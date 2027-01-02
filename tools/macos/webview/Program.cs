using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Services;

// The linked platform sources only need this path. There is deliberately no profile fallback.
internal static class CorePaths
{
    internal static string UserData => Environment.GetEnvironmentVariable("CCP_USERDATA_DIR")
        ?? throw new InvalidOperationException();
}

internal sealed class ProbeApp : Application
{
    private static readonly ConcurrentDictionary<string, object> Results = new();
    private static string stage = "entry", file = "";
    private static int exit = 2;
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(6);

    private static void Step(string name)
    {
        Results["lastStep"] = stage = name;
        File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(Results));
        File.Move(file + ".tmp", file, true);
    }

    private static void Failure(Exception error)
    {
        exit = 2;
        Results["error"] = error.GetType().Name;
        var cause = error.GetBaseException();
        Results["cause"] = cause.GetType().Name;
        // Only compiled symbols and numeric positions. Never serialize exception text or source paths.
        Results["frames"] = new System.Diagnostics.StackTrace(cause, true).GetFrames().Take(10)
            .Select(f => new { type = f.GetMethod()?.DeclaringType?.Name, method = f.GetMethod()?.Name,
                line = f.GetFileLineNumber(), il = f.GetILOffset() }).ToArray();
    }
    public override void Initialize()
    {
        Step("theme");
        RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
        Styles.Add(new Avalonia.Themes.Fluent.FluentTheme());
    }

    [STAThread]
    public static int Main(string[] args)
    {
        if (!OperatingSystem.IsMacOSVersionAtLeast(15) || RuntimeInformation.ProcessArchitecture != Architecture.Arm64
            || args.Length != 3 || args[1] is not ("write" or "restart" or "emptyFolder")) return 2;
        Results["pid"] = Environment.ProcessId;
        file = Path.GetFullPath(args[1] + ".json");
        try
        {
            Step("sandbox-net");
            SandboxNet.Install();
            Step("profile-folder");
            if (!Directory.Exists(Path.Combine(CorePaths.UserData, WebViewProfile.HomeFolderName))) throw new DirectoryNotFoundException();
            Step("mac-main-thread");
            if (MacWindow.pthread_main_np() == 0) throw new InvalidOperationException();
            Step("foundation-home");
            if (!MacWindow.TemporaryHome()) throw new InvalidOperationException();
            Step("bundle-id");
            if (!MacWindow.OwnBundle(args[2])) throw new InvalidOperationException();
            Step("platform-detect");
            var app = AppBuilder.Configure<ProbeApp>().UsePlatformDetect();
            Step("desktop-start");
            app.AfterPlatformServicesSetup(_ => Step("platform-services")).StartWithClassicDesktopLifetime(args);
        }
        catch (Exception e) { Failure(e); }
        Step(stage);
        return exit;
    }

    public override void OnFrameworkInitializationCompleted()
    {
        Step("desktop-lifetime");
        var desktop = (IClassicDesktopStyleApplicationLifetime)ApplicationLifetime!;
        desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        base.OnFrameworkInitializationCompleted();
        Step("dispatcher-post");
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                Step("dispatcher-access");
                if (!Dispatcher.UIThread.CheckAccess() || MacWindow.pthread_main_np() == 0) throw new InvalidOperationException();
                var args = desktop.Args!;
                await Measure(new Uri($"http://127.0.0.1:{ushort.Parse(args[0])}/home"), args[1] == "write");
                exit = 0;
            }
            catch (NotSupportedException) { Results["unsupported"] = stage; exit = 0; }
            catch (TimeoutException) { Results["noResponse"] = stage; exit = 0; }
            catch (Exception e) { Failure(e); }
            finally { Step(stage); desktop.Shutdown(); }
        });
    }

    private static async Task Measure(Uri url, bool write)
    {
        Step("availability");
        var available = Home.Available;
        Results["hostAvailable"] = available;
        if (!available) return;
        Step("adapter");
        var view = new NativeWebView();
        var home = new Home();
        var adapter = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var loaded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Results["environmentRequested"] = false;
        view.EnvironmentRequested += (_, e) =>
        {
            Results["environmentRequested"] = true;
            Results["profileApplied"] = e is AppleWKWebViewEnvironmentRequestedEventArgs apple &&
                WebViewProfile.ApplyApple(apple, Path.Combine(CorePaths.UserData, WebViewProfile.HomeFolderName));
        };
        view.AdapterCreated += (_, _) => adapter.TrySetResult(true);
        view.NewWindowRequested += (_, e) => e.Handled = true;
        view.NavigationStarted += (_, e) =>
        {
            if (e.Request != url || !SandboxNet.Allows(e.Request)) e.Cancel = true;
        };
        view.NavigationCompleted += (_, e) =>
        {
            if ((e.Request ?? view.Source) == url) loaded.TrySetResult(e.IsSuccess);
        };
        view.WebMessageReceived += (_, e) =>
        {
            if (e.Body is not { Length: > 0 } text || home.Receive(text) is not { } body) return;
            if (body == "s5-ack") { Results["topFrameAck"] = true; return; }
            if (!ConditioningControlPanel.Services.Browser.BrowserFrameRules.IsAllowedFromFrame(body)) return;
            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("state", out var state)) return;
            if (state.GetString() is "playing" or "progress") Results["reporter-" + state.GetString()] = true;
            if (state.GetString() == "stopped" && doc.RootElement.TryGetProperty("reason", out var reason)
                && reason.GetString() == "paused") Results["reporter-paused"] = true;
        };
        Step("window-create");
        var window = new Window { Title = "S5 Home", Width = 440, Height = 290, Content = view };
        Step("window-show");
        window.Show();
        try
        {
            Step("adapter-wait");
            await adapter.Task.WaitAsync(Limit);
            Step("adapter-handle");
            var handle = view.TryGetPlatformHandle();
            Results["wkWebView"] = handle is IAppleWKWebViewPlatformHandle;
            Results["startupReady"] = WebViewZoom.IsReady(handle);
            Step("document-start");
            Results["installed"] = await WebViewCarrier.InstallAsync(handle, Home.BrowserMediaReporterScript, true);
            Step("navigation");
            var startupDeadline = Task.Delay(TimeSpan.FromSeconds(15));
            view.Source = url;
            var ok = await loaded.Task.WaitAsync(Limit);
            Results["navigation"] = ok;
            if (!ok) return;

            async Task<string?> Invoke(string code) => (await view.InvokeScript(code))?.Trim('"');
            Task<string?> Eval(string code) => Invoke(code).WaitAsync(Limit);
            Step("script");
            var script = await Eval("document.title") == "S5 Home";
            Results["script"] = script;
            if (!script) return;
            Step("storage");
            var storageReady = await Eval("""
                window.s5Store = function(write) {
                    try {
                        if (write) localStorage.setItem('s5','seed');
                        return localStorage.getItem('s5') === 'seed' ? 'seed' : 'absent';
                    } catch (_) { return 'blocked'; }
                }; 'ready'
                """);
            if (storageReady != "ready") throw new InvalidOperationException();
            Results["before"] = await Eval("s5Store(false)") ?? "no-result";
            if (!write) return;
            Results["after"] = await Eval("s5Store(true)") ?? "no-result";

            Step("bridge");
            Results["topFrameAck"] = false;
            Results["reporter-playing"] = Results["reporter-progress"] = Results["reporter-paused"] = false;
            await Eval(home.Wrap() + " 'wrapped'");
            Results["reporterLoaded"] = await Eval("String(!!window.__ccpMediaBound)") == "true";
            await Eval(Home.BrowserMediaReporterScript + " 'ready'");
            Results["invoke"] = await Eval("""
                (function(){if(typeof window.invokeCSharpAction !== 'function')return 'missing';
                window.invokeCSharpAction('s5-ack');return 'sent';})()
                """) == "sent";

            Step("media");
            await Eval(FormattableString.Invariant($"window.v=document.querySelector('video'); v.playbackRate={Home.DefaultSpeed}; 'ready'"));
            await Eval("window.denied=false; window.onunhandledrejection=e=>{window.denied=e.reason.name==='NotAllowedError'}; 'ready'");
            async Task<bool> Advance()
            {
                await Eval("window.startAt=v.currentTime; 'ready'");
                await Eval(BrowserMediaPlaybackScript.ForPaused(false));
                for (int i = 0; i < 20; i++)
                {
                    await Task.Delay(200);
                    if (await Eval("String(!v.paused && v.videoWidth===320 && v.played.length>0 && v.currentTime>startAt+0.12)") == "true")
                        return true;
                }
                return false;
            }
            var playing = await Advance();
            Results["advanced"] = playing;
            if (!playing)
            {
                await Eval("v.muted=true; 'ready'");
                Results["mutedAdvanced"] = await Advance();
            }
            else
            {
                await Task.Delay(1200);
                await Eval(BrowserMediaPlaybackScript.ForPaused(true));
                await Eval("window.atPause=v.currentTime; 'ready'");
                await Task.Delay(2300);
                Results["paused"] = await Eval("String(v.paused && !v.ended && Math.abs(v.currentTime-atPause)<0.05)") == "true";
                Results["resumed"] = await Advance();
            }
            Results["notAllowed"] = await Eval("String(window.denied)") == "true";
            Results["mediaError"] = await Eval("String(v.error ? v.error.code : 0)") ?? "unknown";
            await Eval(BrowserMediaPlaybackScript.ForPaused(true));
            Step("startup-check");
            await startupDeadline;
            Results["readyAt15s"] = WebViewZoom.IsReady(view.TryGetPlatformHandle());
            Results["scriptAt15s"] = await Eval("document.title") == "S5 Home";
            Step("capture");
            var capture = await MacWindow.Capture(view, id => Results["windowId"] = id);
            Results["captureStatus"] = capture;
            Results["capture"] = capture == "contrast-ok";
        }
        finally { window.Close(); }
    }
}
