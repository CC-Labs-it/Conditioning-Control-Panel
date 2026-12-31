using System;
using System.IO;
using System.Text;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Logging;
using Serilog.Core;
using Serilog.Events;

namespace ConditioningControlPanel.Avalonia.Platform;

// WPF Services/Logging/FlightRecorderSink.cs: the last 4,096 events, Debug included, kept in memory and
// written to logs/diag-*.log on an error, a crash or a bug report. Values arrive redacted by the pipeline's
// enricher (Platform/LogPipeline.cs), and each line goes through WPF's CcpLineFormatter, which redacts the
// finished line too (an interpolated message carries its path in the template, where no enricher sees it).
internal sealed class FlightRecorder : ILogEventSink
{
    internal const int Capacity = 4096;
    internal const int KeepDumps = 5;
    private const int AutoDumpCooldownMs = 60_000;

    private readonly LogEvent?[] _ring = new LogEvent?[Capacity];
    private readonly object _gate = new();
    private readonly string _logsDir;
    private readonly string _sessionId;
    private int _next;
    private long _lastAutoDump = -AutoDumpCooldownMs;

    internal FlightRecorder(string logsDir, string? sessionId = null)
    {
        _logsDir = logsDir;
        _sessionId = sessionId ?? LogPipeline.SessionId;
    }

    internal static FlightRecorder? Current;

    /// <summary>WPF: cancellations thrown while the app closes are ordinary shutdown, not a failure.</summary>
    internal static Func<bool> ShuttingDown = () => App.IsExiting;

    // WPF LogPipeline.cs:99 and BugReportService's head seams.
    internal static FlightRecorder Install(string logsDir)
    {
        var recorder = new FlightRecorder(logsDir);
        Current = recorder;
        BugReportService.FlightRecorderDump = reason => DumpIfActive(reason);
        BugReportService.NewestFlightRecorderDump = NewestDump;
        return recorder;
    }

    public void Emit(LogEvent logEvent)
    {
        if (logEvent == null) return;
        bool autoDump = false;
        try
        {
            lock (_gate)
            {
                _ring[_next] = logEvent;
                _next = (_next + 1) % Capacity;
                if (logEvent.Level >= LogEventLevel.Error && !(logEvent.Exception is OperationCanceledException && ShuttingDown()))
                {
                    long now = Environment.TickCount64;
                    if (now - _lastAutoDump >= AutoDumpCooldownMs) { _lastAutoDump = now; autoDump = true; }
                }
            }
        }
        catch { }
        if (autoDump) Dump("error");
    }

    internal static string? DumpIfActive(string reason)
    {
        try { return Current?.Dump(reason); }
        catch { return null; }
    }

    internal string? Dump(string reason)
    {
        try
        {
            var events = new LogEvent?[Capacity];
            int start;
            lock (_gate) { Array.Copy(_ring, events, Capacity); start = _next; }
            var formatter = new CcpLineFormatter();
            var sb = new StringBuilder(64 * 1024);
            int count = 0;
            using (var sw = new StringWriter(sb))
            {
                // Oldest first, formatted outside the lock so logging threads never wait on a dump.
                for (int i = 0; i < Capacity; i++)
                {
                    var e = events[(start + i) % Capacity];
                    if (e == null) continue;
                    try { formatter.Format(e, sw); count++; } catch { }
                }
            }
            if (count == 0) return null;
            var safeReason = Sanitise(reason);
            // WPF FlightRecorderSink.cs:1327-1331, word for word.
            var header = $"== CCP diag dump reason={safeReason} v{SafeVersion()} session {_sessionId} {DateTime.Now:yyyy-MM-dd HH:mm:ss zzz} events={count} =={Environment.NewLine}";
            Directory.CreateDirectory(_logsDir);
            var path = Path.Combine(_logsDir, $"diag-{DateTime.Now:yyyyMMdd-HHmmss}-{safeReason}.log");
            File.WriteAllText(path, header + sb.ToString(), Encoding.UTF8);
            Prune();
            return path;
        }
        catch { return null; }
    }

    internal static string? NewestDump(string logsDir)
    {
        try
        {
            var files = Directory.GetFiles(logsDir, "diag-*.log");
            if (files.Length == 0) return null;
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            return files[^1];
        }
        catch { return null; }
    }

    private void Prune()
    {
        try
        {
            var files = Directory.GetFiles(_logsDir, "diag-*.log");
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < files.Length - KeepDumps; i++)
            {
                try { File.Delete(files[i]); } catch { }
            }
        }
        catch { }
    }

    private static string SafeVersion()
    {
        try { return LogPipeline.VersionProvider() ?? "?"; }
        catch { return "?"; }
    }

    private static string Sanitise(string reason)
    {
        var sb = new StringBuilder(reason?.Length ?? 0);
        foreach (var c in reason ?? "")
            if (char.IsAsciiLetterOrDigit(c) || c == '-') sb.Append(c);
        return sb.Length == 0 ? "manual" : sb.ToString();
    }
}
