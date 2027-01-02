using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.Features;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Friends;
using ConditioningControlPanel.Services.JustDrop;
using ConditioningControlPanel.Services.Chaos;
using ConditioningControlPanel.Services.Fyp.Online;
using ConditioningControlPanel.Services.PrizeCounter;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Games
{
    /// <summary>
    /// One web game in a window of its own: the port's stand-in for WPF's per-game WebView2 hosts
    /// (BackRoomHostService, BreakoutHostService, PieceByPieceHostService, GoonHostService, ArcademyHostService,
    /// DtrhHostService), all of which load https://ccp.game/&lt;page&gt; through Chaos/ChaosWebViewHost.cs.
    /// Here the page comes off <see cref="WebAssetServer"/> into a <see cref="WebHost"/>, one live window per
    /// game, focused rather than relaunched, and every one of them is a panic surface (PanicSurfaces "games",
    /// WPF Services/Safety/GameSurfaces.cs:53-55).
    ///
    /// <para>The bridge is the shell protocol those pages share (WPF ChaosWebViewHost.cs:1719): the page says
    /// <c>ready</c>, the host answers <c>init</c> (language + identity + Breakout access), a station's
    /// <c>media-request</c> gets a library deal (<see cref="GameMediaManifest.Deal"/>), <c>fx</c> gets its
    /// <c>fx-ack</c>, and <c>exit</c> / <c>exit-done</c> / <c>boot-error</c> close it.
    /// Ported from trunk's Views/Games/GameWindow.cs with the Breakout demo and Piece by Piece (GameWindow.Pbp.cs), Racing Thoughts (GameWindow.Race.cs) and Down the Rabbit Hole (GameWindow.Dtrh.cs) registered; every other
    /// game lands with its own frames.</para>
    /// </summary>
    internal sealed partial class GameWindow : Window
    {
        /// <summary>A game this head can open: its launcher id, title key, page under Resources/web, the
        /// WPF gate run before the window is built (null = free) and the page's query.</summary>
        internal sealed record Game(string Id, string TitleKey, string Page, Func<bool>? Gate = null, string? Query = null);

        /// <summary>WPF 7.1.5's game hosts, StartUrl for StartUrl.</summary>
        internal static readonly Dictionary<string, Game> Games = BuildGames();

        private static Dictionary<string, Game> BuildGames()
        {
            var games = new Dictionary<string, Game>(StringComparer.OrdinalIgnoreCase)
        {
            // WPF BreakoutHostService.cs:8 StartUrl; LaunchDemo (:13) is free and needs no account. demo=1 holds the
            // page to 3 levels even before init lands (access.js reads it wherever chrome.webview is absent).
            ["breakout"] = new("breakout", "launcher_game_breakout_title", "backroom/stations/breakout/play.html", BreakoutGate, "desktop=1"),
            [BreakoutDemoId] = new(BreakoutDemoId, "launcher_game_breakoutdemo_title", "backroom/stations/breakout/play.html", null, "desktop=1&demo=1"),
            // WPF FypHostService.cs:94 StartUrl, behind OpenFypFeed's premium gate (MainWindow.Lab.cs:246).
            [FypId] = new(FypId, "tab_fyp", "fyp/index.html", FypGate),
            // WPF JustDropHostService: the live shop at app.cclabs.app, not a page off disk (GameWindow.JustDrop.cs).
            [JustDropId] = new(JustDropId, "jd_door_title", "", JustDropDoorOpen),
            // WPF PieceByPieceHostService.cs:221 StartUrl; free for everyone since 2026-09-27 (:188), no gate.
            [PbpId] = new(PbpId, "launcher_game_piecebypiece_title", "piecebypiece/index.html"),
            // WPF #3126: the 2D bridge remains, but no production door opens it.
            ["loom"] = new("loom", "billboard_loom_title", "dtrh/loom.html"), // WPF LoomHostService: free
            ["raceclassic"] = new("raceclassic", "launcher_game_raceclassic_title", "dtrh/race.html", RaceGate),
            ["race"] = new(GlassroadId, "launcher_game_race_title", "glassroad/index.html", GlassroadGate),
            // WPF DtrhHostService.cs:196 StartUrl behind the Basic door (GameWindow.Dtrh.cs).
            [DtrhId] = new(DtrhId, "launcher_game_dtrh_title", "dtrh/index.html", DtrhGate),
            // WPF #3132: Racing Thoughts is Prime only, including solo.
            [GlassroadId] = new(GlassroadId, "launcher_game_race_title", "glassroad/index.html", GlassroadGate),
            // WPF PrizeCounterHostService.cs:28 StartUrl; no tile, its doors call LaunchPrizeCounter (GameWindow.PrizeCounter.cs).
            [PrizeCounterId] = new(PrizeCounterId, "shop_title", "prizecounter/index.html"),
            // WPF TcHostService.cs StartUrl; never tier-locked (the edition picks the game), shown only with the tree (GameWindow.Tc.cs).
            [TcId] = new(TcId, "launcher_game_tc_title", "fuzz/index.html", TcGate),
        };

            RegisterGoon(games);
            RegisterBackRoom(games);
            RegisterArcademy(games);
            return games;
        }

        static partial void RegisterGoon(Dictionary<string, Game> games);
        static partial void RegisterBackRoom(Dictionary<string, Game> games);
        static partial void RegisterArcademy(Dictionary<string, Game> games);
        partial void HandleGoonMessage(JObject message, ref bool handled);
        partial void HandleBackRoomMessage(JObject message, ref bool handled);
        partial void HandleArcademyMessage(JObject message, ref bool handled);

        internal const string BreakoutDemoId = "breakoutdemo";

        static GameWindow()
        {
            // Run Breakout in the Linux Electron game shell (main.js GAME_PAGES) so it is not capped by
            // the main process's 20 FPS WebKitGTK display-refresh throttle. Windows WebView2 stays untouched.
            GameShellGames.Add("breakout");
            GameShellGames.Add(BreakoutDemoId);
        }

        private static readonly List<GameWindow> Open = new();

        /// <summary>Where pages come from; tests point it at a throwaway root.</summary>
        internal static Func<WebAssetServer> Server { get; set; } = () => WebAssetServer.Shared;
        /// <summary>Shows the one-time notice that the page origin moved; tests replace it.</summary>
        internal static Action<string, string> PageOriginNotice = (title, message) =>
            new Dialogs.MessageDialog(title, message, showCancel: false).Show();

        internal Game Spec { get; }
        internal WebHost Web { get; }
        internal Uri? PageUrl { get; private set; }
        private readonly List<string> _pendingPosts = new();   // JSON queued until ready (WPF ChaosWebViewHost.cs:201)
        private bool _isReady, _hasNavigated;
        internal bool IsReady
        {
            get => _isReady;
            private set
            {
                if (value && _closing) return;
                _isReady = value;
                if (value) FlushPendingPosts();
                else _pendingPosts.Clear();
            }
        }
        private bool _closing;

        private void OnNavigationBeginning()
        {
            if (_hasNavigated || _isReady || Web.CurrentUrl != null) IsReady = false;
            _hasNavigated = true;
        }

        /// <summary>WPF LauncherHost.LaunchGame -> each host's LaunchCore: one live window per game, focused
        /// rather than relaunched (a second click mid-match must never restart it). Null when refused.</summary>
        internal static GameWindow? Launch(string id, Windows.MainShellWindow? panel = null, bool duckMainWindow = true)
        {
            id = ResolveDoor(id);   // one routing seam for the Racing Thoughts host
            if (!Games.TryGetValue(id, out var spec)) { Log.Warning("[Game] no game {Id}", id); return null; }
            if (spec.Id == JustDropId && !JustDropDoorOpen()) return null;
            return spec.Id == GlassroadId ? LaunchRacingThoughts(panel: panel) :
                spec.Id == "raceclassic" ? (PassesGate(spec) ? LaunchWindow(spec, gated: true, panel: panel) : null) : LaunchWindow(spec, panel: panel, duckMainWindow: duckMainWindow);
        }

        /// <summary>A friend's Racing Thoughts invite: the same race gate and window, plus the room to join
        /// (WPF FriendsLanding.cs:568 -> GlassroadHostService.Launch(joinRoomId)).</summary>
        internal static GameWindow? LaunchFriendRace(string? room) => LaunchRacingThoughts(room);

        /// <summary>The race launch seam; on Linux LaunchWindow tries the owned shell first (GameWindow.FirstRace.cs).
        /// WPF GlassroadHostService.Launch: DemandPrime runs before a live window is re-focused, so a tier
        /// loss cannot bring a live race forward through another door.</summary>
        private static GameWindow? LaunchRacingThoughts(string? room = null, Windows.MainShellWindow? panel = null)
        {
            var spec = Games[GlassroadId];
            return PassesGate(spec) ? LaunchWindow(spec, gated: true, room, panel) : null;
        }

        private static bool PassesGate(Game spec)
        {
            try { return spec.Gate == null || spec.Gate(); }
            catch (Exception ex) { Log.Warning(ex, "[Game] gate for {Id} threw; refused", spec.Id); return false; }
        }

        /// <summary>WPF runs the Back Room, Breakout and the Breakout demo in ONE host window (BackRoomHostService.LaunchCore
        /// :308-328): one of them is open at a time, and opening another asks before it replaces the open one.</summary>
        internal static bool IsRoomHostGame(string id) => id is BackRoomId or "breakout" or BreakoutDemoId;

        private static GameWindow? LaunchWindow(Game spec, bool gated = false, string? room = null,
            Windows.MainShellWindow? panel = null, bool duckMainWindow = true)
        {
            GameWindow? live;
            lock (Open) live = Open.FirstOrDefault(w => string.Equals(w.Spec.Id, spec.Id, StringComparison.OrdinalIgnoreCase)
                || (IsRoomHostGame(spec.Id) && IsRoomHostGame(w.Spec.Id)));
            if (live != null)
            {
                // WPF BreakoutHostService.LaunchFull gates even a focus of the live game.
                if (spec.Id == "breakout" && !BreakoutGate()) return null;
                // WPF BackRoomHostService.cs:312-318: the room's sign-in check runs before the switch question.
                if (spec.Id == BackRoomId && live.Spec.Id != BackRoomId && !PassesGate(spec)) return null;
                live.HandoffRaceRoom(room);
                // #4286: a feed the WM hid (ghost restored on hide) comes back with its door.
                if (live.Spec.Id == FypId && !live.IsVisible) live.Show();
                // WPF JustDropHostService.cs:114 and every HostService Launch: a live host is refocused through FocusWeb.
                if (live.RaceShell != null) live.RaceShell.Focus();
                else if (live.IsRaceLaunching) { }   // still probing: FinishRaceShellAsync shows the shell or card, nothing to focus yet
                else if (live.Spec.Id == JustDropId) live.FocusJustDropPage();
                else ActivateAndFocusWeb(live, live.Web);   // the shell's window is never shown
                if (live.IsRace) live.QueueRaceFocus();
                // WPF PieceByPieceHostService.cs:165 and DtrhHostService.cs:142: reopening returns the page its keyboard too.
                if (live.Spec.Id == PbpId || live.IsDtrh)
                    Dispatcher.UIThread.Post(() => { if (!live._closing) live.FocusGamePage(); }, DispatcherPriority.Loaded);
                if (live.Spec.Id != spec.Id && IsRoomHostGame(live.Spec.Id))
                {
                    _ = live.SwitchRoomHostAsync(spec.Id);
                    return null; // the existing run stays alive until the user answers
                }
                return live;
            }
            // JustDrop's door ran in Launch (before any refocus); the race gated before its refocus.
            if (!gated && spec.Id != JustDropId && !PassesGate(spec)) return null;
            // WPF PieceByPieceHostService.cs:165-168: refocus is free; failed setup still counts.
            if (spec.Id == PbpId)
            {
                try { SeasonFeatureTracking.Track(CoreSettings.Current, ConditioningControlPanel.Models.SeasonFeatureKeys.PieceByPiece,
                    ev => App.FeatureDayLog?.Note(ev), DateTime.UtcNow); }
                catch (Exception ex) { Diag.Swallowed(ex); }
            }
            if (spec.Id == GoonId)
            {
                try { RaceNoteUsage(GoonId); }   // WPF GoonHostService.cs:258 NoteOpen("goon")
                catch (Exception ex) { Log.Debug(ex, "[Game] goon usage failed"); }
            }
            if (spec.Id == BackRoomId)
            {
                try { RaceNoteUsage(BackRoomId); }   // WPF BackRoomHostService.cs:331 NoteOpen("backroom")
                catch (Exception ex) { Log.Debug(ex, "[Game] backroom usage failed"); }
            }
            if (spec.Id == "arcademy")
            {
                try { ConditioningControlPanel.Services.EmiDesk.EmiState.NoteUsage("arcademy"); }
                catch (Exception ex) { Log.Debug(ex, "[Game] arcademy usage failed"); }
                var emi = Windows.EmiDesk.EmiDeskService.Instance;
                try { emi.FarewellForArcademy(); }
                catch (Exception ex) { Log.Debug(ex, "[Game] arcademy farewell failed"); }
                emi.Fire("arcademyOpened");
            }
            if (spec.Id == FypId) OpenFypVisit();
            // WPF App.xaml.cs:2828 loads the active save before any DtRH door. Do not
            // replace the state under a live classic hub or descent.
            if (spec.Id == DtrhId && Chaos.ChaosHubWindow.Current == null && !Chaos.ChaosRunHost.IsActive)
                ChaosMeta.Init();
            try
            {
                // The game still opens; the user hears once that page storage will not carry over.
                if (Server() is { OriginNoticeShown: false } origin && (origin.PortUnsaved || origin.SavedPortTaken))
                {
                    origin.OriginNoticeShown = true;
                    PageOriginNotice(Loc.Get(spec.TitleKey), Loc.Get(origin.PortUnsaved ? "page_origin_unsaved" : "page_origin_moved"));
                }
                var window = new GameWindow(spec);
                if (spec.Id == GlassroadId && UseLinuxRaceCard())
                {
                    var raceShell = window.StartRaceShell(room);   // B2 (#3702): the owned Electron shell first
                    if (raceShell == true) return window;
                    window.ShowRaceCard(room, failed: raceShell == false);
                }
                // Linux: the heavy 3D games run in the owned Electron shell, else in-process (GameWindow.GameShell.cs).
                else if (window.StartGameShell(room, () => window.ShowLaunched(panel, duckMainWindow))) return window;
                else window.Load(Server(), room);
                window.ShowLaunched(panel, duckMainWindow);
                return window;
            }
            catch
            {
                if (spec.Id == FypId) CloseFypVisit();
                throw;
            }
        }

        // WPF ChaosWebViewHost.FocusWeb (:890-898): activate, then return keyboard focus to the web surface.
        // No restore from minimized: WPF only restores in BringToFront (first show), not on refocus.
        internal static void ActivateAndFocusWeb(Window window, WebHost web)
        {
            window.Activate();
            try { web.FocusPage(); }
            catch (Exception ex) { Log.Debug("WebHost: focus on refocus failed: {E}", ex.Message); }
        }

        // WPF ChaosWebViewHost.cs:286-287,397-411: a windowed host starts at 85% of its launching screen, centered.
        internal void CenterDefaultFrame(bool onMain = false) => CenterDefaultFrame(this, onMain);

        internal static void CenterDefaultFrame(Window target, bool onMain = false)
        {
            var main = Windows.MainShellWindow.Current;
            var launcher = Windows.LauncherWindow.Instance;
            Window source = launcher is { IsVisible: true } ? launcher
                : main is { IsVisible: true } ? main : target;
            var screens = ScreenList.Enumerate(source);
            if (screens.Count == 0) return;
            var size = source.FrameSize ?? source.ClientSize;
            var sourceScale = source.RenderScaling > 0 ? source.RenderScaling : 1;
            var x = source.Position.X + size.Width * sourceScale / 2;
            var y = source.Position.Y + size.Height * sourceScale / 2;
            global::Avalonia.Platform.Screen? screen = null;
            if (ScreenList.QueryOverride == null && source.IsVisible)
            {
                try { screen = source.Screens.ScreenFromWindow(source); }
                catch (Exception ex) { Log.Debug(ex, "[Game] screen lookup failed"); }
            }
            screen ??= screens.OrderBy(s =>
            {
                var b = s.Bounds;
                var dx = Math.Max(0, Math.Max(b.X - x, x - b.Right));
                var dy = Math.Max(0, Math.Max(b.Y - y, y - b.Bottom));
                return dx * dx + dy * dy;
            }).ThenByDescending(s => s.IsPrimary).First();
            var scale = screen.Scaling > 0 ? screen.Scaling : 1;
            var bounds = screen.Bounds;
            target.Width = bounds.Width * .85 / scale;
            target.Height = bounds.Height * .85 / scale;
            double left = bounds.X + (bounds.Width - target.Width * scale) / 2;
            double top = bounds.Y + (bounds.Height - target.Height * scale) / 2;
            if (onMain && main is { IsVisible: true, WindowState: not WindowState.Minimized })
            {
                var mainSize = main.FrameSize ?? main.ClientSize;
                if (mainSize.Width > 0 && mainSize.Height > 0)
                {
                    left = main.Position.X + (mainSize.Width * main.RenderScaling - target.Width * scale) / 2;
                    top = main.Position.Y + (mainSize.Height * main.RenderScaling - target.Height * scale) / 2;
                    var virtualBounds = screens.Select(s => s.Bounds).Aggregate((a, b) => a.Union(b));
                    left = Math.Clamp(left, virtualBounds.X, Math.Max(virtualBounds.X, virtualBounds.Right - target.Width * scale));
                    top = Math.Clamp(top, virtualBounds.Y, Math.Max(virtualBounds.Y, virtualBounds.Bottom - target.Height * scale));
                }
            }
            target.Position = new PixelPoint((int)Math.Round(left), (int)Math.Round(top));
            target.WindowStartupLocation = WindowStartupLocation.Manual;
        }

        /// <summary>--render-all's sample: the Breakout demo's frame with no page loaded.</summary>
        internal GameWindow() : this(Games[BreakoutDemoId]) { }

        // WPF ChaosWebViewHost.cs:1503-1509, ChaosTunnelService.cs:221-229: keep the swapchain composited by DWM
        // (anti-MPO) and stop Chromium's occlusion tracker throttling a page native windows stack over.
        internal const string ChromiumCompositionArguments =
            "--disable-direct-composition-video-overlays --disable-features=CalculateNativeWinOcclusion";

        /// <summary>WPF ExtraBrowserArguments for the room and the four games that ride the hosted profile here: the Back Room
        /// and Breakout (one host, BackRoomHostService.cs:30,370,376), Racing Thoughts Classic (CaucusHostService.cs:194,207),
        /// Glassroad (GlassroadHostService.cs:114,121) and Goon (GoonHostService.cs:293,309-312), whose match is a live shared
        /// clock Chromium must not throttle behind another window. Windows only: WebKitGTK plays without a gesture by default
        /// (media-playback-requires-user-gesture FALSE, website-policies autoplay ALLOW, and the 12.1 adapter sets neither).
        /// Each string is a constant and has its own folder, because WebView2 refuses a folder reopened with other
        /// arguments (AGENTS.md).</summary>
        internal static (string Arguments, string Folder)? HostedBrowserOptions(string id) => id switch
        {
            BackRoomId or "breakout" or BreakoutDemoId => (AutoplayArgument, "browser_data_avalonia_backroom"),
            "raceclassic" => (AutoplayArgument, "browser_data_avalonia_race"),
            GlassroadId => (AutoplayArgument, "browser_data_avalonia_glassroad"),
            GoonId => (GoonBrowserArguments, "browser_data_avalonia_goon"),
            _ => null,
        };

        internal const string AutoplayArgument = "--autoplay-policy=no-user-gesture-required";
        /// <summary>WPF GoonHostService.cs:305-312: a match is a live shared clock; Chromium must not throttle its timers in a
        /// backgrounded or occluded window, or Alt-Tab alone desyncs the duel.</summary>
        internal const string GoonBrowserArguments = AutoplayArgument + " --disable-background-timer-throttling --disable-backgrounding-occluded-windows";

        internal static void ConfigureHostedPageMotion(WebViewEnvironmentRequestedEventArgs args)
        {
            args.EnableDevTools = false;   // WPF ChaosWebViewHost.cs:1527, every engine
            if (args is not global::Avalonia.Platform.WindowsWebView2EnvironmentRequestedEventArgs windows) return;
            var level = CoreSettings.Current.MotionLevel;
            // A folder whose last browser is still closing takes only the switch that one started with, or the page never
            // loads; the page hears the member's Motion setting from its own first message either way.
            if (windows.UserDataFolder is { Length: > 0 } own && own != WebViewProfile.Folder)
            {
                if (LastFolderMotion.TryGetValue(own, out var running) && BrowserHolds(own)) level = running;
                LastFolderMotion[own] = level;
            }
            windows.AdditionalBrowserArguments = HostedPageMotion.Merge(ChromiumCompositionArguments + " " + windows.AdditionalBrowserArguments, level);
            // WebView2 refuses a user-data folder reopened with other arguments (Platform/WebViewProfile), so
            // the motion switch never rides the shared profile; one folder per switch (WPF ChaosWebViewHost.cs:1475-1484).
            if (windows.UserDataFolder == WebViewProfile.Folder)
            {
                var folder = System.IO.Path.Combine(CorePaths.UserData, level == ConditioningControlPanel.Models.MotionLevel.Off ? "browser_data_avalonia_hosted_reduce" : "browser_data_avalonia_hosted_motion");
                try { System.IO.Directory.CreateDirectory(folder); } catch (Exception ex) { Diag.Swallowed(ex); }
                windows.UserDataFolder = folder;
            }
        }

        private static readonly Dictionary<string, ConditioningControlPanel.Models.MotionLevel> LastFolderMotion = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Whether a browser still has this profile folder open: Chromium keeps its lock file open, readable but not
        /// writable for others, until it is gone.</summary>
        internal static bool BrowserHolds(string folder)
        {
            var path = System.IO.Path.Combine(folder, "EBWebView", "lockfile");
            if (!System.IO.File.Exists(path)) return false;
            try { using var _ = new System.IO.FileStream(path, System.IO.FileMode.Open, System.IO.FileAccess.ReadWrite, System.IO.FileShare.ReadWrite | System.IO.FileShare.Delete); return false; }
            catch (System.IO.FileNotFoundException) { return false; }
            catch (Exception ex) { Diag.Swallowed(ex); return true; }
        }

        /// <summary>Descent keeps its options and saved looks in one browser folder, whatever the Motion setting: a folder per
        /// setting made them look reset after a change. Earlier versions left up to two. The one the member sees today, the
        /// folder of the current setting, is kept from then on (a marker file in it), else the only one with saves.</summary>
        internal static string DtrhBrowserFolder(string userData, ConditioningControlPanel.Models.MotionLevel level)
        {
            var motion = System.IO.Path.Combine(userData, "browser_data_avalonia_dtrh_motion");
            var reduce = System.IO.Path.Combine(userData, "browser_data_avalonia_dtrh_reduce");
            static bool Kept(string folder) => System.IO.File.Exists(System.IO.Path.Combine(folder, "ccp-keep"));
            static bool Saves(string folder) => System.IO.Directory.Exists(System.IO.Path.Combine(folder, "EBWebView", "Default", "Local Storage", "leveldb"));
            if (Kept(motion)) return motion;
            if (Kept(reduce)) return reduce;
            var (first, second) = level == ConditioningControlPanel.Models.MotionLevel.Off ? (reduce, motion) : (motion, reduce);
            var pick = Saves(first) ? first : Saves(second) ? second : motion;
            try { System.IO.Directory.CreateDirectory(pick); System.IO.File.WriteAllText(System.IO.Path.Combine(pick, "ccp-keep"), ""); }
            catch (Exception ex) { Diag.Swallowed(ex); }
            return pick;
        }

        private WindowState? _pageWindowedState;
        private bool _memoryGuardAcquired;

        // WPF ChaosWebViewHost.cs:1661 routes page fullscreen through SetFullscreen: one window mode,
        // so a page exit always leaves fullscreen, even one the host entered (then to a titled window).
        private void SetPageFullscreen(bool on)
        {
            if (on == (WindowState == WindowState.FullScreen)) return;
            var next = on ? WindowState.FullScreen : _pageWindowedState ?? WindowState.Normal;
            _pageWindowedState = on ? WindowState : null;
            WindowState = next;
        }

        internal GameWindow(Game spec)
        {
            Spec = spec;
            // WPF ChaosWebViewHost.cs:1520-1527: suppress browser chrome in game windows;
            // :1584: sink routing for local pages only (Just Drop is a remote site).
            Web = new WebHost { HostedPageMotion = true, HostedPageSink = spec.Id != JustDropId, ConfigureNative = Platform.SpiralWebView2Policy.Attach };
            if (spec.Id == DtrhId)
            {
                // WPF DtrhHostService.cs:199,213-214: the drone and drift voice start without a click.
                Web.WindowsBrowserArguments = "--autoplay-policy=no-user-gesture-required";
                Web.WindowsUserDataFolder = DtrhBrowserFolder(CorePaths.UserData, CoreSettings.Current.MotionLevel);
                Web.BrowserProcessFailed += () => RecoverDtrh("process-failed");
            }
            if (HostedBrowserOptions(spec.Id) is { } hosted)
            {
                Web.WindowsBrowserArguments = hosted.Arguments;
                Web.WindowsUserDataFolder = System.IO.Path.Combine(CorePaths.UserData, hosted.Folder);
            }
            if (spec.Id == "arcademy") WireArcademy();
            if (IsTc) WireTc();   // own profile and autoplay, before the native view (GameWindow.Tc.cs)
            // Glassroad speaks only chrome.webview (WebView2 native); WebKitGTK gets it from the shim.
            if (spec.Id == "goon" || IsGlassroad || IsTc) Web.InjectCarrier = true; // before the native view or first navigation
            if (spec.Id == JustDropId) Web.BrowserProcessFailed += () => { ConditioningControlPanel.Services.Haptics.JustDropHapticDirector.Stop(); if (!_closing) Close(); };
            if (spec.Id == FypId || spec.Id == "loom" || spec.Id == PbpId || spec.Id == BackRoomId || IsRace || IsGlassroad || IsTc || IsBreakout) Web.BrowserProcessFailed += () => { if (!_closing) Close(); };
            if (IsGlassroad) Web.BrowserProcessUnresponsive += () => _grUnresponsive = true;
            // WPF ChaosWebViewHost.cs:1645: Just Drop owns its window mode.
            if (spec.Id != JustDropId)
            {
                Web.NativeFullscreenEntered += () => SetPageFullscreen(true);
                Web.NativeFullscreenExited += () => SetPageFullscreen(false);
                // The remembered mode belongs to a page-entered fullscreen only; any other exit drops it.
                PropertyChanged += (_, e) => { if (e.Property == WindowStateProperty && WindowState != WindowState.FullScreen) _pageWindowedState = null; };
            }
            // WPF PrizeCounterHostService.cs:360: a dead browser closes the counter as failed.
            if (spec.Id == PrizeCounterId) Web.BrowserProcessFailed += () => Dispatcher.UIThread.Post(() => { if (!_closing) CloseFor(PrizeCounterRules.CloseFailed); });
            if (spec.Id == "loom") Web.EnvironmentRequested += ConfigureLoomEnvironment;
            // Before Load/Show can create the native environment (WPF Pbp host :200-215).
            if (spec.Id == PbpId) Web.EnvironmentRequested += ConfigurePbpEnvironment;
            Web.EnvironmentRequested += ConfigureHostedPageMotion;
            if (OperatingSystem.IsLinux()) GameActivity.EnsureInitialized();
            Title = WindowTitleFor(spec);   // WPF's untranslated host WindowTitle (GameWindow.Titles.cs)
            Width = 1280;
            Height = 800;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Content = Web;
            Web.WebMessage += OnPageMessage;
            Closing += (_, _) => { _closing = true; IsReady = false; };
            Closed += (_, _) => { _closing = true; IsReady = false; };
            PropertyChanged += (_, e) =>
            {
                if (!IsBreakout || e.Property != WindowStateProperty) return;
                RoomMinimizedChanged(WindowState == WindowState.Minimized);
            };
            // The page never leaves the served origin; anything else is refused before the engine loads it.
            Web.AllowNavigation = url => PageUrl != null && SameOrigin(url, PageUrl);
            if (IsDtrh)
            {
                Opened += (_, _) => CaptureDtrhWindowedFrame();
                PositionChanged += (_, _) => CaptureDtrhWindowedFrame();
                SizeChanged += (_, _) => CaptureDtrhWindowedFrame();
                PropertyChanged += (_, e) => { if (e.Property == WindowStateProperty) OnDtrhWindowStateChanged(); };
            }
            Opened += (_, _) => { RegisterOpen(this); if (RaceShell == null && !_memoryGuardAcquired) { _memoryGuardAcquired = true; Platform.WebProcessMemoryGuard.Acquire(); } if (IsRace) StartRace(); if (IsDtrh) StartDtrh(); if (Spec.Id == "arcademy") StartArcademyWatch(); StartBreakoutAccessWatch(); };
            Activated += (_, _) => { FunnelPageMessage.OnAppActivated(); ResumeBreakoutAfterPanic(DateTime.Now); };   // WPF's Application.Activated covers every window
            Closing += (_, _) => { _closing = true; _backRoomFx?.CancelAll(); if (IsBreakout) { StopBreakoutHaptic(); StopBreakoutVoice(); } CancelRaceFetch(); CancelRaceLaunch(); };
            // WPF DtrhHostService.cs:1086-1095 (and every ChaosWebViewHost.Dispose, ChaosWebViewHost.cs:1805-1812): the host gives back
            // its active counts BEFORE a game restores the panel, so the restored panel's ShowTube is not refused as "a host owns
            // the screen". The class-wide closed handler in GameActivity runs after this one; Unregister is idempotent.
            Closed += (_, _) => { GameActivity.Unregister(this); UnregisterOpen(this); StopPayload(); if (_memoryGuardAcquired) { _memoryGuardAcquired = false; Platform.WebProcessMemoryGuard.Release(); } DisposeRace(); DisposeDtrh(); if (Spec.Id == "arcademy") StopArcademyWatch(); if (Spec.Id == FypId) { DisableFypEyes(); CloseFypVisit(); } StopBreakoutAccessWatch(); DisposeBreakoutMedia(); _raceRooms.Clear(); Platform.MemoryTrim.Trim("game-window-close", compactLoh: true); };
            // WPF BackRoom/BackRoomHostService.cs:390,792: Breakout presence lasts until close.
            if (spec.Id == BreakoutDemoId || spec.Id == "breakout")
            {
                Opened += (_, _) => FriendsHead.Service?.EnterActivity(ConditioningControlPanel.Services.Friends.PresenceActivity.Breakout);
                Closed += (_, _) => FriendsHead.Service?.LeaveActivity(ConditioningControlPanel.Services.Friends.PresenceActivity.Breakout);
            }
            if (spec.Id != JustDropId)
                Web.NavigationBeginning += OnNavigationBeginning;
            if (spec.Id != "goon" && spec.Id != JustDropId)
            {
                Web.NavigationStarting += () => _earlyReady = null;
                Web.NavigationFinished += (url, ok) =>
                {
                    // WebHost filters late failures from replaced loads. A failure of this page
                    // clears its retained ready; only a successful completion may replay it.
                    if (_earlyReady is not { } retained
                        || !ConditioningControlPanel.Services.Quiz.IntakeRun.SameDocument(url, retained)) return;
                    _earlyReady = null;
                    if (ok && !_closing && PageUrl != null && ConditioningControlPanel.Services.Quiz.IntakeRun.SameDocument(url, PageUrl))
                        HandleMessage("{\"type\":\"ready\"}");
                };
            }
            if (spec.Id == "goon")
            {
                WireGoon();
                Web.NavigationStarting += () => _goonEarlyReady = false;
                Web.NavigationBeginning += () => { _goonNavigationConfirmed = false; System.Threading.Interlocked.Increment(ref _goonInboxGeneration); };
                Web.NavigationFinished += (url, ok) =>
                {
                    var ready = _goonEarlyReady;
                    _goonEarlyReady = false;
                    _goonNavigationConfirmed = ok && PageUrl != null && ConditioningControlPanel.Services.Quiz.IntakeRun.SameDocument(url, PageUrl);
                    if (ready && _goonNavigationConfirmed && !_closing)
                        HandleMessage("{\"type\":\"ready\"}");
                };
                GoonTransferCacheStart();   // WPF GoonHostService.cs:256-263, before the page can ask the cache anything
                Opened += (_, _) => StartGoonWatch();
                Closing += (_, e) => { if (e.CloseReason is WindowCloseReason.ApplicationShutdown or WindowCloseReason.OSShutdown) CancelGoonRestore(); };
                Closed += (_, _) => { StopGoonWatch(); CloseGoonInbox(); RestoreGoonPanel(); };
            }
            if (spec.Id == BackRoomId)
            {
                OpenBackRoom(); // the bridge must exist before an early page ready
                Closed += (_, _) => DisposeBackRoom();
                // WPF BackRoomHostService.cs:390 and DisposeAll: the room is the friends' presence activity until it closes.
                Opened += (_, _) => { try { FriendsHead.Service?.EnterActivity(ConditioningControlPanel.Services.Friends.PresenceActivity.BackRoom); } catch (Exception ex) { Log.Debug(ex, "[Friends] enter BackRoom"); } };
                Closed += (_, _) => { try { FriendsHead.Service?.LeaveActivity(ConditioningControlPanel.Services.Friends.PresenceActivity.BackRoom); } catch (Exception ex) { Log.Debug(ex, "[Friends] leave BackRoom"); } };
                Activated += (_, _) => OnBackRoomActivated();   // GameWindow.BackRoom.cs (WPF BackRoomHostService.cs:641)
                PropertyChanged += (_, e) =>
                {
                    // WPF BackRoomHostService.cs:572-576 and :630 (a restore under an open counter keeps the room held).
                    if (e.Property == WindowStateProperty) OnBackRoomMinimised(WindowState == WindowState.Minimized);
                };
            }
            if (spec.Id == PbpId) Opened += (_, _) => OpenPbp();
            if (IsTc) Opened += (_, _) => OpenTc();
            if (spec.Id == FypId)
            {
                // WPF FypHostService.cs:99,108-112: own profile; the parked ghost source must keep rendering.
                Web.WindowsBrowserArguments = "--autoplay-policy=no-user-gesture-required "
                    + "--disable-features=CalculateNativeWinOcclusion --disable-backgrounding-occluded-windows";
                Web.WindowsUserDataFolder = System.IO.Path.Combine(CorePaths.UserData, "browser_data_avalonia_fyp");
                // WPF FypHostService.cs:720-748 heals a source hidden or minimized by the WM.
                // Here the source IS the ghost: return it to normal rather than leave orphaned buttons.
                PropertyChanged += (_, e) =>
                {
                    if (!_fypGhosted) return;
                    if (e.Property == IsVisibleProperty && !IsVisible) ExitFypGhost();
                    else if (e.Property == WindowStateProperty && WindowState == WindowState.Minimized)
                        Dispatcher.UIThread.Post(() =>
                        {
                            if (!_fypGhosted || _closing || WindowState != WindowState.Minimized) return;
                            if (_fypMirrored) HealFypGhostSource(); else ExitFypGhost();
                        });
                };
                // Windows mirror path: veto minimize and cascade hide on the parked source (WPF :695).
                Opened += (_, _) =>
                {
                    if (OperatingSystem.IsWindows() && X11Overlay.BackendOf(TryGetPlatformHandle()) == OverlayBackend.Win32)
                        Win32Properties.AddWndProcHookCallback(this, FypGhostWndProc);
                };
                Closed += (_, _) => ExitFypGhost();
            }
            if (spec.Id == JustDropId)
            {
                Opened += (_, _) => CaptureJustDropFrame();
                PositionChanged += (_, _) => CaptureJustDropFrame();
                SizeChanged += (_, _) => CaptureJustDropFrame();
            }
            if (spec.Id == JustDropId) Closed += (_, _) =>
            {
                StopJustDropHaptics();
                JustDropOrdersService.Invalidate();
                Windows.MainShellWindow.Current?.RefreshTakeawayShelf();
            };
            if (spec.Id == GlassroadId) Opened += (_, _) => { if (!_raceCard) OpenGlassroad(); };
            if (spec.Id == PrizeCounterId) WireCounter();
        }

        /// <summary>LaunchWindow's in-process show: frame, Show and the panel's ownership.</summary>
        private void ShowLaunched(Windows.MainShellWindow? panel, bool duckMainWindow)
        {
            if (Spec.Id == JustDropId) CenterJustDrop(panel ?? Windows.MainShellWindow.Current ?? (global::Avalonia.Visual)this);
            // WPF BackRoomHostService.cs:371-374: one host for the room, Breakout and the demo, CenterOnMainWindow = true.
            else CenterDefaultFrame(onMain: IsRoomHostGame(Spec.Id));
            Show();
            if (Spec.Id == "goon") DuckGoonPanel(panel ?? Windows.MainShellWindow.Current, duckMainWindow);
            // WPF ChaosWebViewHost.cs:904-1013 AttachMainWindowGlue: the shop window is owned by the panel.
            // The room too (WPF BackRoomHostService.cs:367-370), so a minimized panel never takes it down.
            if ((panel ?? Windows.MainShellWindow.Current) is { } shell)
            {
                if (Spec.Id == BackRoomId) AttachJustDropOwner(shell);
                else AttachEligibleGameOwner(shell);
            }
        }

        private WebAssetServer? _server;
        private Lazy<GameMediaManifest.Manifest>? _library;   // single-flight: concurrent sit-downs share one walk

        internal void Load(WebAssetServer server, string? room = null)
        {
            if (Spec.Id == JustDropId) { LoadJustDrop(); return; }
            PrepareLoad(server, room);
            if (OperatingSystem.IsMacOS()) MacGameWebView.Prepare(Web, Spec.Id, PageUrl!);
            Web.Navigate(PageUrl!);
        }

        /// <summary>Everything Load does before the page is navigated (the game shell navigates its own window).</summary>
        private void PrepareLoad(WebAssetServer server, string? room)
        {
            IsReady = false;
            _hasNavigated = false;
            _server = server;
            if (Spec.Id == PbpId) StartPbpLocalProbe();
            if (Spec.Id == "loom") DirectoryForLoom();
            if (Spec.Id == PrizeCounterId) StartCounter(FriendsHead.Identity()?.UnifiedId);
            PageUrl = new Uri(server.Url(Spec.Page, RaceQuery(Spec, room)));
        }

        private readonly Queue<string> _raceRooms = new();
        internal void HandoffRaceRoom(string? room)
        {
            if (_closing || !InviteDestination.IsRoomId(room)) return;
            _raceRooms.Enqueue(room!); FlushRaceRooms();
        }
        private void FlushRaceRooms()
        { if (IsReady) while (_raceRooms.TryDequeue(out var room)) Post(new { type = "join-room", roomId = room }); }

        internal static string? RaceQuery(Game spec, string? room) => spec.Id == GlassroadId && InviteDestination.IsRoomId(room) ? "join=" + room : spec.Query;

        internal static bool SameOrigin(Uri a, Uri b) =>
            a.IsAbsoluteUri && b.IsAbsoluteUri && a.Scheme == b.Scheme && a.Authority == b.Authority;

        /// <summary>WPF ChaosWebViewHost.cs:238,1704 fences transferred documents; JustDropHostService.cs:105-108
        /// keeps site navigation for the sign-in redirect. NativeWebView has no message source;
        /// use its last completed top-level URL, as Intake does. Retain ready during an accepted
        /// navigation, but act on it only after that document completes successfully.</summary>
        private bool _goonEarlyReady, _goonNavigationConfirmed;
        private Uri? _earlyReady;   // the accepted navigation a page ready arrived during
        private void OnPageMessage(string json)
        {
            if (PageUrl == null) return;
            if (Spec.Id == "goon" && (Web.CurrentUrl == null || Web.ActiveNavigation != null))
            {
                // The carrier has no source URI. Retain only ready, and only for an accepted
                // navigation to this page; do not act until that navigation succeeds.
                if (json.Length <= 1024 && Web.ActiveNavigation is { } active
                    && ConditioningControlPanel.Services.Quiz.IntakeRun.SameDocument(active, PageUrl))
                    try { if ((string?)JObject.Parse(Unwrap(json))["type"] == "ready") _goonEarlyReady = true; } catch { }
                return;
            }
            if (Spec.Id == "goon" && !_goonNavigationConfirmed) return;
            if (Spec.Id != "goon" && Spec.Id != JustDropId && (Web.CurrentUrl == null || Web.ActiveNavigation != null))
            {
                // NativeWebView supplies no message source. Hold only ready for the accepted page,
                // and discard it if another navigation starts or this one fails.
                try
                {
                    var type = (string?)JObject.Parse(Unwrap(json))["type"];
                    if (json.Length <= 1024 && type == "ready" && Web.ActiveNavigation is { } active
                        && ConditioningControlPanel.Services.Quiz.IntakeRun.SameDocument(active, PageUrl))
                        _earlyReady = active;
                    else Log.Debug("[Game] {Id}: dropped {Type} before navigation completed", Spec.Id, type);
                }
                catch { }
                return;
            }
            if (Web.CurrentUrl == null)
            {
                // The listener runs at document start. Before the first completion, accept only
                // host Escape for an allowed Just Drop navigation, never a page business frame.
                if (Spec.Id != JustDropId || !JustDropHandoff.IsSite(Web.ActiveNavigation))
                {
                    try { Log.Debug("[Game] {Id}: dropped {Type} before navigation completed", Spec.Id, (string?)JObject.Parse(Unwrap(json))["type"]); } catch { }
                    return;
                }
                try
                {
                    var early = JObject.Parse(Unwrap(json));
                    if ((string?)early["type"] == "ccp-host-escape") HandleJustDrop(early);
                    // The shop asks for caps on mount and never posts ready (WPF JustDropHostService.cs:320-322).
                    else if ((string?)early["type"] == "caps-request" && JustDropBridge.IsPageEnvelope(early)) _justDropCapsHeld = true;
                }
                catch (Exception ex) { Log.Debug("[Game] unreadable early message: {E}", ex.Message); }
                return;
            }
            if (Spec.Id == JustDropId
                ? !JustDropHandoff.IsSite(Web.CurrentUrl)
                : !ConditioningControlPanel.Services.Quiz.IntakeRun.SameDocument(Web.CurrentUrl, PageUrl)) return;
            HandleMessage(json);
        }

        /// <summary>The shared shell frames (WPF ChaosWebViewHost.OnWebMessage + each host's OnPageReady).</summary>
        internal void HandleMessage(string json)
        {
            JObject o;
            try { o = JObject.Parse(Unwrap(json)); }
            catch (Exception ex) { Log.Debug("[Game] {Id}: unreadable page message: {E}", Spec.Id, ex.Message); return; }
            if (WebHost.HandlePageLog(o, Spec.Id)) return;
            if (ShellMessageHandler is { } shellHandler) { shellHandler(o); return; }
            if (IsTc && HandleTc(o)) return;   // every frame through Core TcFrameGate (GameWindow.Tc.cs)
            bool handled = false;
            if (Spec.Id == "goon") HandleGoonMessage(o, ref handled);
            if (Spec.Id == "backroom") HandleBackRoomMessage(o, ref handled);
            if (Spec.Id == "arcademy") HandleArcademyMessage(o, ref handled);
            if (handled) return;
            if (Spec.Id == "loom") { HandleLoom(o); return; } // only the Loom bridge subset
            if (Spec.Id == FypId && HandleFyp(o)) return;
            if (Spec.Id == JustDropId) { HandleJustDrop(o); return; }   // the remote site never gets the games' frames
            if (Spec.Id == PrizeCounterId) { HandleCounter(o); return; }   // the counter speaks only its own seam (CONTRACT.md)
            if (Spec.Id == PbpId && HandlePbp(o)) return;
            if (IsRace && HandleRace(o)) return;
            if (IsDtrh && (ObserveDtrhVoice(o) || HandleDtrh(o))) return;
            if (IsGlassroad && HandleGlassroad(o)) return;
            switch ((string?)o["type"])
            {
                case "haptic" when IsBreakout:
                    HandleBreakoutHaptic(o);
                    break;
                case "word.speak" when IsBreakout:
                    HandleBreakoutWord(o);   // WPF BackRoomBridge.cs:218 via BackRoomHostService Voice (:431)
                    break;
                case "word.stop" when IsBreakout:
                    StopBreakoutVoice();
                    break;
                case "room-option" when IsBreakout:
                    HandleBreakoutOption(o);   // #3921
                    break;
                case "funnel" when IsBreakout:
                    // WPF BackRoomBridge.cs:245-249: the demo end card counts on the one funnel path; after exit
                    // starts, or while minimised, it never opens a checkout (#4066).
                    FunnelPageMessage.Handle(o, !_closing && !_shellExiting && !_roomMinimized && WindowState != WindowState.Minimized);
                    break;
                case "breakout-wall" when IsBreakout:
                    // WPF BackRoomHostService.cs:511 (Sparkles B1): one medal per cleared wall, the Story Demo included.
                    DeliverSparkles(ConditioningControlPanel.Services.Sparkles.Claims.SparklesPageResults.Send(ConditioningControlPanel.Services.Sparkles.Claims.SparklesPageResults.BreakoutWall(o), SparklesHead.Service));
                    break;
                case "ready":
                    IsReady = true;
                    Post(InitMessage());   // WPF BackRoomHostService.BuildInit (:566); no manifest frame for Breakout
                    break;
                case "media-request":
                    // WPF BackRoomBridge.cs:208 -> OnMediaRequestAsync: the station's pictures for this sit-down.
                    // The walk touches every library file, so it runs off the UI thread (WPF OffUi); the reply is posted back.
                    if (IsBreakout) { HandleBreakoutMedia(o); break; }
                    var reqId = (string?)o["reqId"];
                    int count = GameMediaManifest.MediaCount(o["count"]?.Type == JTokenType.Integer ? (int?)o["count"] : null);
                    // The library is walked once per window, like WPF's FlashService snapshot, not on every sit-down.
                    var server = _server;
                    var library = _library ??= new(() => server == null ? new() : GameMediaManifest.BuildLocal(server.AssetUrl));
                    _ = System.Threading.Tasks.Task.Run(() =>
                    {
                        object deal;
                        try { deal = GameMediaManifest.Deal(library.Value, reqId, Random.Shared.Next(), count); }
                        catch (Exception ex) { Log.Debug("[Game] media deal failed: {E}", ex.Message); deal = GameMediaManifest.Deal(new(), reqId, 0, count); }
                        Dispatcher.UIThread.Post(() => Post(deal));
                    });
                    break;
                case "fx-release" when IsBreakout:
                    _backRoomFx?.Release((string?)o["token"] ?? "", (string?)o["station"] ?? "");
                    break;
                case "station-open" when IsBreakout:
                    // WPF BackRoomBridge.cs:186-192 with the Station id check (:355).
                    if ((string?)o["station"] is { } open && BreakoutStationId.IsMatch(open))
                        try { BreakoutNoteEvent("e_backroom_" + open); } catch (Exception ex) { Log.Debug("[Breakout] note threw: {E}", ex.Message); }
                    break;
                case "station-close" when IsBreakout:
                    _backRoomFx?.ReleaseStation((string?)o["station"] ?? "");
                    if ((string?)o["station"] == "breakout") StopBreakoutHaptic();
                    break;
                case "fx" when IsBreakout:
                    if (!_shellExiting && !_closing && !_roomMinimized) FireRoomFx(o);
                    else Post(new { type = "fx-ack", token = (string?)o["token"], fired = Array.Empty<string>(),
                        skipped = new[] { new { prim = (string?)o["fxId"] ?? "", why = "busy" } } });
                    break;
                case "fx":
                    // WPF BackRoomBridge.OnFx (:479) answers every fx with one fx-ack, or the page waits out its 4 s
                    // timeout. The five big-beat ids are drawn in the page (page-fx.js); this head has no desktop
                    // primitives for the rest yet, so they ack skipped "unknown" (BackRoomFxSkipReason.Unknown).
                    Post(new
                    {
                        type = "fx-ack", token = (string?)o["token"], fired = Array.Empty<string>(),
                        skipped = new[] { new { prim = (string?)o["fxId"] ?? "", why = "unknown" } },
                    });
                    break;
                case "boot-error":
                    Log.Warning("[Game] {Id}: page boot-error: {Msg}", Spec.Id, Controls.WebHost.CutPageLog((string?)o["msg"]));
                    if (Spec.Id == "arcademy") ArcademyBootFailed((string?)o["msg"]);
                    else Close();
                    break;
                case "exit":
                    // The page winds down and answers exit-done; WPF's ArmExitWatchdog closes it anyway.
                    _backRoomFx?.CancelAll();
                    if (IsBreakout) { StopBreakoutHaptic(); StopBreakoutVoice(); }
                    if (Spec.Id == GoonId) ConditioningControlPanel.Services.GoonGame.GoonToyCues.Close();
                    _shellExiting = true;   // on its way out: it no longer keeps an Escape (GameWindow.Escape.cs)
                    DispatcherTimer.RunOnce(Close, TimeSpan.FromMilliseconds(1200));
                    break;
                case "exit-done":
                case "close":
                    Close();
                    break;
                default:
                    Log.Debug("[Game] {Id}: unhandled page message '{Type}'", Spec.Id, (string?)o["type"]);
                    break;
            }
        }

        /// <summary>The engine may hand a string-carrier message over JSON-quoted.</summary>
        internal static string Unwrap(string body)
        {
            var t = body.Trim();
            if (t.Length > 1 && t[0] == '"')
            {
                try { return JsonConvert.DeserializeObject<string>(t) ?? body; } catch { }
            }
            return body;
        }

        /// <summary>The init every one of these pages reads defensively: language + identity, plus the
        /// Breakout access WPF BackRoomHostService.BuildInit (:566) sends.</summary>
        internal object InitMessage()
        {
            var init = new
            {
                type = "init",
                protocol = 1,
                lang = CoreSettings.Current.Language,
                solo = !CoreAccount.IsLoggedIn,
                identity = new
                {
                    unifiedId = CoreAccount.UnifiedUserId ?? "",
                    displayName = CoreAccount.DisplayName ?? "",
                    appVersion = CoreReleaseContent.AppVersion,
                },
                breakout = BreakoutEntitlementFor(Spec.Id),
                breakoutStandalone = Spec.Id.StartsWith("breakout", StringComparison.OrdinalIgnoreCase),
            };
            if (Spec.Id == GoonId) return WithGoonInit(GoonInitMessage());   // #6027: discord block + last opponent
            if (!IsBreakout) return init;
            // WPF BackRoomHostService.cs:589-607: the page must know Off before it starts.
            var frame = JObject.FromObject(init);
            // WPF BackRoomHostService.cs:684-686: the end card reads the current plan list.
            frame["plans"] = ConditioningControlPanel.Services.Vault.PlanCatalog.ToWire(ConditioningControlPanel.Services.Vault.PlanCatalog.Current);
            // B31: the member's Motion setting, Full read as Reduced while Gentle Visuals is on (never the Windows flag).
            var motion = ConditioningControlPanel.Services.Chaos.HostedPageMotion.ForPage(CoreSettings.Current.MotionLevel, CoreSettings.Current.GentleVisuals);
            frame["motion"] = motion.ToString().ToLowerInvariant();
            frame["reduced"] = motion != ConditioningControlPanel.Models.MotionLevel.Full;
            var settings = CoreSettings.Current;
            frame["intensity"] = ConditioningControlPanel.Services.BackRoom.BackRoomWire.IntensityWire(settings, motion);
            frame["intensityChoice"] = ConditioningControlPanel.Services.BackRoom.BackRoomWire.IntensityChoiceWire(settings);
            frame["gates"] = JToken.FromObject(ConditioningControlPanel.Services.BackRoom.BackRoomWire.GatesWire(settings));
            frame["media"] = JToken.FromObject(ConditioningControlPanel.Services.BackRoom.BackRoomWire.MediaWire(settings));
            frame["bubbleSkin"] = ConditioningControlPanel.BubbleCore.BubbleSkinChoice.Current();
            frame["sp"] = settings.SkillPoints;
            frame["invertLook"] = settings.BackRoomInvertLook;
            frame["audio"] = JObject.FromObject(BreakoutAudio());   // WPF BackRoomHostService.cs:589-607 (#3921)
            // WPF BackRoomHostService.cs:32-38,589-609: the br_ keys, resolved in the active language (#3921).
            var loc = LocalizationManager.Instance;
            frame["lex"] = JObject.FromObject(loc.KeysWithPrefix("br_").Distinct(StringComparer.Ordinal).ToDictionary(k => k, loc.Get));
            return frame;
        }

        /// <summary>WPF BreakoutAccess.Current(demo): the demo door is 3 levels, whatever the tier.</summary>
        internal static object? BreakoutEntitlementFor(string id) =>
            id.Equals("breakoutdemo", StringComparison.OrdinalIgnoreCase)
                ? new { storyLimit = 3, endless = false, demo = true }
                : id.Equals("breakout", StringComparison.OrdinalIgnoreCase)
                    ? FullBreakoutEntitlement() : null;

        /// <summary>Every host -&gt; page frame, as sent (tests read the bridge from here).</summary>
        internal event Action<string>? Posted;

        /// <summary>Host -&gt; page (WPF ChaosWebViewHost.cs:801-812), queued until the page's ready handshake.</summary>
        internal void Post(object message)
        {
            if (_closing) return;
            // Scrolller media: raw urls for a Windows view WPF's gate answers, the loopback relay otherwise (WebHost.ScrolllerFrame).
            var json = Web.ScrolllerFrame(JsonConvert.SerializeObject(message), PageUrl);
            Posted?.Invoke(json);
            if (_closing) return;
            if (IsReady) DeliverToPage(json);
            else _pendingPosts.Add(json);
        }

        /// <summary>Host -&gt; page without waiting for ready (WPF JustDropHostService.PostNow,
        /// GlassroadHostService.PostInitNow, OwnMedia and Pictures).</summary>
        internal void PostNow(object message)
        {
            if (_closing) return;
            var json = Web.ScrolllerFrame(JsonConvert.SerializeObject(message), PageUrl);
            Posted?.Invoke(json);
            if (_closing) return;
            DeliverToPage(json);
        }

        private void DeliverToPage(string json)
        {
            if (_closing) return;
            if (RaceShell != null) { RaceShell.Send(json); return; }
            _ = Web.PostJsonAsync(json);
        }

        // WPF ChaosWebViewHost.cs:1754-1762: flush queued frames FIFO when the page says ready.
        private void FlushPendingPosts()
        {
            if (_closing || !_isReady || _pendingPosts.Count == 0) return;
            var queued = _pendingPosts.ToArray();
            _pendingPosts.Clear();
            foreach (var json in queued)
            {
                if (_closing || !_isReady) break;
                try { DeliverToPage(json); } catch (Exception ex) { Diag.Swallowed(ex); }
            }
        }

        // ---- panic (PanicSurfaces "games", WPF GameSurfaces.cs:53-55 -> CloseActive("panic")) ----

        internal static event Action? OpenStateChanged;

        private static void RaiseOpenStateChanged()
        {
            var handlers = OpenStateChanged;
            if (handlers == null) return;
            foreach (Action handler in handlers.GetInvocationList())
            {
                try { handler(); }
                catch (Exception ex) { Log.Warning(ex, "[Game] OpenStateChanged subscriber failed"); }
            }
        }

        private static void RegisterOpen(GameWindow w)
        {
            bool added;
            lock (Open)
            {
                added = !Open.Contains(w);
                if (added) Open.Add(w);
            }
            if (added) RaiseOpenStateChanged();
        }

        private static void UnregisterOpen(GameWindow w)
        {
            bool removed;
            lock (Open) removed = Open.Remove(w);
            if (removed) RaiseOpenStateChanged();
            // Row C75: a mod pack that arrived while the Descent or the Arcademy was open waits for that window (B260 a);
            // it is tried again as the window goes, and held again if something else still holds it.
            if (removed && (w.IsDtrh || w.Spec.Id.Equals("arcademy", StringComparison.OrdinalIgnoreCase)))
                try { Windows.MainShellWindow.RetryHeldPackArrivedChoice(); }
                catch (Exception ex) { Log.Warning(ex, "[Game] held mod switch retry failed"); }
        }

        internal static bool IsAnyOpen() { lock (Open) return Open.Count > 0; }
        // WPF AwarenessProbes.cs:491-492: only DtRH and Arcademy suppress awareness.
        internal static bool IsAwarenessBlockingGameOpen() { lock (Open) return Open.Any(w => w.IsDtrh || w.Spec.Id.Equals("arcademy", StringComparison.OrdinalIgnoreCase)); }
        internal static bool IsAnyStartupGameOpen() { lock (Open) return Open.Any(w => w.Spec.Id != FypId && w.Spec.Id != "loom"); }

        internal static GameWindow[] OpenWindowsForTests() { lock (Open) return Open.ToArray(); }

        /// <summary>The open game window that is the active window, if any (friends landing anchor).</summary>
        internal static GameWindow? ActiveOpen() { lock (Open) return Open.FirstOrDefault(w => w.IsActive); }

        internal static GameWindow? OpenForTests(string id) => OpenWindowsForTests().FirstOrDefault(w => w.Spec.Id == id);

        internal static void CloseAllForPanic()
        {
            Platform.TcLegacySaveReader.Interrupt();
            ConditioningControlPanel.Services.Haptics.JustDropHapticDirector.Stop();
            _goonPanicEpoch++;
            ClearGoonPendingForPanic();
            CloseGoonBootErrorForPanic();
            _dtrhPanicEpoch++; // also cancels a recovery whose Closed callback re-enters panic
            _arcademyPanicEpoch++; // a queued Arcademy recovery never relaunches after panic (GameWindow.Arcademy.cs)
            // A counter sheet inside a game window goes with the game, for panic, before its window does (as the counter
            // window did, being one of these windows): a wear its page queued never lands after panic.
            if (PrizeSheetHost.OpenGame != null) PrizeSheetHost.CloseForPanic();
            GameWindow[] all;
            lock (Open) all = Open.ToArray();
            foreach (var w in all)
            {
                w._pendingPosts.Clear();
                try { if (w.IsDtrh) w.CloseDtrhForPanic(); else if (w.IsRace) w.CloseRaceForPanic(); else w.CloseFor(PrizeCounterRules.ClosePanic); }
                catch (Exception ex) { Log.Warning(ex, "[Game] panic close of {Id} failed", w.Spec.Id); }
            }
        }
    }
}
