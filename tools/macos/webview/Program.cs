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
            || args.Length != 3 || args[1] is not ("write" or "restart" or "emptyFolder" or "counter")) return 2;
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
                var url = new Uri($"http://127.0.0.1:{ushort.Parse(args[0])}/home");
                if (args[1] == "counter") await MeasureCounter(url);
                else await Measure(url, args[1] == "write");
                exit = 0;
            }
            catch (NotSupportedException) { Results["unsupported"] = stage; exit = 0; }
            catch (TimeoutException) { Results["noResponse"] = stage; exit = 0; }
            catch (Exception e) { Failure(e); }
            finally { Step(stage); desktop.Shutdown(); }
        });
    }

    // A synthetic page and a replacement adapter use the same isolated origin.
    // Read only WKWebView.isHidden and a fixed in-page marker. No screen images.
    private static async Task MeasureCounter(Uri url)
    {
        static void Check(string name, bool pass)
        {
            Results[name] = pass;
            if (!pass) throw new InvalidOperationException();
        }

        static bool Hidden(IAppleWKWebViewPlatformHandle page)
        {
            var view = page.GetWKWebViewRetained();
            if (view == IntPtr.Zero) throw new InvalidOperationException();
            try { return MacWebNative.Hidden(view, MacWebNative.Sel("isHidden")) != 0; }
            finally { MacWebNative.Send(view, MacWebNative.Sel("release")); }
        }

        var visibility = new MacWebVisibility();
        var window = new Window { Width = 440, Height = 290 };
        try
        {
            foreach (var phase in new[] { "first", "replacement" })
            {
                Step("counter-" + phase);
                var view = new NativeWebView();
                var created = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var loaded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                bool isolated = false;
                view.EnvironmentRequested += (_, e) => isolated = e is AppleWKWebViewEnvironmentRequestedEventArgs apple &&
                    WebViewProfile.ApplyApple(apple, Path.Combine(CorePaths.UserData, WebViewProfile.HomeFolderName));
                view.AdapterCreated += (_, _) => created.TrySetResult(true);
                view.NewWindowRequested += (_, e) => e.Handled = true;
                view.NavigationStarted += (_, e) =>
                {
                    if (e.Request != url || !SandboxNet.Allows(e.Request)) e.Cancel = true;
                };
                view.NavigationCompleted += (_, e) =>
                {
                    if ((e.Request ?? view.Source) == url) loaded.TrySetResult(e.IsSuccess);
                };
                window.Content = view;
                if (!window.IsVisible) window.Show();
                await created.Task.WaitAsync(Limit);
                await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
                Check(phase + "Profile", isolated);
                if (view.TryGetPlatformHandle() is not IAppleWKWebViewPlatformHandle page)
                    throw new InvalidOperationException();

                if (phase == "replacement")
                {
                    Check("reapplied", visibility.GameCut && visibility.Apply(page, true) && Hidden(page));
                    visibility.GameCut = false;
                    Check("stillHidden", visibility.Apply(page, false) && Hidden(page));
                    Check("restored", visibility.Apply(page, true) && !Hidden(page));
                }

                view.Source = url;
                Check(phase + "Navigation", await loaded.Task.WaitAsync(Limit));
                async Task<string?> Invoke(string code) => await view.InvokeScript(code);
                async Task<bool> Marker(string code) =>
                    (await Invoke(code).WaitAsync(Limit))?.Trim('"') == "counter";
                Check(phase + "Script", await Marker("window.ccpProbe = document.title"));
                visibility.GameCut = true;
                Check(phase + "Cut", visibility.Apply(page, true) && Hidden(page));
                Check(phase + "Alive", await Marker("window.ccpProbe"));
                if (phase == "first")
                {
                    window.Content = null;
                    visibility.Detach();
                }
                else
                {
                    visibility.GameCut = false;
                    Check("thawed", visibility.Apply(page, true) && !Hidden(page));
                    Check("sameDocument", await Marker("window.ccpProbe"));
                }
            }
            Results["counterPassed"] = true;
        }
        finally { window.Close(); }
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
        Results["navigationStarted"] = false;
        view.NavigationStarted += (_, e) =>
        {
            if (e.Request != url || !SandboxNet.Allows(e.Request)) e.Cancel = true;
            else Results["navigationStarted"] = true;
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
        MacWebProcessWatch? processWatch = null;
        MacWebFullscreen? fullscreenWatch = null;
        try
        {
            Step("adapter-wait");
            await adapter.Task.WaitAsync(Limit);
            Step("adapter-handle");
            var handle = view.TryGetPlatformHandle();
            Results["wkWebView"] = handle is IAppleWKWebViewPlatformHandle;
            Results["startupReady"] = WebViewZoom.IsReady(handle);
            Step("process-watch");
            Results["processTerminated"] = false;
            if (handle is IAppleWKWebViewPlatformHandle appleHandle)
                processWatch = MacWebProcessWatch.Attach(appleHandle, () => Results["processTerminated"] = true);
            Results["processWatch"] = processWatch?.Attached == true;
            Step("web-state");
            Results["nativeHidden"] = Results["nativeShown"] = Results["fullscreenObserver"] = false;
            Results["fullscreenUnexpected"] = false;
            if (handle is IAppleWKWebViewPlatformHandle page)
            {
                var visibility = new MacWebVisibility();
                try { Results["nativeHidden"] = visibility.Apply(page, false); }
                finally { Results["nativeShown"] = visibility.Apply(page, true); }
                try
                {
                    void Unexpected() => Results["fullscreenUnexpected"] = true;
                    fullscreenWatch = MacWebFullscreen.Attach(page, Unexpected, Unexpected);
                    Results["fullscreenObserver"] = true;
                }
                catch (NotSupportedException) { }
            }
            Step("document-start");
            Results["installed"] = await WebViewCarrier.InstallAsync(handle, Home.BrowserMediaReporterScript, true);
            Results["gameScriptInstalled"] = await WebViewCarrier.InstallMacGameAsync(handle,
                "window.__s5GameStart = document.readyState === 'loading'; " +
                "window.__s5EarlyBridge = typeof window.invokeCSharpAction === 'function';");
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
            Results["watchAfterNavigation"] = processWatch?.Attached == true;
            Results["gameMainFrame"] = await Eval("String(window.__s5GameStart)") == "true";
            Results["gameEarlyBridge"] = await Eval("String(window.__s5EarlyBridge)") == "true";
            Step("output-fixture");
            // Capability checks only. Never invoke a real sink or ask for device access.
            Results["mediaSinkAvailable"] = await Eval("String(typeof HTMLMediaElement.prototype.setSinkId === 'function')") == "true";
            Results["contextSinkAvailable"] = await Eval("String(typeof (window.AudioContext || window.webkitAudioContext)?.prototype?.setSinkId === 'function')") == "true";
            // Scope every device API to fakes. This page never enumerates the host's devices.
            var route = MacWebOutput.Script(url.GetLeftPart(UriPartial.Authority), "S5 sample");
            Results["mockOutput"] = false;
            if (route != null)
            {
                await Eval("""
                    (function (result) {
                        const window = {};
                        window.top = window;
                        const navigator = { mediaDevices: { enumerateDevices: async () => [
                            { kind: 'audiooutput', label: 'S5 sample', deviceId: 's5' }
                        ] } };
                        class HTMLMediaElement { setSinkId(id) { result.media = id; } }
                        window.AudioContext = class { setSinkId(id) { result.audio = id; } };
                        let play;
                        const document = { addEventListener(name, callback) { if (name === 'play') play = callback; } };
                    """ + route + """
                        if (play) play({ target: new HTMLMediaElement() });
                        new window.AudioContext();
                    })(window.s5Output = {}); 'ready'
                    """);
                Results["mockOutput"] = await Eval("String(s5Output.media === 's5' && s5Output.audio === 's5')") == "true";
            }
            Console.WriteLine($"S5 hidden={Results["nativeHidden"]} shown={Results["nativeShown"]} " +
                $"observer={Results["fullscreenObserver"]} mockedOutput={Results["mockOutput"]} " +
                $"mediaAPI={Results["mediaSinkAvailable"]} contextAPI={Results["contextSinkAvailable"]}");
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

            Step("zoom");
            WebViewZoom.Set(handle, 0.9, CancellationToken.None);
            Results["zoomReadback"] = false;
            WebViewZoom.Step(handle, 1, CancellationToken.None, value => Results["zoomReadback"] = Math.Abs(value - 1) < 0.001);
            WebViewZoom.Set(handle, 1, CancellationToken.None);

            Step("game-frame");
            // Navigate an actual child to the same loopback fixture. The navigation
            // gate admits only /home. No page or injected script creates more frames.
            Results["gameExcludedChild"] = false;
            Results["gameChildCreated"] = Results["gameChildReady"] = false;
            Results["gameChildReporter"] = Results["gameChildScriptAbsent"] = false;
            var created = await Eval("""
                (function() {
                    if (window !== window.top || document.querySelector('iframe')) return 'blocked';
                    const frame = window.s5Frame = document.createElement('iframe');
                    frame.hidden = true;
                    frame.src = location.href;
                    document.body.appendChild(frame);
                    return frame.isConnected && frame.contentWindow && frame.contentWindow !== window
                        ? 'created' : 'missing';
                })()
                """) == "created";
            Results["gameChildCreated"] = created;
            for (int i = 0; created && i < 20; i++)
            {
                var ready = await Eval("""
                    (function(frame) {
                        const doc = frame.contentDocument, child = frame.contentWindow;
                        return doc && child && child !== window && child.parent === window &&
                            doc.URL === location.href && doc.title === 'S5 Home' &&
                            doc.readyState !== 'loading' && doc.querySelector('video') ? 'ready' : 'pending';
                    })(window.s5Frame)
                    """) == "ready";
                if (ready)
                {
                    Results["gameChildReady"] = true;
                    // Require positive evidence that an all-frame WKUserScript ran here.
                    var reporter = await Eval("String(window.s5Frame.contentWindow.__ccpMediaBound === true)") == "true";
                    var absent = await Eval("""
                        (function(child) {
                            return String(!('__s5GameStart' in child) && !('__s5EarlyBridge' in child));
                        })(window.s5Frame.contentWindow)
                        """) == "true";
                    Results["gameChildReporter"] = reporter;
                    Results["gameChildScriptAbsent"] = absent;
                    Results["gameExcludedChild"] = reporter && absent && Results["gameMainFrame"] is true;
                    break;
                }
                await Task.Delay(50);
            }
            Console.WriteLine($"S5 child created={created} ready={Results["gameChildReady"]} " +
                $"reporter={Results["gameChildReporter"]} gameScriptAbsent={Results["gameChildScriptAbsent"]}");
            await Eval("window.s5Frame?.remove(); 'removed'");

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
        finally
        {
            fullscreenWatch?.Dispose();
            processWatch?.Dispose();
            window.Close();
        }
    }
}
