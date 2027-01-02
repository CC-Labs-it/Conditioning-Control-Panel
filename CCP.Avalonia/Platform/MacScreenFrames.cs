using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.ScreenCapture;
using PixelRect = Avalonia.PixelRect;

namespace ConditioningControlPanel.Avalonia.Platform;

// A scan owns its streams. Keep no stream, pooled frame or native surface between scans.
internal sealed class MacScreenFrames : IScreenFrameSource
{
    internal readonly record struct Display(string Name, PixelRect Bounds, double Scaling, bool IsPrimary);

    private readonly Func<MacDesktopFrameSource?> _open;
    private readonly Func<CancellationToken, Task<IReadOnlyList<Display>>> _eligible;
    private bool _refused;

    // Keep unchanged-screen recognition only for this run. Stop must release the
    // history without waiting on the OCR worker. A late worker can finish writing
    // to its detached history but cannot put it back into the scanner.
    internal sealed class Layout(Func<IEnumerable<MacDisplay>> read)
    {
        internal readonly MacDisplay[] Displays = read().OrderBy(d => d.Id).ToArray();
        internal bool Current() => Displays.SequenceEqual(read().OrderBy(d => d.Id));
    }

    private sealed class Captured(IList<ScreenFrame> frames, Layout layout)
        : System.Collections.ObjectModel.ReadOnlyCollection<ScreenFrame>(frames)
    {
        internal readonly Layout Pinned = layout;
    }

    internal sealed class History(CancellationToken run, Layout layout)
    {
        internal readonly Layout Pinned = layout;
        internal readonly CancellationToken Run = run;
        internal readonly ScreenFrameChanges Changes = new();
        internal readonly Dictionary<string, ScreenOcrService.Word[]> Words = new();
        internal CancellationTokenRegistration Stop;
    }

    private History? _history;
    internal History? CurrentHistory => Volatile.Read(ref _history);

    internal History? HistoryFor(CancellationToken token, IReadOnlyList<ScreenFrame> frames)
    {
        if (frames is not Captured scan || !scan.Pinned.Current())
        {
            ForgetHistory();
            return null;
        }
        if (CurrentHistory is { } current && current.Run == token &&
            current.Pinned.Displays.SequenceEqual(scan.Pinned.Displays)) return current;
        var next = new History(token, scan.Pinned);
        Interlocked.Exchange(ref _history, next)?.Stop.Unregister();
        next.Stop = token.Register(() => Interlocked.CompareExchange(ref _history, null, next));
        return next;
    }

    internal void ForgetHistory() => Interlocked.Exchange(ref _history, null)?.Stop.Unregister();

    private readonly Func<bool> _granted;

    internal MacScreenFrames(Func<MacDesktopFrameSource?> open, Func<CancellationToken, Task<IReadOnlyList<Display>>> eligible,
        Func<bool> granted)
    {
        _open = open;
        _eligible = eligible;
        _granted = granted;
    }

    // Frames are already closed during recognition. Check the no-prompt system
    // grant again after the CPU work and when the UI thread dequeues the words.
    internal sealed class Recognition(MacScreenFrames owner, History history, ScreenOcrService.Word[] words)
        : System.Collections.ObjectModel.ReadOnlyCollection<ScreenOcrService.Word>(words)
    {
        internal bool CanDeliver()
        {
            if (!ReferenceEquals(owner.CurrentHistory, history) || history.Run.IsCancellationRequested) return false;
            try { if (owner._granted() && history.Pinned.Current()) return true; }
            catch { }
            if (ReferenceEquals(Interlocked.CompareExchange(ref owner._history, null, history), history))
                history.Stop.Unregister();
            return false;
        }
    }

    internal static IScreenFrameSource Create() => MacDesktopFrameSource.Eligible
        ? new MacScreenFrames(MacDesktopFrameSource.Create, ActiveDisplays, MacDesktopFrameSource.StillAuthorized)
        : new UnavailableScreenFrames();

    private static Task<IReadOnlyList<Display>> ActiveDisplays(CancellationToken token) =>
        Dispatcher.UIThread.InvokeAsync<IReadOnlyList<Display>>(() =>
        {
            if (token.IsCancellationRequested || !MacDesktopFrameSource.Eligible) return [];
            var settings = CoreSettings.Current;
            if (!settings.KeywordTriggersEnabled || !settings.ScreenOcrEnabled || !KeywordAudioRuntime.HasAccess ||
                !KeywordTriggerHead.Engine.IsActive || (CoreSession.IsSessionRunning && CoreSession.IsSessionPaused))
                return [];
            if (KeywordMatchRules.NeedsForeground(settings))
            {
                var app = KeywordTriggerHead.OcrForeground();
                if (string.IsNullOrEmpty(app.Process) || !KeywordMatchRules.AppAllowed(settings, app.Process, app.Own))
                    return [];
            }
            return WebcamScreens.Enumerate().Select(s =>
                new Display(WebcamScreens.Name(s), s.Bounds, s.Scaling, s.IsPrimary)).ToArray();
        }).GetTask();

    public async Task<ScreenFrameResult> CaptureAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_refused) return ScreenFrameResult.Unavailable;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(5));
        var token = limit.Token;
        var frames = new List<ScreenFrame>();
        bool published = false;
        try
        {
            var displays = await _eligible(token).WaitAsync(token).ConfigureAwait(false);
            if (displays.Count == 0) return ScreenFrameResult.Unavailable;
            token.ThrowIfCancellationRequested();
            using var source = _open();
            if (source is not { Usable: true })
            {
                _refused = true;
                return ScreenFrameResult.Unavailable;
            }
            using var cancel = token.Register(source.Dispose);
            // Pin physical display identity for the whole scan, through recognition
            // and queued delivery. A replacement can have identical pixel bounds.
            var layout = new Layout(source.DisplayLayout);
            foreach (var display in displays)
            {
                token.ThrowIfCancellationRequested();
                var b = display.Bounds;
                if (b.Width <= 0 || b.Height <= 0) return ScreenFrameResult.Unavailable;
                var id = MacDesktopFrameSource.Match(layout.Displays, b, display.Scaling, display.IsPrimary);
                if (id == 0) return ScreenFrameResult.Unavailable;
                source.SetTargets([(b, display.Scaling, display.IsPrimary)]);
                int downscale = Math.Max(1, (int)Math.Ceiling(Math.Sqrt((double)b.Width * b.Height / 16_777_216)));
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    using var frame = source.Capture(b, downscale, id);
                    token.ThrowIfCancellationRequested();
                    if (frame != null)
                    {
                        source.StopCapture();
                        int stride = checked(frame.Width * 4);
                        var copy = frame.Pixels.AsMemory(0, checked(stride * frame.Height)).ToArray();
                        frames.Add(new ScreenFrame(display.Name, new Rectangle(b.X, b.Y, b.Width, b.Height),
                            display.Scaling, frame.Width, frame.Height, stride, ScreenPixelFormat.Bgra32, copy));
                        break;
                    }
                    if (!source.Usable) return ScreenFrameResult.Unavailable;
                    await Task.Delay(30, token).ConfigureAwait(false);
                }
                // Refuse the entire scan on an access, app scope or monitor change.
                if (!displays.SequenceEqual(await _eligible(token).WaitAsync(token).ConfigureAwait(false)) ||
                    !source.Allowed || !layout.Current())
                    return ScreenFrameResult.Unavailable;
            }
            token.ThrowIfCancellationRequested();
            published = true;
            return new ScreenFrameResult(ScreenFrameStatus.Available, new Captured(frames, layout));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch { return ScreenFrameResult.Unavailable; }
        finally { if (!published) Clear(frames); }
    }

    internal static void Clear(IEnumerable<ScreenFrame> frames)
    {
        foreach (var frame in frames)
            if (MemoryMarshal.TryGetArray(frame.Pixels, out var buffer)) buffer.AsSpan().Clear();
    }
}
