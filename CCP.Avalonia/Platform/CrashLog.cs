using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.WebSockets;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Logging;
using ConditioningControlPanel.Avalonia.Views.Dialogs;

namespace ConditioningControlPanel.Avalonia.Platform;

// WPF App.xaml.cs:2468, 2537, 2554, 5955 and 6041.
internal sealed class CrashLog
{
    private readonly string _directory;
    private readonly string _version;
    private readonly Action<Exception> _showError;
    private readonly Action _beginExit;
    private readonly Dictionary<string, int> _counts = new();
    private readonly object _gate = new();
    private bool _dialogShown;
    private int _exitInProgress;

    internal CrashLog(string directory, string version, Action<Exception> showError, Action? beginExit = null)
    { _directory = directory; _version = version; _showError = showError; _beginExit = beginExit ?? BeginExit; }

    internal static CrashLog? Current;

    internal static void Install()
    {
        // The version comes from the head's assembly: Install runs before App.Initialize seeds CoreReleaseContent,
        // which still answers "0.0.0" here (WPF reads its UpdateService constant).
        Current = new CrashLog(Path.Combine(CorePaths.UserData, "logs"), LogPipeline.VersionProvider(), ShowError);
        Current.Rotate();
        DispatcherShutdownStarted();   // latch the shutdown event before any report needs to read it
        RenderFailureReport.WarmAdapters();   // WPF App.xaml.cs:2540: the crash path only prints the list
        RenderPassRecovery.Install();   // GAPS row 11: knows every compositor a render throw can leave stuck
        // WPF App.xaml.cs:2618-2631: a terminating fault closes the session file with its footer.
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            OnDomainFault(e, ev => Current?.DomainFault(ev, LogPipeline.WriteSessionFooter));
        TaskScheduler.UnobservedTaskException += Current.TaskFault;
    }

    /// <summary>Row B29: a terminating fault runs no exit handler, so the toys get one bounded last stop. Row C45:
    /// the stop STARTS first on its own thread, the report and the session footer are written while it runs, then
    /// the handler waits for what is left of the stop's 500 ms. Never the whole stop before the report: a native
    /// fault inside a provider's stop would end the process with nothing written.</summary>
    internal static void OnDomainFault(UnhandledExceptionEventArgs e, Action<UnhandledExceptionEventArgs> report)
    {
        var toys = e.IsTerminating ? ToyLastStop.Begin() : null;
        try { report(e); }
        finally { toys?.Finish(); }
    }

    /// <summary>Row C45: the render-failure exit's backstop. One bounded last stop for the toys, then the
    /// fail-fast, which runs no exit handler.</summary>
    internal static void Backstop(Action failFast)
    {
        ToyLastStop.Run();
        failFast();
    }

    // The tray subscribes later; put this handler after it whenever a tray is created.
    internal static void RegisterDispatcherLast()
    {
        Dispatcher.UIThread.UnhandledException -= OnDispatcher;
        Dispatcher.UIThread.UnhandledException += OnDispatcher;
        _dispatcherAttached = true;
    }

    private static bool _dispatcherAttached;

    /// <summary>Test seam: detach the shared dispatcher handler (a tray built by another test attaches it);
    /// true when it was attached.</summary>
    internal static bool DetachDispatcher()
    {
        var was = _dispatcherAttached;
        Dispatcher.UIThread.UnhandledException -= OnDispatcher;
        _dispatcherAttached = false;
        return was;
    }

    private static void OnDispatcher(object? sender, DispatcherUnhandledExceptionEventArgs e) => Current?.DispatcherFault(sender, e);

    internal void DispatcherFault(object? sender, DispatcherUnhandledExceptionEventArgs e)
    {
        if (e.Handled) return;
        e.Handled = true;
        Write("DISPATCHER", e.Exception);
        // WPF keeps drawing after a render-pass exception; Avalonia's compositor would stop for good (GAPS row 11).
        RenderPassRecovery.AfterDispatcherFault(e.Exception);
        // WPF App.xaml.cs:2474: desktop quota exhaustion drops a frame, not the app.
        if (e.Exception is System.ComponentModel.Win32Exception quota &&
            (quota.NativeErrorCode == 1816 || quota.NativeErrorCode == 1450 ||
             quota.Message.Contains("Not enough quota", StringComparison.Ordinal)))
        {
            try { Serilog.Log.Warning("Window-show quota exhausted, frame dropped"); } catch { }
            return;
        }
        if (IsRenderFailure(e.Exception))
        {
            if (Interlocked.Exchange(ref _exitInProgress, 1) == 0) _beginExit();
            return;
        }
        if (Volatile.Read(ref _exitInProgress) != 0 || _dialogShown) return;
        _dialogShown = true;
        try { _showError(e.Exception); } catch { }
    }

    // WPF Services/Diagnostics/UiThreadExit.cs:35 and App.xaml.cs:2493.
    internal static bool IsRenderFailure(Exception ex) => ex is OutOfMemoryException
        || ex.HResult == unchecked((int)0x88980406)
        || ex.Message.Contains("UCEERR_", StringComparison.Ordinal)
        || ex.Message.Contains("0x88980406", StringComparison.Ordinal);

    private static void BeginExit() => BeginExit(() =>
    {
        // Row B220: this exit runs no exit handler, so the other programs' volume is given back here.
        try { LibVlcAudio.Instance?.RestoreDucksForBackstop(1500); } catch { }
        // WPF App.xaml.cs:2584: the render-failure exit writes the session footer before it terminates.
        try { LogPipeline.WriteSessionFooter(); } catch { }
        try { Serilog.Log.CloseAndFlush(); } catch { }
        Environment.Exit(1);
    }, () => Backstop(() => Environment.FailFast("Unrecoverable render failure")), 5000);

    // Never block the dispatcher: an exit handler can be waiting for it. The backstop
    // runs independently of both log flushing and ProcessExit, on every platform.
    internal static void BeginExit(Action exit, Action terminate, int graceMs)
    {
        var backstop = new Thread(() => { Thread.Sleep(Math.Max(0, graceMs)); terminate(); })
        { IsBackground = true, Name = "CCP exit backstop" };
        backstop.Start();
        var worker = new Thread(() => { try { exit(); } catch { } })
        { IsBackground = true, Name = "CCP exit" };
        worker.Start();
    }

    private static void ShowError(Exception e)
    {
        var dialog = new MessageDialog(Loc.Get("title_unexpected_error"), Loc.GetF("msg_unexpected_error", e.Message), false, icon: MessageIcon.Error);
        var owner = (global::Avalonia.Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;
        _ = dialog.ShowDialogSafe(owner);
    }

    internal void DomainFault(UnhandledExceptionEventArgs e, Action flush)
    {
        Write("DOMAIN", e.ExceptionObject as Exception);
        if (e.IsTerminating) { try { flush(); } catch { } }
    }

    internal void TaskFault(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        e.SetObserved();
        var inner = e.Exception.Flatten().InnerExceptions;
        if (inner.Count > 0 && inner.All(x => x is WebSocketException ws && ws.WebSocketErrorCode == WebSocketError.InvalidState &&
            ((x.StackTrace ?? "").Contains("WebSocket.CloseAsync", StringComparison.Ordinal) ||
             (x.StackTrace ?? "").Contains("WebSocket.CloseOutputAsync", StringComparison.Ordinal)))) return;
        Write("TASK", e.Exception);
    }

    internal void Rotate()
    {
        try
        {
            Directory.CreateDirectory(_directory);
            var path = Path.Combine(_directory, "crash.log");
            var marker = Path.Combine(_directory, "crash.log.version");
            var previous = File.Exists(marker) ? File.ReadAllText(marker).Trim() : "";
            if (File.Exists(path) && (previous != _version || new FileInfo(path).Length > 512 * 1024))
            {
                try { File.Move(path, path + ".prev", true); }
                catch { File.WriteAllText(path, ""); }
            }
            File.WriteAllText(marker, _version);
        }
        catch { }
    }

    /// <summary>WPF App.xaml.cs:6155 MaxReportsPerCrashSignature.</summary>
    internal const int MaxReportsPerCrashSignature = 5;

    /// <summary>WPF App.xaml.cs:6150-6271 LogCrashDetails: the first five reports of one signature in full, then one
    /// "suppressed" line, then nothing; each report in WPF's layout, its Application State block included.</summary>
    internal void Write(string source, Exception? ex)
    {
        if (ex == null) return;
        try
        {
            var top = (ex.StackTrace ?? "").Split('\n')[0].Trim();
            var signature = $"{source}|{ex.GetType().FullName}|{ex.Message}|{top}";
            // WPF App.xaml.cs:6227-6230: a render failure never names its window or device, so its report
            // carries the GPU, monitors and visible windows (not for out-of-memory, which is no render fault).
            bool render = IsRenderFailure(ex) && ex is not OutOfMemoryException;
            int count;
            lock (_gate)
            {
                _counts.TryGetValue(signature, out count);
                _counts[signature] = ++count;
                if (count > MaxReportsPerCrashSignature + 1) return;
                Directory.CreateDirectory(_directory);
                if (count == MaxReportsPerCrashSignature + 1)
                {
                    try
                    {
                        Serilog.Log.Error("UNHANDLED {Source} EXCEPTION repeated more than {Max} times and is now SUPPRESSED for this session (likely a layout/render loop): {Type}: {Message}",
                            source, MaxReportsPerCrashSignature, ex.GetType().FullName, ex.Message);
                    }
                    catch { }
                    File.AppendAllText(Path.Combine(_directory, "crash.log"), SuppressedLine(DateTime.Now));
                    return;
                }
                try { Serilog.Log.Error(ex, "UNHANDLED {Source} EXCEPTION: {Message}", source, ex.Message); } catch { }
                var block = render ? RenderFailureReport.Build() : "";
                var report = Report(DateTime.Now, _version, source, count, ex,
                    global::Avalonia.Application.Current != null, DispatcherShutdownStarted(), block);
                // Redacted before it touches the disk: crash.log is the file users paste into Discord.
                File.AppendAllText(Path.Combine(_directory, "crash.log"), LogRedactor.Redact(report));
            }
            // WPF App.xaml.cs LogCrashDetails: a full report gets the ring beside it, the minutes before the crash.
            FlightRecorder.DumpIfActive("crash");
        }
        catch { }
    }

    /// <summary>WPF App.xaml.cs:6213-6214, word for word.</summary>
    internal static string SuppressedLine(DateTime at) =>
        $"\n[{at:yyyy-MM-dd HH:mm:ss}] The crash above repeated more than {MaxReportsPerCrashSignature} times — further identical reports are suppressed for this session.\n";

    /// <summary>WPF App.xaml.cs:6234-6254, the report's layout line for line. "IsRunning" is whether an
    /// application object exists (WPF <c>Current != null</c>); "Dispatcher Shutdown" is true without one.</summary>
    internal static string Report(DateTime at, string version, string source, int occurrence, Exception ex,
        bool appRunning, bool dispatcherShutdown, string renderBlock)
    {
        var nl = Environment.NewLine;
        const string sep = "================================================================================";
        var inner = ex.InnerException;
        return nl + sep + nl
            + $"CRASH REPORT - {at:yyyy-MM-dd HH:mm:ss}" + nl
            + sep + nl
            + $"App Version: {version}" + nl
            + $"Source: {source}" + nl
            + $"Occurrence: {occurrence} of at most {MaxReportsPerCrashSignature} logged this session for this signature" + nl
            + $"Exception Type: {ex.GetType().FullName}" + nl
            + $"Message: {ex.Message}" + nl
            + nl
            + "Stack Trace:" + nl
            + ex.StackTrace + nl
            + nl
            + $"Inner Exception: {(inner != null ? inner.Message : "None")}" + nl
            + (inner?.StackTrace != null ? $"Inner Stack Trace:\n{inner.StackTrace}" : "") + nl
            + nl
            + "Application State:" + nl
            + $"- IsRunning: {appRunning}" + nl
            + $"- Dispatcher Shutdown: {(!appRunning || dispatcherShutdown)}" + nl
            + renderBlock + sep + nl;
    }

    private static volatile bool _shutdownLatched;
    private static int _shutdownHooked;

    /// <summary>WPF <c>Dispatcher.HasShutdownStarted</c>: Avalonia raises only the event, so it is latched (as
    /// LockCardDeadManSwitch does), plus the app's own exit flag.</summary>
    internal static bool DispatcherShutdownStarted()
    {
        if (Interlocked.Exchange(ref _shutdownHooked, 1) == 0)
        {
            try { Dispatcher.UIThread.ShutdownStarted += (_, _) => _shutdownLatched = true; }
            catch { }
        }
        return _shutdownLatched || App.IsExiting;
    }
}
