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
// silence (120 s before the first beat ever lands, startup) is a hang. The hang is logged, a durable
// hang_*.txt report and a ui_hang.pending sentinel are written and the flight recorder is dumped; recovery
// disarms the sentinel, and the next launch re-logs a sentinel a task-killed session left behind.
// shortcut: no minidump, UI-thread stack capture, [RES] sampling or feature context (Windows dbghelp/PSS and
// WPF-only services); port them when a head-side equivalent exists.
internal sealed class UiHangWatchdog
{
    private const int HeartbeatMs = 2000;
    private const int HangThresholdMs = 10000;
    private const int StartupHangThresholdMs = 120000;
    private const int GraceMs = 3000;
    internal const int MaxReportsPerSession = 5;
    internal const int KeepReports = 4;

    private readonly string _logsDir;
    private long _lastBeatTick = Environment.TickCount64;
    private int _firstBeatSeen;
    private int _startupDone;
    private bool _hangLogged;
    private int _reportsWritten;
    private GcMark _lastGoodGc = GcMark.Now();

    internal UiHangWatchdog(string logsDir) => _logsDir = logsDir;

    internal static UiHangWatchdog? Current;

    private static string DefaultLogsDir => Path.Combine(CorePaths.UserData, "logs");
    private static string SentinelIn(string logsDir) => Path.Combine(logsDir, "ui_hang.pending");

    /// <summary>WPF App.xaml.cs:1869. One watchdog per process.</summary>
    internal static void Start()
    {
        if (Current != null) return;
        var dog = Current = new UiHangWatchdog(DefaultLogsDir);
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
                long silence = Environment.TickCount64 - Volatile.Read(ref _lastBeatTick);
                // WPF UiHangWatchdog.cs:150: GC work is measured from the last good beat.
                if (silence < 2 * HeartbeatMs) _lastGoodGc = GcMark.Now();
                if (IsHung(silence, started))
                {
                    // A sleep/resume gap or a debugger break also stalls the beat, but recovers within one.
                    Thread.Sleep(GraceMs);
                    if (App.IsExiting) return;
                    silence = Environment.TickCount64 - Volatile.Read(ref _lastBeatTick);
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
        Volatile.Write(ref _lastBeatTick, Environment.TickCount64);
        if (Volatile.Read(ref _startupDone) == 1) Volatile.Write(ref _firstBeatSeen, 1);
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
            if (_hangLogged) return;
            _hangLogged = true;
            // WPF UiHangWatchdog.cs:163-181: mirror into the video trace FIRST, which a relaunch cannot scroll
            // and whose enqueue cannot block. This head has no HangContext feature summary, so that part is empty.
            VideoDiag.Log("WATCHDOG", string.Format(CultureInfo.InvariantCulture,
                "UI thread unresponsive for {0:F0}s{1} - last UI mark: {2}; {3}{4}",
                silenceMs / 1000.0, started ? "" : " (never pumped - wedged during startup)",
                VideoDiag.UiMarkDescription, "", StallFacts.Now(_lastGoodGc)));
            Serilog.Log.Error("[WATCHDOG] UI thread unresponsive for {Sec:F0}s{Phase} - likely render-thread deadlock",
                silenceMs / 1000.0, started ? "" : " (never pumped - wedged during startup)");
            WriteHangReport(silenceMs, started);
        }
        else if (_hangLogged)
        {
            _hangLogged = false;
            Serilog.Log.Warning("[WATCHDOG] UI thread recovered");
            VideoDiag.Log("WATCHDOG", "UI thread recovered");
            // The session will tell its own story now; the sentinel speaks only for a task-killed one.
            ClearSentinel(_logsDir);
        }
    }

    /// <summary>WPF WriteHangReport: flushed through to disk before anything slower, capped per session,
    /// newest four kept. Returns the report path, or null.</summary>
    internal string? WriteHangReport(long silenceMs, bool startedPumping)
    {
        try
        {
            if (_reportsWritten >= MaxReportsPerSession) return null;
            _reportsWritten++;
            Directory.CreateDirectory(_logsDir);
            string path = Path.Combine(_logsDir, $"hang_{DateTime.Now:yyyyMMdd_HHmmss}.txt");

            var c = CultureInfo.InvariantCulture;
            var body = new StringBuilder(512);
            body.AppendLine("CCP UI-hang report");
            body.Append("when       : ").AppendLine(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", c));
            body.Append("version    : ").AppendLine(CoreReleaseContent.AppVersion);
            body.Append("pid        : ").AppendLine(Environment.ProcessId.ToString(c));
            body.Append("silence    : ").Append((silenceMs / 1000.0).ToString("F0", c)).AppendLine("s");
            body.Append("phase      : ").AppendLine(startedPumping ? "running" : "STARTUP (dispatcher never pumped)");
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
            return path;
        }
        catch (Exception ex)
        {
            try { Serilog.Log.Error("[WATCHDOG] hang report file failed ({E})", ex.Message); } catch { }
            return null;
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
