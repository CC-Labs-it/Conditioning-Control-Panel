using System;
using System.IO;
using System.Linq;
using Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Localization;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Quiz;
using ConditioningControlPanel.Services.Fyp.Online;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    /// <summary>
    /// The Graded Intake window (WPF Services/Quiz/IntakeHostService.cs). The run's rules are Core
    /// <see cref="IntakeRun"/>; this owns the <see cref="WebHost"/> and the carrier:
    ///   page -&gt; host: <c>window.invokeCSharpAction(json)</c> (engine-injected; web-shim.js treats it
    ///                  as its string carrier) -&gt; <see cref="WebHost.WebMessage"/> -&gt; <see cref="HandleMessage"/>
    ///   host -&gt; page: <see cref="WebHost.PostJsonAsync"/>, the carrier the game windows share: the page's
    ///                  <c>__ccpRnPush</c> on WebKitGTK, a <c>chrome.webview</c> message event on WebView2.
    /// The page is served by <see cref="WebAssetServer"/> (WPF's https://ccp.game virtual host) and the
    /// user's asset library under its <see cref="WebAssetServer.AssetsPrefix"/> (WPF's ccp.assets).
    ///
    /// loom-save, intake-save-image, need-remote, the speech bridge and the audio-web pack request
    /// are in IntakeHostWindow.Bridge.cs; window mode, duck and the heartbeat watchdog in
    /// IntakeHostWindow.Lifecycle.cs.
    /// The EmiDesk intakeRunning hold is armed by GradedIntakeTabView.OpenIntake and released on close.
    /// </summary>
    internal sealed partial class IntakeHostWindow : Window
    {
        private static readonly TimeSpan ExitWatchdog = TimeSpan.FromMilliseconds(1200);   // WPF ArmExitWatchdog
        private const int Protocol = 1;                                                     // WPF IntakeHostService.Protocol
        private const string ProxyBaseUrl = "https://codebambi-proxy.vercel.app";          // WPF IntakeHostService.ProxyBaseUrl

        internal static Action<Window?, string> ShowWarning = (owner, message) =>
        {
            var dialog = new Views.Dialogs.MessageDialog("Graded Intake", message, showCancel: false, icon: Views.Dialogs.MessageIcon.Warning);   // WPF OK + Warning
            _ = dialog.ShowDialogSafe<bool?>(owner);   // OwnedDialog: a hidden owner falls back to a shown window
        };
        internal Window? WarningOwner { get; init; }
        internal IntakeRun Run { get; } = new();
        private DateTime _openedUtc;
        /// <summary>The intake claim's slip delivery (tests await it).</summary>
        internal System.Threading.Tasks.Task SparklesPending { get; private set; } = System.Threading.Tasks.Task.CompletedTask;
        internal WebHost Web { get; } = new() { HostedPageMotion = true, HostedPageSink = true, ConfigureNative = Platform.SpiralWebView2Policy.Attach };
        internal string SessionsFolder { get; init; } = SessionFileService.CustomSessionsFolder;

        /// <summary>The page this host loaded; messages from any other document are dropped.</summary>
        internal Uri? PageUrl { get; set; }

        private WindowState? _pageWindowedState;

        // WPF ChaosWebViewHost.SetFullscreen (cs:602-614), reached from the page's fullscreen-set and
        // from native page fullscreen (cs:1661) alike: one window mode. The same mode is a no-op;
        // entering remembers whether the frame was maximized (CaptureWindowedFrame), leaving puts a
        // maximized frame back maximized and anything else Normal (ApplyWindowMode cs:369-378), and a
        // real change activates the window (InputEnabled) so the page keeps the keyboard.
        private void SetPageFullscreen(bool on)
        {
            if (on == (WindowState == WindowState.FullScreen)) return;
            var next = on ? WindowState.FullScreen : _pageWindowedState ?? WindowState.Normal;
            _pageWindowedState = on ? (WindowState == WindowState.Maximized ? WindowState.Maximized : WindowState.Normal) : null;
            WindowState = next;
            try { Activate(); } catch (Exception ex) { Log.Debug("IntakeHost.SetFullscreen: {E}", ex.Message); }
        }

        public IntakeHostWindow()
        {
            Title = "Graded Intake";   // WPF IntakeHostService.ProductName
            Width = 1280;
            Height = 800;
            Views.Games.GameWindow.CenterDefaultFrame(this);
            // WPF ChaosWebViewHost.cs:254-260, 283: window, grid and the web view's default background are
            // black, so nothing theme-coloured shows before the page paints (WebHost binds its Background
            // to the native view's).
            Background = global::Avalonia.Media.Brushes.Black;
            Web.Background = global::Avalonia.Media.Brushes.Black;
            Web.EnvironmentRequested += Views.Games.GameWindow.ConfigureHostedPageMotion;
            Content = Web;
            Web.WindowsBrowserArguments = "--autoplay-policy=no-user-gesture-required";
            // WPF IntakeHostService: its own profile (browser_data_intake). The autoplay argument must never
            // share the games' hosted-motion folder: WebView2 refuses one folder opened with two argument sets.
            Web.WindowsUserDataFolder = Path.Combine(CorePaths.UserData, "browser_data_avalonia_intake");
            Web.NativeFullscreenEntered += () => SetPageFullscreen(true);
            Web.NativeFullscreenExited += () => SetPageFullscreen(false);
            // The remembered mode belongs to a page-entered fullscreen only; any other exit drops it.
            PropertyChanged += (_, e) => { if (e.Property == WindowStateProperty && WindowState != WindowState.FullScreen) _pageWindowedState = null; };
            Web.WebMessage += OnPageMessage;
            Web.NavigationStarting += () => _readyDuring = null;
            Web.NavigationFinished += OnNavigationFinished;
            Web.BrowserProcessFailed += OnBrowserProcessFailed;
            // WPF DisposeAll: a closed window never leaves the mic open.
            Opened += (_, _) =>
            {
                lock (OpenWindows) { if (OpenWindows.Contains(this)) return; OpenWindows.Add(this); }
                _openedUtc = Now;
                StartLifecycle();
            };
            Closed += (_, _) =>
            {
                _closed = true;
                Web.BrowserProcessFailed -= OnBrowserProcessFailed;
                lock (OpenWindows) OpenWindows.Remove(this);
                ReleaseSpeechMic("closed", notifyPage: false);
                EndLifecycle();
                EmiDesk.EmiDeskService.Instance.EndIntake();
            };
            // The page never leaves the served origin; anything else is refused before the engine loads it.
            Web.AllowNavigation = url => PageUrl != null && SameOrigin(url, PageUrl);
        }

        /// <summary>WPF StartUrl https://ccp.game/intake/index.html, here on the loopback server.</summary>
        internal void Load(WebAssetServer server)
        {
            RequestAudioPack(App.ReleaseContent);   // WPF Launch: kicked, never awaited
            PageUrl = new Uri(server.Url("intake/index.html"));
            AssetsBase = "/" + WebAssetServer.AssetsPrefix;
            Web.Navigate(PageUrl);
        }

        /// <summary>Where the media manifest points (WPF https://ccp.assets/). Root-relative like DtRH
        /// (WebAssetServer.AssetPath): core/mediaLog.js LOCAL_URL_RE treats http://127.0.0.1 as remote.</summary>
        internal string AssetsBase { get; private set; } = "";

        internal static bool SameOrigin(Uri a, Uri b) =>
            a.IsAbsoluteUri && b.IsAbsoluteUri && a.Scheme == b.Scheme && a.Authority == b.Authority;

        /// <summary>WPF ChaosWebViewHost.OnWebMessage's SameDocument guard. The engine's message args
        /// carry no source, so the source is the page the web view last finished navigating to.</summary>
        private void OnPageMessage(string json)
        {
            if (PageUrl == null) return;
            if (Web.CurrentUrl == null) { HoldEarlyReady(json); return; }
            if (!IntakeRun.SameDocument(Web.CurrentUrl, PageUrl)) return;
            HandleMessage(json);
        }

        private Uri? _readyDuring;   // the navigation to this page that was still loading when its ready arrived

        /// <summary>boot.js says ready once, as its module ends, which is before the first load completes. Keep that
        /// one frame (GameWindow does the same); everything else sent before the document is confirmed is dropped.</summary>
        private void HoldEarlyReady(string json)
        {
            if (json.Length > 1024 || Web.ActiveNavigation is not { } loading || !IntakeRun.SameDocument(loading, PageUrl!)) return;
            try { if ((string?)JObject.Parse(json)["type"] == "ready") _readyDuring = loading; }
            catch (Exception ex) { Log.Debug("IntakeHost: unreadable early page message: {E}", ex.Message); }
        }

        /// <summary>Answers a held ready once its own navigation succeeds; a failed load drops it.</summary>
        private void OnNavigationFinished(Uri url, bool ok)
        {
            if (_readyDuring is not { } loading || !IntakeRun.SameDocument(url, loading)) return;
            _readyDuring = null;
            if (ok && !_closed && PageUrl != null && IntakeRun.SameDocument(url, PageUrl))
                HandleMessage("{\"type\":\"ready\"}");
        }

        /// <summary>One page message (WPF IntakeHostService.OnPageMessage). Only a parsed
        /// <c>quiz-result</c> reaches <see cref="IntakeRun.Complete"/>, so only it spends the pass.</summary>
        internal void HandleMessage(string json)
        {
            JObject o;
            try { o = JObject.Parse(json); }
            catch (Exception ex) { Log.Debug("IntakeHost: unreadable page message: {E}", ex.Message); return; }

            if (WebHost.HandlePageLog(o, "IntakeHost")) return;
            switch ((string?)o["type"])
            {
                case "ready":   // WPF ChaosWebViewHost "ready" -> IntakeHostService.OnPageReady
                    _pageReady = true;
                    Run.Beat(Now);
                    try { FocusIntakePage(); }   // WPF OnPageReady (:340): the page's inputs work from the first frame
                    catch (Exception ex) { Log.Debug("IntakeHost: focus on ready: {E}", ex.Message); }
                    SendInit();
                    break;
                case "heartbeat":
                case "pong":
                    Run.Beat(Now);
                    break;
                case "fullscreen-set":   // pause menu / Options / F11: C# owns the borderless toggle
                    ApplyFullscreen((bool?)o["on"] ?? false);
                    break;
                case "quiz-result":
                    OnQuizResult(o);
                    break;
                case "boot-error":
                    Log.Warning("IntakeHost: page boot-error: {Msg}", Controls.WebHost.CutPageLog((string?)o["msg"]));
                    Close();
                    ShowWarning(WarningOwner, Loc.GetF("arcademy_boot_error_body", "Graded Intake", (string?)o["msg"] ?? ""));
                    break;
                case "exit":   // page-initiated wind-down: its own exit-done, or the watchdog
                    ReportWalkOutIfUnfinished();
                    ReleaseSpeechMic("closing");
                    Run.Exiting = true;
                    DispatcherTimer.RunOnce(Close, ExitWatchdog);
                    break;
                case "intake-close":   // "are you sure? -> Yes": an abort, nothing is earned
                    ReportWalkOutIfUnfinished();
                    ReleaseSpeechMic("closing");
                    Run.Exiting = true;
                    Close();
                    break;
                case "exit-done":
                    Close();
                    break;
                case "loom-save":           // outro recap "Keep it" -> the Spirals library
                    OnLoomSave(o);
                    break;
                case "intake-save-image":   // outro recap "Save PNG" -> intake_spirals/
                    Post(SaveSpiralImage(o, SpiralImageFolder));
                    break;
                case "need-remote":         // the page's remote still pool is running low
                    _ = ServeRemoteBatchAsync();
                    break;
                case "speech-start":
                    OnSpeechStart(o);
                    break;
                case "speech-stop":
                    OnSpeechStop(o);
                    break;
            }
        }

        /// <summary>WPF ReportWalkOutIfUnfinished: QuizService.RaiseQuizAbandoned -> GamificationBridge.</summary>
        private void ReportWalkOutIfUnfinished()
        {
            if (Run.TakeWalkOut()) App.Achievements?.TrackQuizAbandoned();
        }

        /// <summary>WPF IntakeHostService.OnQuizResult: achievements, pass, draft, then the app and the page are told.</summary>
        private void OnQuizResult(JObject o)
        {
            bool firstResult = !Run.ResultReceived;
            var run = Run.AcceptResult(o);
            if (run == null) return;
            // WPF IntakeHostService.cs:504 (Sparkles B1): one claim per opened intake, graded by its marks.
            if (firstResult && _openedUtc != default)
                SparklesPending = SparklesHead.Deliver(ConditioningControlPanel.Services.Sparkles.Claims.SparklesGameEnd.Claim(SparklesHead.Service, "intake", "solo",
                    ConditioningControlPanel.Services.Sparkles.Claims.SparklesResult.ForMedal(ConditioningControlPanel.Services.Sparkles.Claims.SparklesGameEnd.IntakeMedal(run.TotalScore, run.MaxScore, IntakeRun.TopMarksPercent)),
                    Now - _openedUtc), msg => Post(msg), () => _closed);
            var (session, path) = IntakeRun.Complete(run, SessionsFolder,
                () => App.IntakePass.ConsumeForCompletedIntake(),
                (_, passed, perfect, category) => App.Achievements?.TrackQuizCompleted(passed, perfect, category));
            if (session != null && path != null)
            {
                App.IntakePunchCard?.NotifyIntakeCompleted(session.Id);
                Drafted?.Invoke(session, path);
            }
            Post(new { type = "session-drafted", ok = session != null, name = session?.Name, path });
        }

        /// <summary>A session was drafted and saved; the opener refreshes Sessions and toasts it.</summary>
        internal event Action<Session, string>? Drafted;

        /// <summary>WPF IntakeHostService.OnPageReady: web-shim.fromHostInit wants { type:'init', config, ai }.</summary>
        private void SendInit()
        {
            Post(InitMessage());
            Post(new { type = "fullscreen", on = WindowState == WindowState.FullScreen });
        }

        internal object InitMessage()
        {
            var settings = CoreSettings.Current;
            var want = IntakeRun.ResolveNiche(App.Mods?.ActiveModId, App.Mods?.ActiveMod?.Manifest?.Tags,
                settings.ContentMode == ContentMode.SissyHypno);
            // WPF SafeNiche: a niche with no prompt bank serves the default one.
            var niche = File.Exists(Path.Combine(AppContext.BaseDirectory, "Resources", "web", "intake", "banks", want + ".json"))
                ? want : IntakeRun.FallbackNiche;
            object? media = null;
            try
            {
                var (gifs, images) = IntakeRun.SampleMedia(CorePaths.EffectiveAssets, settings.DisabledAssetPaths);
                var bubbleSprite = BubbleSpriteDataUri();
                var subliminals = IntakeSubliminals.Sample(settings.SubliminalPool);
                if (gifs.Length + images.Length > 0 || bubbleSprite != null || subliminals != null)
                    media = new { gifs = gifs.Select(r => AssetsBase + r).ToArray(), images = images.Select(r => AssetsBase + r).ToArray(), bubbleSprite, subliminals };
            }
            catch (Exception ex) { Log.Debug("IntakeHost: media manifest: {E}", ex.Message); }

            // A sandbox never reaches the real AI server: no serverBase -> the page's local stub.
            var ai = SandboxNet.Allows(new Uri(ProxyBaseUrl))
                ? new { serverBase = ProxyBaseUrl, authToken = AccountSeed.Patreon?.GetAccessToken() ?? "" }
                : null;
            Log.Information("IntakeHost: sending init (niche={N})", niche);
            return new
            {
                type = "init",
                protocol = Protocol,
                config = new
                {
                    niche,
                    caps = new { flashRate = 1.0, flashOpacity = 1.0, subDensity = 1.0, duckDepth = 1.0,
                                 bubbleRate = 1.0, binauralDepth = 1.0, bgIntensity = 1.0, masterIntensity = 1.0 },
                    endless = false,
                    steerValve = 1.0,
                    priorRun = (object?)null,
                    m2Test = false,
                    micEnabled = settings.MicConsentGiven,
                    speech = SpeechCaps(),
                    media,
                    remoteMedia = IntakeRun.RemoteMediaEnabled(settings),
                    subjectId = IntakeRun.SubjectId(CorePaths.UserData),
                    subliminals = IntakeSubliminals.Build(settings.SubliminalPool, settings.SubAudioAudible,
                        App.Mods?.ActiveMod?.InstalledPath is { Length: > 0 } modPath
                            ? Path.Combine(modPath, "resources", "sounds", "flashes_audio") : null,
                        ModAudioPolicy.UsesSharedSubAudio(App.Mods?.ActiveModId)
                            ? Path.Combine(AppContext.BaseDirectory, "Resources", "sub_audio") : null),
                },
                ai,
            };
        }

        /// <summary>WPF BuildBubbleSpriteDataUri: mod-aware bitmap, encoded on the UI thread.</summary>
        internal static string? BubbleSpriteDataUri()
        {
            try
            {
                using var sprite = Helpers.ModArt.TryLoad("bubble.png");
                if (sprite == null) return null;
                using var encoded = new MemoryStream();
                sprite.Save(encoded);
                return "data:image/png;base64," + Convert.ToBase64String(encoded.ToArray());
            }
            catch (Exception ex) { Log.Debug("IntakeHost: bubble sprite: {E}", ex.Message); return null; }
        }

        /// <summary>Every host -&gt; page frame, as sent (tests read the bridge from here).</summary>
        internal event Action<string>? Posted;

        /// <summary>Host -&gt; page (WPF ChaosWebViewHost.Post). web-shim.js installs __ccpRnPush only without a
        /// chrome.webview, so a push to that function alone never arrives on Windows.</summary>
        internal void Post(object message)
        {
            // Scrolller media: raw urls for a Windows view WPF's gate answers, the loopback relay otherwise (WebHost.ScrolllerFrame).
            var json = Web.ScrolllerFrame(JsonConvert.SerializeObject(message), PageUrl);
            Posted?.Invoke(json);
            _ = Web.PostJsonAsync(json);
        }
    }
}
