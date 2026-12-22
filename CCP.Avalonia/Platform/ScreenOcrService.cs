using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.ScreenCapture;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Platform;

// Scan orchestration. KeywordTriggerHead.SyncOcr owns it and supplies the delivery to the consumer.
internal sealed class ScreenOcrService : IDisposable
{
    internal readonly record struct Word(string Text, Rectangle Bounds, string? Screen = null);
    private readonly Func<CancellationToken, Task<IReadOnlyList<Word>>> _scan;
    private readonly Func<bool> _hasAccess;
    private readonly Func<IReadOnlyList<Word>, CancellationToken, Task<bool>> _deliver;
    private readonly Func<int, CancellationToken, Task> _delay;
    private readonly object _gate = new();
    private Timer? _timer;
    private CancellationTokenSource? _run;
    private CancellationTokenSource? _live; // ends with the run or at a pause; null while paused
    private bool _paused;
    private int _scanning;
    internal int IntervalMs { get; private set; }

    // Linux-only one-shot notice for refused Wayland screenshot portal capture.
    internal static Func<bool> IsLinuxPlatform = OperatingSystem.IsLinux;
    internal static int PortalRefusalNotifiedFlag;
    internal static bool PortalRefusalNotified => Volatile.Read(ref PortalRefusalNotifiedFlag) != 0;
    internal static event Action? PortalRefused;

    internal static void NotifyPortalRefused()
    {
        if (!IsLinuxPlatform()) return;
        if (Interlocked.Exchange(ref PortalRefusalNotifiedFlag, 1) != 0) return;
        try
        {
            Dispatcher.UIThread.Post(() =>
            {
                try { App.Notifications.Show(Loc.Get("awareness_ocr_portal_refused"), NotificationType.Warning, TimeSpan.FromSeconds(10)); }
                catch (Exception ex) { Log.Debug(ex, "Screen OCR portal refusal toast failed"); }
                if (PortalRefused is { } handlers)
                    foreach (Action handler in handlers.GetInvocationList())
                    {
                        try { handler(); }
                        catch (Exception ex) { Log.Debug(ex, "Screen OCR portal refusal listener failed"); }
                    }
            });
        }
        catch (Exception ex) { Log.Debug(ex, "Screen OCR portal refusal notice failed"); }
    }

    /// <summary>The Linux source: X11 root grab or, on Wayland, the Screenshot portal (ScreenFrameSourceFactory), read by
    /// RapidOcrNet. Built once on first use; null off Linux, in a sandboxed run (no capture) or with the models missing.
    /// Windows keeps the WinRT helper (WindowsOcrSource).</summary>
    internal static Lazy<Func<CancellationToken, Task<IReadOnlyList<Word>>>?> Linux = // settable: tests swap in a fake engine path
        new(() => OperatingSystem.IsLinux() ? CreateSource() : null);

    // WPF ScreenOcrService.cs:41-43 only logs why OCR cannot run; so does this.
    internal static Func<CancellationToken, Task<IReadOnlyList<Word>>>? CreateSource(IScreenFrameSource? frames = null, IScreenOcrEngine? engine = null)
    {
        frames ??= ScreenFrameSourceFactory.Create();
        if (frames is UnavailableScreenFrames) { Log.Information("Screen OCR unavailable: no screen capture here"); return null; }
        engine ??= new RapidScreenOcrEngine(); // one per process; its ORT sessions live until exit
        if (!engine.IsAvailable) { Log.Warning("Screen OCR unavailable: OCR models missing"); return null; }
        return Scan(frames, engine);
    }

    // Every monitor's frame through the engine, mapped to desktop pixels. Recognition is CPU-bound: off the UI thread.
    // An unchanged monitor re-delivers its last words without recognition: WPF ScreenOcrService.cs:128-140 re-reads
    // every screen each scan, so the quick confirmations (:85-115) see the same words either way.
    internal static Func<CancellationToken, Task<IReadOnlyList<Word>>> Scan(IScreenFrameSource frames, IScreenOcrEngine engine)
    {
        var changes = new ScreenFrameChanges();
        var cache = new Dictionary<string, Word[]>();
        var run = CancellationToken.None; // each start of the scanner has a new token: a new run drops the cache
        var readers = ""; // so do new recognizers (a language change): unchanged screens must be read with them
        return async token =>
        {
            var result = await frames.CaptureAsync(token).ConfigureAwait(false);
            if (result.Status != ScreenFrameStatus.Available)
            {
                if (!token.IsCancellationRequested && frames is PortalScreenFrames && PortalScreenFrames.Refused) NotifyPortalRefused();
                return [];
            }
            return await Task.Run<IReadOnlyList<Word>>(() =>
            {
                lock (cache)
                {
                    var now = engine.Recognizers;
                    if (token != run || now != readers) { changes.Reset(); cache.Clear(); run = token; readers = now; }
                    return result.Frames.SelectMany(f =>
                    {
                        if (!changes.Changed(f) && cache.TryGetValue(f.Screen, out var last)) return last;
                        cache.Remove(f.Screen); // a cancelled or failed (null) read leaves no words: the next scan reads it again
                        if (engine.Recognize(f, token) is not { } words) return [];
                        return cache[f.Screen] = words.Select(w => new Word(w.Text, f.ToScreen(w.Bounds), f.Screen)).ToArray();
                    }).ToArray();
                }
            }, token).ConfigureAwait(false);
        };
    }

    internal ScreenOcrService(Func<CancellationToken, Task<IReadOnlyList<Word>>> scan,
        Func<bool> hasAccess, Func<IReadOnlyList<Word>, CancellationToken, Task<bool>> deliver,
        Func<int, CancellationToken, Task>? delay = null)
    {
        _scan = scan; _hasAccess = hasAccess; _deliver = deliver; _delay = delay ?? Task.Delay;
    }

    // WPF MainWindow.Awareness.cs:414-428,461-468, KeywordTriggers.cs:119. Access is checked per scan:
    // a lapse skips scans and a regain resumes them (WPF Patreon.cs:190,457), as keyboard input does here.
    internal void Sync(bool master, bool ocr, int intervalMs)
    {
        lock (_gate)
        {
            if (!master || !ocr) { StopLocked(); return; }
            var interval = Math.Max(1, intervalMs);
            if (_run == null)
            {
                IntervalMs = interval;
                _run = new CancellationTokenSource();
                if (!_paused) _live = CancellationTokenSource.CreateLinkedTokenSource(_run.Token);
                _timer = new Timer(_ => _ = TickAsync(), null, IntervalMs, IntervalMs);
            }
            // A running scanner is left alone (WPF Start no-ops while running); only a new interval re-times it.
            else if (interval != IntervalMs) { IntervalMs = interval; _timer?.Change(IntervalMs, IntervalMs); }
        }
    }

    /// <summary>Holds scans without ending the run: the scan source drops its word cache when the run token changes,
    /// and unchanged screens would all be read again. A scan already running finishes but is not delivered.</summary>
    internal void SetPaused(bool paused)
    {
        lock (_gate)
        {
            if (_paused == paused) return;
            _paused = paused;
            if (paused) { _live?.Cancel(); _live?.Dispose(); _live = null; }
            else if (_run != null) _live = CancellationTokenSource.CreateLinkedTokenSource(_run.Token);
        }
    }

    internal void Stop() { lock (_gate) StopLocked(); }
    private void StopLocked()
    {
        _timer?.Dispose(); _timer = null;
        _run?.Cancel(); _live?.Dispose(); _live = null; _run?.Dispose(); _run = null;
    }

    // One discovery and at most three quick confirmations (WPF ScreenOcrService.cs:85-115).
    private int _consecutiveFailures;
    internal int ConsecutiveFailures => Volatile.Read(ref _consecutiveFailures);

    internal async Task TickAsync()
    {
        if (Interlocked.Exchange(ref _scanning, 1) != 0) return;
        try
        {
            CancellationToken run, token;
            lock (_gate)
            {
                if (_run == null || _live == null || !_hasAccess()) return;
                run = _run.Token; token = _live.Token;
            }
            for (var quick = 0; quick <= 3; quick++)
            {
                if (quick > 0) await _delay(200, token).ConfigureAwait(false);
                if (token.IsCancellationRequested || !_hasAccess()) return;
                var words = await _scan(run).ConfigureAwait(false);
                _consecutiveFailures = 0;
                // In-flight results never outlive a stop, a pause or an access lapse (WPF KeywordTriggerService.cs:719).
                if (token.IsCancellationRequested || !_hasAccess()) return;
                if (!await _deliver(words, token).ConfigureAwait(false)) return;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (++_consecutiveFailures == 3) Log.Warning(ex, "Screen OCR failed three consecutive reads");
            else Log.Debug(ex, "Screen OCR scan failed");
        }
        finally { Volatile.Write(ref _scanning, 0); }
    }

    public void Dispose() => Stop();
}
