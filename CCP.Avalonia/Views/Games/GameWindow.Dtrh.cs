// Down the Rabbit Hole on the shared GameWindow: WPF Services/Chaos/DtrhHostService.cs, slice A - the
// host half the first descent needs. Launch's Basic door (LauncherCatalogue.cs:241), boot (:271 init with
// motionLevel + runSetup, then the manifest :83), request-run -> run-config (:523, rules in Core
// DtrhRunWire), run-started / run-progress / run-ended with the one-payout latch (:360, :583) and the
// close-mid-run booking (:1002 DtrhRunCloseRule). The kept Escape (:119) is posted by the panic key's pause
// claim (MainShellWindow.PanicKey.cs, Core PanicPolicy.KeptEscapePage.Dtrh). Panic requests end-run
// and gives the page 1200 ms to settle before forcing close (WPF DtrhHostService.cs:250-266,1017-1028).
// Slice B: the manifest's online half (Core DtrhRemoteMedia: online media copied to this machine, re-posted as
// copies land, loops lane, loops-dry back-off) and root-relative asset urls the page's WebGL layer may draw.
// Slice C: heartbeat recovery (one relaunch per app session).
// Slice D: favorites + asset-stats (engagement history, #3727), the saved Loom spirals (loom-list and loom-*, #3949).
// Remaining gaps are tracked in docs/avalonia-parity.html (game-dtrh).
using System;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Chaos;
using Newtonsoft.Json.Linq;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Games
{
    internal sealed partial class GameWindow
    {
        internal const string DtrhId = "dtrh";

        /// <summary>WPF LauncherCatalogue: Basic, or the server's daily-free DtRH drop.</summary>
        internal static bool DtrhGate() => TierGate.DemandPremium(Loc.Get("launcher_game_dtrh_title"), DtrhId);

        /// <summary>The launcher's padlock probe for the same door, without the toast.</summary>
        internal static bool DtrhLocked() => !TierGate.RequiresPremium(Loc.Get("launcher_game_dtrh_title"), DtrhId).Allowed;

        /// <summary>Spark banking (WPF DtrhMetaBridge.AwardRun -> ChaosMeta.AwardRunRewards); tests swap it.</summary>
        internal static Func<ChaosMeta.ChaosRunRewardInput, bool, int> DtrhBankSparks =
            (input, countsAsRun) => ChaosMeta.AwardRunRewards(input, countsAsRun);

        /// <summary>The host's own clock inside a descent (P08); tests step it.</summary>
        internal static Func<DateTime> DtrhUtcNow = () => DateTime.UtcNow;
        // WPF DtrhHostService.cs:386-396: the page's haptic-state feed and every bark (effect-fired included).
        internal static Action<JObject> DtrhHapticState = ConditioningControlPanel.Services.Haptics.DtrhHapticDirector.OnHapticState;
        internal static Action<JObject> DtrhHapticEvent = ConditioningControlPanel.Services.Haptics.DtrhHapticDirector.OnGameEvent;
        internal static Action<bool> DtrhHapticRunEnded = farewell => ConditioningControlPanel.Services.Haptics.DtrhHapticDirector.OnRunEnded(farewell);
        private DateTime? _dtrhOpenedUtc;
        private MandatoryVideoScheduler? _dtrhVideo;   // the publisher hooked at open (WPF HookVideoEvents :845)

        internal static Action<GameWindow, int> DtrhCreditBubbles = (window, count) => window.CreditRaceBubbles(count);

        // WPF DtrhHostService.cs:314,403. Keep the store at the head boundary so bridge tests
        // need neither a profile write nor process-wide engagement history.
        internal static Func<int, System.Collections.Generic.List<string>> DtrhFavorites = DtrhAssetStatsStore.TopAssets;
        internal static Action<JObject> DtrhMergeAssetStats = DtrhAssetStatsStore.Merge;

        internal Action<string> DtrhRunStartedBark = difficulty =>
            BarkHead.Engine?.Raise("ChaosRunStarted", c => c.Set("difficulty", difficulty));
        internal Action<int, string> DtrhRunCompletedBark = (xp, difficulty) =>
            BarkHead.Engine?.Raise("ChaosRunCompleted", c => c.Set("xp", (double)xp).Set("difficulty", difficulty)
                .Set("runs_completed", (double)ChaosMeta.State.RunsCompleted).Set("rank", ChaosRanks.NameLower(ChaosMeta.RankIndex)));

        private bool IsDtrh => string.Equals(Spec.Id, DtrhId, StringComparison.OrdinalIgnoreCase);
        private DtrhMetaBridge? _dtrhMeta;
        private bool _dtrhRunActive, _dtrhExiting, _dtrhWorldFrozen;
        private IDisposable? _dtrhExitWatchdog;
        private JObject? _dtrhLastProgress;
        private global::Avalonia.PixelPoint _dtrhWindowPosition;
        private double _dtrhWindowWidth, _dtrhWindowHeight;
        private global::Avalonia.Controls.WindowState _dtrhWindowState;
        private bool _dtrhFullscreen, _dtrhHasWindowedFrame, _dtrhChangingMode;
        private DateTime _dtrhRunStartedUtc = DateTime.MinValue;
        private (double VideoWatchSec, int VideosShown, int VideosSkipped, int VoicelinesHeard, double VoiceoverSec, int SubliminalsHeard) _dtrhRunMetrics;

        private DispatcherTimer? _dtrhHeartbeatWatch;
        private DateTime _dtrhLastHeartbeatUtc;
        private bool _dtrhRecoveryQueued;
        private static int _dtrhPanicEpoch;
        // WPF's _relaunchedOnce is application-wide: closing/reopening the hub does not replenish it.
        internal static bool DtrhRelaunchedOnce;
        internal bool DtrhWatchRunning => _dtrhHeartbeatWatch?.IsEnabled == true;

        internal bool DtrhRunActive => _dtrhRunActive;
        internal static bool IsDtrhRunning { get { lock (Open) return Open.Any(w => w.IsDtrh && w._dtrhRunActive); } }

        /// <summary>WPF IsReady: the page said ready and is not on its way out.</summary>
        internal bool DtrhReady => IsReady && !_dtrhExiting && !_closing;

        /// <summary>WPF DtrhHostService.IsActive: a DtRH window is open.</summary>
        internal static bool IsDtrhOpen() { lock (Open) return Open.Any(w => w.IsDtrh); }

        /// <summary>WPF IsInFront: the open DtRH window when it is the active one, else null.</summary>
        internal static GameWindow? DtrhInFront()
        {
            lock (Open) return Open.FirstOrDefault(w => w.IsDtrh && w.IsActive);
        }

        // #3984 (WPF DtrhHostService.cs:923-954): ChaosRunHost.ForceShutdown runs on panic and app exit, even with
        // no run, and cancels a boot-error fallback still queued on the dispatcher.
        internal static void CancelPendingDtrhFallbacks() => _dtrhPanicEpoch++;

        /// <summary>WPF App.xaml.cs:3239-3249: --dtrh opens DtRH at startup for a tier that may play it.
        /// A refusal only logs: a dialog would fire before the user has done anything.</summary>
        internal static GameWindow? LaunchDtrhFromArgs(string[]? args)
        {
            if (args == null || !args.Contains("--dtrh", StringComparer.Ordinal)) return null;
            if (DtrhLocked()) { Log.Information("--dtrh ignored: the tier gate refused"); return null; }
            return Launch(DtrhId);
        }

        /// <summary>WPF App.OnExit:5948 CloseActive. Stricter than WPF: the window closes now, because the
        /// 1,200 ms end-run watchdog cannot tick during exit; the close still banks a mid-run snapshot.</summary>
        internal static void CloseDtrhForExit()
        {
            _dtrhPanicEpoch++; // a queued heartbeat recovery must not relaunch during exit
            GameWindow[] windows;
            lock (Open) windows = Open.Where(w => w.IsDtrh).ToArray();
            foreach (var window in windows) { window._dtrhExiting = true; window.Close(); }
        }

        internal static void CloseDtrhForModSwitch()
        {
            _dtrhPanicEpoch++; // cancel a queued recovery of the old mod
            GameWindow[] windows;
            lock (Open) windows = Open.Where(w => w.IsDtrh).ToArray();
            foreach (var window in windows) window.CloseDtrhForPanic();
        }

        // WPF PostKeptEscape (:119): GameWindow.Escape.cs, shared with the race, the board and Breakout.

        /// <summary>WPF OnPageMessage (:321). True = claimed; false falls through to the shell frames.</summary>
        private bool HandleDtrh(JObject o)
        {
            var type = (string?)o["type"];
            // A dead carrier cannot start another run; a funnel event is still counted (Handle refuses checkout).
            if (_closing && type != "funnel") return true;
            // WPF :388-390: the tap comes first; the bark itself stays unclaimed for the shell route.
            if (type == "bark") { try { DtrhHapticEvent(o); } catch (Exception ex) { Log.Debug("DtrhHost haptic tap: {E}", ex.Message); } }
            switch (type)
            {
                case "haptic-state":
                    try { DtrhHapticState(o); } catch (Exception ex) { Log.Debug("DtrhHost haptic state: {E}", ex.Message); }
                    return true;
                case "freeze-state":
                    // Stricter than WPF :346: a page settling after panic can lift a freeze, not start one.
                    var freeze = (bool?)o["on"] ?? false;
                    if (!freeze || !_dtrhExiting) ApplyDtrhWorldFreeze(freeze);
                    return true;
                case "fire-payload":
                    FirePayload(o);
                    return true;
                case "mute-state":
                    // WPF ApplyDiveMute (:889): the page's mute also silences a native video. Held until teardown.
                    // Stricter than WPF: a page settling after panic can release mute, not re-mute.
                    var mute = (bool?)o["on"] ?? false;
                    if (!mute || !_dtrhExiting) Overlays.MandatoryVideoOverlay.Instance.SetExternalMute(mute);
                    return true;
                case "boot-error":
                    // WPF DtrhHostService.cs:1014-1025: close the failed web host, then fall back on the
                    // dispatcher (BeginInvoke), so a run started in between keeps the screen (#3540).
                    if (_closing) return true;
                    int fallbackEpoch = _dtrhPanicEpoch;   // #3984: a panic before the post runs cancels it
                    Log.Warning("DtrhHost: page boot-error: {Msg}; opening classic game", Controls.WebHost.CutPageLog((string?)o["msg"]));
                    Close();
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (fallbackEpoch != _dtrhPanicEpoch) return;
                        try { LaunchDtrhLegacy(); }
                        catch (Exception ex) { Log.Error(ex, "DtrhHost: legacy fallback failed"); }
                    });
                    return true;
                case "ready":
                    IsReady = true;
                    _dtrhLastHeartbeatUtc = DtrhUtcNow(); // WPF OnPageReady :275: loading does not spend the deadline
                    OnDtrhPageReady();
                    return true;
                case "fullscreen-set":
                    SetDtrhFullscreen((bool?)o["on"] ?? false);
                    Post(new { type = "fullscreen", on = _dtrhFullscreen });
                    return true;
                case "funnel":
                    FunnelPageMessage.Handle(o, !_dtrhRunActive && !_dtrhExiting && !_closing);
                    return true;
                case "heartbeat":
                case "pong":
                    _dtrhLastHeartbeatUtc = DtrhUtcNow(); // WPF DtrhHostService.cs:397-398,451-452
                    return true;
                case "loom-save":
                case "loom-delete":
                case "loom-reveal":
                    HandleLoom(o); // WPF DtrhHostService.cs:405-433; same store and replies as the standalone Loom.
                    return true;
                case "asset-stats":
                    // WPF DtrhHostService.cs:400-404: deltas are additive, best-effort telemetry.
                    try { DtrhMergeAssetStats(o); }
                    catch (Exception ex) { Log.Debug("DtrhHost: asset stats failed: {E}", ex.Message); }
                    return true;
                case "meta-command":
                    _dtrhMeta?.Handle(o);
                    return true;
                case "request-run":
                    OnDtrhRequestRun(o);
                    return true;
                case "run-progress":
                    // The page's ~10 s snapshot: a window that dies without a word banks this instead.
                    if (_dtrhRunActive) _dtrhLastProgress = o;
                    return true;
                case "run-started":
                    SeasonFeatureTracking.Track(CoreSettings.Current, ConditioningControlPanel.Models.SeasonFeatureKeys.Dtrh, ev => App.FeatureDayLog?.Note(ev), DateTime.UtcNow);
                    lock (Open)
                    {
                        _dtrhRunMetrics = default;
                        _dtrhRunActive = true;
                    }
                    _dtrhLastProgress = null;
                    _dtrhRunStartedUtc = DtrhUtcNow();
                    var difficulty = (string?)o["difficulty"] ?? "Gentle";
                    try { ChaosCrashSentinel.Mark($"mode=dtrh-web diff={difficulty}"); }
                    catch (Exception ex) { Log.Debug("DtrhHost sentinel: {E}", ex.Message); }
                    ApplyDtrhWorldFreeze(false);   // WPF :371: a stale freeze must not bleed into this descent
                    try { DtrhRunStartedBark(difficulty); }
                    catch (Exception ex) { Log.Debug("DtrhHost start bark: {E}", ex.Message); }
                    try { ConditioningControlPanel.Services.Haptics.DtrhHapticDirector.OnRunStarted(); }   // WPF :379
                    catch (Exception ex) { Log.Debug("DtrhHost haptics: {E}", ex.Message); }
                    Log.Information("DtrhHost: run started (diff={D}, mode={M})", (string?)o["difficulty"] ?? "Gentle", (string?)o["mode"]);
                    return true;
                case "run-ended":
                    OnDtrhRunEnded(o, fromTeardown: false);
                    return true;
                case "report-bug":
                    if (_dtrhExiting) return true;
                    try { _ = new BugReportWindow().ShowDialogSafe(this); }
                    catch (Exception ex) { Log.Warning("DtrhHost.report-bug: {E}", ex.Message); }
                    return true;
                case "exit":
                    _dtrhExiting = true;
                    ArmDtrhExitWatchdog();
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>WPF MainWindow.xaml.cs:1741: DtRH takes an unclaimed ladder press before the Back Room.</summary>
        internal static bool HandleDtrhPanic()
        {
            GameWindow? w;
            lock (Open) w = Open.FirstOrDefault(w => w.IsDtrh);
            if (w == null) return false;
            _dtrhPanicEpoch++; // a queued heartbeat recovery must not relaunch after panic
            w.CloseDtrhForPanic();
            return true;
        }

        /// <summary>WPF DtrhHostService.cs:250-266: panic asks a ready page to settle its run.
        /// A booting page, or a second close while exiting, closes immediately.</summary>
        private void CloseDtrhForPanic()
        {
            StopPayload();
            // Panic stops the toy now: the page may take the whole 1,200 ms watchdog to settle (review P1).
            // Only panic cuts a farewell still playing; an ordinary close lets it finish, as WPF :1071.
            try { ConditioningControlPanel.Services.Haptics.DtrhHapticDirector.CancelFarewell(); ConditioningControlPanel.Services.Haptics.DtrhHapticDirector.OnClosed(); }
            catch (Exception ex) { Log.Debug("DtrhHost haptics: {E}", ex.Message); }
            try
            {
                if (DtrhReady)
                {
                    _dtrhExiting = true;
                    Post(new { type = "end-run", reason = "host" });
                    ArmDtrhExitWatchdog();
                }
                else Close();
            }
            catch (Exception ex)
            {
                Log.Debug("DtrhHost: end-run post failed: {E}", ex.Message);
                Close(); // WPF :266: a broken bridge must not prevent panic closing the window.
            }
        }

        /// <summary>WPF DtrhHostService.cs:1017-1028: replace the deadline on each exit;
        /// exit-done closes sooner, teardown cancels the outstanding callback.</summary>
        private void ArmDtrhExitWatchdog()
        {
            _dtrhExitWatchdog?.Dispose();
            _dtrhExitWatchdog = DispatcherTimer.RunOnce(Close, TimeSpan.FromMilliseconds(1200));
        }

        /// <summary>WPF DtrhHostService.cs:939-954. The existing Core first-run deal is shared
        /// with ChaosHappyPath; repeat players enter the one live hub (ChaosHubWindow.OpenAt, #3540)
        /// and use its FALL IN button.</summary>
        private static void LaunchDtrhLegacy()
        {
            if (Chaos.ChaosRunHost.IsActive) return;
            // WPF App.xaml.cs:2828 loads the active save before choosing the fallback.
            // A live hub already owns that state; otherwise read the saved run count.
            if (Chaos.ChaosHubWindow.Current == null) ChaosMeta.Init();
            if (ChaosMeta.State.RunsCompleted == 0)
            {
                Chaos.ChaosRunHost.StartRun(DtrhRunWire.FirstRunConfig());
                return;
            }
            Chaos.ChaosHubWindow.OpenAt();
        }

        // Avalonia has no RestoreBounds. Remember the normal frame while the user moves or resizes it.
        private void CaptureDtrhWindowedFrame()
        {
            if (_dtrhFullscreen || WindowState != WindowState.Normal || !IsVisible) return;
            if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
            _dtrhWindowPosition = Position;
            _dtrhWindowWidth = ClientSize.Width;
            _dtrhWindowHeight = ClientSize.Height;
            _dtrhHasWindowedFrame = true;
        }

        // A window manager (or a keyboard shortcut it owns) can enter or leave fullscreen without the page asking.
        // Keep the host state true to the window and tell a ready page, so its next toggle asks for the right edge
        // (WPF DtrhHostService.cs:488-502 echoes the host state; the page's scene.js reads that echo).
        private void OnDtrhWindowStateChanged()
        {
            if (_dtrhChangingMode) return;
            bool on = WindowState == WindowState.FullScreen;
            if (on == _dtrhFullscreen) return;
            _dtrhFullscreen = on;
            if (!IsReady || _closing) return;
            try { Post(new { type = "fullscreen", on }); }
            catch (Exception ex) { Log.Debug("DtrhHost: fullscreen notification: {E}", ex.Message); }
        }

        // WPF DtrhHostService.ApplyHostFullscreen and ChaosWebViewHost.ApplyWindowMode.
        private void SetDtrhFullscreen(bool on)
        {
            if (ShellFullscreen(on)) return;
            // A native exit already cleared the flag above; this also covers a missed state event.
            if (_dtrhFullscreen && WindowState != WindowState.FullScreen) _dtrhFullscreen = false;
            if (_dtrhFullscreen == on) return;
            _dtrhChangingMode = true;
            try { ApplyDtrhFullscreen(on); }
            finally { _dtrhChangingMode = false; }
        }

        private void ApplyDtrhFullscreen(bool on)
        {
            if (on)
            {
                _dtrhWindowState = WindowState;
                CaptureDtrhWindowedFrame();
                _dtrhFullscreen = true;
                WindowState = WindowState.FullScreen;
            }
            else
            {
                var screens = ScreenList.Enumerate(this);
                // Position and screen bounds are physical pixels; sizes are DIPs.
                bool reachable = _dtrhHasWindowedFrame && screens.Any(s =>
                    _dtrhWindowPosition.X < s.Bounds.Right && _dtrhWindowPosition.Y < s.Bounds.Bottom &&
                    _dtrhWindowPosition.X + _dtrhWindowWidth * s.Scaling > s.Bounds.X &&
                    _dtrhWindowPosition.Y + _dtrhWindowHeight * s.Scaling > s.Bounds.Y);
                var target = screens.FirstOrDefault(s => s.Bounds.Contains(Position))
                    ?? screens.FirstOrDefault(s => s.IsPrimary) ?? screens.FirstOrDefault();
                WindowState = WindowState.Normal;
                if (reachable || target == null)
                {
                    if (_dtrhHasWindowedFrame)
                    {
                        Width = _dtrhWindowWidth;
                        Height = _dtrhWindowHeight;
                        Position = _dtrhWindowPosition;
                    }
                }
                else
                {
                    var bounds = target.Bounds;
                    var scale = target.Scaling > 0 ? target.Scaling : 1;
                    Width = Math.Min(_dtrhWindowWidth, bounds.Width / scale);
                    Height = Math.Min(_dtrhWindowHeight, bounds.Height / scale);
                    Position = new PixelPoint(bounds.X + (int)((bounds.Width - Width * scale) / 2),
                                              bounds.Y + (int)((bounds.Height - Height * scale) / 2));
                }
                if (reachable && _dtrhWindowState == WindowState.Maximized)
                    WindowState = WindowState.Maximized;
                _dtrhFullscreen = false;
                CaptureDtrhWindowedFrame();
            }
            Activate();
        }

        /// <summary>WPF OnPageReady (:271): init, then the manifest.</summary>
        private void OnDtrhPageReady()
        {
            try { ActivateAndFocusWeb(this, Web); }   // WPF :278 FocusWeb: Escape (pause / hold-to-exit) works from the first frame
            catch (Exception ex) { Log.Debug("DtrhHost: focus: {E}", ex.Message); }
            Post(DtrhInitMessage());
            _dtrhMeta ??= new DtrhMetaBridge(false, Post);
            Post(_dtrhMeta.SnapshotMessage());
            _ = ConditioningControlPanel.Services.Vault.PlanCatalog.GetAsync();
            try { PostDtrhManifest(); }
            catch (Exception ex) { Log.Warning("DtrhHostService.OnPageReady: {E}", ex.Message); }
            // WPF :303: online media copied to this machine after this frame reaches the page as a fresh manifest
            // (the page replaces its pools), so the tube fills without a relaunch. Unsubscribed in DisposeDtrh (P68).
            DtrhRemoteMedia.CopiesReady -= OnDtrhCopiesReady;
            DtrhRemoteMedia.CopiesReady += OnDtrhCopiesReady;
            // WPF DtrhHostService.cs:309,462-479: saved spirals seed the descent pool.
            PostLoomList();
            // WPF DtrhHostService.cs:310-318: seed biome selection with the top twelve;
            // an empty history sends no frame, and a failed read must not prevent play.
            try
            {
                var favorites = DtrhFavorites(12);
                if (favorites.Count > 0) Post(new { type = "favorites", names = favorites });
            }
            catch (Exception ex) { Log.Debug("DtrhHost: favorites post failed: {E}", ex.Message); }
        }

        /// <summary>WPF PostManifest (:83): the library, then the online half on top (Core DtrhRemoteMedia). Urls are
        /// root-relative (WebAssetServer.AssetPath), the shape hostMedia.js counts as local and lets WebGL draw.</summary>
        private void PostDtrhManifest()
        {
            var m = _server == null ? new GameMediaManifest.Manifest() : GameMediaManifest.BuildActive(WebAssetServer.AssetPath);
            if (_server != null)
            {
                var root = CorePaths.EffectiveAssets;
                DtrhRemoteMedia.AppendTo(m, CoreSettings.Current, copy => WebAssetServer.AssetPath(Path.GetRelativePath(root, copy)),
                    DtrhCopier);
            }
            GameModDtrhContent.MergeMedia(m, CoreMods.ActiveModPackage?.InstalledPath, "/" + WebAssetServer.ModPrefix);
            Post(GameMediaManifest.Frame(m));
        }

        /// <summary>Where online copies come from; tests swap it (no network in a test).</summary>
        internal static DtrhRemoteMedia.Copier DtrhCopier = DtrhRemoteMedia.AssetsTempCopier;

        /// <summary>WPF OnRemoteCopiesReady (:97): off the UI thread; re-post while the page is up and not leaving.</summary>
        private void OnDtrhCopiesReady() => Dispatcher.UIThread.Post(() =>
        {
            try { if (DtrhReady) PostDtrhManifest(); }
            catch (Exception ex) { Log.Debug("DtrhHost: manifest re-post failed: {E}", ex.Message); }
        });

        internal object DtrhInitMessage() => new
        {
            type = "init",
            protocol = 1,
            settings = new { masterVolume = RaceSafe(() => CoreSettings.Current.MasterVolume, 100) },
            // The player's Motion setting (full / reduced / off) for shared/motion.js.
            motionLevel = RaceSafe(DtrhMotionWire.Current, DtrhMotionWire.Full),
            modId = RaceSafe(() => CoreMods.ActiveModId, "builtin-sissyhypno"),
            modContent = DtrhModContent(),   // null = shipped assets
            runSetup = DtrhRunWire.RunSetup(CoreSettings.Current),
            m2Test = false,
            plans = ConditioningControlPanel.Services.Vault.PlanCatalog.ToWire(ConditioningControlPanel.Services.Vault.PlanCatalog.Current),
        };

        /// <summary>WPF DtrhModContent.BuildInitPayload (DtrhHostService.cs:292) with urls under the loopback mod prefix.</summary>
        private static object? DtrhModContent()
        {
            var mod = CoreMods.ActiveModPackage;
            return mod == null ? null : GameModDtrhContent.BuildInitPayload(mod.InstalledPath, mod.Id,
                mod.Manifest.Identity?.CompanionName, mod.Name, "/" + WebAssetServer.ModPrefix);
        }

        /// <summary>WPF OnRequestRun (:523): persist the hub's choices, deal the run, answer run-config.</summary>
        private void OnDtrhRequestRun(JObject o)
        {
            try
            {
                if (o["setup"] is JObject setup) DtrhRunWire.PersistRunSetup(setup, CoreSettings.Current);
                var (cfg, scripted, _) = DtrhRunWire.Deal(testMode: false);
                _dtrhMeta?.Rebroadcast();
                Post(new { type = "run-config", runConfig = DtrhRunWire.RunConfig(cfg, CoreSettings.Current) });
                Log.Information("DtrhHost: dealt run config (diff={D}, scripted={S})", cfg.Difficulty, scripted);
            }
            catch (Exception ex) { Log.Warning("DtrhHost.OnRequestRun: {E}", ex.Message); }
        }

        // WPF ApplyWorldFreeze (:814-837): the in-world Freeze holds the toy, the primary video and the spoken line.
        private void ApplyDtrhWorldFreeze(bool on)
        {
            if (on == _dtrhWorldFrozen) return;
            _dtrhWorldFrozen = on;
            try { ConditioningControlPanel.Services.Haptics.DtrhHapticDirector.OnWorldFreeze(on); }
            catch (Exception ex) { Log.Debug("DtrhHost haptic freeze: {E}", ex.Message); }
            try { DtrhFreezeMedia(on); }
            catch (Exception ex) { Log.Debug("DtrhHost.ApplyWorldFreeze: {E}", ex.Message); }
        }

        /// <summary>WPF :826-834: PausePrimary + PauseSpokenAudio, or PlayPrimary + ResumeSpokenAudio; tests swap it.</summary>
        internal static Action<bool> DtrhFreezeMedia = on =>
        {
            var video = Overlays.MandatoryVideoOverlay.Instance;
            if (on) video.PausePrimary(); else video.PlayPrimary();
            Views.AvatarTube.AvatarTubeWindow.Live?.SetSpokenPaused(on);
        };

        /// <summary>WPF OnRunEnded (:583): XP + Sparks, answered with payout-result. One payout per descent:
        /// the page's run-ended and the teardown's synthetic one share the latch.</summary>
        private void OnDtrhRunEnded(JObject o, bool fromTeardown)
        {
            double? hostElapsed = _dtrhRunStartedUtc == DateTime.MinValue ? null : (DtrhUtcNow() - _dtrhRunStartedUtc).TotalSeconds;
            bool wasActive;
            (double VideoWatchSec, int VideosShown, int VideosSkipped, int VoicelinesHeard, double VoiceoverSec, int SubliminalsHeard) metrics;
            lock (Open)
            {
                wasActive = _dtrhRunActive;
                _dtrhRunActive = false;
                metrics = _dtrhRunMetrics;
            }
            _dtrhLastProgress = null;
            _dtrhRunStartedUtc = DateTime.MinValue;
            // WPF :606. No farewell wave while the window is going (panic, exit, teardown): OnClosed follows.
            try { DtrhHapticRunEnded(!fromTeardown && !_dtrhExiting); }
            catch (Exception ex) { Log.Debug("DtrhHost haptics: {E}", ex.Message); }
            ApplyDtrhWorldFreeze(false);   // WPF :607
            if (!DtrhRunCloseRule.ShouldPayBooking(wasActive))
            {
                Log.Debug("DtrhHost: run-ended for a descent that is already banked - ignored");
                return;
            }
            try
            {
                var booking = DtrhRunWire.Book(o, hostElapsed);
                // WPF DtrhHostService.cs:622 (Sparkles B1): a descent that reached its own ending claims a medal
                // against this run's XP ceiling. A left descent pays nothing.
                if (!((bool?)o["abandoned"] ?? false))
                    DeliverSparkles(ConditioningControlPanel.Services.Sparkles.Claims.SparklesGameEnd.Claim(SparklesHead.Service, "dtrh", "solo",
                        ConditioningControlPanel.Services.Sparkles.Claims.SparklesResult.ForMedal(ConditioningControlPanel.Services.Sparkles.Claims.SparklesGameEnd.RatioMedal(booking.Score, 250.0 * (booking.DurationSec / 60.0) * booking.DiffMult)),
                        TimeSpan.FromSeconds(booking.DurationSec), new JObject { ["difficulty"] = booking.Difficulty }));
                double skillMult = global::ConditioningControlPanel.Models.SkillTreeRules.GetTotalXpMultiplier(CoreSettings.Current, DateTime.Now.Hour, 0.0);
                double finalXp = booking.BaseXp * skillMult;
                long previousBest = ChaosMeta.State.BestScore;
                int sparksEarned = DtrhBankSparks(booking.RewardInput(o), booking.Payout.CountsAsRun);
                try { CoreProgression.AddXP(booking.BaseXp, "Chaos"); }   // WPF AddXP(baseXp, XPSource.Chaos)
                catch (Exception ex) { Log.Debug("DtrhHost payout AddXP: {E}", ex.Message); }
                if (!fromTeardown)
                {
                    try { DtrhRunCompletedBark((int)finalXp, booking.Difficulty); }
                    catch (Exception ex) { Log.Debug("DtrhHost completion bark: {E}", ex.Message); }
                    try { ChaosCrashSentinel.Clear(); }
                    catch (Exception ex) { Log.Debug("DtrhHost sentinel: {E}", ex.Message); }
                }
                // WPF DtrhHostService.cs:648-656: include run bubbles in achievements and quests.
                try
                {
                    int bubbles = (int?)o["sessionStats"]?["bubblesPopped"] ?? 0;
                    if (bubbles > 0) DtrhCreditBubbles(this, bubbles);
                }
                catch (Exception ex) { Log.Debug("DtrhHost bubble credit: {E}", ex.Message); }
                // WPF DtrhHostService.cs:776-792: session telemetry is local and best effort.
                try
                {
                    var stats = o["sessionStats"] is JObject snapshot ? (JObject)snapshot.DeepClone() : new JObject();
                    stats["videoWatchSec"] = metrics.VideoWatchSec;
                    stats["videosShown"] = metrics.VideosShown;
                    stats["videosSkipped"] = metrics.VideosSkipped;
                    stats["voicelinesHeard"] = metrics.VoicelinesHeard;
                    stats["voiceoverSec"] = metrics.VoiceoverSec;
                    stats["subliminalsHeard"] = metrics.SubliminalsHeard;
                    stats["sparksEarned"] = sparksEarned;
                    stats["xpEarned"] = finalXp;
                    DtrhSessionStatsStore.Record(stats, booking.Difficulty);
                }
                catch (Exception ex) { Log.Debug("DtrhHost session metrics: {E}", ex.Message); }
                try { RevealService.Sync("run_end"); } catch (Exception ex) { Log.Debug("DtrhHost: reveal sync: {E}", ex.Message); }
                _dtrhMeta?.Rebroadcast();
                ChaosRank? rankUp = null;
                var nowRank = ChaosRanks.For(ChaosMeta.State.RunsCompleted);
                if ((int)nowRank > ChaosMeta.State.LastRankSeen) rankUp = nowRank;
                bool dailyGift = !CoreEntitlement.HasPremium && CoreEntitlement.IsFreeToday(DtrhId);
                Post(new
                {
                    type = "payout-result", baseXp = booking.BaseXp, skillMult, finalXp, sparksEarned, previousBest,
                    rankUp = rankUp?.ToString(), dryRun = false,
                    plan = dailyGift ? "basic" : null, daily_gift = dailyGift,
                });
                Log.Information("DtrhHost: web run complete: base {Base:0} x skill {Mult:0.0} = {Final:0} XP, {Sparks} sparks{T}",
                    booking.BaseXp, skillMult, finalXp, sparksEarned, fromTeardown ? " (banked on close)" : "");
            }
            catch (Exception ex) { Log.Warning("DtrhHost.OnRunEnded: {E}", ex.Message); }
        }

        private Windows.MainShellWindow? _dtrhTuckedPanel;

        /// <summary>WPF DtrhHostService.cs:959-981 StartHeartbeatWatch: the page beats only after ready, every ~2 s.</summary>
        private void StartDtrh()
        {
            // WPF DtrhHostService.cs:146-153: the ring notes the open, EMI hears it, the audio-web pack is asked for.
            try { RaceNoteUsage(DtrhId); } catch (Exception ex) { Log.Debug("DtrhHost: usage: {E}", ex.Message); }
            try { Windows.EmiDesk.EmiTargets.Moment("dtrhOpened", null); } catch (Exception ex) { Log.Debug("DtrhHost: emi: {E}", ex.Message); }
            _dtrhOpenedUtc = DtrhUtcNow();
            try { RaceRequestPack("audio-web"); } catch (Exception ex) { Log.Debug("DtrhHost: audio pack: {E}", ex.Message); }
            // WPF :224-226: a covering mandatory video owns the toy; the director wakes for this open.
            _dtrhVideo = CoreEngine.Video;
            if (_dtrhVideo != null)
            {
                _dtrhVideo.VideoStarted += OnDtrhVideoStarted;
                _dtrhVideo.VideoEnded += OnDtrhVideoEnded;
                _dtrhVideo.VideoSequenceAborted += OnDtrhVideoEnded;
            }
            CoreProgression.VideoWatchInfoCredited += OnDtrhVideoWatchCredited;
            try { ConditioningControlPanel.Services.Haptics.DtrhHapticDirector.OnLaunch(false); }
            catch (Exception ex) { Log.Debug("DtrhHost haptics: {E}", ex.Message); }
            _dtrhLastHeartbeatUtc = DtrhUtcNow();
            _dtrhHeartbeatWatch = new DispatcherTimer { Interval = TimeSpan.FromSeconds(DtrhHeartbeatRule.PollSeconds) };
            _dtrhHeartbeatWatch.Tick += (_, _) => CheckDtrhHeartbeat(DtrhUtcNow());
            _dtrhHeartbeatWatch.Start();
            try
            {
                if (Windows.MainShellWindow.Current is { } panel)
                {
                    panel.MinimizeToTrayForChaos();
                    _dtrhTuckedPanel = panel;
                    ActivateGamePage();
                }
            }
            catch (Exception ex) { Log.Debug("DtrhHost: minimize main window failed: {E}", ex.Message); }
        }

        // WPF OnVideoWatchCredited (:971-976): watched seconds count only while a run is live.
        private void OnDtrhVideoWatchCredited(double watchedSec, double durationSec)
        {
            if (!double.IsFinite(watchedSec) || watchedSec <= 0) return;
            bool skipped = double.IsFinite(durationSec) && durationSec > 0 && watchedSec / durationSec < 0.90;
            lock (Open)
            {
                if (!_dtrhRunActive) return;
                _dtrhRunMetrics.VideoWatchSec += watchedSec;
                if (skipped) _dtrhRunMetrics.VideosSkipped++;
            }
        }

        // WPF NoteVoicelineHeard (:991-997), called when a bark voiceline starts playing.
        internal static void NoteDtrhVoicelineHeard(TimeSpan duration)
        {
            lock (Open)
            {
                if (Open.FirstOrDefault(w => w.IsDtrh && w._dtrhRunActive) is not { } window) return;
                window._dtrhRunMetrics.VoicelinesHeard++;
                window._dtrhRunMetrics.VoiceoverSec += Math.Max(0, duration.TotalSeconds);
            }
        }

        // WPF OnVideoStarted (:959-961): count the video, then the haptics and the page.
        private void OnDtrhVideoStarted()
        {
            lock (Open)
                if (_dtrhRunActive) _dtrhRunMetrics.VideosShown++;
            DtrhVideoCovering(true);
            PostDtrhVideoState(true);
        }

        private void OnDtrhVideoEnded()
        {
            if (_dtrhVideo?.AttentionReplayPending == true) return;
            DtrhVideoCovering(false);
            PostDtrhVideoState(false);
        }

        private static void DtrhVideoCovering(bool on)
        {
            try { ConditioningControlPanel.Services.Haptics.DtrhHapticDirector.OnVideoCovering(on); }
            catch (Exception ex) { Log.Debug("DtrhHost haptics: {E}", ex.Message); }
        }

        /// <summary>One production timer tick; tests step the same clock without sleeping.</summary>
        internal string CheckDtrhHeartbeat(DateTime nowUtc)
        {
            if (_closing || _dtrhExiting || !IsReady) return "idle";
            if (_dtrhRecoveryQueued) return "recovering";
            if (!DtrhHeartbeatRule.ShouldRecover(IsReady, _dtrhExiting, _dtrhRunActive, nowUtc - _dtrhLastHeartbeatUtc))
                return "ok";
            return RecoverDtrh("heartbeat-silent");
        }

        // WPF DtrhHostService.cs:990-1013: browser failure also recovers before page ready.
        private string RecoverDtrh(string reason)
        {
            if (_closing || _dtrhExiting) return "idle";
            if (_dtrhRecoveryQueued) return "recovering";
            _dtrhRecoveryQueued = true;
            int panicEpoch = _dtrhPanicEpoch;
            // WPF DtrhHostService.cs:997-1013 Recover dispatches before disposing. A panic/close queued ahead of this wins.
            Dispatcher.UIThread.Post(() =>
            {
                if (_closing || _dtrhExiting || panicEpoch != _dtrhPanicEpoch) return;
                bool retry = !DtrhRelaunchedOnce;
                if (retry) DtrhRelaunchedOnce = true;
                Log.Warning("DtrhHost: recovery ({Reason}) - {Action}", reason, retry ? "relaunching once" : "giving up");
                Close(); // stops the timer and banks the last snapshot
                if (retry && panicEpoch == _dtrhPanicEpoch)
                {
                    try { Launch(DtrhId); }
                    catch (Exception ex) { Log.Warning(ex, "DtrhHost: recovery launch failed; giving up"); }
                }
            });
            return "recovering";
        }

        /// <summary>WPF DisposeAll (:1002): the window died with a descent still falling (frame X, Alt+F4, panic),
        /// so bank the last snapshot as an abandoned booking rather than dropping the run.</summary>
        private void DisposeDtrh()
        {
            if (!IsDtrh) return;
            _dtrhExitWatchdog?.Dispose();
            _dtrhExitWatchdog = null;
            _dtrhHeartbeatWatch?.Stop();
            _dtrhHeartbeatWatch = null;
            DtrhRemoteMedia.CopiesReady -= OnDtrhCopiesReady;
            CoreProgression.VideoWatchInfoCredited -= OnDtrhVideoWatchCredited;
            if (_dtrhVideo != null)
            {
                _dtrhVideo.VideoStarted -= OnDtrhVideoStarted;
                _dtrhVideo.VideoEnded -= OnDtrhVideoEnded;
                _dtrhVideo.VideoSequenceAborted -= OnDtrhVideoEnded;
                _dtrhVideo = null;
            }
            if (DtrhRunCloseRule.ShouldBookOnClose(_dtrhRunActive, _dtrhLastProgress != null))
            {
                Log.Information("DtrhHost: the window closed mid-run - banking the last run snapshot");
                var snapshot = _dtrhLastProgress!;
                snapshot["abandoned"] = true;
                OnDtrhRunEnded(snapshot, fromTeardown: true);
            }
            _dtrhMeta?.FlushSave();
            _dtrhMeta = null;
            lock (Open) _dtrhRunActive = false;
            _dtrhExiting = false;
            // WPF :1071: never leave the toy running after the window dies (panic, watchdog, recovery alike).
            try { ConditioningControlPanel.Services.Haptics.DtrhHapticDirector.OnClosed(); }
            catch (Exception ex) { Log.Debug("DtrhHost haptics: {E}", ex.Message); }
            // WPF :1073: a freeze still held at close lets the video and the spoken line go again.
            if (_dtrhWorldFrozen)
            {
                _dtrhWorldFrozen = false;
                try { DtrhFreezeMedia(false); } catch (Exception ex) { Log.Debug("DtrhHost.ApplyWorldFreeze: {E}", ex.Message); }
            }
            // WPF :1166-1171 (#1103): released whatever the page last said, or every later video stays silent.
            try { Overlays.MandatoryVideoOverlay.Instance.SetExternalMute(false); }
            catch (Exception ex) { Log.Debug("DtrhHost: mute release: {E}", ex.Message); }
            // WPF DtrhHostService.cs:1041-1046: dtrhClosed {minutes}, once per open.
            if (_dtrhOpenedUtc is DateTime opened)
            {
                _dtrhOpenedUtc = null;
                int minutes = Math.Max(0, (int)(DtrhUtcNow() - opened).TotalMinutes);
                try { Windows.EmiDesk.EmiTargets.Moment("dtrhClosed", new { minutes }); } catch (Exception ex) { Log.Debug("DtrhHost: emi: {E}", ex.Message); }
            }
            var panel = _dtrhTuckedPanel;
            _dtrhTuckedPanel = null;
            try { panel?.ShowFromTray(); } catch (Exception ex) { Log.Debug("DtrhHost: restore main window failed: {E}", ex.Message); }
            Log.Information("DtrhHostService: closed");
        }
    }
}
