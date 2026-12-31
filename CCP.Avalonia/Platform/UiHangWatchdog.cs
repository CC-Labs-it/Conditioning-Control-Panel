using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Avalonia.Threading;
using ConditioningControlPanel.Services;

namespace ConditioningControlPanel.Avalonia.Platform;

// WPF Services/UI/UiHangWatchdog.cs: a background thread posts a heartbeat to the UI thread every 2 s; 10 s of
// silence (120 s before the first beat ever lands, startup) is a hang. The hang is logged with the last UI mark,
// the feature state (HangContext) and the stall facts; a durable hang_*.txt report (header, last UI mark, the
// HangContext block with the renderer, Auto performance and feature-state lines) and a ui_hang.pending sentinel
// are written, the flight recorder is dumped, and then the UI thread's managed stack is appended (UiThreadStacks;
// Windows only, Linux names why and adds what each thread was doing, LinuxThreadFacts). Recovery disarms the sentinel; the next launch re-logs one a task-killed
// session left behind.
// Not on this head, and not report lines: the minidump file (WPF writes hang_*.dmp through dbghelp, a Windows
// debugging API with no counterpart on Linux, and no bug report ever carried one), the [RES] resource sampler
// and its [RES-JUMP] breakdown (Windows USER/GDI counters and a Win32 address-space walk), and the
// --test-ui-hang developer switch.
internal sealed class UiHangWatchdog
{
    private const int HeartbeatMs = 2000;
    private const int HangThresholdMs = 10000;
    private const int StartupHangThresholdMs = 120000;
    private const int GraceMs = 3000;
    internal const int MaxReportsPerSession = 5;
    internal const int KeepReports = 4;
    /// <summary>WPF UiHangWatchdog.cs:477: how long the in-process stack capture may take.</summary>
    internal const int StackCaptureBudgetMs = 20_000;

    private readonly string _logsDir;
    private long _lastBeatTick;
    private readonly Func<long> _clock;
    private int _firstBeatSeen;
    private int _startupDone;
    private bool _hangLogged;
    private int _reportsWritten;
    private int _uiManagedThreadId = -1;
    private GcMark _lastGoodGc = GcMark.Now();
    private DrawingWatch? _drawing;

    /// <summary>The stack capture, a seam so a test need not snapshot its own process for every report.</summary>
    internal Func<int, string> CaptureStacks = id => UiThreadStacks.CaptureWithBudget(id, StackCaptureBudgetMs);

    internal UiHangWatchdog(string logsDir, Func<long>? clock = null)
    {
        _logsDir = logsDir;
        _clock = clock ?? WatchdogClock.AwakeMs;
        _lastBeatTick = _clock();
    }

    internal long SilenceMs => _clock() - Volatile.Read(ref _lastBeatTick);

    /// <summary>What a hang during a Lockdown does beyond the report (owner 2026-12-13, "Fail safe after 15 s").</summary>
    internal LockdownFailSafe FailSafe { get; set; } = new();

    internal static UiHangWatchdog? Current;

    private static string DefaultLogsDir => Path.Combine(CorePaths.UserData, "logs");
    private static string SentinelIn(string logsDir) => Path.Combine(logsDir, "ui_hang.pending");

    /// <summary>WPF App.xaml.cs:1869. One watchdog per process.</summary>
    internal static void Start()
    {
        if (Current != null) return;
        var dog = Current = new UiHangWatchdog(DefaultLogsDir);
        if (OperatingSystem.IsLinux()) dog._drawing = new DrawingWatch();   // #1918: drawing stops, the UI thread does not
        // AboveNormal as in WPF (7.4.2): it sleeps almost always and must not starve in a process-wide stall.
        new Thread(dog.Loop) { IsBackground = true, Name = "UiHangWatchdog", Priority = ThreadPriority.AboveNormal }.Start();
    }

    internal static long ThresholdFor(bool hasPumpedOnce) => hasPumpedOnce ? HangThresholdMs : StartupHangThresholdMs;

    internal static bool IsHung(long silenceMs, bool hasPumpedOnce) => silenceMs > ThresholdFor(hasPumpedOnce);

    private void Loop()
    {
        while (true)
        {
            try
            {
                Thread.Sleep(HeartbeatMs);
                if (App.IsExiting) return;
                Dispatcher.UIThread.Post(Beat, DispatcherPriority.Normal);

                bool started = Started;
                long silence = SilenceMs;
                // WPF UiHangWatchdog.cs:150: GC work is measured from the last good beat.
                if (silence < 2 * HeartbeatMs) _lastGoodGc = GcMark.Now();
                if (IsHung(silence, started))
                {
                    // A sleep/resume gap or a debugger break also stalls the beat, but recovers within one.
                    Thread.Sleep(GraceMs);
                    if (App.IsExiting) return;
                    silence = SilenceMs;
                    // During a Lockdown the verdict waits for the fail-safe's full 15 s and measures again, so the
                    // fail-safe goes at 15 s, not after the report's stack capture (which can take 20 s).
                    if (IsHung(silence, started) && FailSafe.WantsFullSilence(silence, started))
                    {
                        Thread.Sleep((int)(LockdownFailSafe.SilenceMs - silence) + 50);
                        if (App.IsExiting) return;
                        silence = SilenceMs;
                    }
                }
                Observe(silence, started);
            }
            catch { }
        }
    }

    /// <summary>WPF's startup runs inside OnStartup, so its first beat lands only once startup is over. Here
    /// the startup steps yield a frame each behind the splash; a beat between them must not end the
    /// 120 s startup allowance, or a slow cold step would be judged on the 10 s budget.</summary>
    internal void Beat()
    {
        Volatile.Write(ref _lastBeatTick, _clock());
        // The beat runs on the UI thread: this is the managed thread the stack capture looks for
        // (WPF SafeUiManagedThreadId reads dispatcher.Thread, which Avalonia's dispatcher does not expose).
        Volatile.Write(ref _uiManagedThreadId, Environment.CurrentManagedThreadId);
        if (Volatile.Read(ref _startupDone) == 1) Volatile.Write(ref _firstBeatSeen, 1);
        LinuxThreadFacts.RememberUiThread();
        try { _drawing?.Beat(); }
        catch (Exception ex) { Serilog.Log.Debug("[WATCHDOG] drawing check: {E}", ex.Message); }
    }

    /// <summary>WPF App.xaml.cs:4069-4074 (OnStartup returns): from the next beat on, the running budget applies.</summary>
    internal void EndStartup() => Volatile.Write(ref _startupDone, 1);

    internal bool Started => Volatile.Read(ref _firstBeatSeen) == 1;

    /// <summary>One verdict after the grace re-check: the first hung one of an episode logs and writes the
    /// report, the first healthy one after it logs the recovery and disarms the sentinel.</summary>
    internal void Observe(long silenceMs, bool started)
    {
        if (IsHung(silenceMs, started))
        {
            // Before the report: during a Lockdown, 15 s of silence ends things (LockdownFailSafe).
            try { FailSafe.OnHung(silenceMs, started, () => Volatile.Read(ref _lastBeatTick)); }
            catch (Exception ex) { try { Serilog.Log.Warning(ex, "[WATCHDOG] Lockdown fail-safe failed"); } catch { } }
            if (_hangLogged) return;
            _hangLogged = true;
            // WPF UiHangWatchdog.cs:163-184: the last UI mark names the call the UI thread never returned from,
            // HangContext which feature was live, StallFacts the GC work and memory. The video trace gets it
            // FIRST: a relaunch cannot scroll it and its enqueue cannot block.
            string mark = VideoDiag.UiMarkDescription;
            string state = HangContext.DescribeCompact();
            string facts = StallFacts.Now(_lastGoodGc);
            VideoDiag.Log("WATCHDOG", string.Format(CultureInfo.InvariantCulture,
                "UI thread unresponsive for {0:F0}s{1} - last UI mark: {2}; {3}{4}",
                silenceMs / 1000.0, started ? "" : " (never pumped - wedged during startup)", mark, state, facts));
            Serilog.Log.Error("[WATCHDOG] UI thread unresponsive for {Sec:F0}s{Phase} - likely render-thread deadlock; last UI mark: {Mark}; {State}{Facts}",
                silenceMs / 1000.0, started ? "" : " (never pumped - wedged during startup)", mark, state, facts);
            WriteHangReport(silenceMs, started, mark, Volatile.Read(ref _uiManagedThreadId));
        }
        else if (_hangLogged || FailSafe.Fired)
        {
            FailSafe.OnHealthy();
            if (!_hangLogged) return;
            _hangLogged = false;
            Serilog.Log.Warning("[WATCHDOG] UI thread recovered");
            VideoDiag.Log("WATCHDOG", "UI thread recovered");
            // The session will tell its own story now; the sentinel speaks only for a task-killed one.
            ClearSentinel(_logsDir);
        }
    }

    /// <summary>WPF WriteHangReport (UiHangWatchdog.cs:408-470): flushed through to disk before anything slower,
    /// capped per session, newest four kept; the stack is appended only after the rest is safe. Returns the
    /// report path, or null.</summary>
    internal string? WriteHangReport(long silenceMs, bool startedPumping, string? mark = null, int uiManagedThreadId = -1)
    {
        try
        {
            if (_reportsWritten >= MaxReportsPerSession) return null;
            _reportsWritten++;
            Directory.CreateDirectory(_logsDir);
            string path = Path.Combine(_logsDir, $"hang_{DateTime.Now:yyyyMMdd_HHmmss}.txt");

            var c = CultureInfo.InvariantCulture;
            var body = new StringBuilder(2048);
            body.AppendLine("CCP UI-hang report");
            body.Append("when       : ").AppendLine(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", c));
            body.Append("version    : ").AppendLine(CoreReleaseContent.AppVersion);
            body.Append("pid        : ").AppendLine(Environment.ProcessId.ToString(c));
            body.Append("silence    : ").Append((silenceMs / 1000.0).ToString("F0", c)).AppendLine("s");
            body.Append("phase      : ").AppendLine(startedPumping ? "running" : "STARTUP (dispatcher never pumped)");
            body.Append("lastUiMark : ").AppendLine(mark ?? VideoDiag.UiMarkDescription);
            body.AppendLine();
            body.AppendLine(HangContext.Describe());
            string text = body.ToString();

            WriteThrough(path, text);
            WriteThrough(SentinelIn(_logsDir), text);
            PruneReports();

            // File name only: this head's log file is not redacted, and the full path names the user.
            Serilog.Log.Error("[WATCHDOG] hang report written: {File}", Path.GetFileName(path));
            // WPF UiHangWatchdog.cs:447; the trace's writer redacts the path on its way to disk.
            VideoDiag.Log("WATCHDOG", "hang report written: " + path);
            // The report is the moment; the flight recorder is the run-up to it.
            FlightRecorder.DumpIfActive("hang");
            // ...and only NOW the expensive part, which can add to the evidence but never cost it.
            AppendUiThreadStacks(path, text, uiManagedThreadId);
            return path;
        }
        catch (Exception ex)
        {
            // WPF :462-468: if the file could not be written, at least get the state into the log.
            try
            {
                Serilog.Log.Error("[WATCHDOG] hang report file failed ({E}); state inline:{NL}{State}",
                    ex.Message, Environment.NewLine, HangContext.Describe());
            }
            catch { }
            return null;
        }
    }

    /// <summary>WPF AppendUiThreadStacks (UiHangWatchdog.cs:499-535): append the stack block, then re-arm the
    /// sentinel with the fuller text so a task-killed session still carries the stack into the next log.</summary>
    private void AppendUiThreadStacks(string path, string reportSoFar, int uiManagedThreadId)
    {
        try
        {
            string stacks = CaptureStacks(uiManagedThreadId);
            string block = "ui thread managed stack (captured in-process at hang time)" + Environment.NewLine + stacks;

            using (var fs = new FileStream(path, FileMode.Append, FileAccess.Write,
                       FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.WriteThrough))
            using (var sw = new StreamWriter(fs, Encoding.UTF8))
            {
                sw.Write(Environment.NewLine);
                sw.Write(block);
                sw.Flush();
                fs.Flush(true);
            }
            WriteThrough(SentinelIn(_logsDir), reportSoFar + Environment.NewLine + block);

            Serilog.Log.Error("[WATCHDOG] ui thread stack captured into {File}{NL}{Stacks}",
                Path.GetFileName(path), Environment.NewLine, stacks);
            VideoDiag.Log("WATCHDOG", "ui thread stack captured into " + path);
        }
        catch (Exception ex)
        {
            try
            {
                Serilog.Log.Error("[WATCHDOG] ui thread stack capture failed: {E}", ex.Message);
                VideoDiag.Log("WATCHDOG", "ui thread stack capture failed: " + ex.Message);
            }
            catch { }
        }
    }

    // WPF CleanupOldReports (UiHangWatchdog.cs:602-614): its own try, so a listing that throws cannot skip the dump.
    internal void PruneReports()
    {
        try
        {
            foreach (var f in new DirectoryInfo(_logsDir).GetFiles("hang_*.txt")
                         .OrderByDescending(f => f.LastWriteTimeUtc).Skip(KeepReports))
                try { f.Delete(); } catch { }
        }
        catch { }
    }

    // WriteThrough: a hard power-off must not take the file back with it.
    private static void WriteThrough(string path, string text)
    {
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write,
            FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.WriteThrough);
        using var sw = new StreamWriter(fs, Encoding.UTF8);
        sw.Write(text);
        sw.Flush();
        fs.Flush(true);
    }

    private static void ClearSentinel(string logsDir)
    {
        try { File.Delete(SentinelIn(logsDir)); } catch { }
    }

    /// <summary>WPF App.OnExit:5934: a clean exit, even a slow one, is not a hang.</summary>
    internal static void ClearSentinelOnCleanExit(string? logsDir = null) => ClearSentinel(logsDir ?? DefaultLogsDir);

    /// <summary>WPF App.xaml.cs:1859: a sentinel that survived means the last session died wedged; re-log it
    /// at Error (the file floor is Information) and consume it so it reports once.</summary>
    internal static void ConsumeAndReportPreviousHang(Serilog.ILogger? logger, string? logsDir = null)
    {
        try
        {
            string path = SentinelIn(logsDir ?? DefaultLogsDir);
            if (!File.Exists(path)) return;
            string body = "";
            DateTime armed = DateTime.MinValue;
            try { body = File.ReadAllText(path).Trim(); } catch { }
            try { armed = File.GetLastWriteTime(path); } catch { }
            logger?.Error(
                "[WATCHDOG] PREVIOUS SESSION HUNG: the UI thread was unresponsive at {Armed} and the process " +
                "died without recovering (task-kill / hard reset), so nothing else was logged. " +
                "Captured state follows; a matching hang_*.txt may be next to this log.{NL}{Body}",
                armed == DateTime.MinValue ? "(unknown)" : armed.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                Environment.NewLine,
                string.IsNullOrWhiteSpace(body) ? "(state unavailable)" : body);
            File.Delete(path);
        }
        catch { }
    }
}
