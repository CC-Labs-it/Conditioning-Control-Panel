// Racing Thoughts on the shared GameWindow: WPF Services/Chaos/CaucusHostService.cs (7.1.5), the host half
// that needs nothing this head lacks. Launch's door (:132 RacingAccess.CanLaunch), boot (:255 init +
// manifest), run-started / run-ended with the one-payout latch (:336, :431), the ping-then-close heartbeat
// watchdog (:595) and the teardown funnel (:686). Shell frames the race shares (boot-error, exit's 1200 ms
// watchdog, exit-done) stay in GameWindow.HandleMessage, and panic closes it with every other game.
// Remaining gaps are tracked in docs/avalonia-parity.html (game-race).
using System;
using System.Linq;
using Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Prizes;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Chaos;
using ConditioningControlPanel.Services.Friends;
using ConditioningControlPanel.Services.Race;
using Avalonia.Threading;
using Newtonsoft.Json.Linq;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Games
{
    internal sealed partial class GameWindow
    {
        /// <summary>WPF CaucusHostService.Launch (:132): no racing purchase, no race.</summary>
        internal static bool RaceGate()
        {
            if (RacingAccess.CanLaunch) return true;
            Log.Information("RaceHost: launch refused, no racing purchase");
            return false;
        }

        internal static Action<string> RaceRequestPack = id => { _ = App.ReleaseContent?.RequestPackAsync(id); };
        internal static Action<string> RaceNoteUsage = id => ConditioningControlPanel.Services.EmiDesk.EmiState.NoteUsage(id);

        /// <summary>Spark banking (WPF DtrhMetaBridge.AwardRun, real state: ChaosMeta.AwardRunRewards); tests swap it.</summary>
        internal static Func<ChaosMeta.ChaosRunRewardInput, int> RaceBankSparks = input => ChaosMeta.AwardRunRewards(input);

        private bool IsRace => string.Equals(Spec.Id, "raceclassic", StringComparison.OrdinalIgnoreCase);
        private readonly RaceRunLifecycle _raceRun = new();
        private DispatcherTimer? _raceHeartbeatWatch;
        private IDisposable? _raceExitWatchdog;
        private DateTime _raceLastHeartbeatUtc;
        private int[] _raceOwnedTracks = Array.Empty<int>();
        private bool _racePinged, _raceExiting, _raceStarted, _raceDisposed, _racePanicked;

        /// <summary>The host cue player (WPF ChaosSfx.Play); tests swap it.</summary>
        internal Action<string, float> RacePlaySfx = (name, scale) => Chaos.ChaosOverlayWindow.ChaosSfx.Play(name, scale);

        private WindowState _raceWindowedState = WindowState.Normal;
        private MandatoryVideoScheduler? _raceVideo;   // the publisher hooked at open (WPF HookVideoEvents :217)

        internal bool RaceRunActive => _raceRun.IsActive;
        /// <summary>The watchdog clock (P08); tests step it.</summary>
        internal static Func<DateTime> RaceUtcNow = () => DateTime.UtcNow;
        internal bool RaceWatchRunning => _raceHeartbeatWatch?.IsEnabled == true;
        internal bool RaceExitWatchdogArmed => _raceExitWatchdog != null;

        /// <summary>WPF Launch after the gate: fresh run state, heartbeat watch, presence. On Opened.</summary>
        private void StartRace()
        {
            if (_raceStarted) return;
            _raceStarted = true;
            QueueRaceFocus();
            try { RaceNoteUsage("race"); } catch (Exception ex) { Log.Debug("RaceHost: usage: {E}", ex.Message); }
            try { RaceRequestPack("audio-web"); } catch (Exception ex) { Log.Debug("RaceHost: audio pack: {E}", ex.Message); }
            _raceOwnedTracks = RacingAccess.OwnedTracks;
            PrizeGrants.GrantsChanged += OnRaceGrantsChanged;
            _raceRun.Reset();
            _raceExiting = _racePinged = false;
            _raceLastHeartbeatUtc = RaceUtcNow();
            _raceHeartbeatWatch = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            _raceHeartbeatWatch.Tick += (_, _) => CheckRaceHeartbeat(RaceUtcNow());
            _raceHeartbeatWatch.Start();
            // WPF CaucusHostService.cs:217,556-593: a mandatory video covering the page pauses the kart.
            _raceVideo = CoreEngine.Video;
            if (_raceVideo != null) { _raceVideo.VideoStarted += OnRaceVideoStarted; _raceVideo.VideoEnded += OnRaceVideoEnded; }
            try { Platform.FriendsHead.Service?.EnterActivity(PresenceActivity.Race); }   // WPF :223
            catch (Exception ex) { Log.Debug("RaceHost: presence enter: {E}", ex.Message); }
            Log.Information("CaucusHostService: launched");
        }

        // WPF Services/Chaos/CaucusHostService.cs:1108: additions update the menu; any loss closes
        // the host, even when another owned track would still allow launch.
        private void OnRaceGrantsChanged()
        {
            if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(OnRaceGrantsChanged); return; }
            if (_raceDisposed || _closing) return;
            var owned = RacingAccess.OwnedTracks;
            if (!RacingAccess.CanLaunch || _raceOwnedTracks.Except(owned).Any()) { Close(); return; }
            if (_raceOwnedTracks.SequenceEqual(owned)) return;
            _raceOwnedTracks = owned;
            Post(new { type = "race-ownership", tracks = owned });
        }

        /// <summary>WPF OnPageMessage (:317). True = claimed; false falls through to the shell frames.</summary>
        private bool HandleRace(JObject o)
        {
            var type = (string?)o["type"];
            if (HandleRaceTrack(type, o)) return true;
            switch (type)
            {
                case "ready":
                    IsReady = true;
                    OnRacePageReady();
                    return true;
                case "heartbeat":
                case "pong":
                    _raceLastHeartbeatUtc = RaceUtcNow();
                    _racePinged = false;
                    return true;
                case "fullscreen-set":
                    RaceQueue(() =>
                    {
                        bool on = (bool?)o["on"] == true;
                        if (on && WindowState != WindowState.FullScreen)
                        {
                            _raceWindowedState = WindowState;
                            WindowState = WindowState.FullScreen;
                        }
                        else if (!on && WindowState == WindowState.FullScreen)
                            WindowState = _raceWindowedState;
                        Post(new { type = "fullscreen", on = WindowState == global::Avalonia.Controls.WindowState.FullScreen });
                        Web.FocusPage();   // WPF SetFullscreen re-activates the window, and its WebView2 keeps the keyboard
                    });
                    return true;
                case "sfx":
                {
                    // WPF CaucusHostService.cs:326-332: ChaosSfx.Play(name, scale) = Resources/sounds/chaos/{name}.mp3,
                    // a mod's file first, at master x scale. Stricter than WPF: nothing new sounds once panic was pressed.
                    if (_closing || _racePanicked) return true;
                    var name = (string?)o["name"];
                    if (!string.IsNullOrEmpty(name)) RacePlaySfx(name, (float?)o["scale"] ?? 0.6f);
                    return true;
                }
                case "fire-payload":
                    FirePayload(o);   // WPF CaucusHostService.cs:333
                    return true;
                case "report-bug":
                    RaceQueue(() => { _ = new BugReportWindow().ShowDialogSafe(this); });   // WPF :347,529
                    return true;
                case "run-started":
                    if (_raceRun.TryStart())
                    {
                        SeasonFeatureTracking.Track(CoreSettings.Current, ConditioningControlPanel.Models.SeasonFeatureKeys.Race, ev => App.FeatureDayLog?.Note(ev), DateTime.UtcNow);
                        Log.Information("RaceHost: run started (seed={Seed})", (string?)o["seed"]);
                    }
                    return true;
                case "run-ended":
                    OnRaceRunEnded(o);
                    return true;
                case "cloud-open":
                    RaceOpenCloud((string?)o["url"], (bool?)o["front"] != true);
                    return true;
                case "cloud-start":
                    RaceQueue(() => { RaceGetCloud().RequestStart(); ActivateAndFocusWeb(this, Web); });   // WPF CaucusHostService.cs:1176
                    return true;
                case "exit":
                    RaceStopTrack();   // WPF CaucusHostService.cs:383
                    _raceExiting = true;
                    ArmRaceExitWatchdog();
                    return true;
                default:
                    return false;
            }
        }

        // WPF CaucusHostService.CloseActive: a ready page gets time to settle its run.
        private void CloseRaceForPanic()
        {
            _racePanicked = true;   // the page's settling run sends no more host cues to the speakers
            StopPayload();
            try
            {
                DisposeRaceCloud();
                RaceStopTrack();
                if (IsReady && !_raceExiting && !_closing)
                {
                    _raceExiting = true;
                    Post(new { type = "exit-request" });
                    ArmRaceExitWatchdog();
                }
                else if (!_closing) Close();
            }
            catch (Exception ex)
            {
                Log.Debug("RaceHost: exit-request failed: {E}", ex.Message);
                if (!_closing) Close();
            }
        }

        private void ArmRaceExitWatchdog()
        {
            _raceExitWatchdog?.Dispose();
            if (_closing) { _raceExitWatchdog = null; return; }
            _raceExitWatchdog = DispatcherTimer.RunOnce(Close, TimeSpan.FromMilliseconds(1200));
        }

        /// <summary>WPF OnPageReady (:255): init with the race's settings block, then the manifest.</summary>
        private void OnRacePageReady()
        {
            _raceLastHeartbeatUtc = RaceUtcNow();
            _racePinged = false;
            QueueRaceFocus();
            Post(RaceInitMessage());
            try
            {
                // Root-relative like DtRH (WebAssetServer.AssetPath): hostMedia.js treats http://127.0.0.1 as remote, never drawn by WebGL.
                var m = (_library ??= new(() => _server == null ? new() : GameMediaManifest.BuildLocal(ConditioningControlPanel.Avalonia.Platform.WebAssetServer.AssetPath))).Value;
                // Copy the shared local snapshot before the race-only creator mod merge.
                var raceMedia = new GameMediaManifest.Manifest { Skipped = m.Skipped, Truncated = m.Truncated };
                raceMedia.Images.AddRange(m.Images);
                raceMedia.Videos.AddRange(m.Videos);
                var modRoot = GameMediaManifest.RaceModRoot();
                if (_server != null) _server.RaceModRoot = modRoot;
                GameMediaManifest.MergeRaceModMedia(raceMedia, modRoot, rel => "/ccp.mod/" + string.Join('/', rel.Split('/').Select(Uri.EscapeDataString)));
                Post(GameMediaManifest.Frame(raceMedia));
                var favorites = DtrhAssetStatsStore.TopAssets(12);
                if (favorites.Count > 0) Post(new { type = "favorites", names = favorites });
                PostRaceLoomList();
                DtrhLoomStore.Changed -= OnRaceLoomChanged;
                DtrhLoomStore.Changed += OnRaceLoomChanged;
            }
            catch (Exception ex) { Log.Warning("CaucusHostService.OnPageReady: {E}", ex.Message); }
        }

        internal object RaceInitMessage() => new
        {
            type = "init",
            protocol = 1,
            settings = new
            {
                masterVolume = RaceSafe(() => CoreSettings.Current.MasterVolume, 100),
                // Reduced and Off both read as reduced motion: the page has no third state. Gentle Visuals
                // also reads as reduced, as WPF's resolved level did (B30); the Windows flag stays out (#980).
                reducedMotion = RaceSafe(() => ConditioningControlPanel.Services.Chaos.HostedPageMotion.Reduced(
                    CoreSettings.Current.MotionLevel, CoreSettings.Current.GentleVisuals), false),
                // No hostSfx key, as WPF: the page counts as hosted (race/audio.js:198) and sends its
                // eleven host cues as `sfx` frames, played by the sfx arm from Resources/sounds/chaos.
                cloud = true,
                racingTracks = RacingAccess.OwnedTracks,
                returnToCasino = false,   // no Back Room cabinet on this head
            },
            modId = RaceSafe(() => CoreMods.ActiveModId, "builtin-sissyhypno"),
            modContent = RaceSafe(DtrhModContent, (object?)null),   // WPF CaucusHostService.cs:285: null = shipped assets
        };

        private static T RaceSafe<T>(Func<T> read, T fallback)
        {
            try { return read(); } catch { return fallback; }
        }

        /// <summary>WPF OnRunEnded (:431): the descent's formula with the score divided by 5, under the
        /// same 250 XP a minute ceiling.</summary>
        internal static (int BaseXp, int FinalXp) RacePayout(double score, double durationSec, double skillMult)
        {
            score = Math.Max(0, score);
            durationSec = Math.Max(1, durationSec);
            int baseXp = (int)Math.Min(score / 5.0, 250.0 * (durationSec / 60.0));
            return (baseXp, (int)Math.Round(baseXp * skillMult));
        }

        /// <summary>run-ended -> XP + Sparks, answered with payout-result. One payout per run.</summary>
        private void OnRaceRunEnded(JObject o)
        {
            if (!_raceRun.TryEnd()) return;
            RaceStopTrack();   // WPF CaucusHostService.cs:435
            try
            {
                double score = Math.Max(0, (double?)o["score"] ?? 0);
                double durationSec = Math.Max(1, (double?)o["durationSec"] ?? 60);
                double skillMult = ChaosRunState.SkillMultProvider?.Invoke() ?? 1.0;
                var pay = RacePayout(score, durationSec, skillMult);
                // WPF CaucusHostService.cs:447 (Sparkles B1): the race runs against the track, so it claims a medal
                // against its own XP ceiling (the same scale as baseXp).
                DeliverSparkles(ConditioningControlPanel.Services.Sparkles.Claims.SparklesGameEnd.Claim(Platform.SparklesHead.Service, "caucus", "solo",
                    ConditioningControlPanel.Services.Sparkles.Claims.SparklesResult.ForMedal(ConditioningControlPanel.Services.Sparkles.Claims.SparklesGameEnd.RatioMedal(score / 5.0, 250.0 * (durationSec / 60.0))),
                    TimeSpan.FromSeconds(durationSec)));
                long previousBest = ChaosMeta.State.BestScore;
                int sparksEarned = RaceBankSparks(new ChaosMeta.ChaosRunRewardInput(
                    RunDurationSec: durationSec, DifficultyMult: 1.0, SparkGainMult: 1.0, Score: score / 5.0,
                    TrickleDrops: 0, DripFeedMaxed: false, BestCombo: (int?)o["bestCombo"] ?? 0,
                    Defused: (int?)o["effects"] ?? 0, ElapsedSec: durationSec));
                try { CoreProgression.AddXP(pay.BaseXp, "Chaos"); }
                catch (Exception ex) { Log.Debug("RaceHost payout AddXP: {E}", ex.Message); }
                try { CreditRaceBubbles((int?)o["popped"] ?? 0); }
                catch (Exception ex) { Log.Debug("RaceHost bubble credit: {E}", ex.Message); }
                Post(new
                {
                    type = "payout-result", baseXp = pay.BaseXp, skillMult, finalXp = pay.FinalXp,
                    sparksEarned, previousBest, dryRun = false,
                });
                Log.Information("RaceHost: run complete: score {Score:0} over {Dur:0}s -> {Base} XP, {Sparks} sparks",
                    score, durationSec, pay.BaseXp, sparksEarned);
            }
            catch (Exception ex) { Log.Warning("RaceHost.OnRunEnded: {E}", ex.Message); }
        }

        internal Windows.AchievementPopup? RaceMilestonePopup { get; private set; }

        // Instance seams exercise constructor and display failures without leaking process state.
        internal Func<int, Windows.AchievementPopup> RaceCreateMilestonePopup = boundary =>
            new Windows.AchievementPopup(Loc.GetF("achievement_bubble_milestone_name", boundary),
                    Loc.Get("achievement_bubble_milestone_flavor"), "bubble_pop.png",
                    headerText: Loc.Get("achievement_bubble_milestone_header"));
        internal Action<Windows.AchievementPopup> RaceShowMilestonePopup = popup => popup.Show();

        private void CreditRaceBubbles(int count)
        {
            if (count <= 0 || App.Achievements is not { } achievements) return;
            int milestones = achievements.TrackBubblesPopped(count);
            if (milestones > 0)
            {
                var settings = CoreSettings.Current;
                int previous = settings.SkillPoints;
                global::ConditioningControlPanel.Services.Prizes.SparklesLedger.Write(settings, settings.SkillPoints + milestones, global::ConditioningControlPanel.Services.Prizes.SparkleSource.BubbleMilestone);   // WPF AchievementService.cs:450
                CoreSettings.Save();
                SparklePointRewards.PublishCredit(previous, settings.SkillPoints, SparklePointSource.BubbleMilestone);
                // WPF AchievementService.cs:468 isolates notification failures from quest credit.
                try
                {
                    RaceMilestonePopup?.Close();
                    int boundary = achievements.Progress.TotalBubblesPopped / 100 * 100;
                    RaceMilestonePopup = RaceCreateMilestonePopup(boundary);
                    RaceMilestonePopup.FindControl<IconGlyph>("TxtHeaderIcon")!.Kind = IconKind.Sparkle;
                    RaceShowMilestonePopup(RaceMilestonePopup);
                }
                catch (Exception ex) { Log.Warning("RaceHost bubble milestone popup: {E}", ex.Message); }
            }
            App.Quests?.TrackBubblesPopped(count);
        }

        // WPF CaucusHostService.cs:131,219,263: give steering to the page after launch and ready.
        private void QueueRaceFocus() => Dispatcher.UIThread.Post(() =>
        {
            if (_raceDisposed || _closing || _raceExiting) return;
            try { Web.FocusPage(); }
            catch (Exception ex) { Log.Debug("RaceHost: focus: {E}", ex.Message); }
        }, DispatcherPriority.Loaded);

        // WPF OnVideoStarted / OnVideoEnded / PostPause (CaucusHostService.cs:579-593): the page pauses under a
        // covering video and resumes when it ends; the video window had focus, so the keyboard comes back.
        private void OnRaceVideoStarted() => RaceQueue(() => Post(new { type = "pause", on = true }));

        private void OnRaceVideoEnded() => RaceQueue(() =>
        {
            Post(new { type = "pause", on = false });
            ActivateAndFocusWeb(this, Web);
        });

        private void RaceQueue(Action action) => Dispatcher.UIThread.Post(() =>
        {
            if (_raceDisposed || _closing || _raceExiting) return;
            try { action(); }
            catch (Exception ex) { Log.Debug("RaceHost: queued action: {E}", ex.Message); }
        });

        private void OnRaceLoomChanged() => RaceQueue(PostRaceLoomList);

        private void PostRaceLoomList() => Post(new
        {
            type = "loom-list",
            spirals = DtrhLoomStore.List().Select(s => new
            {
                slug = s.Slug, url = "/__spirals__/loom_" + s.Slug + ".gif",
                @params = ParseRaceLoomParams(s.ParamsJson),
            }),
        });

        private static JObject? ParseRaceLoomParams(string? json)
        {
            try { return string.IsNullOrWhiteSpace(json) ? null : JObject.Parse(json); }
            catch { return null; }
        }

        /// <summary>One WPF StartHeartbeatWatch tick (:600). Guarded on IsReady: a loading page cannot
        /// trip it. 10 s mid-run, 20 s on the menu; silent past that gets one ping, then the close.</summary>
        internal string CheckRaceHeartbeat(DateTime nowUtc)
        {
            if (!IsReady || _raceExiting || _closing) return "idle";
            double limit = _raceRun.IsActive ? 10 : 20;
            if ((nowUtc - _raceLastHeartbeatUtc).TotalSeconds <= limit) return "ok";
            if (!_racePinged)
            {
                _racePinged = true;
                Post(new { type = "ping" });
                return "pinged";
            }
            Log.Warning("RaceHost: page heartbeat silent >{Limit}s and no pong - closing", limit);
            Close();
            return "closed";
        }

        /// <summary>WPF DisposeAll (:686): the one funnel every exit reaches (Closed). Idempotent.</summary>
        private void DisposeRace()
        {
            _raceExitWatchdog?.Dispose();
            _raceExitWatchdog = null;
            DisposeRaceCloud();
            DtrhLoomStore.Changed -= OnRaceLoomChanged;
            if (_raceVideo != null) { _raceVideo.VideoStarted -= OnRaceVideoStarted; _raceVideo.VideoEnded -= OnRaceVideoEnded; _raceVideo = null; }   // WPF :705
            RaceMilestonePopup?.Close();
            if (!_raceStarted || _raceDisposed) return;
            _raceDisposed = true;
            PrizeGrants.GrantsChanged -= OnRaceGrantsChanged;
            try { _raceHeartbeatWatch?.Stop(); } catch { }
            _raceHeartbeatWatch = null;
            try { DisposeRaceTracks(); }
            catch (Exception ex) { Log.Debug("RaceHost: track teardown: {E}", ex.Message); }
            _raceRun.Reset();
            Log.Information("CaucusHostService: closed");
            try { Platform.FriendsHead.Service?.LeaveActivity(PresenceActivity.Race); }   // WPF :722
            catch (Exception ex) { Log.Debug("RaceHost: presence leave: {E}", ex.Message); }
        }
    }
}
