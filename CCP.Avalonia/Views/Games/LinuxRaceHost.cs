using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Race;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Windows;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
namespace ConditioningControlPanel.Avalonia.Views.Games;
/// <summary>B2 (#3702) step 3: the owned Electron race shell, one process group per race. Its GameWindow is never shown
/// and keeps the whole Glassroad session (GameWindow.Glassroad.cs); this class only owns the process and its pipe.</summary>
internal sealed class LinuxRaceHost : IDisposable
{
    internal static LinuxRaceHost? Current { get; private set; }
    internal static Func<MainShellWindow?> Shell = () => MainShellWindow.Current;
    private readonly GameWindow _window;
    private readonly Process _process;
    private readonly Action<DateTime> _panic;
    private readonly int _pid;
    private readonly DispatcherTimer _watch;
    private readonly object _writeLock = new();
    private Task _writes = Task.CompletedTask;
    private int _closed; private long _lastEscape; private bool _escapeHeld, _disposed; private int _pausedFrameClock;
    private volatile string? _displayBackend; private volatile bool _backendKnown, _loaded;
    private readonly Func<bool> _x11Listening; private readonly string? _launchBackend;   // the session's ozone platform; null = unknown
    // The asset server's origin: its library and Scrolller copy urls reach the shell's page as https://ccp.assets (RaceShellProtocol.ToShell).
    private readonly string? _serverOrigin;
    internal bool IsWebKitHelper { get; }
    internal bool InFront { get; private set; }
    internal bool IsAlive => Volatile.Read(ref _closed) == 0;
    /// <summary>The race session window while the live shell has focus (TryGamePauseOnEscape's front game).</summary>
    internal static GameWindow? InFrontWindow => Current is { InFront: true, IsAlive: true } host ? host._window : null;
    internal static string? EnginePath => RuntimeInformation.ProcessArchitecture is Architecture.X64 or Architecture.Arm64
        ? Path.Combine(RaceEngineFetcher.DefaultRoot, RaceEngineManifest.For(RuntimeInformation.ProcessArchitecture).DirectoryName, "electron") : null;
    internal static string ShellPath => Path.Combine(AppContext.BaseDirectory, "Resources", "web", "glassroad-shell", "main.js");
    internal static string ProbeScriptPath => Path.Combine(AppContext.BaseDirectory, "packaging", "linux", "rt-engine-check.sh");
    internal static Func<string, string, CancellationToken, Task<string?>> ProbeEngine = ProbeEngineAsync;
    // The helper owns the namespace decision and licence gate. Only its documented argument is accepted.
    internal static async Task<string?> ProbeEngineAsync(string script, string engineDirectory, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo("/bin/bash") { UseShellExecute = false, RedirectStandardOutput = true,
            RedirectStandardError = true, CreateNoWindow = true };
        start.ArgumentList.Add(script);
        start.ArgumentList.Add(engineDirectory);
        using var process = new Process { StartInfo = start };
        if (!process.Start()) throw new IOException("Race engine check did not start");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        // Above the script's own 3s unshare timeout plus 1s kill grace, so a slow probe still yields its decision.
        deadline.CancelAfter(TimeSpan.FromSeconds(6));
        string decision, argument;
        try
        {
            await process.WaitForExitAsync(deadline.Token);
            decision = await stderr.WaitAsync(deadline.Token);
            argument = (await stdout.WaitAsync(deadline.Token)).Trim();
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            throw;
        }
        Serilog.Log.Information("Glassroad: engine check: {Decision}", decision.Trim());
        if (process.ExitCode != 0) throw new IOException("Race engine check failed");
        if (argument.Length == 0) return null;
        if (argument == "--no-sandbox") return argument;
        throw new IOException("Race engine check returned an invalid argument");
    }
    internal static void ConfigureShellEnvironment(
        IDictionary<string, string?> env,
        RenderBudget.LinuxHardwareCapabilities? hw,
        bool softwareRender)
    {
        // Inheriting ELECTRON_RUN_AS_NODE=1 makes Electron abort immediately on Chromium flags.
        env.Remove("ELECTRON_RUN_AS_NODE");
        bool sw = softwareRender || (env.TryGetValue("CCP_RACE_SW_RENDER", out var swVal) && swVal == "1");
        if (sw)
        {
            SetIfUnset(env, "CCP_RACE_SW_RENDER", "1");
            return;
        }
        if (hw is not { Gpus: var gpus } || gpus.Count <= 1) return;
        bool hasNvidia = gpus.Any(g => !g.IsVirtual && g.VendorId == 0x10de);
        bool hasNonNvidia = gpus.Any(g => !g.IsVirtual && g.VendorId != 0x10de);
        if (hasNvidia && hasNonNvidia)
        {
            SetIfUnset(env, "__NV_PRIME_RENDER_OFFLOAD", "1");
            SetIfUnset(env, "__GLX_VENDOR_LIBRARY_NAME", "nvidia");
            SetIfUnset(env, "__VK_LAYER_NV_optimus", "NVIDIA_only");
            SetIfUnset(env, "VK_LOADER_DRIVERS_SELECT", "*nvidia*");
            return;
        }
        bool hasAmd = gpus.Any(g => !g.IsVirtual && g.VendorId == 0x1002);
        bool hasIntel = gpus.Any(g => !g.IsVirtual && g.VendorId == 0x8086);
        if (hasAmd && hasIntel)
            SetIfUnset(env, "DRI_PRIME", "1");
    }

    private static void SetIfUnset(IDictionary<string, string?> env, string key, string value)
    {
        if (!env.TryGetValue(key, out var cur) || cur is null) env[key] = value;
    }

    private const string LaunchBackend = "x11";
    internal static Task<LinuxRaceHost?> TryLaunchAsync(GameWindow window, Uri url, CancellationToken cancellationToken = default)
        => TryLaunchAsync(window, url, EnginePath, ShellPath, cancellationToken);
    /// <summary>Null when the engine or shell is not installed; throws when they are and the probe or shell did not start.</summary>
    internal static async Task<LinuxRaceHost?> TryLaunchAsync(GameWindow window, Uri url, string? enginePath, string shellPath, CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsLinux() || enginePath == null || !File.Exists(enginePath) || !File.Exists(shellPath)) return null;
        var probeArg = await ProbeEngine(ProbeScriptPath, Path.GetDirectoryName(enginePath)!, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo("/usr/bin/setsid") { UseShellExecute = false, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        ConfigureShellEnvironment(start.Environment, SoftwareRender.CurrentHardwareCapabilities(), SoftwareRender.FloorActive);
        // setsid execs without forking: this child's pid is its process group, never CCP's group.
        foreach (var arg in new[] { enginePath, "--ozone-platform=" + LaunchBackend, probeArg, shellPath }) if (arg != null) start.ArgumentList.Add(arg);
        var process = new Process { StartInfo = start };
        LinuxRaceHost? host = null;
        try
        {
            if (!process.Start()) throw new IOException("Race shell did not start");
            ConditioningControlPanel.Avalonia.Controls.Fx.TopLevelFrameSource.ExternalRacePaused = true;
            host = new LinuxRaceHost(window, process, launchBackend: LaunchBackend, serverOrigin: url.GetLeftPart(UriPartial.Authority)) { _pausedFrameClock = 1 };
            host.Send(new { type = "launch", url = url.AbsoluteUri }); return host.StartReading();
        }
        catch
        {
            if (host != null) { host.Kill(); host._watch.Stop(); Current = null; }
            else
            {
                ConditioningControlPanel.Avalonia.Controls.Fx.TopLevelFrameSource.ExternalRacePaused = false;
                try { kill(process.Id, 9); kill(-process.Id, 9); } catch { }
            }
            process.Dispose();
            throw; // the caller shows the race card with rt_engine_start_failed
        }
    }

    internal static Func<(string FileName, string[] Args)?>? WebKitRaceCommand;

    internal static (string FileName, string[] Args)? ResolveWebKitRaceCommand()
    {
        if (WebKitRaceCommand != null) return WebKitRaceCommand();
        if (!OperatingSystem.IsLinux()
            || global::Avalonia.Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime)
            return null;
        var entry = System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name ?? "";
        if (entry.StartsWith("testhost", StringComparison.OrdinalIgnoreCase)
            || entry.EndsWith(".Tests", StringComparison.OrdinalIgnoreCase))
            return null;
        var exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe) || !File.Exists(exe)) return null;
        if (Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            var dll = Path.Combine(AppContext.BaseDirectory, "CCP.Avalonia.dll");
            if (!File.Exists(dll)) return null;
            return (exe, new[] { dll, "--webkit-race" });
        }
        return (exe, new[] { "--webkit-race" });
    }

    /// <summary>Spawns an isolated <c>CCP.Avalonia --webkit-race</c> child process over setsid + stdin/stdout JSON pipe
    /// so WebKitGTK runs at high display refresh divisor without lifting the main CCP process's 20 fps throttle.</summary>
    internal static Task<LinuxRaceHost?> TryLaunchWebKitRaceAsync(GameWindow window, Uri url, CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsLinux()) return Task.FromResult<LinuxRaceHost?>(null);
        var cmd = ResolveWebKitRaceCommand();
        if (cmd is not { } spec) return Task.FromResult<LinuxRaceHost?>(null);
        cancellationToken.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo("/usr/bin/setsid") { UseShellExecute = false, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        start.Environment.Remove("ELECTRON_RUN_AS_NODE");
        start.Environment.Remove(LinuxWebKitEnv.DisplayRefreshThrottleFps);
        start.ArgumentList.Add(spec.FileName);
        foreach (var a in spec.Args) start.ArgumentList.Add(a);
        var process = new Process { StartInfo = start };
        LinuxRaceHost? host = null;
        try
        {
            if (!process.Start()) throw new IOException("WebKit race helper did not start");
            ConditioningControlPanel.Avalonia.Controls.Fx.TopLevelFrameSource.ExternalRacePaused = true;
            host = new LinuxRaceHost(window, process, launchBackend: LaunchBackend, serverOrigin: null, isWebKitHelper: true) { _pausedFrameClock = 1 };
            host.Send(new { type = "launch", url = url.AbsoluteUri });
            return Task.FromResult<LinuxRaceHost?>(host.StartReading());
        }
        catch
        {
            if (host != null) { host.Kill(); host._watch.Stop(); Current = null; }
            else
            {
                ConditioningControlPanel.Avalonia.Controls.Fx.TopLevelFrameSource.ExternalRacePaused = false;
                try { kill(process.Id, 9); kill(-process.Id, 9); } catch { }
            }
            process.Dispose();
            throw;
        }
    }

    internal LinuxRaceHost(GameWindow window, Process process, Action<DateTime>? panic = null, Func<bool>? x11Listening = null, string? launchBackend = null,
        string? serverOrigin = null, bool isWebKitHelper = false)
    {
        _window = window; _process = process; _pid = process.Id; _launchBackend = launchBackend; _serverOrigin = serverOrigin;
        IsWebKitHelper = isWebKitHelper;
        _x11Listening = x11Listening ?? (() => Platform.X11PanicKey.IsListening && Platform.X11PanicKey.BoundKeycode != 0);
        _panic = panic ?? (now => Shell()?.HandlePanicKeyPress(now));
        _watch = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _watch.Tick += (_, _) => CheckPanicKey();
        _watch.Start(); Current = this;
    }
    internal LinuxRaceHost StartReading()
    {
        _ = Task.Run(async () =>
        {
            try
            {
                var line = new System.Text.StringBuilder(); var buffer = new char[1];
                while (await _process.StandardOutput.ReadAsync(buffer, 0, 1) != 0)
                {
                    if (buffer[0] == '\n') { var frame = RaceShellProtocol.Parse(line.ToString()); line.Clear(); ReadFrame(frame); }
                    else if (line.Length >= RaceShellProtocol.MaxLineLength) break;
                    else line.Append(buffer[0]);
                }
            }
            catch { }
            finally { Kill(pipeEnded: true); Dispatcher.UIThread.Post(Dispose); }
        });
        _ = Task.Run(async () => { try { var b = new char[1024]; while (await _process.StandardError.ReadAsync(b, 0, b.Length) != 0) { } } catch { } });
        return this;
    }
    internal void CheckPanicKey() { if (UnsupportedPanicKey) Dispose(); }
    // A non-Escape key needs X11 for panic or leash safety (WPF MainWindow.Leash.cs:402-409, 432-437).
    private bool UnsupportedPanicKey => _backendKnown && MainShellWindow.PanicRouteWanted && CoreSettings.Current.PanicKey != "Escape" && !(_displayBackend == "x11" && _x11Listening());
    // One panic source per session, never both: XInput2 raw events reach the listener AND an X11 shell, on separate
    // channels, so no time window can pair them. The launch fixes the backend; a page reporting another hands it to the shell.
    private bool X11Source => _launchBackend == "x11" && (_displayBackend is null or "x11") && _x11Listening() && CoreSettings.Current.PanicKey == "Escape";
    // Runs on the pipe reader: arm the watchdog before anything is queued behind a wedged UI.
    internal void ReadFrame(JObject frame)
    {
        if (!IsAlive) return;
        var type = (string?)frame["type"];
        if (type == RaceShellProtocol.Loaded)
        {
            _displayBackend = (string?)frame["displayBackend"]; _backendKnown = true; _loaded = true;
            if (UnsupportedPanicKey) { Kill(); Dispatcher.UIThread.Post(Dispose); return; }
        }
        if (type != RaceShellProtocol.Escape) { Dispatcher.UIThread.Post(() => Receive(frame)); return; }
        bool x11 = X11Source;
        if (!RaceShellProtocol.AcceptEscape(ref _lastEscape, (long?)frame["sequence"] ?? 0, x11))
            { if (x11) Serilog.Log.Debug("Glassroad: shell Escape ignored, X11 is this race's panic source"); return; }
        void Handle()
        {
            bool escapePanics = CoreSettings.Current.PanicKey == "Escape";
            // Killed meanwhile (watchdog): the race is gone, so the recovered UI still runs the full panic, not a pause.
            if (!IsAlive) { try { if (escapePanics) _panic(DateTime.Now); } finally { Dispose(); } return; }
            InFront = true; if (!escapePanics) { Pause(); return; }
            // WPF hold-to-cut rides the panic key (OnX11PanicPress): this shell owns it, so it reports the release.
            _panic(DateTime.Now); Shell()?.OnRaceEscape(true); _escapeHeld = IsAlive;
            if (!_escapeHeld) Shell()?.OnRaceEscape(null);
        }
        if (CoreSettings.Current.PanicKey == "Escape" && CoreSettings.Current.PanicKeyEnabled && !MainShellWindow.LockdownActive
            && !MainShellWindow.CapturingPanicKey && !Controls.AppSettings.DevicesSettingsSection.CapturingPauseKey)
            Platform.PanicWatchdog.QueueWatched(Handle);
        else Dispatcher.UIThread.Post(Handle);
    }
    internal void Receive(JObject frame)
    {
        if (!IsAlive) return;
        var type = (string?)frame["type"];
        switch (type)
        {
            case RaceShellProtocol.Loaded:
                _displayBackend = (string?)frame["displayBackend"]; _backendKnown = true; _loaded = true;
                LogShellLoaded(frame);
                if (UnsupportedPanicKey) { Dispose(); break; }
                _window.PostGlassroadInit(); break;
            case RaceShellProtocol.Focus:
                InFront = (bool?)frame["active"] == true;
                // A lost key-up never asks (LeashHold.cs): focus gone mid-hold hands off to the key probe.
                if (!InFront && _escapeHeld) { _escapeHeld = false; Shell()?.OnRaceEscape(null); }
                break;
            case RaceShellProtocol.Escape: ReadFrame(frame); break;
            case RaceShellProtocol.Unresponsive: _window.MarkGlassroadUnresponsive(); break;
            case RaceShellProtocol.EscapeUp: if (_escapeHeld) { _escapeHeld = false; Shell()?.OnRaceEscape(false); } break;
            default:
                _window.HandleMessage(frame.ToString(Formatting.None));   // the window's own Glassroad and shell frames
                if (type == "ready") Focus();
                break;
        }
    }
    private void LogShellLoaded(JObject frame)
    {
        var glRenderer = (string?)frame["glRenderer"];
        var gpuVendor = (string?)frame["gpuVendor"];
        string? gpuDeviceSummary = null;
        if (frame["gpuDevice"] is JArray devices && devices.Count > 0)
        {
            gpuDeviceSummary = string.Join(", ", devices.OfType<JObject>().Select(d =>
            {
                var v = d["vendorId"]?.ToString() ?? "?";
                var dev = d["deviceId"]?.ToString() ?? "?";
                var active = (bool?)d["active"] == true ? "*" : "";
                return $"{v}:{dev}{active}";
            }));
            if (string.IsNullOrEmpty(gpuVendor))
                gpuVendor = devices.OfType<JObject>().FirstOrDefault(d => (bool?)d["active"] == true)?["vendorId"]?.ToString()
                    ?? devices.OfType<JObject>().FirstOrDefault()?["vendorId"]?.ToString();
        }
        else if (frame["gpuDevice"] != null)
        {
            gpuDeviceSummary = frame["gpuDevice"]!.ToString(Formatting.None);
        }
        Serilog.Log.Information(
            "[Glassroad] shell loaded: backend={Backend} glRenderer={GlRenderer} gpuVendor={GpuVendor} gpuDevice={GpuDevice}",
            string.IsNullOrEmpty(_displayBackend) ? "?" : _displayBackend,
            string.IsNullOrEmpty(glRenderer) ? "(none)" : glRenderer,
            string.IsNullOrEmpty(gpuVendor) ? "(none)" : gpuVendor,
            string.IsNullOrEmpty(gpuDeviceSummary) ? "(none)" : gpuDeviceSummary);
    }
    internal void Pause() => _window.PostKeptEscape();
    internal void Focus() => Send(new { type = "focus" });
    internal void Send(object frame)
    {
        if (!IsAlive) return;
        var json = frame is string s ? JObject.Parse(s) : JObject.FromObject(frame);
        if (_serverOrigin != null) json = RaceShellProtocol.ToShell(json, _serverOrigin);
        if ((string?)json["type"] == "init" && json["caps"] is JObject caps)
        {
            var force = GlassroadHostRules.SelectForceRenderer(
                SoftwareRender.FloorActive,
                Environment.GetEnvironmentVariable("CCP_RACE_FORCE_WEBGL2"),
                Environment.GetEnvironmentVariable("CCP_RACE_SW_RENDER"),
                forceWebgl2Fallback: IsWebKitHelper);
            caps["forceRenderer"] = force == null ? JValue.CreateNull() : new JValue(force);
        }
        lock (_writeLock) _writes = _writes.ContinueWith(_ =>
        {
            try { if (IsAlive) { _process.StandardInput.WriteLine(json.ToString(Formatting.None)); _process.StandardInput.Flush(); } }
            catch { Kill(pipeEnded: true); Dispatcher.UIThread.Post(Dispose); }
        });
    }
    [DllImport("libc", SetLastError = true)] private static extern int kill(int pid, int signal);
    /// <summary>Thread-safe (the panic watchdog calls it off the UI thread): the race is gone, never in front again.</summary>
    /// <summary>The first kill sets the one end state: a pipe ended before any page loaded is a failed start (B2 section 1).</summary>
    internal void Kill(bool pipeEnded = false)
    {
        InFront = false;
        if (Interlocked.CompareExchange(ref _closed, pipeEnded && !_loaded ? 2 : 1, 0) != 0) return;
        // Exact child first, then its isolated group, including orphaned Chromium helpers.
        kill(_pid, 9); kill(-_pid, 9);
        if (Interlocked.Exchange(ref _pausedFrameClock, 0) == 1)
            ConditioningControlPanel.Avalonia.Controls.Fx.TopLevelFrameSource.ExternalRacePaused = false;
    }
    public void Dispose()
    {
        Kill();
        if (Interlocked.Exchange(ref _pausedFrameClock, 0) == 1)
            ConditioningControlPanel.Avalonia.Controls.Fx.TopLevelFrameSource.ExternalRacePaused = false;
        if (_disposed) return;
        _disposed = true; _watch.Stop();
        if (ReferenceEquals(Current, this)) Current = null;
        _process.Dispose();
        if (_escapeHeld) { _escapeHeld = false; Shell()?.OnRaceEscape(null); }
        try { if (Volatile.Read(ref _closed) == 2) _window.RaceShellFailed(); else _window.Close(); }
        catch (Exception ex) { Serilog.Log.Debug(ex, "Glassroad: race window close failed"); }
    }
}
