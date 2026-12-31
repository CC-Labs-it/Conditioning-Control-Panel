using System;
using System.Threading;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Logging;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>
/// WPF Services/Logging/LogPipeline.cs: the one logger this head uses, built the same way. One file per run
/// (<c>logs/session-yyyyMMdd-HHmmss.log</c>, CCP.Core SessionLog) that opens with the header and closes with
/// the footer, the category column and redaction (CategoryEnricher, RedactingEnricher, CcpLineFormatter),
/// the repeat cap (ThrottlingSink), the 8 MB cap, and Debug only into the flight recorder ring unless the
/// run asked for verbose. The stderr sink is this head's own addition, for CI and the desk kit.
/// </summary>
internal static class LogPipeline
{
    /// <summary>WPF LogPipeline.cs:23: the global floor is Debug so the ring sees every Debug line.</summary>
    internal static readonly LoggingLevelSwitch LevelSwitch = new(LogEventLevel.Debug);

    /// <summary>Identifies this run: names its log file, its diag dumps and its header.</summary>
    internal static string SessionId { get; } = DateTime.Now.ToString("yyyyMMdd-HHmmss");

    /// <summary>WPF LogPipeline.cs:29: 8 MB. Without a size cap one bad loop writes an unbounded file.</summary>
    internal const long FileSizeLimitBytes = 8L * 1024 * 1024;

    /// <summary>This run's log file, or null before the pipeline is built.</summary>
    internal static string? SessionFilePath { get; private set; }

    private static Logger? _logger;
    private static ThrottlingSink? _throttle;
    private static CountingSink? _counters;
    private static string? _logsDir;
    private static bool _footerHooked;
    private static int _footerWritten;

    /// <summary>The header's and the ready line's <c>lang=</c> and <c>mod=</c>. "?" until settings exist, as WPF
    /// (its App.Settings is null when the logger is built); never the shared default instance.</summary>
    internal static Func<(string Language, string ModId)> EnvironmentProvider { get; set; } = DefaultEnvironment;

    private static (string, string) DefaultEnvironment()
    {
        try
        {
            if (!CoreSettings.HasProvider) return ("?", "?");
            var s = CoreSettings.Current;
            return (s?.Language ?? "?", s?.ActiveModId ?? "?");
        }
        catch { return ("?", "?"); }   // never let a settings read cost us the log
    }

    /// <summary>The running build's version. The logger is built before App.Initialize seeds
    /// CoreReleaseContent, so this reads the head's own assembly the same way App.Initialize does.</summary>
    internal static Func<string> VersionProvider { get; set; } = DefaultVersion;

    private static string DefaultVersion()
    {
        try
        {
            var v = typeof(LogPipeline).Assembly.GetName().Version;
            return v is null ? "?" : $"{v.Major}.{v.Minor}.{v.Build}";
        }
        catch { return "?"; }
    }

    /// <summary>WPF LogPipeline.cs:185: the footer's <c>swallowed=</c>.</summary>
    internal static Func<(int Count, string Summary)> SwallowProvider { get; set; } = DefaultSwallow;

    private static (int, string) DefaultSwallow()
    {
        try { return (Diag.SwallowCount, Diag.SwallowSummary(SessionLog.MaxSwallowSites)); }
        catch { return (0, string.Empty); }
    }

    /// <summary>
    /// WPF LogPipeline.Build (:93-162): configure the redactor's roots, prepare the session file (retention
    /// first, then the header), and build the logger. <paramref name="fileFloor"/> is the file's level when
    /// the run did not ask for verbose (Information, as WPF); <paramref name="extra"/> is this head's stderr sink
    /// with its own floor.
    /// </summary>
    internal static Logger Build(string logsDir, bool verbose, FlightRecorder recorder,
        LogEventLevel fileFloor = LogEventLevel.Information, (ILogEventSink Sink, LogEventLevel Floor)? extra = null)
    {
        LogRedactor.ConfigureRoots(CorePaths.UserData, AppContext.BaseDirectory);
        LogRedactor.AssetsRootProvider = () => CorePaths.EffectiveAssets;

        LevelSwitch.MinimumLevel = LogEventLevel.Debug;

        _logsDir = logsDir;
        var (lang, mod) = SafeEnvironment();
        // Retention and the header run BEFORE the sink opens the file: the sweep must not consider the
        // file we are about to write, and the header must be its first line.
        var sessionPath = SessionLog.Prepare(logsDir, SessionId, SafeVersion(), lang, mod);
        SessionFilePath = sessionPath;

        // The file sink is its own logger so the throttle can wrap it (WPF LogPipeline.cs:110-131).
        var fileSink = new LoggerConfiguration()
            .MinimumLevel.Verbose()
            .WriteTo.File(
                new CcpLineFormatter(),
                sessionPath,
                rollingInterval: RollingInterval.Infinite,
                fileSizeLimitBytes: FileSizeLimitBytes,
                rollOnFileSizeLimit: true,
                flushToDiskInterval: TimeSpan.FromSeconds(1))
            .CreateLogger();

        var throttled = new ThrottlingSink(fileSink);
        var previousThrottle = _throttle;
        _throttle = throttled;

        var counters = new CountingSink();
        _counters = counters;

        var config = new LoggerConfiguration()
            .MinimumLevel.ControlledBy(LevelSwitch)
            .Enrich.With(new CategoryEnricher())
            .Enrich.With(new RedactingEnricher())
            .WriteTo.Sink(recorder)
            .WriteTo.Sink(counters, restrictedToMinimumLevel: LogEventLevel.Warning)
            .WriteTo.Sink(throttled, restrictedToMinimumLevel: verbose ? LogEventLevel.Debug : fileFloor);
        if (extra is { } e) config = config.WriteTo.Sink(e.Sink, restrictedToMinimumLevel: e.Floor);

        try { previousThrottle?.Dispose(); } catch { }

        var built = config.CreateLogger();
        var previous = _logger;
        _logger = built;
        try { previous?.Dispose(); } catch { }

        HookFooter();
        return built;
    }

    /// <summary>WPF LogPipeline.cs:172: ProcessExit is the backup; the normal exit and the crash paths call
    /// <see cref="WriteSessionFooter"/> themselves.</summary>
    private static void HookFooter()
    {
        if (_footerHooked) return;
        _footerHooked = true;
        try { AppDomain.CurrentDomain.ProcessExit += (_, _) => WriteSessionFooter(); }
        catch { }
    }

    /// <summary>WPF LogPipeline.cs:197: close the sinks and write the last line. Idempotent; only the first
    /// caller writes.</summary>
    internal static void WriteSessionFooter()
    {
        if (Interlocked.Exchange(ref _footerWritten, 1) != 0) return;

        int warn = _counters?.Warnings ?? 0;
        int err = _counters?.Errors ?? 0;
        int suppressed = _throttle?.TotalSuppressed ?? 0;
        var dir = _logsDir;
        var (swallowed, swallowSites) = SafeSwallow();

        // Sinks first: the file sink holds the handle, and the throttle's flush can still add
        // suppression summaries that belong above the footer.
        Shutdown();

        if (!string.IsNullOrEmpty(dir))
            SessionLog.WriteFooter(dir!, SessionId, Uptime(), warn, err, suppressed, swallowed, swallowSites);
    }

    /// <summary>WPF LogPipeline.cs:226: "App ready in N ms | lang= mod=", from process start to the first
    /// idle frame after startup.</summary>
    internal static void LogAppReady()
    {
        try
        {
            var (lang, mod) = SafeEnvironment();
            Log.Information("App ready in {Ms} ms | lang={Lang} mod={Mod}", (long)Uptime().TotalMilliseconds, lang, mod);
        }
        catch { }
    }

    private static (int, string) SafeSwallow()
    {
        try { return SwallowProvider(); }
        catch { return (0, string.Empty); }
    }

    private static TimeSpan Uptime()
    {
        try
        {
            using var p = System.Diagnostics.Process.GetCurrentProcess();
            var up = DateTime.Now - p.StartTime;
            return up > TimeSpan.Zero ? up : TimeSpan.Zero;
        }
        catch { return TimeSpan.Zero; }
    }

    private static (string, string) SafeEnvironment()
    {
        try { return EnvironmentProvider(); }
        catch { return ("?", "?"); }
    }

    private static string SafeVersion()
    {
        try { return VersionProvider() ?? "?"; }
        catch { return "?"; }
    }

    /// <summary>Flush and release the file handle. Idempotent.</summary>
    internal static void Shutdown()
    {
        // Program assigns this logger to Log.Logger, so in the app this is WPF's Log.CloseAndFlush; a test's
        // own pipeline never closes a static logger another test may be holding.
        try { if (_logger != null && ReferenceEquals(Log.Logger, _logger)) Log.CloseAndFlush(); } catch { }
        try { _logger?.Dispose(); } catch { }
        // Disposing the throttle flushes whatever the last minute suppressed, then closes the file sink.
        try { _throttle?.Dispose(); } catch { }
        _logger = null;
        _throttle = null;
    }

    /// <summary>Test seam: let a test build, write and close a pipeline of its own.</summary>
    internal static void ResetForTests()
    {
        Shutdown();
        _counters = null;
        _logsDir = null;
        SessionFilePath = null;
        Interlocked.Exchange(ref _footerWritten, 0);
    }
}
