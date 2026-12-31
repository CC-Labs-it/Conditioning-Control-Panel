using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using Avalonia.Threading;
using ConditioningControlPanel.Services.Logging;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>
/// WPF Services/Video/VideoDiag.cs: the flush-on-write trace for the video show path and the panic key, in its
/// own small file (logs/video-diag.log) so the relaunch a user needs to FILE a report cannot scroll a freeze out of
/// the app-log tail, and every line written through to disk so a hard reset cannot roll it back. The bug report
/// attaches its tail as "===== video/panic diagnostic trace (video-diag.log) =====".
///
/// Same contract as WPF: <see cref="Log"/> only timestamps and enqueues (safe from the UI thread, a LibVLC
/// callback thread or a timer), one background thread owns the file, the queue is bounded, and a second
/// background thread posts a Normal and an Input beat to the dispatcher every second and writes the stall ladder.
/// One forced difference: WPF's slow-operation tracer reads <c>Dispatcher.Hooks</c> (OperationStarted /
/// OperationCompleted), which Avalonia's Dispatcher does not expose, so no "DISPATCH slow op" lines are written
/// here; the UI marks and the stall ladder are.
/// </summary>
internal static class VideoDiag
{
    private const int MaxQueued = 4000;
    private static readonly long AliveMarkerTicks = TimeSpan.TicksPerMinute * 10;
    private const long MaxFileBytes = 1_000_000;

    private static readonly ConcurrentQueue<string> _queue = new();
    private static readonly AutoResetEvent _signal = new(false);
    private static int _started;
    private static int _dropped;
    private static string _path = "";

    private static long _lastUiBeatTicks;
    private static volatile bool _uiBeatSeen;
    private static long _lastUiInputBeatTicks;
    private static string _headerDate = "";

    /// <summary>Milliseconds since the UI thread last ran a posted callback (0 if never started).</summary>
    public static long UiStallMs
    {
        get
        {
            var last = Interlocked.Read(ref _lastUiBeatTicks);
            if (last == 0) return 0;
            return (DateTime.UtcNow.Ticks - last) / TimeSpan.TicksPerMillisecond;
        }
    }

    /// <summary>Milliseconds since the UI thread last ran a callback posted at INPUT priority (0 if never started).</summary>
    public static long UiInputStallMs
    {
        get
        {
            var last = Interlocked.Read(ref _lastUiInputBeatTicks);
            if (last == 0) return 0;
            return (DateTime.UtcNow.Ticks - last) / TimeSpan.TicksPerMillisecond;
        }
    }

    /// <summary>The trace file, for tests.</summary>
    internal static string FilePath => _path;

    /// <summary>WPF App.xaml.cs:2539, right after the hang watchdog. Idempotent; never throws.</summary>
    public static void Start(string? logsDir = null)
    {
        if (Interlocked.Exchange(ref _started, 1) == 1) return;
        try
        {
            var dir = logsDir ?? Path.Combine(CorePaths.UserData, "logs");
            Directory.CreateDirectory(dir);
            _path = Path.Combine(dir, "video-diag.log");
            RollIfNeeded();
        }
        catch { /* diagnostics must never take the app down */ }

        new Thread(WriterLoop) { IsBackground = true, Name = "VideoDiagWriter", Priority = ThreadPriority.BelowNormal }.Start();
        // AboveNormal as in WPF (7.4.2): it sleeps almost always, and at BelowNormal it starved through the stalls it reports.
        new Thread(HeartbeatLoop) { IsBackground = true, Name = "VideoDiagHeartbeat", Priority = ThreadPriority.AboveNormal }.Start();

        Log("SESSION", $"---- app start, v{CoreReleaseContent.AppVersion}, pid {Environment.ProcessId} ----");
    }

    /// <summary>Record one trace line. Enqueue-only; safe from any thread.</summary>
    public static void Log(string tag, string message)
    {
        if (_started == 0) return;
        try
        {
            if (_queue.Count >= MaxQueued)
            {
                Interlocked.Increment(ref _dropped);
                return;
            }
            var line = string.Concat(
                DateTime.Now.ToString("HH:mm:ss.fff"),
                " [t", Environment.CurrentManagedThreadId.ToString(), "]",
                _uiBeatSeen ? " (ui+" + UiStallMs.ToString() + "ms)" : "",
                " ", tag, ": ", message);
            _queue.Enqueue(line);
            _signal.Set();
        }
        catch { }
    }

    // UI-thread breadcrumb (WPF #775/#777/#779/#780): written only by the UI thread, read by the beat threads.
    private static string _uiMark = "(idle)";
    private static long _uiMarkTicks;

    /// <summary>Stamp what the UI thread is about to do. UI thread only; never throws.</summary>
    public static void UiMark(string label)
    {
        _uiMark = label;
        Volatile.Write(ref _uiMarkTicks, DateTime.UtcNow.Ticks);
    }

    public static UiMarkScope UiScope(string label) => new(label);

    public readonly struct UiMarkScope : IDisposable
    {
        private readonly string _previous;
        internal UiMarkScope(string label)
        {
            _previous = _uiMark;
            UiMark(label);
        }
        public void Dispose() => UiMark(_previous);
    }

    /// <summary>"Compositor.Show (entered 41213ms ago)": what the UI thread was last doing. Any thread.</summary>
    public static string UiMarkDescription
    {
        get
        {
            try
            {
                var mark = _uiMark;
                var at = Volatile.Read(ref _uiMarkTicks);
                if (at == 0) return mark;
                long ageMs = (DateTime.UtcNow.Ticks - at) / TimeSpan.TicksPerMillisecond;
                return $"{mark} (entered {ageMs}ms ago)";
            }
            catch { return "(unknown)"; }
        }
    }

    /// <summary>Last <paramref name="maxLines"/> lines of the trace, for the bug report attachment.</summary>
    public static string Tail(int maxLines)
    {
        try
        {
            if (string.IsNullOrEmpty(_path) || !File.Exists(_path)) return string.Empty;
            using var fs = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var sr = new StreamReader(fs, Encoding.UTF8);
            var buf = new List<string>();
            string? line;
            while ((line = sr.ReadLine()) != null)
            {
                buf.Add(line);
                if (buf.Count > maxLines * 3) buf.RemoveRange(0, buf.Count - maxLines);
            }
            int start = Math.Max(0, buf.Count - maxLines);
            return string.Join(Environment.NewLine, buf.GetRange(start, buf.Count - start));
        }
        catch { return string.Empty; }
    }

    /// <summary>Drain the queue now (tests; the writer thread does the same on its signal).</summary>
    internal static void Flush() => Drain();

    private static readonly object _drainLock = new();

    private static void WriterLoop()
    {
        while (true)
        {
            try
            {
                _signal.WaitOne(1000);
                Drain();
            }
            catch { }
        }
    }

    private static void Drain()
    {
        lock (_drainLock)
        {
            try
            {
                if (_queue.IsEmpty) return;
                if (string.IsNullOrEmpty(_path)) { while (_queue.TryDequeue(out _)) { } return; }

                // WriteThrough + Flush(true): the bytes are past the OS cache when this returns. Opened per drain
                // so an external reader (the bug report tail) always sees a complete file.
                using var fs = new FileStream(_path, FileMode.Append, FileAccess.Write,
                    FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.WriteThrough);
                using var sw = new StreamWriter(fs, Encoding.UTF8);
                var today = DateTime.Now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);   // row B235
                if (fs.Length == 0 || _headerDate != today)
                {
                    _headerDate = today;
                    sw.WriteLine($"==== {today} (local, UTC{DateTime.Now:zzz}) ====");
                }
                // Redacted on the way to disk, on this thread (WPF VideoDiag.cs:281-295): the file bypasses Serilog.
                while (_queue.TryDequeue(out var line))
                    sw.WriteLine(LogRedactor.Redact(line));
                int dropped = Interlocked.Exchange(ref _dropped, 0);
                if (dropped > 0) sw.WriteLine($"(diag queue overflow — {dropped} line(s) dropped)");
                sw.Flush();
                fs.Flush(true);
                RollIfNeeded();
            }
            catch
            {
                try { while (_queue.Count > MaxQueued / 2 && _queue.TryDequeue(out _)) { } } catch { }
            }
        }
    }

    private static void RollIfNeeded()
    {
        try
        {
            if (string.IsNullOrEmpty(_path) || !File.Exists(_path)) return;
            if (new FileInfo(_path).Length < MaxFileBytes) return;
            var prev = _path + ".1";
            try { if (File.Exists(prev)) File.Delete(prev); } catch { }
            File.Move(_path, prev);
        }
        catch { }
    }

    /// <summary>WPF VideoDiag.HeartbeatLoop (VideoDiag.cs:338-446): a Normal and an Input beat every second,
    /// the escalating stall ladder, the starvation ladder, recovery lines and the 10-minute alive marker.</summary>
    private static void HeartbeatLoop()
    {
        long lastReported = 0;
        long inputLastReported = 0;
        long aliveMarkerTicks = 0;
        var thresholds = new long[] { 3_000, 10_000, 30_000, 60_000, 300_000, 900_000 };

        var normalBeat = new Action(() =>
        {
            Interlocked.Exchange(ref _lastUiBeatTicks, DateTime.UtcNow.Ticks);
            _uiBeatSeen = true;
        });
        var inputBeat = new Action(() => Interlocked.Exchange(ref _lastUiInputBeatTicks, DateTime.UtcNow.Ticks));

        Interlocked.Exchange(ref _lastUiBeatTicks, DateTime.UtcNow.Ticks);
        Interlocked.Exchange(ref _lastUiInputBeatTicks, DateTime.UtcNow.Ticks);

        var lastGoodGc = GcMark.Now();
        var sleepClock = new System.Diagnostics.Stopwatch();

        while (true)
        {
            try
            {
                sleepClock.Restart();
                Thread.Sleep(1000);
                if (App.IsExiting) return;
                long slept = sleepClock.ElapsedMilliseconds;
                if (StallFacts.IsLate(slept))
                    Log("UI", StallFacts.LateLine(slept, 1000) + StallFacts.Now(lastGoodGc));

                Dispatcher.UIThread.Post(normalBeat, DispatcherPriority.Normal);
                Dispatcher.UIThread.Post(inputBeat, DispatcherPriority.Input);

                long stall = UiStallMs;
                long inputStall = UiInputStallMs;

                if (inputStall >= 3000 && stall < 2000)
                {
                    foreach (var t in thresholds)
                    {
                        if (inputStall >= t && inputLastReported < t)
                        {
                            inputLastReported = t;
                            Log("UI", $"dispatcher STARVED at INPUT priority for {inputStall}ms while Normal still runs (ui+{stall}ms) - something above Input is re-posting itself; the window will repaint but ignore clicks - last UI mark: {UiMarkDescription}{StallFacts.Now(lastGoodGc)} last={HangContext.LastBreadcrumb()}");
                            break;
                        }
                    }
                }
                else if (inputStall < 2000 && inputLastReported > 0)
                {
                    Log("UI", $"input priority RECOVERED after {inputLastReported}ms+ of starvation");
                    inputLastReported = 0;
                }

                if (stall < 2000)
                {
                    lastGoodGc = GcMark.Now();
                    if (lastReported > 0)
                    {
                        Log("UI", $"dispatcher RECOVERED after {lastReported}ms+ of silence");
                        lastReported = 0;
                    }
                    if (DateTime.UtcNow.Ticks - aliveMarkerTicks > AliveMarkerTicks)
                    {
                        aliveMarkerTicks = DateTime.UtcNow.Ticks;
                        Log("UI", "dispatcher alive");
                    }
                    continue;
                }

                foreach (var t in thresholds)
                {
                    if (stall >= t && lastReported < t)
                    {
                        lastReported = t;
                        Log("UI", $"dispatcher UNRESPONSIVE for {stall}ms (input+{inputStall}ms, no posted callback has run) - last UI mark: {UiMarkDescription}{StallFacts.Now(lastGoodGc)} last={HangContext.LastBreadcrumb()}");
                        break;
                    }
                }
            }
            catch { }
        }
    }
}
