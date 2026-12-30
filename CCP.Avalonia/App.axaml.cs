using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input.Platform;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;

namespace ConditioningControlPanel.Avalonia
{
    public partial class App : Application
    {
        internal static Action? PostCodeInputsChanged;

        private static bool _shutdownAfterGazePending;
        private static bool _shutdownAfterGazeReady;

        // The pending teardown retains its player, media and sink if native Stop wedges.
        internal static Task ShutdownAfterGazeCleanupAsync(Action shutdown) =>
            ShutdownAfterGazeCleanupAsync(StopHapticsBeforeGazeWait,
                Views.Lab.GazeMinigame.GazeMinigameWindow.PrepareForShutdownAsync, shutdown,
                TimeSpan.FromMilliseconds(500));

        internal static async Task ShutdownAfterGazeCleanupAsync(Action safety, Func<Task> prepare, Action shutdown, TimeSpan budget)
        {
            safety();
            var cleanup = prepare();
            await Task.WhenAny(cleanup, Task.Delay(budget));
            shutdown();
        }

        /// <summary>The holiday, promo and announcement cards are windows of their own. Left open when the panel closes for
        /// good (no tray to hide in), one would keep the app running with nothing else on screen.</summary>
        internal static void CloseCardsWithShell()
        {
            try { Platform.StartupLadder.CancelDeferred(); Views.Windows.AnnouncementPopup.CloseForPanic(); Views.Windows.PromoCardWindow.CloseForPanic(); }
            catch (Exception ex) { Serilog.Log.Warning(ex, "Open cards did not close with the panel"); }
        }

        internal static void StopHapticsBeforeGazeWait()
        {
            try { CoreHaptics.Service?.PanicStop(); }
            catch (Exception ex) { Serilog.Log.Warning(ex, "Haptics early stop failed"); }
        }

        internal static void StopHapticsForExit()
        {
            try { CoreHaptics.Service?.ShutdownStop(); }
            catch (Exception ex) { Serilog.Log.Warning(ex, "Haptics shutdown stop failed"); }
        }

        internal static async void RequestDesktopShutdown(IClassicDesktopStyleApplicationLifetime desktop, int exitCode = 0)
        {
            if (_shutdownAfterGazePending) return;
            _shutdownAfterGazePending = true;
            try { await ShutdownAfterGazeCleanupAsync(() => { _shutdownAfterGazeReady = true; desktop.Shutdown(exitCode); }); }
            catch (Exception ex) { Serilog.Log.Error(ex, "Desktop shutdown failed"); }
            finally { _shutdownAfterGazeReady = false; _shutdownAfterGazePending = false; }
        }

        // Shared by daily rotation and provider tier changes, as in WPF MainWindow.xaml.cs:465.
        internal static Action WireDailyRepaints(DailyFreeService dailyFree, Views.Windows.MainShellWindow shell)
        {
            void RepaintVeils() => Dispatcher.UIThread.Post(() =>
            {
                shell.SettingsPage?.RefreshMysteryFace();
                shell.RefreshEntitlementVeils(persist: true);
                shell.RefreshExclusivesTab();
                shell.RefreshNavPremiumTags();
                // The profile bubble repaints from the shell's own tier and grace handlers (MainShellWindow.Patreon.cs);
                // WPF's daily rotation never touches it (MainWindow.xaml.cs:502), #4130.
            });
            dailyFree.TodayChanged += RepaintVeils;
            return RepaintVeils;
        }

        /// <summary>The settings service, or null on the headless render path.</summary>
        public static SettingsService? Settings { get; private set; }

        /// <summary>The daily-free service (WPF App.DailyFree), or null on the headless render path.</summary>
        internal static DailyFreeService? DailyFree { get; set; }

        /// <summary>The haunted-UI layer that rides a running lockdown (WPF App.Possession; Core director,
        /// this head's effects and attribution). Arms only when a lockdown starts with Possession on.</summary>
        public static global::ConditioningControlPanel.Services.Possession.PossessionDirector? Possession { get; internal set; }

        /// <summary>The playlist player, null until a service is installed.</summary>
        public static Services.AudioPlayer.IAudioPlaylistService? AudioPlaylist { get; private set; }

        /// <summary>
        /// WPF App.StopAudioPlaylist (App.xaml.cs:1324): stops the audio player with a playlist, from any
        /// thread (panic, Stop, exit). The playlist itself stays; nothing here writes a setting.
        /// </summary>
        public static void StopAudioPlaylist()
        {
            try
            {
                var playlist = AudioPlaylist;
                if (playlist is Platform.AudioPlaylistService service) service.StopEmergency();
                else if (playlist != null)
                {
                    if (global::Avalonia.Threading.Dispatcher.UIThread.CheckAccess()) playlist.Stop();
                    else global::Avalonia.Threading.Dispatcher.UIThread.Post(playlist.Stop);
                }
            }
            catch (Exception ex) { Serilog.Log.Debug("StopAudioPlaylist error: {Error}", ex.Message); }
        }

        /// <summary>WPF RadioService exit hook: stop and dispose the radio before LibVLC shuts down.</summary>
        internal static void StopRadioOnExit()
        {
            try { Platform.RadioService.ShutdownIfCreated(); }
            catch (Exception ex) { Serilog.Log.Debug("StopRadioOnExit error: {Error}", ex.Message); }
        }

        /// <summary>In-app corner toasts (WPF App.Notifications). Queues until the shell attaches it.</summary>
        public static Helpers.NotificationService Notifications { get; internal set; } = new();

        /// <summary>Shared preset events, as WPF App.xaml.cs:1254,3230.</summary>
        internal static KeywordTriggerPresetService KeywordPresets { get; } = new();

        /// <summary>Weekly free-tier pass for the Graded Intake (WPF App.IntakePass).</summary>
        public static IntakePassService IntakePass { get; } = new();
        internal static IntakePunchCardService? IntakePunchCard { get; set; }

        /// <summary>The VR remote (WPF App.Vr, Core ConditioningControlPanel.Services.Vr since lane zvr): sends what to open to
        /// the player's headset, runs the home bridge while signed in with Prime and a headset is paired. Null until startup.</summary>
        internal static ConditioningControlPanel.Services.Vr.VrService? Vr { get; private set; }

        /// <summary>HT-URL lookup + download (WPF App.CatalogueLookup). The shell registers the opener.</summary>
        internal static CatalogueLookup CatalogueLookup { get; set; } = new(
            () => Services.Deeper.DeeperLocalLibrary.DefaultFolder, CoreReleaseContent.AppVersion, OnUiThread);

        /// <summary>The list behind Library &gt; Catalogue. Settable for tests.</summary>
        internal static CatalogueBrowse CatalogueBrowse { get; set; } = new(CoreReleaseContent.AppVersion);

        /// <summary>The lookup resumes off the UI thread (ConfigureAwait(false)); its opener builds a window.</summary>
        internal static Task<bool> OnUiThread(Func<bool> open) => Dispatcher.UIThread.InvokeAsync(open).GetTask();

        /// <summary>The v2 observer (WPF App.Awareness, App.xaml.cs:3093). Null without one.</summary>
        internal static ConditioningControlPanel.Services.Awareness.AwarenessObserver? AwarenessObserverHost { get; private set; }

#if DEBUG
        /// <summary>WPF App.xaml.cs:2949-2955 (CCP_SHOP_PREVIEW=1): wire the local shop preview into the Core relay,
        /// WornLooks and SparklePointRewards. Off: leaves everything untouched.</summary>
        internal static EventHandler<SparklePointAward>? WireShopPreview(
            Func<bool>? enabled = null,
            Func<ConditioningControlPanel.Services.PrizeCounter.ShopPreviewBackend>? backend = null)
        {
            var isOn = enabled ?? (() => ConditioningControlPanel.Services.PrizeCounter.ShopPreviewBackend.Enabled);
            if (!isOn()) return null;
            ConditioningControlPanel.Services.PrizeCounter.ShopPreviewBackend.BundledSample = () =>
                typeof(App).Assembly.GetManifestResourceStream(ConditioningControlPanel.Services.PrizeCounter.ShopPreviewBackend.SampleResource);
            var get = backend ?? (() => ConditioningControlPanel.Services.PrizeCounter.ShopPreviewBackend.Shared);
            var sub = ConditioningControlPanel.Services.PrizeCounter.ShopPreviewBackend.WireBackend(get());
            ConditioningControlPanel.Services.PrizeCounter.PrizeCounterRelay.PreviewOn = isOn;
            ConditioningControlPanel.Services.PrizeCounter.PrizeCounterRelay.PreviewHandle = (op, body, idem) => get().Handle(op, body, idem);
            return sub;
        }
#endif

        /// <summary>WPF App.xaml.cs:3062-3099: one memory and one scorer shared by the observer and its arbiter.
        /// This head has no speaker or line source yet (WPF :3091-3094), so the arbiter stays silent, nothing
        /// leaves the machine and the legacy mouth is not muted (WPF AwarenessRouting.Attach is not called).</summary>
        internal static ConditioningControlPanel.Services.Awareness.AwarenessObserver CreateAwarenessObserver(
            ConditioningControlPanel.Services.Awareness.ActivityLedger ledger,
            ConditioningControlPanel.Services.Awareness.IForegroundProbe foreground,
            ConditioningControlPanel.Services.Awareness.IInputProbe input,
            ConditioningControlPanel.Services.Awareness.IMicrophoneProbe microphone)
        {
            var memory = new ConditioningControlPanel.Services.Awareness.StubCompanionMemory();
            var scorer = new ConditioningControlPanel.Services.Awareness.WorthinessScorer();
            // As WPF :3091-3099: a cancelled request falls back to a bark (ReactionArbiter.cs:161-163), decision 2026-12-09.
            var arbiter = new ConditioningControlPanel.Services.Awareness.ReactionArbiter(scorer: scorer, memory: memory);
            ConditioningControlPanel.Services.Awareness.AwarenessLive.Memory = memory;   // WPF :3103, the wipe forgets it
            return new ConditioningControlPanel.Services.Awareness.AwarenessObserver(ledger, scorer, arbiter, memory, null,
                foreground, input, microphone, null, new AwarenessAppStateProbe(), null);
        }

        /// <summary>WPF AppStateProbe (AwarenessProbes.cs:452) without the achievement ring and blocking surfaces.</summary>
        private sealed class AwarenessAppStateProbe : ConditioningControlPanel.Services.Awareness.IAppStateProbe
        {
            public ConditioningControlPanel.Services.Awareness.AppStateSample Read(DateTime at)
            {
                try
                {
                    var s = CoreSettings.Current;
                    return new(CoreSession.IsSessionRunning, s.PlayerLevel, s.CurrentStreak, null, false);
                }
                catch { return ConditioningControlPanel.Services.Awareness.AppStateSample.Empty; }
            }
        }

        /// <summary>Stricter than WPF: a panic stops the v2 poll, drops queued awareness speech and flushes the ledger. The dial or a relaunch
        /// starts it again; the legacy poll is untouched.</summary>
        internal static void StopAwarenessObserverForPanic()
        {
            Views.AvatarTube.AvatarTubeWindow.InvalidateQueuedAwarenessSpeech();
            if (AwarenessObserverHost is not { } observer) return;
            observer.Stop();
            ConditioningControlPanel.Services.Awareness.AwarenessV2Routing.Detach();
            ConditioningControlPanel.Services.Awareness.AwarenessLive.ObserverEnabled = false;
        }

        /// <summary>WPF App.xaml.cs:2853/2928: publish the ledger, sweep retention on disk (creates nothing),
        /// and let the awareness switch start/stop it (WPF :3087, through the observer when there is one).
        /// Startup calls this; tests drive the same hook.</summary>
        internal static void InstallPrivacyLedger(ConditioningControlPanel.Services.Awareness.ActivityLedger ledger,
            ConditioningControlPanel.Services.Awareness.AwarenessObserver? observer = null)
        {
            // WPF App.xaml.cs:3125: upgraders may never reopen the consent dialog.
            try
            {
                var settings = CoreSettings.Service;
                bool wrote = ConditioningControlPanel.Services.Awareness.AwarenessPrivacyRules.EnsureSeeded(settings?.Current);
                wrote |= ConditioningControlPanel.Services.Awareness.AwarenessIntensityMigration.EnsureMigrated(settings?.Current);
                if (wrote) settings?.Save();
            }
            catch (Exception ex) { Serilog.Log.Warning(ex, "Awareness: startup migration failed"); }
            ConditioningControlPanel.Services.Awareness.AwarenessLive.Ledger = ledger;
            try { ledger.PruneOnDisk(); }
            catch (Exception ex) { Serilog.Log.Warning(ex, "ActivityLedger: startup retention sweep failed"); }
            AwarenessObserverHost = observer;
            if (observer != null)
            {
                // WPF App.xaml.cs:3105-3119: the wipe and forget reach the observer and pacing state too.
                var arbiter = observer.Arbiter as ConditioningControlPanel.Services.Awareness.ReactionArbiter;
                ConditioningControlPanel.Services.Awareness.AwarenessLive.ResetObserverState = observer.ResetTransientState;
                ConditioningControlPanel.Services.Awareness.AwarenessLive.ResetPacingState = () => { arbiter?.Cooldowns.Reset(); observer.Scorer.Reset(); };
                ConditioningControlPanel.Services.Awareness.AwarenessLive.ForgetPacingState = id => { arbiter?.Cooldowns.Forget(id); observer.Scorer.Forget(id); };
            }
            WindowAwarenessService.V2Lifecycle = start =>
            {
                if (start)
                {
                    observer?.Start();
                    if (observer != null) ConditioningControlPanel.Services.Awareness.AwarenessLive.ObserverEnabled = observer.IsRunning;
                    if (observer?.IsRunning != true && System.IO.File.Exists(ledger.LedgerPath)) ledger.Start();
                }
                else
                {
                    observer?.Stop();
                    if (observer != null) ConditioningControlPanel.Services.Awareness.AwarenessLive.ObserverEnabled = false;
                    ledger.Stop();
                    Views.AvatarTube.AvatarTubeWindow.InvalidateQueuedAwarenessSpeech();
                }
            };
        }

        /// <summary>WPF App.OnExit:6285: dispose the ledger and unpublish it.</summary>
        internal static void ReleasePrivacyLedger()
        {
            try { AwarenessObserverHost?.Dispose(); } catch { }
            Views.AvatarTube.AvatarTubeWindow.InvalidateQueuedAwarenessSpeech();
            if (AwarenessObserverHost != null)
            {
                AwarenessObserverHost = null;
                ConditioningControlPanel.Services.Awareness.AwarenessLive.ObserverEnabled = false;
                ConditioningControlPanel.Services.Awareness.AwarenessLive.Memory = null;
                ConditioningControlPanel.Services.Awareness.AwarenessLive.ResetObserverState = null;
                ConditioningControlPanel.Services.Awareness.AwarenessLive.ResetPacingState = null;
                ConditioningControlPanel.Services.Awareness.AwarenessLive.ForgetPacingState = null;
            }
            try { ConditioningControlPanel.Services.Awareness.AwarenessLive.Ledger?.Dispose(); } catch { }
            ConditioningControlPanel.Services.Awareness.AwarenessLive.Ledger = null;
        }

        /// <summary>The achievement engine (achievements.json), or null on the headless render path.
        /// Login streak startup is handled by LoginStreakHead.</summary>
        internal static AchievementEngine? Achievements { get; set; }
        private DispatcherTimer? _achievementSaveTimer;
        private DispatcherTimer? _achievementEffectsTimer;

        /// <summary>WPF AchievementService.cs:99-107: periodically save dirty progress off the UI thread.</summary>
        internal static DispatcherTimer StartAchievementAutosave(AchievementEngine engine, Action? checkDay = null)
        {
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
            timer.Tick += (_, _) => { checkDay?.Invoke(); _ = engine.SaveIfDirtyAsync(); };
            timer.Start();
            return timer;
        }

        /// <summary>WPF SeasonRecapService.cs:146 and :159, AchievementService.cs:93: mark today's UTC date
        /// active and sample the season peak streak, at startup and on each autosave tick (UTC day rollover).
        /// Saves settings only when something changed.</summary>
        internal static void NoteSeasonActivity(SettingsService settings, ConditioningControlPanel.Models.AchievementProgress progress, DateTime utcNow)
        {
            var s = settings.Current;
            var added = SeasonActivity.MarkActiveToday(s, utcNow);
            if (SeasonActivity.TrackStreakPeak(s, progress.ConsecutiveDays) || added) settings.Save();
        }

        /// <summary>The automatic cloud settings backup (WPF ProfileSyncService.BackupSettingsAsync, force: false).</summary>
        internal static AutoSettingsBackup? CloudAutoBackup { get; private set; }

        /// <summary>WPF AchievementService.cs:947-954: flush even when an autosave already cleared IsDirty.</summary>
        /// <summary>WPF GamificationBridge.cs:114-136,299-358: restore the best available chat
        /// count once, silently, after both the brain and achievements are ready.</summary>
        internal static void BackfillCompanionChatCount(AchievementEngine? achievements,
            ConditioningControlPanel.Services.Companion.Brain.CompanionBrain? brain)
        {
            if (achievements == null || brain == null || achievements.Progress.CompanionChatBackfilled) return;
            var wasSuppressed = achievements.SuppressPopups;
            achievements.SuppressPopups = true;
            try
            {
                var readSomething = false;
                var restoredTurns = 0;
                try
                {
                    restoredTurns = brain.Session.Turns.Count(t => t != null &&
                        t.Kind == ConditioningControlPanel.Services.Companion.Brain.TurnKind.UserChat);
                    readSomething = true;
                }
                catch (Exception ex) { Serilog.Log.Debug("Chat backfill: turn-log read failed: {Error}", ex.Message); }

                var relationshipTurns = 0;
                try
                {
                    if (brain.Memory is ConditioningControlPanel.Services.Companion.Brain.MemoryStore store)
                        relationshipTurns = store.Relationships.Values.Sum(r => r?.ChatTurnsTotal ?? 0);
                    readSomething = true;
                }
                catch (Exception ex) { Serilog.Log.Debug("Chat backfill: relationship read failed: {Error}", ex.Message); }

                if (!readSomething) return;
                var progress = achievements.Progress;
                progress.CompanionChatBackfilled = true;
                progress.CompanionMessages = Math.Max(progress.CompanionMessages, Math.Max(restoredTurns, relationshipTurns));
                achievements.IsDirty = true;
                if (progress.CompanionMessages > 0) achievements.TryUnlock("pleased_to_meet_you");
                if (progress.CompanionMessages >= AchievementRules.PillowTalkMessages) achievements.TryUnlock("pillow_talk");
            }
            catch (Exception ex) { Serilog.Log.Warning(ex, "Companion chat backfill failed"); }
            finally { achievements.SuppressPopups = wasSuppressed; }
        }

        /// <summary>An empty backfill only sets the one-shot latch. Keep it in memory until a real
        /// achievement change saves it, so the autosave tick does not create or rewrite the file.</summary>
        internal static void DeferEmptyBackfillSave(AchievementEngine engine, bool dirtyBeforeBackfill)
        {
            if (!dirtyBeforeBackfill && engine.Progress.CompanionChatBackfilled && engine.Progress.CompanionMessages == 0)
                engine.IsDirty = false;
        }

        /// <summary>WPF AchievementService.cs:98-105 autosaves dirty progress every 30 seconds.
        /// This head saves a non-empty backfill now; a failed write stays dirty for the autosave and exit retries.</summary>
        internal static void SaveNonEmptyChatBackfill(AchievementEngine engine, bool wasBackfilled)
        {
            if (!wasBackfilled && engine.Progress.CompanionChatBackfilled
                && engine.Progress.CompanionMessages > 0 && engine.IsDirty)
                engine.Save();
        }

        internal static void SaveAchievementsOnExit(DispatcherTimer? timer, AchievementEngine? engine)
        {
            try { timer?.Stop(); }
            finally { engine?.Save(); } // the store serializes this with any pending background write
        }

        /// <summary>WPF App.FeatureDayLog (App.xaml.cs:1045): the per-day feature log over the same
        /// feature_day_log.json. Null on the headless render path or if its construction failed.</summary>
        internal static FeatureDayLogService? FeatureDayLog { get; private set; }
        private static string? _dayLogPath;

        // The server accepts day rows but never sends them back. Keep the original file with
        // its launch account and separate later accounts instead of erasing the outgoing log.
        internal static string DayLogPath(string root, string? account, bool startup)
        {
            var key = string.IsNullOrEmpty(account) ? "offline" : Convert.ToHexString(
                System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(account)));
            var legacy = Path.Combine(root, "feature_day_log.json");
            if (File.Exists(legacy))
            {
                var owner = legacy + ".owner";
                if (startup && !File.Exists(owner))
                {
                    using var file = new FileStream(owner, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    file.Write(System.Text.Encoding.ASCII.GetBytes(key));
                }
                if (File.Exists(owner) && File.ReadAllText(owner) == key) return legacy;
            }
            return Path.Combine(root, "feature_day_log-" + key + ".json");
        }

        internal static void SwitchDayLog(string? account, bool startup = false)
        {
            if (!startup && FeatureDayLog == null) return;
            try
            {
                var path = DayLogPath(CorePaths.UserData, account, startup);
                if (path == _dayLogPath && FeatureDayLog != null) return;
                FeatureDayLog?.Dispose();
                FeatureDayLog = new FeatureDayLogService(() => Achievements?.Progress, path);
                _dayLogPath = path;
            }
            catch (Exception ex)
            {
                var old = FeatureDayLog;
                FeatureDayLog = null;
                _dayLogPath = null;
                try { old?.Dispose(); } catch { }
                Serilog.Log.Warning(ex, "[FeatureDayLog] Cannot open the current account log");
            }
        }
        private static void RebaselineDayLogAfterCloudMerge(global::ConditioningControlPanel.Models.AppSettings _) => FeatureDayLog?.Rebaseline("v2 cloud merge");

        /// <summary>WPF App.WindowAwareness (App.xaml.cs:3005), the legacy title observer. On Windows and
        /// X11/XWayland, privacy rules also check the foreground process before reactions.</summary>
        internal static WindowAwarenessService WindowAwareness { get; } =
            CreateWindowAwareness(OperatingSystem.IsWindows()
                ? Platform.Win32Windows.ReadAwarenessForeground : Platform.X11ActiveWindow.ReadForeground);

        // Keep the title and process from one foreground sample together for the privacy check.
        internal static WindowAwarenessService CreateWindowAwareness(Func<(string Title, string Process)> read)
        {
            string process = "";
            return new WindowAwarenessService(
                () => { var sample = read(); process = sample.Process; return sample.Title; },
                title => WindowAwarenessService.PassesPrivacyRules(title, process));
        }

        /// <summary>The one session runner (WPF MainWindow._sessionEngine), or null on the headless render path.</summary>
        internal static SessionRunner? Sessions { get; set; }
        internal static Services.Dares.IDaresService? Dares => (Services.Dares.IDaresService?)Platform.DareHead.Preview ?? Platform.DareHead.Service;
        /// <summary>The app-lifetime media recap (WPF App.MediaHistory), or null on the headless render path.</summary>
        internal static MediaHistoryService? MediaHistory { get; set; }

        /// <summary>A mandatory video went on screen: the media recap (WPF App.xaml.cs:2860) and the running
        /// session's log (WPF VideoService.cs:3492 and VideoService.Browser.cs:630, App.SessionLog.RecordVideo),
        /// which the session recap and the session history list. The session log is a no-op with no session.</summary>
        internal static void RecordStartedVideo(string? path, MediaHistoryService? history, SessionLogService? sessionLog)
        {
            history?.RecordVideo(path);
            sessionLog?.RecordVideo(path);
        }
        /// <summary>The tube the countdown speaks through. Test seam: a headless app cannot swap its lifetime after init.</summary>
        internal static Func<Views.AvatarTube.AvatarTubeWindow?> DescentTube = () => Views.AvatarTube.AvatarTubeWindow.Live;

        /// <summary>WPF App.xaml.cs:3196-3206: arm before the shell; a missing tube leaves the line retryable.</summary>
        internal static void StartDescentCountdown()
        {
            DescentCountdown = CreateDescentCountdown();
            DescentCountdown.Start();
        }

        /// <summary>THE FUSE (WPF App.DescentCountdown). Built before the shell so its spark can subscribe.</summary>
        internal static Services.Descent.DescentCountdownService? DescentCountdown { get; set; }
        internal static Services.Descent.DescentService? Descent { get; set; }
        /// <summary>WPF App.DiscordRpc. Null until startup built it (and in headless tests).</summary>
        internal static Services.DiscordRichPresenceService? DiscordRpc { get; set; }

        /// <summary>The checked state to paint on both Rich Presence switches.</summary>
        internal static event Action<bool>? RichPresenceChanged;

        /// <summary>WPF ProfileSyncService.ApplyServerCurveEpoch -> RaiseProfileLoadedIfProgressionChanged: follow the
        /// server's curve, save, and repaint the level header on the UI thread.</summary>
        internal static void AdoptServerCurveEpoch(int? epoch, Func<Views.Windows.MainShellWindow?> shell)
        {
            if (!Services.ProfileAdopt.ApplyCurveEpoch(CoreSettings.Current, epoch)) return;
            CoreSettings.Save();
            Dispatcher.UIThread.Post(() => shell()?.UpdateLevelDisplay());
        }

        internal static void WireRecoveredProfileRefresh(SyncPush sync, Func<Views.Windows.MainShellWindow?> shell)
        {
            sync.RecoveredProgressionChanged = () => Dispatcher.UIThread.Post(() => shell()?.UpdateLevelDisplay());
        }

        /// <summary>WPF App.xaml.cs:3184-3187: follow the curve before adopting level/XP.
        /// ProfileSyncService.cs:475-489 saves and repaints only an accepted progression change.</summary>
        internal static void AdoptServerProgression(int level, double xp, string? season, int? epoch,
            Func<Views.Windows.MainShellWindow?> shell)
        {
            AdoptServerCurveEpoch(epoch, shell);
            if (!Services.ProfileAdopt.AdoptProfilePoll(CoreSettings.Current, level, xp, season)) return;
            CoreSettings.Save();
            Dispatcher.UIThread.Post(() => shell()?.UpdateLevelDisplay());
        }

        /// <summary>WPF App.xaml.cs:3126: built always, armed only if asked AND a Discord is linked. The client
        /// connects on its own thread; no Discord running is a logged failure, nothing else.</summary>
        internal static void StartRichPresence()
        {
            Services.DiscordRichPresenceService.PostToUi = a => Dispatcher.UIThread.Post(a);
            DiscordRpc = new Services.DiscordRichPresenceService();
            CoreDiscord.ServiceProvider = () => DiscordRpc;
            ApplyRichPresence();
        }

        /// <summary>
        /// WPF ChkDiscordRichPresence_Changed's tail (MainWindow.AccountShell.cs:300-316) and the startup arm
        /// (App.xaml.cs:3126-3130): the setting is already written; this arms or drops the client and tells
        /// the other surface. Never arms without a linked Discord, nor in offline mode
        /// (WPF DisconnectNetworkServices, MainWindow.UiUpdates.cs:2818).
        /// </summary>
        internal static void ApplyRichPresence()
        {
            var s = CoreSettings.Current;
            try
            {
                if (DiscordRpc is { } rpc) rpc.IsEnabled = s.DiscordRichPresenceEnabled && s.HasLinkedDiscord && !s.OfflineMode;
            }
            catch (Exception ex) { Serilog.Log.Debug("ApplyRichPresence: {E}", ex.Message); }
            RepaintRichPresenceSwitches(s.DiscordRichPresenceEnabled);
        }

        internal static void RepaintRichPresenceSwitches(bool enabled)
        {
            try { RichPresenceChanged?.Invoke(enabled); }
            catch (Exception ex) { Serilog.Log.Debug("RichPresenceChanged: {E}", ex.Message); }
        }

        /// <summary>The Core quest board (WPF App.Quests), built by StartQuests before the shell.</summary>
        internal static QuestService? Quests { get; set; }

        /// <summary>WPF App.QuestDefinitions: the quest catalogue and the season title.</summary>
        internal static QuestDefinitionService? QuestDefinitions { get; set; }

        /// <summary>WPF App.Programs (App.xaml.cs:2704), the full writing instance since programs 3a
        /// (docs/avalonia-decisions.html): timers, startup repair + rollover, Dispose flush. A file stamped by
        /// a newer build loads read-only (IsReadOnly) and the Programs tab greys its lifecycle controls.</summary>
        internal static Services.Program.ProgramService? Programs { get; set; }

        /// <summary>WPF App.ProgramRewards (App.xaml.cs:3044): turns banked chapter rewards into a filed
        /// session, installed subliminal phrases and one toast (Platform/ProgramRewards.cs).</summary>
        internal static Platform.ProgramRewardService? ProgramRewards { get; set; }

        /// <summary>The typed mantra game (WPF App.Mantra, built unconditionally at App.xaml.cs:3260).</summary>
        internal static MantraService Mantra { get; } = new();
        /// <summary>WPF App.MantraVoice: the active mod's Spoken Mantras (mantras.json).</summary>
        internal static MantraVoiceService MantraVoice { get; } = new();
        internal static Platform.MantraChantHost MantraChant { get; } = new();

        /// <summary>WPF App.xaml.cs:2527-2536 plus the CoreQuests seeds of :398-421. Seeded where this
        /// head has the service. The streak shield is WPF SkillTreeService.UseStreakShield (:378) over
        /// Core settings; the perfect-week bonus uses Core rules from WPF SkillTreeService.cs:461-527.
        /// Programs (TrackVerifier) is seeded next to the ProgramService below.</summary>
        private static void StartQuests()
        {
            CoreQuests.PatreonVerifyingProvider = () => Platform.AccountSeed.Patreon?.IsVerifying;
            CoreQuests.SubscribeStarVerifyingProvider = () => Platform.AccountSeed.SubscribeStar?.IsVerifying == true;
            CoreQuests.HasStreakShieldProvider = () => CoreSettings.Service?.Current is { } s
                && Models.SkillTreeRules.HasSkill(s, "good_girl_streak") && s.StreakShieldsRemaining > 0;
            CoreQuests.UseStreakShieldProvider = () =>
            {
                if (CoreQuests.HasStreakShieldProvider?.Invoke() != true) return false;
                CoreSettings.Current.StreakShieldsRemaining--;
                CoreSettings.Save();
                return true;
            };
            CoreQuests.PlayCompletionEffectsProvider = PlayQuestCompletionEffects;
            WireQuestRewards(Sessions);
            // Real probes, not the fail-open default (which reads present + resolved). A throw
            // reaches the gate's CachedProbe and still fails open, as WPF's strict pair does; no pactl at all
            // fails open without spawning it (distro-check F6).
            CoreQuests.CameraProbe = () => Platform.WindowsCameras.CameraPresent(OperatingSystem.IsWindows(),
                Platform.WindowsCameras.EnumerateStrict, Platform.WindowsCameras.EnumerateWinRtStrict,
                () => System.IO.Directory.EnumerateFiles("/dev", "video*").Any());
            CoreQuests.MicrophoneProbe = Platform.PulseMicSource.QuestMicrophoneProbe(
                OperatingSystem.IsWindows(), Platform.WinMmMicSource.StrictDeviceCount);

            var definitions = QuestDefinitions = new QuestDefinitionService();
            _ = definitions.InitializeAsync(); // cache first, then the server, as WPF
            Quests = new QuestService(definitions);
            global::ConditioningControlPanel.Services.Companion.ConversationDelivery.QuestsOpenProvider = () => Quests?.HasUnfinishedQuest();
            definitions.QuestDefinitionsUpdated += () => Quests?.CheckAndGenerateQuests();
            // WPF ProgressionService.AddXP:120 feeds every award to the "earn X XP" quests.
            WireQuestXpAndPay(Achievements);
            CreditBankedLoginStreak(Quests, Achievements?.Progress, DateTime.Today);
        }

        internal static void TrackQuestXp(double amount, string source) => Quests?.TrackXPEarned((int)amount);

        internal static void WireQuestXpAndPay(AchievementEngine? engine)
        {
            ProgressionBank.QuestAwarded += TrackQuestXp;
            Platform.LoginStreakHead.QuestXpReady(engine);
        }

        /// <summary>Credit only a day already banked by the login streak writer. A stale local
        /// streak may have a gap or a newer cloud value and must not complete a quest yet.</summary>
        internal static void CreditBankedLoginStreak(QuestService quests, Models.AchievementProgress? progress, DateTime today)
        {
            if (progress != null && progress.LastLaunchDate.Date == today.Date && !progress.PendingStreakBreak)
                quests.TrackStreak(progress.ConsecutiveDays);
        }

        /// <summary>WPF App.xaml.cs:414. WPF plays SystemSounds.Exclamation; Linux has no stock
        /// equivalent, so a bundled chime through the head audio. Then ONE QuestComplete haptic post:
        /// the Haptics tab's "Quest complete" routing row decides how it feels.</summary>
        internal static void PlayQuestCompletionEffects()
        {
            // WPF App.xaml.cs (#4078): the perk opt-out drops the popup, so the ding goes with it.
            if (CoreSettings.Current.SuppressPerkNotifications != true)
                PlayExclamationChime("quest-complete");  // the haptic still posts if the chime fails
            _ = CoreHaptics.Service?.PostEvent(ConditioningControlPanel.Services.Haptics.Core.HapticEventKind.QuestComplete);
        }

        /// <summary>WPF's SystemSounds.Exclamation (quest :527, roadmap step :461): the Windows scheme's sound on
        /// Windows, the bundled chime1 on Linux (Platform/SystemSound).</summary>
        internal static void PlayExclamationChime(string tag) => Platform.SystemSound.Play(Platform.SystemSound.Kind.Exclamation,
            tag == "roadmap-step" ? "system:roadmap" : "system:quest", "chime1.mp3", tag);

        // WPF App.xaml.cs:677: the real effects dispatcher. Webcam events are not seeded here: each
        // binder passes its own adapter (browser card, mandatory video) and the player window seeds its own.
        internal static void SeedDeeperEnhancements() =>
            Services.Deeper.EnhancementHostService.DispatcherFactory = () => new Platform.Deeper.BrowserEnhancementDispatcher();

        // WPF App.xaml.cs:3218: subscribe at construction time and return the exact detach.
        internal static void SeedHapticPlaybackTime()
        {
            Services.Haptics.FunScriptService.SubscribePlaybackTime =
                Views.Overlays.MandatoryVideoOverlay.SubscribePlaybackTime;
        }

        // WPF App.xaml.cs:3376 seeds this before AutoConnect (:3434); WireAppEvents later swaps in the same Moment.
        internal static void SeedHapticsMoment() =>
            Services.HapticService.EmiDeskFire = (moment, context) => Views.Windows.EmiDesk.EmiDeskService.Instance.Moment(moment, context);

        // WPF App.xaml.cs:3199: false before the avatar exists leaves the phase retryable.
        // findAvatar is a test seam only: Application.ApplicationLifetime cannot be set after init,
        // so a headless test cannot make AvatarTubeWindow.Live non-null.
        internal static Services.Descent.DescentCountdownService CreateDescentCountdown(
            Func<Views.AvatarTube.AvatarTubeWindow?>? findAvatar = null) => new()
        {
            Speaker = line => SpeakCountdownLine(line, (findAvatar ?? DescentTube)()),
        };

        internal static bool SpeakCountdownLine(string line, Views.AvatarTube.AvatarTubeWindow? avatar)
        {
            if (avatar is null) return false;
            avatar.GigglePriority(line, playSound: false, aiGenerated: false);
            return true;
        }

        /// <summary>The mod service (WPF App.Mods), or null on the headless render path.</summary>
        internal static ModService? Mods { get; private set; }

        /// <summary>
        /// WPF App.OnStartup's mod block (App.xaml.cs, "Initialize mod system"): one service, seeded
        /// into CoreMods, initialised from the saved ActiveModId. Desktop lifetime only, so a headless
        /// render never reads or writes a profile. Initialize restores the per-mod pools and runs the
        /// one-shot Hypnotube migration on CoreSettings.Current; with KnownVideoLinksProvider seeded
        /// below from the same Core title table WPF's AvatarTubeWindow.KnownVideoLinks starts from,
        /// that is the write WPF makes at launch (StartModsTests pins it against the Core golden).
        /// The brain is built after the mod service, so its callback reads Brain lazily as WPF does.
        /// The shared prompt prefix is also invalidated when a mod changes its content. BarkHead and
        /// CompanionHead seed their own hooks later; portrait and Arcademy hooks stay unseeded.
        /// The other startup services are built in OnFrameworkInitializationCompleted below; WPF's global
        /// hotkeys (GlobalHotkeyService: chat, camera, quick recalibration, EMI) are registered from
        /// MainShellWindow.SessionIO / .CameraHotkey / .QuickRecal and EmiDeskService (Platform/Win32*Hotkey,
        /// Portal*Hotkey), and the panic key is Win32PanicKey / X11PanicKey.
        /// </summary>
        internal static void StartMods()
        {
            // WPF seeds this with AvatarTubeWindow.KnownVideoLinks, which at startup is a copy of
            // the same Core table; this head has no per-mod link reload, so the table itself.
            CoreModsHooks.KnownVideoLinksProvider = () => HypnotubeDefaultLinks.KnownVideoTitles;
            // WPF App.xaml.cs:317/327: discard stale voice context on a switch or content replacement.
            CoreModsHooks.ModSwitched = name => Brain?.OnModSwitched(name);
            CoreModsHooks.CloseDtrhHost = Views.Games.GameWindow.CloseDtrhForModSwitch;
            CoreModsHooks.CloseArcademyHost = Views.Games.GameWindow.CloseArcademy;   // WPF App.xaml.cs:372 CloseActive
            // WPF App.xaml.cs:358: drop cached art (the startup prewarm and the program art chains)
            // before mod or pack change notifications.
            CoreModsHooks.ClearModResourceCache = () => { Helpers.StartupArt.InvalidateOverrides(); Helpers.ModArt.ClearModCache(); };
            CoreModsHooks.InvalidateStablePrompt = BambiSprite.InvalidateStablePrompt;
            // WPF App.xaml.cs:370: a pack that lands mid-session maps the legacy voice-line ids.
            CoreModsHooks.RefreshVoiceLineIndex = RefreshVoiceLineIndex;
            Mods = new ModService();
            var mods = Mods;
            mods.ModChanged += (_, _) =>
            {
                void RefreshModAppearance()
                {
                    Controls.AmbientFxCanvas.Env.ApplyPalette(mods);
                    LocalizationManager.Instance.NotifyVocabChanged();
                }
                if (Dispatcher.UIThread.CheckAccess()) RefreshModAppearance();
                else Dispatcher.UIThread.Post(RefreshModAppearance);
            };
            CoreMods.Attach(Mods);
            Mods.Initialize(CoreSettings.Current.ActiveModId);
            Controls.AmbientFxCanvas.Env.ApplyPalette(Mods);
            Platform.Win32Window.RegisterDarkTitleBars();
        }

        /// <summary>WPF CompanionPhraseService.RefreshVoiceLineIndex (:408): migrate once the folder has files. Never throws.</summary>
        internal static void RefreshVoiceLineIndex()
        {
            try
            {
                if (ConditioningControlPanel.Services.Companion.CompanionVoiceLines.MigrateLegacyIds(
                        CoreSettings.Current, ConditioningControlPanel.Services.Companion.CompanionVoiceLines.GetFiles()))
                    CoreSettings.Save();
            }
            catch (Exception ex) { Serilog.Log.Debug(ex, "Voice-line refresh failed"); }
        }

        /// <summary>The cclabs catalogue client (WPF App.Catalogue): the same Core client and inputs as WPF's
        /// CatalogueService. Settable so a test can hand in a fake-handler client.</summary>
        internal static CatalogueClient Catalogue { get; set; } = new(
            () => CoreSettings.Current.AuthToken, () => CoreAccount.UnifiedUserId, CoreReleaseContent.AppVersion);

        /// <summary>The cloud companion AI (WPF App.Ai), the same Core AiService. Its base URL follows
        /// AiService.ResolveBaseUrl: a sandbox without a loopback CCP_AI_BASE_URL never sends.
        /// Settable so a test can hand in a fake-endpoint instance.</summary>
        /// <para>local-providers: WPF's router (App.xaml.cs:2736) now in Core, so Settings → Local / OpenAI-compatible
        /// reaches the user's own server exactly as WPF; the cloud leg is the same AiService as before.</para>
        internal static ConditioningControlPanel.Services.AIService.IAiService? Ai { get; set; } =
            new ConditioningControlPanel.Services.AIService.AiServiceStrategy();

        // The bouncer only enumerates screens from its host: the run overlay, as for the other payloads.
        internal static Func<global::Avalonia.Visual?> ChaosTextHost = () => (global::Avalonia.Visual?)Views.Chaos.ChaosRunHost.Overlay
            ?? (Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;

        // WPF Services/Chaos/EffectPayloadFiring.cs:225-237. Only the global multiplier
        // applies to rain, including on a prism pop (DurationMult is deliberately ignored).
        internal static Action<Visual, int?, int?, int?, bool, Views.Overlays.FlashOverlay.Delivered?> FireChaosFlash =
            (host, amount, duration, size, ambient, delivery) => Views.Overlays.FlashOverlay.TriggerOwned(host, amount, duration, size, ambient, null, delivery: delivery);
        internal static void FireChaosPayload(Services.Chaos.EffectPayload payload)
        {
            var host = Views.Chaos.ChaosRunHost.Overlay;
            if (payload is Services.Chaos.VideoPayload video)
            {
                var scheduler = video.ChaosToken != 0 ? Views.Chaos.ChaosRunHost.RunVideo : CoreEngine.Video;
                if (scheduler == null) return;
                try
                {
                    if (video.ChaosToken != 0)
                        scheduler.ArmRandomSegment(video.ChaosToken, (int)Services.Chaos.VideoPayload.SEGMENT_SEC);
                    scheduler.Trigger(userEarned: true, silentIfEmpty: true, chaosToken: video.ChaosToken);
                }
                catch (Exception ex) { Serilog.Log.Information(ex, "Chaos video payload failed"); scheduler.CancelChaosVideo(video.ChaosToken); }
                return;
            }
            if (payload is Services.Chaos.FlashPayload flash)
            {
                if (host != null)
                {
                    var (amount, duration, size) = flash.ResolveBurst(CoreSettings.Current);
                    // WPF EffectPayload.cs:99-108: a run's flash bubble delivers the picture it showed.
                    FireChaosFlash(host, amount, duration, size, false, Views.Overlays.FlashOverlay.DeliveryOf(flash));
                }
                return;
            }
            // WPF EffectPayloadFiring.cs:46, 166: both payloads call FlashSubliminal(), whose card always
            // shows (never rested by Super Afterglow running alone; only the ambient tick rests it).
            if (payload is Services.Chaos.SubliminalPayload or Services.Chaos.AudioPayload)
            {
                Views.Overlays.SubliminalWhisperShow.FlashOneShot();
                return;
            }
            if (payload is Services.Chaos.OverlayPayload overlay)
            {
                if (host == null) return;
                int duration = (int)(overlay.Scale(1500, 4500) * Services.Chaos.EffectPayload.GlobalDurationMult * overlay.DurationMult);
                double opacity = overlay.ScaleD(0.25, 0.70);
                switch (overlay.OverlayKind)
                {
                    case "pink_filter": Views.Overlays.PinkFilterOverlay.ShowTimed(host, duration, opacity); break;
                    case "spiral": Views.Overlays.SpiralOverlay.ShowTimed(host, duration, opacity); break;
                    case "braindrain":
                        var (washMs, washOpacity) = Views.Overlays.ChaosFlashOverlay.WashFor(overlay.BraindrainOpacity, duration);
                        Views.Overlays.ChaosFlashOverlay.Show(host, washMs, washOpacity);
                        break;
                }
                return;
            }
            if (payload is Services.Chaos.GifCascadePayload)
            {
                Views.Chaos.ChaosGifCascadeOverlay.Show(
                    Services.Chaos.GifCascadePayload.SPAWN_RATE_PER_SEC,
                    Services.Chaos.GifCascadePayload.DURATION_SEC * Services.Chaos.EffectPayload.GlobalDurationMult,
                    Services.Chaos.GifCascadePayload.GIF_SIZE,
                    Services.Chaos.GifCascadePayload.FALL_SPEED,
                    Services.Chaos.GifCascadePayload.OPACITY,
                    Services.Chaos.GifCascadePayload.START_SCALE);
                return;
            }
            // WPF EffectPayloadFiring.cs:177-220: reuse the bouncer for ambient text too.
            if (payload is Services.Chaos.BouncingTextPayload)
            {
                if (ChaosTextHost() is { } textHost)
                    Views.Chaos.ChaosBouncingTextEffect.Start(textHost);
                return;
            }
            // WPF origin/main:ConditioningControlPanel/Services/Chaos/EffectPayload.cs:310-321.
            if (payload is Services.Chaos.BambiFreezePayload)
            {
                CoreSubliminal.TriggerBambiFreeze();
                return;
            }
            // WPF origin/main:ConditioningControlPanel/Services/Chaos/EffectPayload.cs:262-292.
            if (payload is Services.Chaos.HtLinkPayload)
            {
                var media = ConditioningControlPanel.Services.Browser.BrowserMediaSession.Shared;
                if (media.ShouldDeferNewVideo)
                {
                    Serilog.Log.Debug("HtLinkPayload: browser media active (or in cool-off) - skipping");
                    return;
                }
                var url = Views.Chaos.HtLinkPool.PickRandom();
                if (CoreSettings.Current.OfflineMode || string.IsNullOrWhiteSpace(url) || Views.Windows.MainShellWindow.Current is not { HasBrowserEngine: true } shell) return;
                if (!media.BeginTakeover(ConditioningControlPanel.Services.Browser.BrowserMediaSession.MediaOwner.Chaos,
                        () => Views.Windows.LockCardWindow.InteractionBusy))
                    return;
                bool opened = false;
                try { opened = shell.NavigateToUrlInBrowser(url, autoPlayFullscreen: true, userInitiated: false); }
                catch (Exception ex) { Serilog.Log.Debug("HtLinkPayload: {E}", ex.Message); }
                if (!opened && media.Owner == ConditioningControlPanel.Services.Browser.BrowserMediaSession.MediaOwner.Chaos)
                    media.OnMediaStopped("chaos-browser-unavailable");
                return;
            }
            // WPF EffectPayloadFiring.cs:20 BrainDrainMelt (:70-98): ten seconds of the melt, or nothing when a drain is
            // already up or the blur dial is at 0 (a keyword trigger's "Brain Drain" lands here, ccp-bugs #1214).
            // Panic ends it through the "brain-drain" and "bubble-host" rows.
            if (payload is Services.Chaos.BrainDrainMeltPayload)
            {
                if ((host ?? (Visual?)Views.Overlays.BubblePayloadHost.HostProvider()) is { } meltHost)
                    Views.Overlays.BubblePayloadHost.BrainDrainMelt(meltHost);
                return;
            }
            // WPF EffectPayloadFiring.cs:15-27 has no default case: an unknown payload type does nothing.
            Serilog.Log.Information("Chaos payload {Payload} not fired: unknown payload type", payload.DisplayName);
        }

        /// <summary>The companion's conversational spine (WPF App.Brain, App.xaml.cs:2690): the same Core
        /// CompanionBrain over <see cref="Ai"/>, so history and memory live where WPF keeps them
        /// (CorePaths.UserData/companion). Null when construction failed or on the headless render path,
        /// which sends through the stateless call exactly as WPF's kill-switch-off path.</summary>
        internal static ConditioningControlPanel.Services.Companion.Brain.CompanionBrain? Brain { get; set; }

        /// <summary>
        /// WPF App.xaml.cs:765-789 SeedAskSeams + NoticeSurface: the asks service and the oversize-prompt toast.
        /// Session offers use the Sessions page's confirmation path; busy gates are re-read at offer time.
        /// </summary>
        internal static void SeedCompanionTubeSeams()
        {
            ConditioningControlPanel.Services.Companion.Brain.PromptAssembler.NoticeSurface = () =>
                message => global::Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    try { Notifications.Show(message, Helpers.NotificationType.Warning, TimeSpan.FromSeconds(12)); }
                    catch (Exception ex) { Serilog.Log.Debug("PromptAssembler: oversize notice failed to show: {Error}", ex.Message); }
                });
            ConditioningControlPanel.Services.Companion.Asks.CompanionAskService.SessionOptions = () =>
                Views.Windows.MainShellWindow.Current?.CompanionSessionOptions()
                ?? Array.Empty<ConditioningControlPanel.Services.Companion.Asks.AskOption>();
            ConditioningControlPanel.Services.Companion.Asks.CompanionAskService.StartSession = id =>
                Views.Windows.MainShellWindow.Current?.StartSessionFromBillboard(id) == true;
            // Only suppress the model's invitation when a card can really follow here.
            ConditioningControlPanel.Services.Companion.ConversationDelivery.AskCardsShown =
                ConditioningControlPanel.Services.Companion.Asks.CompanionAskService.Instance.CanOfferFor;
            ConditioningControlPanel.Services.Companion.Asks.CompanionAskService.BrainProvider = () => Brain;
            ConditioningControlPanel.Services.Companion.Asks.CompanionAskService.ShowCardSurface = (card, unprompted) =>
                Views.AvatarTube.AvatarTubeWindow.Live?.RunOnAvatar(() => Views.AvatarTube.AvatarTubeWindow.Live?.ShowAskCard(card, unprompted));
            // WPF App.xaml.cs:815-819: a line goes to the tube only while the tube is on screen.
            ConditioningControlPanel.Services.Companion.Asks.CompanionAskService.SaySurface = text =>
            {
                var avatar = Views.AvatarTube.AvatarTubeWindow.Live;
                avatar?.RunOnAvatar(() => { if (avatar.IsVisible) avatar.GigglePriority(text, aiGenerated: false); });
            };
            static bool BusyProbe() => CoreSession.IsSessionRunning
                || Sessions?.IsRunning == true || Platform.StartupLadder.IsQuiet || Mantra.IsActive
                || (Views.Tabs.RemoteControlTabView.Relay.IsValueCreated && Views.Tabs.RemoteControlTabView.Relay.Value.ControllerConnected)
                || Views.Overlays.MandatoryVideoOverlay.Instance.GracePaused
                || CoreEngine.Video?.IsPlaying == true
                || ConditioningControlPanel.Services.Browser.BrowserMediaSession.Shared.IsPlaying
                || ConditioningControlPanel.Services.Browser.BrowserMediaSession.Shared.IsTakeover
                || Views.Deeper.EnhancementPlayerWindow.IsAnyEnhancementRunning
                || ConditioningControlPanel.Services.Companion.CompanionCore.AutonomyActionInProgress?.Invoke() == true
                || Views.Windows.MainShellWindow.Current?.SettingsPage?.BrowserEnhanceHost.IsRunning == true
                || Views.Windows.LockCardWindow.IsAnyOpen()
                || Views.Windows.BubbleCountWindow.IsAnyOpen() || Views.Windows.PopQuizWindow.IsAnyOpen()
                || ConditioningControlPanel.Services.LockdownService.Current?.IsActive == true;   // WPF App.xaml.cs:796-810
            // The window and startup probes touch Avalonia state, and a chat reply can ask from a worker (#4227):
            // read them on the UI thread. A UI thread that does not answer in 2 s counts as busy (no offer).
            ConditioningControlPanel.Services.Companion.Asks.CompanionAskService.BusyProvider = () =>
            {
                var ui = global::Avalonia.Threading.Dispatcher.UIThread;
                if (ui.CheckAccess()) return BusyProbe();
                var probe = ui.InvokeAsync(BusyProbe).GetTask();
                return !probe.Wait(TimeSpan.FromSeconds(2)) || probe.Result;
            };
            // WPF App.xaml.cs:715 routes this through CompanionLinkLauncher.Open (remote guard, embedded browser, https fallback).
            ConditioningControlPanel.Services.Companion.Asks.CompanionAskService.OpenLink = url =>
                _ = Views.Controls.Companion.CompanionLinkLauncher.OpenAsync(url);
            ConditioningControlPanel.Services.Companion.Asks.CompanionAskService.Instance.Start();
        }

        /// <summary>WPF App.xaml.cs:2747: one moderation session shared by every AI provider.</summary>
        internal static void SeedModeration()
        {
            var log = new Services.Moderation.ModerationLog(new Services.Moderation.ModerationSession());
            var guard = new Services.Moderation.ModerationGuard();
            // The old app kept the file in its roaming folder (ModerationCounter()); RoamingData is that folder for a
            // player and stays inside a CCP_USERDATA_DIR sandbox, so a test hit never lands in the real file.
            var counter = new Services.Moderation.ModerationCounter(
                Path.Combine(CorePaths.RoamingData, "moderation-counter.json"));
            try { counter.LoadFromDisk(); }
            catch (Exception ex) { Serilog.Log.Debug("ModerationCounter.LoadFromDisk failed: {Error}", ex.Message); }
            // Row B76: 7.4.9 kept the file in the local folder; its strikes and cooldown are adopted once.
            counter.AdoptOnce(Path.Combine(CorePaths.UserData, "moderation-counter.json"));
            CoreModerationLog.CounterProvider = () => counter;
            CoreModerationLog.GuardProvider = () => guard;
            CoreModerationLog.InstanceProvider = () => log;
        }

        /// <summary>WPF CompanionService.UserMessageSent (the "user just talked to her" signal).</summary>
        internal static event Action? UserMessageSent;
        internal static void NotifyUserMessageSent()
        {
            UserMessageSent?.Invoke();
            // WPF Services/GamificationBridge.cs:361-380: marshal only the achievement leg.
            void Credit() => Achievements?.TrackCompanionMessage();
            if (global::Avalonia.Threading.Dispatcher.UIThread.CheckAccess()) Credit();
            else global::Avalonia.Threading.Dispatcher.UIThread.Post(Credit);
        }

        // WPF App.xaml.cs:2963 and Services/GamificationBridge.cs:629-636.
        internal static void SeedCompanionRecall()
        {
            ConditioningControlPanel.Services.Companion.Brain.CompanionBrain.MemoryRecalled =
                ConditioningControlPanel.Services.AIService.LocalAiService.SignalPersistentMemoryRecalled;
            ConditioningControlPanel.Services.AIService.LocalAiService.PersistentMemoryRecalled -= OnCompanionMemoryRecalled;
            ConditioningControlPanel.Services.AIService.LocalAiService.PersistentMemoryRecalled += OnCompanionMemoryRecalled;
        }

        private static void OnCompanionMemoryRecalled(object? sender, EventArgs e)
        {
            void Credit() => Achievements?.TryUnlockExclusive("she_remembers");
            if (global::Avalonia.Threading.Dispatcher.UIThread.CheckAccess()) Credit();
            else global::Avalonia.Threading.Dispatcher.UIThread.Post(Credit);
        }

        // WPF Services/GamificationBridge.cs:82-83,190-191,658-679: subscribe to EnhancementHostService
        // completions with an explicit unsubscribe handle so neither player teardown nor tests leak.
        internal static IDisposable WatchEnhancementCompletions(Services.Deeper.EnhancementHostService host)
        {
            host.EnhancementCompleted -= OnEnhancementCompleted;
            host.EnhancementCompleted += OnEnhancementCompleted;
            return new EnhancementCompletionSubscription(host);
        }

        internal static void UnwatchEnhancementCompletions(Services.Deeper.EnhancementHostService host) =>
            host.EnhancementCompleted -= OnEnhancementCompleted;

        private sealed class EnhancementCompletionSubscription(Services.Deeper.EnhancementHostService host) : IDisposable
        {
            private Services.Deeper.EnhancementHostService? _host = host;
            public void Dispose()
            {
                if (Interlocked.Exchange(ref _host, null) is { } h)
                    h.EnhancementCompleted -= OnEnhancementCompleted;
            }
        }

        internal static void OnEnhancementCompleted(object? sender, Services.Deeper.EnhancementCompletedEventArgs e)
        {
            void Credit()
            {
                try
                {
                    var achievements = Achievements;
                    if (achievements == null) return;
                    var p = achievements.Progress;
                    p.EnhancementsPlayed++;
                    achievements.IsDirty = true;

                    achievements.TryUnlock("going_deeper");
                    if (p.EnhancementsPlayed >= AchievementRules.DownTheRabbitHolePlays)
                        achievements.TryUnlock("down_the_rabbit_hole");
                    if (e.DistinctTriggerTypes >= AchievementRules.OnRailsTriggerTypes)
                        achievements.TryUnlock("on_rails");
                    if (e.WebcamTriggerUsed)
                        achievements.TryUnlock("wired_in");
                    if (e.GazeHeldFull)
                        achievements.TryUnlock("dont_look_away");
                    if (e.Featured)
                        achievements.TryUnlock("directors_cut");
                }
                catch (Exception ex) { Serilog.Log.Warning(ex, "Enhancement completed achievement handler failed"); }
            }
            if (global::Avalonia.Threading.Dispatcher.UIThread.CheckAccess()) Credit();
            else global::Avalonia.Threading.Dispatcher.UIThread.Post(Credit);
        }

        /// <summary>WPF FlashDisplayed / SubliminalDisplayed / OnBubblePopped, as a MemorySignalWriter feature id.</summary>
        internal static event Action<string>? FeatureUsed;
        internal static void NoteFeatureUsed(string feature) => FeatureUsed?.Invoke(feature);

        internal static void SeedSubliminalFeatureUse()
        {
            CoreSubliminal.ShowProvider = Views.Overlays.SubliminalWhisperShow.Phrase;
            Views.Overlays.SteamOverlay.Seed();   // the Super stage's seams for this head
            Views.Overlays.WhirlpoolOverlay.Seed();   // its pool surface (rides the spiral windows)
            Views.Overlays.SubliminalOverlay.Displayed -= NoteSubliminalFeatureUse;
            Views.Overlays.SubliminalOverlay.Displayed += NoteSubliminalFeatureUse;
        }

        private static void NoteSubliminalFeatureUse() =>
            NoteFeatureUsed(ConditioningControlPanel.Services.Companion.Brain.MemorySignalWriter.FeatureSubliminal);

        /// <summary>
        /// WPF App.xaml.cs SignalMirrorFactory + WireMemorySignalSources: the brain's memory profile gets
        /// level, streak, sessions, archetype (CoreSettings), level-ups, favourite features and per-mod
        /// chat turns and mantra reps (WPF's DeferredSourcesHook; App.Mantra exists from the start here).
        /// Brain Drain triggers and mind-wipe playback emit through FeatureUsed.
        /// </summary>
        internal static void SeedMemorySignals()
        {
            ConditioningControlPanel.Services.Companion.Brain.MemoryStore.SignalMirrorFactory = store =>
            {
                var writer = new ConditioningControlPanel.Services.Companion.Brain.MemorySignalWriter(store);
                try { writer.Start(); }
                catch { writer.Dispose(); throw; }
                return writer;
            };
            ConditioningControlPanel.Services.Companion.Brain.MemorySignalWriter.SourcesHook = w =>
            {
                w.Wire<Action<int>>(h => ProgressionBank.LevelUp += h, h => ProgressionBank.LevelUp -= h, _ => w.SafeRefresh());
                w.Wire<Action<string>>(h => FeatureUsed += h, h => FeatureUsed -= h, f => w.NoteFeatureUse(f));
                w.Wire<Action>(h => Mantra.MantraCompleted += h, h => Mantra.MantraCompleted -= h,
                    () => w.NoteFeatureUse(ConditioningControlPanel.Services.Companion.Brain.MemorySignalWriter.FeatureMantra));
                if (CoreEngine.Video is { } video)
                    w.Wire<Action>(h => video.VideoStarted += h, h => video.VideoStarted -= h,
                        () => w.NoteFeatureUse(ConditioningControlPanel.Services.Companion.Brain.MemorySignalWriter.FeatureVideo));
                w.Wire<Action>(h => UserMessageSent += h, h => UserMessageSent -= h, () => w.NoteChatTurn(CoreMods.ActiveModId));
            };
            // The brain raises this for every send it takes (CompanionBrain.cs:311); the tube raises the rest.
            ConditioningControlPanel.Services.Companion.Brain.CompanionBrain.UserMessageSent = NotifyUserMessageSent;
        }

        /// <summary>The release-content pack service (WPF App.ReleaseContent), or null on the headless render path.</summary>
        internal static ReleaseContentService? ReleaseContent { get; private set; }

        /// <summary>
        /// WPF App.xaml.cs:346-356 (seams) and :2943-2951 (service + AttachReleaseContent): the pack
        /// service the mod service reads stamps and sizes from. Install stamps are written on the UI
        /// thread, blocking, and skipped once the dispatcher is shutting down (WPF HasShutdownStarted).
        /// </summary>
        private static volatile bool _exiting;
        internal static bool IsExiting => _exiting;

        /// <summary>
        /// Hard guard on top of WPF's rules: a sandboxed profile (CCP_USERDATA_DIR, i.e. tests and
        /// Keincheck runs) never auto-fetches from GitHub. Only an honoured loopback
        /// CCP_CONTENT_BASE_URL lets the startup check run there.
        /// </summary>
        internal static bool SkipStartupFetch(string? userDataDir, string? contentBaseUrl) =>
            !string.IsNullOrEmpty(userDataDir)
            && ReleaseContentService.ResolveBaseUrlFormat(contentBaseUrl) == ReleaseContentService.ResolveBaseUrlFormat(null);

        /// <summary>Test-only: forget the pack service, the mod service and the exit flag.</summary>
        internal static void ResetReleaseContent()
        {
            ReleaseContent = null;
            Mods = null;
            _exiting = false;
        }

        internal static void StartReleaseContent(ReleaseContentService service)
        {
            CoreReleaseContent.StampProvider = ReleaseContentService.GetStampFor;
            CoreReleaseContent.PackInfoProvider = id => ReleaseContent?.GetPackInfo(id);
            CoreReleaseContent.UiInvoke = apply =>
            {
                var ui = Dispatcher.UIThread;
                if (_exiting) return false;
                if (ui.CheckAccess()) apply();
                else ui.Invoke(apply);
                return true;
            };
            ReleaseContent = service;
            Mods?.AttachReleaseContent();
        }

        /// <summary>WPF App.xaml.cs:723,2738,6035: one Deeper library for the app lifetime. Constructing it
        /// seeds the bundled demos once (HasSeededDeeperDemos) and starts the folder watch; the resolver's
        /// library tier (mandatory videos, the player) asks it. The shell hub and the player reuse it.</summary>
        internal static Services.Deeper.EnhancementLibrary? DeeperLibrary { get; private set; }

        internal static void StartDeeperLibrary()
        {
            DeeperLibrary ??= new Services.Deeper.EnhancementLibrary();
            Services.Deeper.EnhancementResolver.LibraryMatchProvider = (path, type) => DeeperLibrary?.FindMatch(path, type);
        }

        internal static void StopDeeperLibrary()
        {
            Services.Deeper.EnhancementResolver.LibraryMatchProvider = null;
            DeeperLibrary?.Dispose();
            DeeperLibrary = null;
        }

        /// <summary>
        /// WPF App.xaml.cs:3163 (<c>ContentPacks = new ContentPackService()</c>) and :448 (the pack-video
        /// seam): register the installed packs under &lt;assets&gt;/.packs and the network half beside them.
        /// The proxy follows the friends rule: a sandbox without a loopback override sends nothing.
        /// </summary>
        internal static void StartContentPacks(ContentPackStore store, string? userDataDir, string? overrideUrl, System.Net.Http.HttpClient? http = null)
        {
            var url = Platform.FriendsHead.BaseUrl(userDataDir, overrideUrl);
            ConditioningControlPanel.Services.Packs.ContentPackService.DefaultBaseUrl = () => url;
            ContentPackStore.Current = store;
            ConditioningControlPanel.Services.Packs.ContentPackService.Current = new ConditioningControlPanel.Services.Packs.ContentPackService(store, http: http,
                // WPF ContentPackService.cs:831-863: read live provider state, including logout.
                patreonToken: () => Platform.AccountSeed.Patreon?.IsAuthenticated == true ? Platform.AccountSeed.Patreon.GetAccessToken() : null,
                discordToken: () => Platform.AccountSeed.Discord?.IsAuthenticated == true ? Platform.AccountSeed.Discord.GetAccessToken() : null);
            // WPF ContentPackService.cs:586,680: EMI's contentPackInstalled behind each PackDownloadCompleted.
            Views.Windows.EmiDesk.EmiPackMoments.Attach(ConditioningControlPanel.Services.Packs.ContentPackService.Current);
            CoreProgram.ActivePackVideoCountProvider = () => ContentPackStore.Current?.GetAllActivePackVideos().Count ?? 0;
        }

        private AvaloniaCoreDispatch? _desktopDispatch;
        private int _exitHandled;
        private int _warnedMissingCustomAssetsPath;

        /// <summary>
        /// Creates the desktop session catalogue. Headless paths never call this factory; tests can
        /// override it with a manager backed by explicit temporary folders.
        /// </summary>
        protected virtual SessionManager CreateSessionManager() => new();

        /// <summary>achievements.json. Tests that run the desktop path override it with a sandbox path.</summary>
        protected virtual string AchievementsPath => AchievementStore.DefaultPath;

        /// <summary>WPF App.Chaster?.Note(id), with its swallow: inert until the tab is on and priced.</summary>
        internal static void ChasterNote(string id)
        {
            try { Platform.ChasterHead.Service?.Note(id); }
            catch (Exception ex) { Serilog.Log.Debug(ex, "[Chaster] {Id} hook", id); }
        }

        public override void Initialize()
        {
            Controls.ComboBoxPictureCache.Hook();
            Platform.MemoryTrim.ConfigureStartup();
            // Core cannot read the running build's version - the entry assembly is whichever
            // head started the process, and Core is not it. Reading the version is a head job,
            // so this head reports its own; unseeded, CoreReleaseContent answers "0.0.0".
            var version = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
            CoreReleaseContent.AppVersionProvider = () =>
                version is null ? null : $"{version.Major}.{version.Minor}.{version.Build}";
            // WPF App.xaml.cs:4982-4985: notes for a returning account without a backup.
            CoreReleaseContent.PatchNotesProvider = () => ReleaseNotes.Current;
            // WPF App.xaml.cs:558: this head says which weekly Super try runs.
            ConditioningControlPanel.Services.Super.SuperAccess.TryingProvider = () => Controls.Super.SuperPreview.Trying;

            // WPF Services/Fyp/FypAssetManifest.cs:101-106: video durations from the warm metadata cache.
            ConditioningControlPanel.Services.Fyp.FypAssetManifest.DurationProvider = Views.Overlays.MandatoryVideoOverlay.CachedLengthOf;

            AvaloniaXamlLoader.Load(this);
            ConditioningControlPanel.Services.Chaos.ChaosRunState.IconResolver = Views.Chaos.ChaosBoonBarArt.Resolve;
            SeedChaosRunModel();
            Views.Chaos.ChaosStoryCards.WireDirector();   // WPF App.xaml.cs:509-513: the Madam's voice and story cards
            Platform.FontGuard.Startup.Verify(Resources, OperatingSystem.IsWindows()); // before any window, including the splash
            // Fluent names Inter for every control (ContentControlThemeFontFamily "fonts:Inter#Inter, $Default"), so the
            // FontManager default alone never reached the UI. Unstyled text draws what WPF draws: Segoe UI on Windows,
            // its bundled stand-in elsewhere (type faces decision 2026-12-09).
            Platform.AppFonts.EnsureUiSans(global::Avalonia.Media.FontManager.Current);
            Resources["ContentControlThemeFontFamily"] = new global::Avalonia.Media.FontFamily(Platform.AppFonts.Default);
            ConditioningControlPanel.Services.PlayerLook.KnownIdsProvider = () =>
                (ConditioningControlPanel.Services.ShopCosmeticsRegistry.AllAvatarIds(), ConditioningControlPanel.Services.ShopCosmeticsRegistry.FrameIds());
            Controls.ButtonAccessibleName.Install();   // a panel-content button is not read as its type name
            Controls.PlaceholderLook.Install();        // WPF's placeholders are opaque, one brush in every state
            Controls.WpfWheelStep.Install();           // a wheel notch moves a plain ScrollViewer 48 DIP, as WPF

            // Load the language table before any view binds a string. The WPF head does this in
            // App.OnStartup; every head must, because LocalizationManager holds no language until
            // told. The JSON now ships with CCP.Core, so it is in this head's output too.
            //
            // Here rather than in OnFrameworkInitializationCompleted deliberately: the offscreen
            // render path uses SetupWithoutStarting(), which never reaches that callback, so a
            // view rendered for CI would show raw keys while the running app showed real strings.
            // Initialize() runs on both paths.
            //
            // The real profile is intentionally not opened here: headless rendering reaches
            // Initialize() without a desktop lifetime. The desktop path restores the saved
            // language after SettingsService is available, immediately before constructing the
            // shell below.
            if (!CoreSettings.HasProvider)
                LocalizationManager.Instance.SetLanguage("en");
        }

        /// <summary>Set by Program.Main: a real launch shows the splash. Every other desktop setup
        /// (tests, PanicCheck, VideoCheck) starts synchronously without one, as before.</summary>
        internal static bool SplashOnStartup;
        internal static Action? DesktopStartupCompleted;
        /// <summary>Set by Program.Main (row C89): the single-instance step-down, the first thing the desktop exit runs.</summary>
        internal static Action? DesktopExiting;
        /// <summary>Set by Program.Main: second-launch handoffs, routed to the shell once it has opened.</summary>
        internal static Platform.HandoffQueue? Handoffs;

        public override void OnFrameworkInitializationCompleted()
        {
            BillboardServices.BoardPng.Install();
#if DEBUG
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime preview && TryStartFirstShowPreview(preview))
            {
                base.OnFrameworkInitializationCompleted();
                return;
            }
#endif
            Views.Games.GameWindow.RaceEngineFetch = Platform.RaceEngineFetchAdapter.Seed(
                OperatingSystem.IsLinux(), System.IO.File.Exists(System.IO.Path.Combine(
                    AppContext.BaseDirectory, "Resources", "web", "glassroad-shell", "main.js")));
            // "[SANDBOX] " on every window title of a CCP_USERDATA_DIR run. Desktop only: offscreen renders/snapshots
            // reach this callback too and must keep the real titles.
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime) Platform.SandboxMarker.Install();
            // Transparent frameless windows (tube, EMI, cards) show only their painted pixels, as WPF's layered
            // windows do: no WSLg/Weston frame shadow "ghost" around them. Before the splash, the first such window.
            Platform.FramelessShadow.Install();
            // Lane perf: a machine without a GPU backend takes the lighter FX tier before the shell is built.
            Platform.SoftwareRender.DetectEarly();
            // WPF App.xaml.cs:1949 shows the splash before anything else and threads SetProgress
            // through startup. One UI thread here, so startup yields a frame per step instead.
            var splash = SplashOnStartup && ApplicationLifetime is IClassicDesktopStyleApplicationLifetime
                ? Views.Windows.SplashScreen.ShowOnOwnThread() : null;
            // Behind a splash every step already resumes from a frame wait, so the audio step may wait for the
            // native LibVLC built on a background task; without one startup stays synchronous (inline creation).
            _audioBehindSplash = splash != null;
            var start = StartBehindSplash(splash, StartDesktop,
                () => (ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow, DesktopStartupCompleted);
            // Without a splash every step completed inline, so a startup failure throws here as before;
            // behind one it is rethrown on the UI thread.
            if (start.IsCompleted) start.GetAwaiter().GetResult();
            // Behind one, end the loop with a failure code; Program.Main rethrows StartupFailure.
            else start.ContinueWith(_ => Dispatcher.UIThread.Post(() =>
                    (ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Shutdown(1)),
                TaskContinuationOptions.OnlyOnFaulted);
            base.OnFrameworkInitializationCompleted();
        }

#if DEBUG
        internal static bool TryStartFirstShowPreview(IClassicDesktopStyleApplicationLifetime desktop, Func<Action?>? startHook = null)
        {
            if (desktop.Args?.Contains("--first-show-preview", StringComparer.Ordinal) != true) return false;
            var stopHook = (startHook ?? (() => StartFirstShowPreviewHook(OperatingSystem.IsWindows(),
                () => Platform.Win32PanicKey.IsListening, Platform.Win32PanicKey.EnsureListening, Platform.Win32PanicKey.Stop)))();
            void StopHook() { var stop = stopHook; stopHook = null; stop?.Invoke(); }
            try
            {
                desktop.ShutdownMode = global::Avalonia.Controls.ShutdownMode.OnMainWindowClose;
                if (Views.Windows.WelcomeShow.FirstShowService.Open(preview: true))
                {
                    var stage = Views.Windows.WelcomeShow.FirstShowService.Window!;
                    stage.Closed += (_, _) => StopHook();
                    desktop.MainWindow = stage;
                }
                else { StopHook(); desktop.Shutdown(1); }
                return true;
            }
            catch { StopHook(); throw; }
        }

        internal static Action? StartFirstShowPreviewHook(bool windows, Func<bool> isListening, Func<bool> ensure, Action stop)
        {
            if (!windows || isListening()) return null;
            // WPF FirstShowDesktopWindow.cs:98: the isolated preview needs its own global Esc hook.
            ensure();
            return stop;
        }
#endif

        /// <summary>Runs <paramref name="start"/>, painting each step on the splash; then shows the
        /// shell (the lifetime found no MainWindow to show yet) and fades the splash out (WPF
        /// App.xaml.cs:3837-3867). No splash: the steps are no-ops and everything runs inline.</summary>
        /// <summary>A startup failure behind the splash; Program.Main rethrows it after the loop ends.</summary>
        internal static System.Runtime.ExceptionServices.ExceptionDispatchInfo? StartupFailure;

        internal static async Task StartBehindSplash(Views.Windows.SplashScreen? splash,
            Func<Func<double, string, Task>, Task> start, Func<global::Avalonia.Controls.Window?> shell, Action? completed = null)
        {
            if (splash is null) { await start(static (_, _) => Task.CompletedTask); EndStartup(completed); return; }
            var clock = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                await start((progress, status) => { MarkStartupStep(status, clock.ElapsedMilliseconds); splash.ShowStep(progress, status); return splash.NextFrame(); });
            }
            catch (Exception ex)
            {
                // Recorded before the splash closes: closing the last window ends the loop with code 0.
                Serilog.Log.Fatal(ex, "Startup failed");
                StartupFailure = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex);
                splash.CloseImmediate();
                throw;
            }
            MarkStartupStep("Showing the shell", clock.ElapsedMilliseconds);
            var window = shell();
            window?.Show();
            splash.SetProgress(1.0, "Ready!");
            StartupTrace("STARTUP", StartupStepLine("Ready!", clock.ElapsedMilliseconds));
            Platform.VideoDiag.UiMark("(idle)");
            // WPF App.xaml.cs:4287-4310: the panel is brought forward before AND after the fade; a launcher boot
            // (the panel tucked away by its Opened routing) brings the launcher forward once the splash is gone.
            if (window is { IsVisible: true }) BringToFront(window);
            splash.FadeOutAndClose(() =>
            {
                if (window is { IsVisible: true }) BringToFront(window);
                else if (BootLauncher() is { IsVisible: true } launcher) BringToFront(launcher);
            });
            EndStartup(completed); // WPF App.xaml.cs:4069-4074: initialization has finished successfully.
        }

        /// <summary>The trace a bug report attaches (video-diag.log); a test seam. Enqueue-only, never a path.</summary>
        internal static Action<string, string> StartupTrace = Platform.VideoDiag.Log;

        /// <summary>"Loading settings... after 812 ms": one line per splash step, so a report of a window frozen at
        /// start names the step it froze in. The status is the splash's own fixed English label.</summary>
        internal static string StartupStepLine(string status, long elapsedMs) => $"{status} after {elapsedMs} ms";

        /// <summary>The UI mark the hang watchdog names ("Startup.Loading settings...") and one trace line.
        /// Steps before VideoDiag.Start write no line (its Log drops them); the mark is still set.</summary>
        private static void MarkStartupStep(string status, long elapsedMs)
        {
            Platform.VideoDiag.UiMark("Startup." + status);
            StartupTrace("STARTUP", StartupStepLine(status, elapsedMs));
        }

        /// <summary>The launcher a hidden-panel boot routed to (test seam).</summary>
        internal static Func<global::Avalonia.Controls.Window?> BootLauncher = () => Views.Windows.LauncherWindow.Instance;

        /// <summary>WPF ForceWindowToFront (App.xaml.cs:4590-4606), settable for tests.</summary>
        internal static Action<global::Avalonia.Controls.Window> BringToFront = ForceWindowToFront;

        /// <summary>WPF ForceWindowToFront: Activate alone is ignored while the OS's foreground lock is on, so restore
        /// a minimised window, activate it and pulse Topmost (the documented workaround), then focus it. On Linux the
        /// window manager decides whether a window may take the focus; the Topmost pulse still raises it.</summary>
        internal static void ForceWindowToFront(global::Avalonia.Controls.Window window)
        {
            try
            {
                if (window.WindowState == global::Avalonia.Controls.WindowState.Minimized)
                    window.WindowState = global::Avalonia.Controls.WindowState.Normal;
                window.Activate();
                var wasTopmost = window.Topmost;
                window.Topmost = true;
                window.Topmost = wasTopmost;
                window.Focus();
            }
            catch (Exception ex) { Serilog.Log.Debug("ForceWindowToFront failed: {Error}", ex.Message); }
        }

        private static void EndStartup(Action? completed)
        {
            Platform.UiHangWatchdog.Current?.EndStartup();
            completed?.Invoke();
        }

        private Platform.GazeDriftCorrection? _gazeDrift;

        internal static void RepairLaunchSettings(SettingsService settings)
        {
            // WPF App.xaml.cs:380,463,2952,3282: re-clones must see the live AI availability (the one seed).
            CoreAi.IsAvailableProvider = () => Ai?.IsAvailable == true;
            var presets = KeywordPresets;   // the one head-owned service (WPF App.KeywordPresets)
            try { presets.SyncInstalledCustomSources(); }
            catch (Exception ex) { Serilog.Log.Warning(ex, "Custom preset source sync failed"); }
            foreach (var id in settings.PendingPresetReinstalls.ToList())
            {
                try { presets.InstallPreset(id, presets.ChasterTimeWasAllowed(id)); }
                catch (Exception ex) { Serilog.Log.Warning(ex, "Pending preset reinstall failed for {Id}", id); }
            }
            settings.PendingPresetReinstalls.Clear();
        }

        /// <summary>
        /// WPF App.xaml.cs:505,507: the Chaos run's XP multiplier is the skill tree's (results card, bark and payout
        /// show it; ProgressionBank already pays it), and the variant catalogue fills a run with no saved list. WPF adds
        /// the live event's boost, which neither head ever receives (0 here, as Enhancements and DtRH read it).
        /// </summary>
        internal static void SeedChaosRunModel()
        {
            ConditioningControlPanel.Services.Chaos.ChaosRunState.SkillMultProvider =
                () => global::ConditioningControlPanel.Models.SkillTreeRules.GetTotalXpMultiplier(CoreSettings.Current, DateTime.Now.Hour, 0.0);
            ConditioningControlPanel.Services.Chaos.ChaosRunConfig.AllVariantIds = ConditioningControlPanel.Services.Chaos.ChaosBubbleVariants.AllIds;
        }

        internal static void InitializeChaos()
        {
            // WPF App.xaml.cs:2427,2827. Settings must be loaded before selecting the save slot.
            Services.Chaos.ChaosCrashSentinel.ConsumeAndReport(Serilog.Log.Logger);
            Services.Chaos.ChaosMeta.Init();
        }

        private Platform.WinterSounds? _winterSounds;

        /// <summary>Seeds Core <see cref="Services.Season.WinterSeason"/> with this head's ambient-motion gate
        /// (including the WPF MotionFx.PanelQuiet stand-down while the engine, a session or a Lockdown runs,
        /// whatever Auto performance says: WPF MotionFx.cs:64,118,121 QuietRule).</summary>
        internal static void SeedWinter()
        {
            Services.Season.WinterSeason.AllowAmbientLoopsProvider = () =>
                Controls.AmbientFxCanvas.Env.AllowAmbientLoops
                && !(CoreSession.IsEngineRunning || CoreSession.IsSessionRunning
                     || ConditioningControlPanel.Services.LockdownService.Current?.IsActive == true);
            Controls.AmbientFxCanvas.Env.MotionGateChanged -= Services.Season.WinterSeason.RaiseChanged;
            Controls.AmbientFxCanvas.Env.MotionGateChanged += Services.Season.WinterSeason.RaiseChanged;
            Views.Overlays.WinterHats.Wire();
        }

        private bool _audioBehindSplash;

        private async Task StartDesktop(Func<double, string, Task> step)
        {
            // ccp-bugs #1932: the LibVLC plugin load (321 DLLs, each scanned by an antivirus on a first start) froze the
            // window for about 9 s on the UI thread. Its native half starts now on a background task; the audio step
            // below takes the finished engine with an await, and everything the engine publishes stays at that step.
            var nativeVlc = _audioBehindSplash && ApplicationLifetime is IClassicDesktopStyleApplicationLifetime
                ? Platform.LibVlcAudio.StartNative(Array.Empty<string>()) : null;
            await step(0.0, "Starting...");
            // WPF OnStartup paints these three while it starts logging and makes its folders (App.xaml.cs:2402,2542,2658);
            // here logging started in Program.Main, but the player reads the same line-up and the bar never runs back.
            await step(0.05, "Initializing logging...");
            await step(0.1, "Initializing...");
            await step(0.1, "Creating directories...");
            // The app shell is the startup window. Until now this head opened the diagnostics
            // MainWindow, which was right while the shell did not exist and is wrong now that it
            // does. The diagnostics window has no door a player sees (WPF has none): `--render <out.png>`
            // draws it offscreen, and RenderProof still hosts single views inside it.
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                // Core timers and background engine callbacks must return to this dispatcher,
                // while Core's unseeded providers remain the contract for renders and tests.
                _desktopDispatch = new AvaloniaCoreDispatch(Dispatcher.UIThread);
                _desktopDispatch.Attach();
                desktop.ShutdownRequested += (_, e) =>
                {
                    Platform.TcLegacySaveReader.Interrupt();
                    // Stop the toys before a wallpaper restore can block logoff for three seconds.
                    if (!_shutdownAfterGazeReady) StopHapticsBeforeGazeWait();
                    try { Platform.WallpaperHead.Service?.StopAndFlush(TimeSpan.FromSeconds(3)); }
                    catch (Exception ex) { Serilog.Log.Debug(ex, "wallpaper restore on session end"); }
                    if (_shutdownAfterGazeReady) return;
                    // WPF MainWindow.WindowChrome.cs:297-301: close dirty editors before Avalonia walks OwnedWindows.
                    try { Views.Deeper.DeeperEditorWindow.ForceCloseAll(); } catch { }
                    var cleanup = Views.Lab.GazeMinigame.GazeMinigameWindow.PrepareForShutdownAsync();
                    if (!cleanup.IsCompleted)
                    {
                        e.Cancel = true;
                        RequestDesktopShutdown(desktop);
                    }
                };
                desktop.Exit += OnDesktopExit;
                RecoverEngineCrash(() => Views.Windows.EmiDesk.EmiDeskService.Instance.Fire("crashRecovered", null));
                // WPF App.xaml.cs:1859,1869: replay a freeze the last session died in, then watch this one.
                Platform.UiHangWatchdog.ConsumeAndReportPreviousHang(Serilog.Log.Logger);
                Platform.UiHangWatchdog.Start();
                // WPF SessionEngine.cs:158/337: Core's session runner names its session in the hang report.
                Platform.HangContext.SeedCore();
                Platform.HangContext.WatchShell();
                // WPF App.xaml.cs:2534-2539: the flush-on-write video/panic trace starts beside the watchdog.
                Platform.VideoDiag.Start();
                Platform.EntitlementRefresh.Install();

                // Real settings on this head: SettingsService now lives in Core and reads and
                // writes settings.json under CorePaths.UserData (~/.local/share on Linux), with
                // the same migrations, backups and recovery the Windows app has. Seeded here and
                // not in Initialize() on purpose: the headless render path never reaches this
                // callback, so a CI render cannot touch a user's profile. Unseeded, Core hands
                // out one default instance, which is what the renders bind against.
                await step(0.2, "Loading settings...");
                // WPF AudioService.RecoverFromCrash: apps a dead run (WPF or this head) left ducked get their volume
                // back; the Windows ducker queues behind it. Linux recovers on the pactl queue after vlc.Seed below.
                if (OperatingSystem.IsWindows()) Platform.DuckRecovery.RecoverWpfJournalAtLaunch(CorePaths.UserData);
                // Secrets first: SettingsService's auth-token migration asks CoreSecrets.HasStore on load.
                Platform.PrizeOwnership.WatchShutdown();
                // WPF App.xaml.cs:696-697: every settings save (and the exit flush) offers the automatic cloud
                // backup; AutoSettingsBackup holds WPF's five-minute debounce, daily-backup guard and 413 stop.
                CloudAutoBackup = new AutoSettingsBackup(() => Views.Controls.AppSettings.AccountSettingsSection.NewBackup());
                CoreSettingsHooks.CloudBackup = () => CloudAutoBackup.RunAsync(CoreSettings.Current, Settings?.RestoredFromBackup == true);
                Platform.SecretStore.Seed();
                Platform.BrowserVideoSurface.Seed();
                Settings = new SettingsService();
                CoreSettings.ServiceProvider = () => Settings;
                // Winter core gate (s22-winter-core): seed ambient gate + motion-gate signal.
                SeedWinter();
                InitializeChaos();
                Platform.WallpaperHead.Initialize();
                // WPF App.xaml.cs:2928: launch only sweeps retention on disk (creates nothing, arms no timer);
                // The observer starts from the awareness switch after consent.
                var awarenessLedger = new ConditioningControlPanel.Services.Awareness.ActivityLedger();
                try { InstallAwarenessObserver(awarenessLedger); }
                catch (Exception ex)
                {
                    Serilog.Log.Warning(ex, "Awareness: observer unavailable; using legacy pipeline");
                    InstallPrivacyLedger(awarenessLedger);
                }

                // WPF App.xaml.cs:2582-2624: scaffold and the Flash decoupling migration run before the heal
                // below (2630), so the migration reads the profile's saved FlashClickable, not the journal's.
                var launchAssets = LaunchAssetsPath(OperatingSystem.IsLinux(), Settings.Current.CustomAssetsPath, () => DefaultAssetsRoot);
                RunLaunchMigrations(Settings, launchAssets, CorePaths.UserData);
                // Main 8a89eaeb0 / 36370021a: a session or intensity ramp that crashed or was killed before
                // it handed the user's settings back gets them back now, before anything reads them.
                try
                {
                    // Saved at once (HB3); the journals go with the first save after the heal that reaches disk, never
                    // before it and never on a timer (row B144, KeptRecord).
                    SessionSettingsJournal.HealOnLaunch(CorePaths.UserData, Settings);
                }
                catch (Exception ex) { Serilog.Log.Warning(ex, "Session settings heal failed (non-fatal)"); }
                try { InstallDateRecorder.EnsureRecorded(Settings, CorePaths.UserData, AppDomain.CurrentDomain.BaseDirectory); }
                catch (Exception ex) { Serilog.Log.Debug(ex, "Install date recording failed"); }
                // WPF App.xaml.cs:2725: the one-time rescue of an old install folder's media, off the UI thread.
                if (OperatingSystem.IsWindows())
                {
                    var migrationAssets = DefaultAssetsRoot;
                    _ = Task.Run(() => Platform.LegacyAssetMigration.Run(Settings, AppDomain.CurrentDomain.BaseDirectory,
                        migrationAssets, CorePaths.UserData));
                }
                // WPF App.xaml.cs:2571-2577: the installer's Content Folder pick (Windows), then the custom
                // folder's subdirs (#391), before anything resolves the assets folder.
                // Preview bug 36 (owner's option A): a copied path to the WPF app's own assets folder is dropped, once.
                if (PreviewProfile.HealCopiedAssetsPath(Settings.Current, PreviewProfile.IsActive, CorePaths.WpfUserData)) Settings.Save();
                Platform.InstallerAssetsPath.Apply(Settings);
                CorePaths.EnsureCustomAssetsDirectories(Settings.Current.CustomAssetsPath);
                // WPF ConditioningControlPanel/App.xaml.cs:3494-3503: never auto-start.
                MantraChant.StopAndDisarm();
                Services.Prizes.WornLooks.Wire();
                // WPF AccountLookStore.Shared + Wire (App.xaml.cs:2999): the account's worn looks, /v2/equip family
                // looks, cached on this PC in looks-equip.json; a Studio wear lands at once and is pushed behind.
                var looks = new Services.Prizes.AccountLooks.AccountLookStore(
                    new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(10) },
                    () =>
                    {
                        var current = Settings?.Current;
                        return current == null || string.IsNullOrWhiteSpace(current.UnifiedId)
                            || string.IsNullOrWhiteSpace(current.AuthToken) ? null : current.UnifiedId;
                    },
                    Services.BackRoom.BackRoomApi.AppIdentity,
                    Platform.PrizeOwnership.KnownGrant,
                    System.IO.Path.Combine(CorePaths.UserData, Services.Prizes.AccountLooks.AccountLookStore.FileName));
                looks.Wire();
                Platform.LookWardrobe.Wire(looks);   // WPF LookWardrobe.Worn: owned checked, the free Baubles pick on top
                // Core RacingAccess asks this head's prize store (WPF seeds PrizeGrants.IsGranted in App()).
                global::ConditioningControlPanel.Services.Race.RacingAccess.IsGrantedProvider = id => Platform.PrizeOwnership.IsGranted(id);
                CorePaths.EffectiveAssetsProvider = ResolveEffectiveAssetsPath;
                Services.Chaos.EffectPayload.Firer = FireChaosPayload;
                LocalizationManager.Instance.SetLanguage(Settings.Current.Language);
                // WPF App.xaml.cs:3652: every Core flip of PanicKeyEnabled repaints the Settings box.
                LockdownService.PanicKeyUiSync = Views.Controls.AppSettings.DevicesSettingsSection.SyncNoPanicState;
                // Row B146: the Lockdown recovery, the Lockdown dose and the remote hand-back heal, in that order, as
                // one callable sequence (WPF App.xaml.cs:3088, 3479 and main 4adc4c476).
                LaunchSafetyRecovery.Run();
                // WPF App.xaml.cs:2738: after every launch heal, so the demo seed's one save writes healed values.
                try { StartDeeperLibrary(); }
                catch (Exception ex) { Serilog.Log.Warning(ex, "Deeper library start failed (non-fatal)"); }
                LockdownService.Current = new LockdownService();
                // WPF App.xaml.cs:3295: quest credit for each completed lockdown of 20+ minutes.
                // LastActiveDuration is set in Deactivate before the event fires.
                var lockdown = LockdownService.Current;
                Controls.AmbientFxCanvas.Env.WatchLockdown(lockdown);   // WPF LockdownService: panel chrome stands down (#1808)
                // WPF App.xaml.cs:3506-3515: the haunt that rides the lockdown timer, its ember tick / dip
                // cues and the one remembered charge a Full Doki lockdown leaves. Constructing it costs
                // nothing: it arms only when a lockdown starts with LockdownPossessionEnabled on.
                try { Possession = global::ConditioningControlPanel.Avalonia.Possession.PossessionAvaloniaHead.Install(lockdown); }
                catch (Exception ex) { Serilog.Log.Warning(ex, "Possession install failed (non-fatal)"); }
                lockdown.LockdownDeactivated += () =>
                {
                    try { Quests?.TrackLockdownCompleted(lockdown.LastActiveDuration); }
                    catch (Exception ex) { Serilog.Log.Debug(ex, "Lockdown quest credit failed"); }
                };
                try { Platform.DareMeterHead.Start(); }
                catch (Exception ex) { Serilog.Log.Warning(ex, "Dares meter hooks failed to start (non-fatal)"); }
                StartVr(lockdown);

                // Mod art: the same Core chain WPF's ModResourceResolver walks. Answers from the
                // active mod once StartMods (below) seeds CoreMods; before that every answer is "no override".
                // No event skin on this head yet (nothing arms LiveEventService on either head).
                CoreModArt.OverridePathProvider = p => CoreModArt.ResolveOverride(p, null, CoreMods.ActiveModPackage?.InstalledPath);
                CoreModArt.AudioOverridePathProvider = p => CoreModArt.ModAudioFile(p, CoreMods.ActiveModPackage?.InstalledPath);
                SeedPortraitProbe();

                // The lock-card surface seam. The schedule and the no-repeat phrase rotation are in
                // Core now (LockCardScheduler); this is the half that draws, and on this head that
                // is LockCardWindow.ShowOnAllMonitors - which already refuses to stack a second
                // card and solves a voice-mode card by speech when the seeded engine, a model and
                // mic consent allow it (typing otherwise).
                //
                // The hop is explicit because CoreDispatch is unseeded on this head, so the
                // scheduler's tick arrives on a thread-pool thread. Everything after the hop -
                // including the phrase draw - therefore runs on the UI thread, which is what keeps
                // the scheduler's rotation state single-threaded.
                CoreLockCard.ShowHandler = Views.Windows.LockCardWindow.PostNext;
                CoreLockCard.CloseAllHandler = Views.Windows.LockCardWindow.ForceCloseAll;

                // Pop quiz: Core schedules, PopQuizHost opens the window (WPF App.PopQuiz).
                CoreEngine.PopQuiz = Views.Windows.PopQuizHost.Instance.Scheduler;
                // Mandatory video: Core schedules, the overlay plays (WPF App.Video).
                CoreEngine.Video = Views.Overlays.MandatoryVideoOverlay.Instance.Scheduler;
                CoreEngine.Video.DeferTrigger = Views.Windows.LockCardWindow.DeferVideo;
                // WPF VideoService.Cleanup Complete(Video) (:8105): a card, quiz or game waiting behind the clip starts next.
                CoreEngine.Video.VideoEnded += () => ConditioningControlPanel.Services.InteractionQueueCoordinator.Shared.Complete(
                    ConditioningControlPanel.Services.InteractionQueueCoordinator.InteractionType.Video);
                // The ONE shared interaction queue (WPF App.InteractionQueue): its probe, reset and 30-minute watch hooks.
                Views.Windows.LockCardWindow.SeedInteractionQueue();
                // WPF BrowserMediaService.ForceEndCore -> MainWindow.EndWebVideoTakeover; the session's tick is off-thread.
                ConditioningControlPanel.Services.Browser.BrowserMediaSession.Shared.TearDownTakeover = () =>
                    global::Avalonia.Threading.Dispatcher.UIThread.Post(() => Views.Windows.MainShellWindow.Current?.EndWebVideoTakeover());
                CoreEngine.BubbleCount = Views.Windows.BubbleCountHost.Instance.Scheduler;

                // WPF App.xaml.cs:2825-2832 paints audio (0.3) then flash (0.4); this head seeds the flash surface first.
                await step(0.3, "Initializing audio...");
                await step(0.4, "Initializing flash service...");
                // The ambient flash surface. CoreFlash owns the rhythm; a burst needs any attached
                // visual to reach Screens, and the main window is the one that always is.
                Views.Overlays.FlashOverlay.SeedCore(() => desktop.MainWindow,
                    () => NoteFeatureUsed(ConditioningControlPanel.Services.Companion.Brain.MemorySignalWriter.FeatureFlash));

                // Subliminal and bouncing-text surfaces. Core owns the schedule / the motion;
                // these draw on click-through overlays (Views/Overlays), hosted like the flash.
                // SubliminalWhisperShow plays the linked whisper first, then draws SubliminalOverlay.
                SeedSubliminalFeatureUse();
                CoreSubliminal.CustomShowProvider = text => Views.Overlays.SubliminalWhisperShow.Custom(text);
                CoreSubliminal.BambiFreezeProvider = Views.Overlays.SubliminalWhisperShow.Freeze;
                CoreSubliminal.RunStateChanged = Views.Overlays.SubliminalWhisperShow.RunStateChanged;
                CoreBouncingText.StartAction = () =>
                {
                    if (desktop.MainWindow is { } host) Views.Overlays.BouncingTextOverlay.Start(host);
                };
                CoreBouncingText.StopAction = Views.Overlays.BouncingTextOverlay.Stop;
                CoreBouncingText.IsRunningProvider = () => Views.Overlays.BouncingTextOverlay.IsRunning;
                CoreBubbles.IsRunningProvider = () => Views.Overlays.BubbleOverlay.IsRunning;
                CoreEngine.IsChaosRunningProvider = () => Views.Chaos.ChaosRunHost.IsActive;
                Views.Overlays.CornerGifOverlay.Seed(() => desktop.MainWindow);   // the corner-GIF surface seam
                CoreBouncingText.RefreshAction = Views.Overlays.BouncingTextOverlay.Refresh;
                CoreBouncingText.RestartAction = Views.Overlays.BouncingTextOverlay.Restart;
                CoreBubbles.StartAction = () =>
                {
                    if (desktop.MainWindow is { } host) Views.Overlays.BubbleOverlay.Start(host);
                };
                CoreBubbles.StopAction = Views.Overlays.BubbleOverlay.Stop;
                // WPF BubbleService.PauseAndClear/Resume for a Bubble Count round or a mandatory video: the spawn timer
                // stops and the field clears, then the timer restarts; the service keeps running throughout.
                // WPF clears in the same call (BubbleService.cs:929-938, called on the UI thread), so a caller on the UI
                // thread runs it inline; only a caller off it (an unseeded CoreDispatch in tests) is posted.
                CoreBubbles.PauseAction = () => Views.Overlays.BubbleOverlay.OnUi(Views.Overlays.BubbleOverlay.PauseAndClear);
                CoreBubbles.ResumeAction = () => Views.Overlays.BubbleOverlay.OnUi(Views.Overlays.BubbleOverlay.Resume);
                CoreBubbles.RefreshFrequencyAction = Views.Overlays.BubbleOverlay.RefreshFrequency;

                // WPF App.xaml.cs:2567-2576, after the version seed (the honest user-agent carries it): the Scrolller
                // licence switch (launch + every 30 min), the device cache's books, and the hourly 24 h sweep.
                Platform.ScrolllerHead.Start();
                Platform.ScrolllerAwayHost.Start();   // WPF App.xaml.cs:2587: no fresh Scrolller fetch while the room is empty
                // WPF App.xaml.cs:490/2549: the ? box's daily-free rotation that TierGate ORs in.
                // Pure ctor; the override fetch is fire-and-forget and falls back to the seeded pick.
                // A sandbox never reaches the real proxy (the SkipStartupFetch rule); the seeded pick still works.
                var dailyFree = new DailyFreeService(
                    fetchOverride: string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CCP_USERDATA_DIR")));
                PostCodeInputsChanged = dailyFree.NotifyInputsChanged;
                DailyFree = dailyFree;
                _ = dailyFree.RefreshAsync();
                CoreEntitlement.IsFreeTodayProvider = dailyFree.IsFreeToday;
                CoreEntitlement.DailyFreeKeyProvider = () => dailyFree.TodayKey;
                Views.Windows.MainShellWindow.GiftSeededKeyFor = dailyFree.SeededKeyFor;
                Views.Windows.MainShellWindow.GiftIsFreeToday = dailyFree.IsFreeToday;
                // WPF App.xaml.cs:494: the weekly Graded Intake pass. Its TierChanged hooks are
                // attached by AccountSeed.Seed() below, once the providers exist.
                CoreEntitlement.IntakePassAvailableProvider = () => IntakePass.IsPassAvailable;
                // WPF App.xaml.cs:2875/2941: the one HapticService; its mixer asks HapticsAccess, open to every
                // account since 2026-11-11 (toys are free). Connects only to what the user runs (Intiface at ButtplugUrl, Lovense Remote).
                // WPF App.xaml.cs:3218: seed the clock before constructing the haptic service.
                SeedHapticPlaybackTime();
                SeedHapticsMoment();   // before AutoConnect below, so its hapticsConnected reaches EMI
                Views.Overlays.HapticMockToast.Seed();
                CoreHaptics.Service = new Services.HapticService(Settings.Current.Haptics);
                Platform.AudioSyncHost.Start(CoreHaptics.Service, Settings.Current.Haptics.AudioSync);
                _ = CoreHaptics.Service.AutoConnectOnStartupAsync();
                // Presence connects only after the shell has rendered; its settings are read then.
                // WPF ProgressionService.cs:294: the level shown in presence follows a level-up (online only).
                ProgressionBank.LevelUp += level => { if (!ProgressionBank.InOfflineMode(Settings.Current)) DiscordRpc?.UpdateLevel(level); };
                // WPF ProgressionService.cs:296-302: the opt-in community post for a milestone level (online only).
                ProgressionBank.LevelUp += level => AnnounceLevelUp(level, Platform.AccountSeed.Discord);
                // WPF SkillTreeService.OnLevelUp:636: a level-up Sparkle counts toward the lifetime earned stat.
                ProgressionBank.SkillPointsAwarded += points => Achievements?.TrackSkillPointsEarned(points);
                // After the version seed (the proxy client's headers carry it). Fail closed; the
                // startup validate runs on the UI thread as WPF's does (App.xaml.cs OnStartup).
                // WPF App.xaml.cs:2856. Start() arms nothing without a cached ceremony timestamp.
                StartDescentCountdown();
                Descent = new Services.Descent.DescentService
                {
                    ProgressionReceived = (level, xp, season, epoch) =>
                        AdoptServerProgression(level, xp, season, epoch, () => desktop.MainWindow as Views.Windows.MainShellWindow),
                };
                // WPF MainWindow.Marquee.cs:688: the server announcement check, 7 s after the shell opens.
                // A sandbox never reaches the real proxy (the dailyFree rule above).
                if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CCP_USERDATA_DIR")))
                {
                    Views.Windows.MainShellWindow.IntakeNudgeArmed = true;
                    Views.Windows.MainShellWindow.AnnouncementClient = () => new V2AuthService();
                    // WPF MainWindow.JustDrop.cs:66: the Just Drop door flag, 9 s after startup.
                    Views.Windows.MainShellWindow.JustDropAvailabilityCheck = Services.JustDrop.JustDropService.RefreshAvailabilityAsync;
                }
                // A restored profile can pay a web claim during startup, before later splash steps.
                Achievements = new AchievementEngine(new AchievementStore(AchievementsPath));
                _achievementSaveTimer?.Stop();
                _achievementSaveTimer = StartAchievementAutosave(Achievements);
                SeedAchievementXp(Achievements);
#if DEBUG
                Platform.SandboxPictures.Install();   // desk runs only: a local Scrolller kit for the race's pictures
#endif
                if (Platform.AccountSeed.Seed())
                {
                    // Unit 7c, with the logout clear: the push, XP banking and its two triggers (WPF
                    // MainWindow OnLevelUp -> sync, ProfileSyncService.AttachXpNudge outside sessions).
                    var sync = Platform.AccountSeed.Sync = Platform.AccountSeed.NewSync(
                        () => Achievements?.Progress?.UnlockedAchievements, () => Sessions?.IsRunning == true);
                    sync.ApplyOnUi = async apply => Dispatcher.UIThread.CheckAccess()
                        ? apply() : await Dispatcher.UIThread.InvokeAsync(apply);
                    WireRecoveredProfileRefresh(sync, () => desktop.MainWindow as Views.Windows.MainShellWindow);
                    // WPF ProfileSyncService: the heartbeat body is also a server tier reading (#4073).
                    sync.HeartbeatIdentityBody = (id, token, body) => Dispatcher.UIThread.Post(() =>
                        Platform.AccountSeed.ApplyHeartbeatTier(id, token, body));
                    SkillPurchase.Current = new SkillPurchase
                    {
                        SyncBeforeRetry = sync.SyncBeforeRetryAsync,
                        PointsSpent = cost => Achievements?.TrackSkillPointsSpent(cost),
                        LifetimeSpentReconciled = total => Achievements?.ReconcileLifetimePointsSpent(total),
                    };
                    SkillPurchase.Current.SkillUnlocked += (_, id) =>
                    {
                        Platform.BarkHead.Engine?.Raise("SkillUnlocked", c => c.Set("skill", id));
                        if (id == Models.PinkRushRules.SkillId) Dispatcher.UIThread.Post(Views.Windows.PinkRushHost.Arm);
                    };
                    CoreProgression.AddXPProvider = ProgressionBank.Add;
                    ProgressionBank.LevelUp += level => sync.PushAsync($"level-up {level}");
                    ProgressionBank.Awarded += (amount, source) =>
                    {
                        if (amount > 0 && Sessions?.IsRunning != true) sync.Nudge($"xp:{source}");
                    };
                    Platform.AccountSeed.RestoreSession();
                    // WPF CheckCloudSettingsRestoreAsync: a fresh settings file arms the welcome-back sheet.
                    Platform.WelcomeBackOffer.Arm(CoreSettings.Service?.WasSettingsFileMissing == true, CorePaths.UserData);
                    Dispatcher.UIThread.Post(async () =>
                    {
                        await Platform.AccountSeed.InitializeAsync();
                        // WPF App.xaml.cs:4887, 4954: a signed-in provider with no V2 identity or token mints one first.
                        await Platform.MergedAccountRecoveryHead.EnsureAuthTokenAsync();
                        await Platform.AccountSeed.ValidateRestoredSessionAsync();
                        (desktop.MainWindow as Views.Windows.MainShellWindow)?.UpdateQuickLoginUI();
                    });
                    // WPF App.xaml.cs:3777,5092: the first look waits 5 s beside the sign-in work, not behind it.
                    Dispatcher.UIThread.Post(async () => await Platform.WelcomeBackOffer.StartupLookAsync());
                }
                // WPF App.xaml.cs:2303: moderation is seeded BEFORE the AI services; RepairLaunchSettings
                // makes the AI provider live (the one seed), so moderation goes first.
                SeedModeration();
                RepairLaunchSettings(Settings);
                // After the version seed: installing / loading a mod checks its MinAppVersion.
                StartMods();
                // Once the active mod is known (its overrides key the entries): decode the art the last
                // launch's first seconds asked for on worker threads, ahead of the shell build that wants it.
                if (SplashOnStartup) Helpers.StartupArt.Start(StartupArtManifest, Helpers.ModArt.PrewarmOverride, Helpers.ModArt.Prewarm, Helpers.StartupArt.StockList);
                // Every panic opens Circe's Tab safety hold through this one seam (PanicSurfaces, PanicWatchdog,
                // a controller's trigger_panic in Core RemoteCommands).
                ConditioningControlPanel.Services.Safety.PanicChasterHold.Service = () => Platform.ChasterHead.Service;
                // WPF App.xaml.cs:2513 (App.Chaster). After the version seed: it is the User-Agent.
                try
                {
                    Platform.ChasterHead.Service = Platform.ChasterHead.Create(
                        Environment.GetEnvironmentVariable("CCP_USERDATA_DIR"), Environment.GetEnvironmentVariable(Platform.ChasterHead.EnvVar));
                    // WPF :3149-3150: the daily settle (a minute in, then every ten) and the hooks.
                    // A sandbox settles only against its loopback fake: ChasterHead routes fail closed.
                    Platform.ChasterHead.Service.StartSettle();
                    Platform.ChasterHead.Attach(Platform.ChasterHead.Service, Quests);
                }
                catch (Exception ex) { Serilog.Log.Warning(ex, "[Chaster] service could not be built"); }
                // WPF App.xaml.cs FRIENDS: no request at build; a new identity is the sign-in moment to poll now.
                try
                {
                    var friends = Platform.FriendsHead.Create(
                        Environment.GetEnvironmentVariable("CCP_USERDATA_DIR"), Environment.GetEnvironmentVariable(Platform.FriendsHead.EnvVar));
                    if (friends != null)
                    {
                        Platform.FriendsHead.Service = friends;
#if DEBUG
                        // WPF App.xaml.cs:3287: CCP_DARES_PREVIEW=1 shows three fake friends while the real list is empty or signed out.
                        if (Services.Dares.PreviewDaresService.Enabled) Platform.FriendsHead.Service = new Services.Dares.PreviewFriendsService(friends);
#endif
                        // WPF App.xaml.cs:2979: the feed listens to the service from startup on.
                        try { Platform.FriendsHead.Feed = global::ConditioningControlPanel.Services.Friends.FriendsFeed.CreateForApp(friends, () => Platform.FriendsHead.Identity()?.UnifiedId); }
                        catch (Exception exFeed) { Serilog.Log.Debug("[Friends] feed failed to start: {E}", exFeed.Message); }
                        CoreAccount.UnifiedIdentityChanged += (_, _) => friends.Kick();
                        friends.Start(new Platform.FriendsHead.Timer());
                        // WPF App.xaml.cs:2991 LEASH: rides the friends poll (report out, block in, 20 s while leashed).
                        try
                        {
                            Platform.LeashHead.Start(friends, Environment.GetEnvironmentVariable("CCP_USERDATA_DIR"),
                                Environment.GetEnvironmentVariable(Platform.FriendsHead.EnvVar));
                        }
                        catch (Exception exLeash) { Serilog.Log.Warning(exLeash, "[Leash] service could not be built"); }
                        // WPF App.xaml.cs:3160: what a delivery does when it lands (the knock card).
                        Platform.FriendsLanding.Start();
                    }
                }
                catch (Exception ex) { Serilog.Log.Warning(ex, "[Friends] service could not be built"); }
                Platform.LeashHead.StartDemoIfAsked();   // Debug + sandbox only (WPF CCP_LEASH_DEMO)
                // WPF App.xaml.cs V2Purchase: pure constructor, the counter is read when a Get it row shows.
                // The cache is per account (WPF MainWindow.Login.cs:128/316 Invalidate on sign-in/out).
                if (Platform.V2PurchaseHead.Create(Environment.GetEnvironmentVariable("CCP_USERDATA_DIR"),
                        Environment.GetEnvironmentVariable(Platform.V2PurchaseHead.EnvVar)) is { } v2Purchase)
                {
                    Platform.V2PurchaseHead.Service = v2Purchase;
                    CoreAccount.UnifiedIdentityChanged += (_, _) => v2Purchase.Invalidate();
                }
                Platform.SparklesHead.Service = Platform.SparklesHead.Create(
                    Environment.GetEnvironmentVariable("CCP_USERDATA_DIR"),
                    Environment.GetEnvironmentVariable(Platform.V2PurchaseHead.EnvVar));
#if DEBUG
                // CCP_SHOP_PREVIEW=1: the counter answers from a local preview file and feeds the worn looks.
                WireShopPreview();
#endif
                // WPF App.xaml.cs:3010-3013: the task runner the gate's action starts.
                try { Platform.LeashTaskHost.Start(Platform.LeashHead.Service as ConditioningControlPanel.Services.Leash.LeashService); }
                catch (Exception exRunner) { Serilog.Log.Warning(exRunner, "[Leash] task runner could not be built"); }
                // WPF App.xaml.cs:2940-2968. EnsureBaselineAsync keeps WPF's rules: no-op on a full
                // install, under a debugger, in offline mode, or when nothing is missing. A Linux dev
                // build never reads as a full install (flashes_audio is not shipped here), so an
                // undebugged run with Bambi Sleep active fetches; sandbox runs point it at a loopback
                // server with CCP_CONTENT_BASE_URL.
                try
                {
                    var releaseContent = new ReleaseContentService();
                    StartReleaseContent(releaseContent);
                    if (SkipStartupFetch(Environment.GetEnvironmentVariable("CCP_USERDATA_DIR"), Environment.GetEnvironmentVariable("CCP_CONTENT_BASE_URL")))
                        Serilog.Log.Information("ReleaseContent: sandboxed profile without a loopback CCP_CONTENT_BASE_URL - startup fetch skipped");
                    else _ = System.Threading.Tasks.Task.Run(async () =>
                    {
                        try { await releaseContent.EnsureBaselineAsync(); }
                        catch (Exception ex) { Serilog.Log.Warning(ex, "ReleaseContent: baseline check failed"); }
                    });
                }
                catch (Exception ex)
                {
                    Serilog.Log.Error(ex, "Failed to initialize ReleaseContentService - downloaded content unavailable this session");
                }
                // WPF App.xaml.cs:915 CleanupStaleTempFiles: decrypts a crash or kill left behind. A sandbox
                // sweeps only its own assets, never the shared system temp another instance may be using.
                var sandboxed = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CCP_USERDATA_DIR"));
                try { ContentPackStore.SweepStaleTemps(Path.Combine(CorePaths.EffectiveAssets, ".temp"), sandboxed ? null : Path.GetTempPath()); }
                catch (Exception ex) { Serilog.Log.Debug("Stale pack temp sweep failed: {E}", ex.Message); }
                // WPF App.xaml.cs:1083-1093 (the last installer download) and :2645-2655 UpdateService.CleanupOldPackages
                // (legacy Velopack temp, old single-file extraction folders) in the background. Never in a sandbox.
                if (!sandboxed)
                {
                    Platform.StaleCaches.SweepUpdateDownloads(Platform.AppUpdater.DownloadDir);
                    var exeName = Path.GetFileNameWithoutExtension(Environment.ProcessPath);
                    _ = Task.Run(() => Platform.StaleCaches.CleanupOldPackages(Path.GetTempPath(), exeName));
                }
                try
                {
                    StartContentPacks(new ContentPackStore(), Environment.GetEnvironmentVariable("CCP_USERDATA_DIR"),
                        Environment.GetEnvironmentVariable(Platform.FriendsHead.EnvVar));
                }
                catch (Exception ex) { Serilog.Log.Error(ex, "Failed to initialize ContentPackStore - content packs unavailable this session"); }
                // WPF App.xaml.cs:2832-2862: video (0.5) then effects (0.6), the labels WPF shows at this stage.
                await step(0.5, "Initializing video service...");
                WireBrainDrainQuestMinutes();
                // Real audio through LibVLC, seeded only if libvlc loads. If it is missing,
                // CoreAudio stays unseeded: every clip "finishes" at once and nothing plays.
                // Console as well as Serilog: this head configures no Serilog sink yet.
                try
                {
                    var vlcClock = System.Diagnostics.Stopwatch.StartNew();
                    Platform.LibVlcAudio vlc;
                    if (nativeVlc is null) vlc = new Platform.LibVlcAudio();
                    else
                    {
                        // Never .Result here: the await leaves the UI thread free while the plugins load.
                        var native = await nativeVlc;
                        StartupTrace("STARTUP", $"LibVLC built off the UI thread in {native.ElapsedMs} ms, waited {vlcClock.ElapsedMilliseconds} ms");
                        vlc = new Platform.LibVlcAudio(native);
                    }
                    StartupTrace("STARTUP", $"LibVLC created in {vlcClock.ElapsedMilliseconds} ms");
                    vlc.Seed();
                    Platform.BrainDrainPlayer.Instance = new Platform.BrainDrainPlayer(vlc.PrepareVoice);
                    CoreEngine.StartBrainDrain = Platform.BrainDrainPlayer.Instance.Start;
                    // Ducking crash journal (Linux): restore what a dead run left ducked, then journal every duck.
                    vlc.StartDuckJournal(Path.Combine(CorePaths.UserData, Platform.DuckRecovery.PulseFileName));
                    // A device change re-arms a tripped output breaker at once (WPF AudioService.Playback.cs:466).
                    vlc.StartEndpointWatcher();
                    // Mind wipe plays through the same LibVLC (WPF App.MindWipe, App.xaml.cs:385).
                    new Platform.MindWipePlayer(vlc.PlayMindWipeVoice, vlc.PrepareVoice) { CleanSlate = secs => Achievements?.TrackMindWipeDuration(secs) }.Seed();
                    Console.WriteLine("[Audio] LibVLC seeded CoreAudio");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[Audio] LibVLC unavailable, audio disabled: {ex.Message}");
                    Serilog.Log.Warning(ex, "[Audio] LibVLC unavailable; audio disabled on this head");
                }
                // WPF App.xaml.cs:269-271: the transfer cache's pool, its animated-webp test and its video engine.
                ConditioningControlPanel.Services.Transfer.AssetCompressionPlanner.ActivePool = ConditioningControlPanel.Services.Chaos.GameMediaManifest.EnumerateActive;
                ConditioningControlPanel.Services.Transfer.AssetCompressionPlanner.IsAnimatedWebp = ConditioningControlPanel.Services.Arcademy.ArcademyLocalAssets.IsAnimatedWebpFile;
                Platform.VideoTranscodeEngines.Install();
                _winterSounds ??= new Platform.WinterSounds();
                // WPF App.xaml.cs:3469: the audio player with a playlist, its own player, list and level from the
                // settings. Cheap; nothing opens until the first Play (no libvlc = no track opens).
                try { AudioPlaylist = new Platform.AudioPlaylistService(); }
                catch (Exception ex) { Serilog.Log.Warning(ex, "Audio playlist player failed to start"); }
                // WPF App.xaml.cs:3630: a Deeper enhancement rides the playlist track (embedded, sidecar or library).
                Platform.Deeper.PlaylistEnhancementBridge.Install();
                // Speech: Core Vosk engine over parec, seeding CoreSpeech (model is a drop-in, no download).
                try { Platform.PulseMicSource.Seed(); }
                catch (Exception ex) { Serilog.Log.Warning(ex, "[Speech] engine unavailable on this head"); }
                // Webcam: this head has a tracking engine (WPF: Webcam != null). OpenCV/models/camera load at
                // Start, which fails with a message; revoke keeps all four of the consent dialog's promises.
                CoreWebcam.IsAvailableProvider = () => true;
                CoreWebcam.RevokeConsentAction = Platform.WebcamTracker.RevokeConsent;
                _ = Task.Run(Platform.WebcamTracker.DeleteLeftovers);
                _gazeDrift = new Platform.GazeDriftCorrection(Platform.WebcamTracker.Instance, Settings.Current);
                SeedDeeperEnhancements();
                await step(0.6, "Initializing effects...");
                // The plain engine (Start/Stop) is CoreEngine; the one SessionRunner seeds
                // IsSessionRunningProvider, so the feature lock fires for a session, not a plain Start.
                CoreSession.IsEngineRunningProvider = () => CoreEngine.IsRunning;
                Sessions = new SessionRunner(new SessionLogService())
                {
                    // Main 8a89eaeb0: the crash journal (healed above at the next launch).
                    JournalDir = CorePaths.UserData,
                    // Main 8fe2a80a0: a Takeover pulse hands its boosted tint back before the snapshot.
                    SettleBeforeSnapshot = () => Views.Windows.MainShellWindow.Current?.SettleAutonomyPulses(),
                    NoteFeatureDayEvent = ev => FeatureDayLog?.Note(ev),
                };
                // WPF App.IsSessionRunning setter: the panel stands down while a session runs.
                Sessions.Started += Controls.AmbientFxCanvas.Env.SyncShowRunning;
                Sessions.Stopped += (_, _) => Controls.AmbientFxCanvas.Env.SyncShowRunning();
                Sessions.Started += Services.Season.WinterSeason.RaiseChanged;
                Sessions.Stopped += (_, _) => Services.Season.WinterSeason.RaiseChanged();
                // WPF SessionEngine.cs:1766: the restored settings go through ApplySessionSettings ->
                // LoadSettings, which refreshes the Takeover voice hint (TakeoverVoiceHint).
                Sessions.Stopped += (_, _) => Views.Tabs.TakeoverVoiceHint.NoteSettingsReloaded();
                IntakePunchCard = new IntakePunchCardService();
                WireIntakeSessionCredit(Sessions);
                // WPF Services/Session/SessionEngine.cs:396: clear session presence on every stop.
                Platform.FriendsHead.WatchSessionStop(Sessions);
                // WPF App.xaml.cs:2566: the media recap. FlashOverlay feeds images; the video scheduler feeds clips.
                MediaHistory = new MediaHistoryService();
                if (CoreEngine.Video is { } recapVideo)
                    recapVideo.VideoStarted += () => RecordStartedVideo(recapVideo.LastVideoPath, MediaHistory, Sessions?.SessionLog);
                //
                // WPF App.xaml.cs:2929,3069: achievements (0.75) before companion (0.85); the bar never runs back.
                await step(0.75, "Loading achievements...");
                // WPF App.xaml.cs:2690: built unconditionally, UseCompanionBrain decides per send. The bark
                // echo is attached by Platform.BarkHead.Start below; command executor and
                // activities are CompanionEffects (seeded below). SeedMemorySignals seeds UserMessageSent for the memory
                // chat counter; NotifyUserMessageSent also credits the companion-chat achievements.
                SeedMemorySignals();
                try { if (Ai != null) Brain = new ConditioningControlPanel.Services.Companion.Brain.CompanionBrain(Ai); }
                catch (Exception ex) { Brain = null; Serilog.Log.Error(ex, "CompanionBrain: initialization failed, falling back to the stateless AI path"); }
                SeedCompanionTubeSeams();
                CompanionEffects.Seed();
                // WPF App.xaml.cs:554 / 2786 / 2816: legacy adapters route through the brain, a brain wipe also
                // clears the legacy local transcript, and a Local user gets the model warmed up in the background.
                ConditioningControlPanel.Services.AIService.AiServiceStrategy.BrainProvider = () => Brain;
                // WPF App.xaml.cs:573 (#1079): warm-up may bring up `ollama serve` (PATH lookup off Windows).
                ConditioningControlPanel.Services.AIService.LocalAiService.EnsureServerRunning =
                    host => ConditioningControlPanel.Services.AIService.OllamaSetupService.EnsureServerRunningAsync(host);
                ConditioningControlPanel.Services.Companion.Brain.CompanionBrain.ClearLegacyLocalHistoryHook =
                    () => (Ai as ConditioningControlPanel.Services.AIService.AiServiceStrategy)?.ClearLocalHistory();
                if (Ai is ConditioningControlPanel.Services.AIService.AiServiceStrategy strategy)
                    _ = Task.Run(async () => { try { await strategy.WarmUpLocalAsync(); } catch (Exception ex) { Serilog.Log.Debug("WarmUpLocal: {E}", ex.Message); } });

                // Guided tours (WPF App.Tutorial): the head's TutorialService behind the CoreTutorial
                // seam every page already calls; PanicSurfaces "tour" ends a tour at once.
                Tours.TutorialHead.Seed();

                await step(0.85, "Initializing companion...");
                // Achievements: the Core engine over the same achievements.json WPF uses, seeded the
                // way WPF App.xaml.cs:384/:394 seeds the two unlock seams. Unlocked is raised on the
                // caller's thread; the popup hops to the UI thread as WPF's DispatcherHelper does.
                // The engine itself is created before AccountSeed.Seed (restack b08, #4544).
                Platform.LoginStreakHead.Start(Achievements, CoreSettings.Current);
                var seasonEngine = Achievements;
                void CheckSeasonActivity()
                {
                    if (!ReferenceEquals(Achievements, seasonEngine) || Settings is not { } live) return;
                    try { NoteSeasonActivity(live, seasonEngine.Progress, DateTime.UtcNow); }
                    catch (Exception exSeason) { Serilog.Log.Warning(exSeason, "Season activity write failed"); }
                }
                CheckSeasonActivity();
                _achievementSaveTimer?.Stop();
                _achievementSaveTimer = StartAchievementAutosave(Achievements, CheckSeasonActivity);
                WireAchievementUnlocks(Achievements);
                _achievementEffectsTimer?.Stop();
                _achievementEffectsTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                _achievementEffectsTimer.Tick += (_, _) =>
                {
                    Achievements?.CheckEffectCombinations(CoreSettings.Current);
                };
                _achievementEffectsTimer.Start();
                var chatBackfillWasComplete = Achievements.Progress.CompanionChatBackfilled;
                var dirtyBeforeChatBackfill = Achievements.IsDirty;
                BackfillCompanionChatCount(Achievements, Brain);   // WPF GamificationBridge.Start:132
                DeferEmptyBackfillSave(Achievements, dirtyBeforeChatBackfill);
                SaveNonEmptyChatBackfill(Achievements, chatBackfillWasComplete);
                SeedCompanionRecall();
                WardrobeCatalog.ProgressProvider = () => Achievements?.Progress;
                // WPF App.xaml.cs:2662: the Spiral rail day log, once Achievements and Settings are up.
                // Its loss must not cost the launch.
                SwitchDayLog(CoreSettings.Current.UnifiedId ?? Platform.AccountSeed.LastKnownUnifiedId, startup: true);
                // WPF ProfileSyncService.cs:2187: minutes another device banked belong to other days, not today.
                ProfileAdopt.ConditioningMinutesLifted -= RebaselineDayLogAfterCloudMerge;
                ProfileAdopt.ConditioningMinutesLifted += RebaselineDayLogAfterCloudMerge;
                CoreProgram.UnlockAchievementProvider = id => Achievements?.TryUnlock(id);
                // WPF App.xaml.cs: the invite ladder's badges and the invites wire (friends' proxy and
                // door; a sandbox reaches only a loopback CCP_FRIENDS_API_URL, else nothing is sent).
                Services.Invites.InviteRewards.UnlockedProvider = () => Achievements?.Progress?.UnlockedAchievements;
                Services.Invites.InviteRewards.TryUnlockProvider = id => Achievements?.TryUnlock(id) == true;
                Platform.FriendsHead.SeedInvites(
                    Environment.GetEnvironmentVariable("CCP_USERDATA_DIR"), Environment.GetEnvironmentVariable(Platform.FriendsHead.EnvVar));
                // WPF App.xaml.cs:462 StakeAppHooks.Seed: the stakes' Chaster gate, loss row and wallet (the wire rides the invites door above).
                Platform.StakeHead.Seed();
                // WPF App.xaml.cs:3642: the local preview only in a DEBUG build started with CCP_DARES_PREVIEW=1.
                var daresPreview = false;
#if DEBUG
                daresPreview = Services.Dares.PreviewDaresService.Enabled;
#endif
                try { if (Sessions != null) Platform.DareHead.Start(daresPreview); }
                catch (Exception ex) { Serilog.Log.Warning(ex, "Dares startup failed"); Platform.DareHead.Shutdown(); }
                CoreProgression.TrackBubbleCountResultProvider = correct => Achievements?.TrackBubbleCountResult(correct);
                CoreProgression.TrackBubbleCountGameStartedProvider = () => Achievements?.TrackBubbleCountGameStarted();
                CoreProgression.TrackBubbleCountCompletedProvider = () => Quests?.TrackBubbleCountCompleted();
                // WPF MantraService's App.Quests / App.Chaster reads (seeded in WPF App.xaml.cs the same way).
                CoreProgression.TrackMantraCompletedProvider = () => Quests?.TrackMantraCompleted();
                MantraService.ChasterNote = reps => { try { Platform.ChasterHead.Service?.Note("mantra", reps); } catch (Exception ex) { Serilog.Log.Debug(ex, "[Chaster] mantra hook"); } };
                // WPF AchievementService.TrackVideoWatched -> App.Quests.TrackVideoMinutes.
                CoreProgression.TrackVideoWatchedProvider = sec => Quests?.TrackVideoMinutes(Achievements?.TrackVideoWatched(sec) ?? sec / 60.0);
                CoreProgression.TrackAttentionCheckProvider = passed =>
                {
                    if (passed) { Achievements?.TrackAttentionCheckPassed(isVideo: true); return; }
                    // WPF (7e14c2870): one failed check books "attention" ONCE. Booking it for both
                    // trackers charged one failure twice (+10:00, more with heat on).
                    Achievements?.TrackAttentionCheckFailed();
                    ChasterNote("attention");
                    Achievements?.TrackVideoAttentionCheckFailed();
                    // WPF App.Companion?.OnAttentionCheckFailed(): the Trainer's -25 XP.
                    if (Services.Companion.CompanionPerks.ApplyAttentionFailPenalty(CoreSettings.Current))
                    {
                        CoreSettings.Save();
                        Serilog.Log.Information("Trainer penalty: -25 XP for attention check fail. Current XP: {XP:F1}", CoreSettings.Current.ActiveCompanionProgress.CurrentXP);
                    }
                };
                SeedLevelAchievements(Achievements);
                Platform.ActivityIdleSource.Start();   // WPF App.xaml.cs:2864: the tracker runs before the bark sources hear its flip
                StartQuests();
                // WPF SessionEngine's EMI Desk raise points; after StartQuests so firstSessionEver reads the
                // start the achievement tracker has already counted.
                if (Sessions != null) Views.Windows.EmiDesk.EmiSessionMoments.Attach(Sessions);
                Platform.CompanionHead.Start();   // WPF App.Companion: switch seams, companion XP, drain, level-up
                Platform.BarkHead.Start();        // WPF App.Bark (App.xaml.cs:313/336/604/2826): rules, gate, sources
                // WPF App.xaml.cs:290: a game.* palette row is listed only when this head can start it.
                SettingsPaletteIndex.GameAvailableProvider = Views.Windows.LauncherWindow.CanStartGame;
                // Owner 2026-12-09 (the full 1 to 1): Studio > Wallpaper runs on this head (Platform/WallpaperHead), so the
                // door is open on Windows and Linux; a Linux desktop with no wallpaper interface says so on the page.
                SettingsPaletteIndex.WallpaperDoorAvailableProvider = () => true;
                // WPF App.xaml.cs:312: the race's door asks this head's prize store (P31).
                ConditioningControlPanel.Services.Race.RacingAccess.IsGrantedProvider = id => Platform.PrizeOwnership.IsGranted(id);
                // WPF App.xaml.cs:313: the race charts a track through this head's decoder (LibVLC, not NAudio).
                ConditioningControlPanel.Services.Race.TrackDecoder.DecodeProvider = Views.Games.RaceTrackPlayer.Decode;
                // WPF DeeperEditorWindow.xaml.cs:1198 uses the same Core peaks cache.
                ConditioningControlPanel.Services.Deeper.AudioWaveformCache.Decoder = Views.Games.RaceTrackPlayer.DecodeWaveform;
                ConditioningControlPanel.Services.Deeper.AudioWaveformCache.DecoderCacheTag = "|source-pcm16-v1";
                // WPF App.xaml.cs:513 (main 03af6e8bb): a preset that switches the online selection re-deals every channel.
                ConditioningControlPanel.Services.AssetPresetService.OnlineChannelsReset = ConditioningControlPanel.Services.Fyp.Online.FypOnlineCoordinator.ResetAllChannels;
                // programs-3a decision: refuse programs whose required tasks this head never raises
                // (WPF leaves it unseeded = all available). Seeded before the service so it is never unset.
                CoreProgram.TaskAvailableProvider = Platform.ProgramCapabilities.IsAvailable;
                Programs = new Services.Program.ProgramService();
                // WPF App.xaml.cs:3039-3044: follows Programs (subscribes to ChapterCompleted, silent catch-up
                // of everything banked, before the session catalogue below reads CustomSessions).
                ProgramRewards = new Platform.ProgramRewardService(Programs);
                Platform.ChasterHead.AttachPrograms(Programs);   // WPF ChasterHooks.cs:65-69
                CoreQuests.TrackProgramVerifierProvider = (category, amount) => Programs?.TrackVerifier(category, amount);   // WPF App.xaml.cs:413

                // WPF App.xaml.cs:447: ritual photos file through the roadmap. Lazy - the shell creates its
                // RoadmapService on first use, so DisposeRoadmapIfCreated keeps its contract.
                CoreProgram.RoadmapProvider = () => Views.Windows.MainShellWindow.Roadmap;
                // CoreProgram's pack-video provider is seeded by StartContentPacks.
                // HasPremiumProvider is seeded by AccountSeed.Seed(); NotifyProvider below, once the
                // shell's toast host exists.

                // CoreAccount and CoreEntitlement are seeded by Platform.AccountSeed.Seed() (the
                // Patreon/SubscribeStar gates, WPF App.xaml.cs:487-488). If the providers cannot be
                // built, Seed() returns false and both seams stay unseeded: signed out and NOT
                // entitled, because an entitlement seam that failed open would hand every Linux
                // user the paid tier.
                //
                // CoreSpeech is deliberately left unseeded: there is no speech engine on this head
                // yet, and the seam's unseeded answers (no mic, empty device list, NotProbed) are
                // exactly what that is. Seeding it with anything else would be a lie.

                // Open the session catalogue only on the ordinary desktop path. A failed load must
                // not leak the manager that may already contain built-ins into the shell: the custom
                // folder can fail after built-in files have been read, so publish only a fully loaded
                // candidate and keep the parameterless hardcoded rack as the fallback.
                SessionManager? sessions = null;
                try
                {
                    var candidate = CreateSessionManager();
                    candidate.LoadAllSessions();
                    sessions = candidate;
                }
                catch (Exception ex)
                {
                    Serilog.Log.Warning(ex, "Session catalogue could not be loaded; showing built-in fallback");
                }

                await step(0.95, "Opening main window...");
                // WPF decides with `Welcomed && !FirstRunClaimedThisLaunch`: the shell's constructor
                // claims Welcomed on a fresh install, so read it before the shell exists.
                bool welcomed = Settings.Current.Welcomed;
                // Before the shell builds any web view (follow-up 130).
                Platform.AppUpdater.DecideHomeProfileNotice(CorePaths.UserData, OperatingSystem.IsWindows());
                desktop.MainWindow = Views.Windows.MainShellWindow.CreateForLaunch(sessions);
                // WPF CenterOnPrimaryScreen, with the Linux default size (Views/Windows/MainShellWindow.WorkAreaFit.cs).
                (desktop.MainWindow as Views.Windows.MainShellWindow)?.PlaceForFirstShow();
                if (global::Avalonia.Controls.ControlExtensions.FindControl<global::Avalonia.Controls.Panel>(desktop.MainWindow, "NotificationHost") is { } toastHost)
                    Notifications.AttachHost(toastHost);

                // The two toast seams, as WPF App.xaml.cs:390 and :453 seed them.
                CoreProgram.NotifyProvider = (message, kind, duration) => global::Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                    Notifications.Show(message,
                        Enum.TryParse<Helpers.NotificationType>(kind, out var t) ? t : Helpers.NotificationType.Info,
                        duration));
                // WPF App.xaml.cs:505: the Reconnect answer for gates (Core PatreonReconnectRule).
                TierGate.ReconnectIsTheAnswerProvider = Views.Windows.MainShellWindow.ReconnectIsTheAnswerNow;
                var shell = (Views.Windows.MainShellWindow)desktop.MainWindow;
                // WPF App.xaml.cs:3780-3781 starts the pending-outcome report + background update check during service
                // init (then its own 500 ms), not after the first frame; this is the first point with a shell to own it.
                _ = Platform.AppUpdater.StartupAsync(shell);
                Platform.AfterFirstFrame.Schedule(shell, StartRichPresence);
                Platform.AfterFirstFrame.Schedule(shell, shell.BuildStudioWhenResting);
                // Windows: the 7.4.7 T&C save, read once in the background 20 s after the first frame (TcLegacySaveReader).
                Platform.AfterFirstFrame.Schedule(shell, Platform.TcLegacySaveReader.ScheduleAfterStart);
                CoreEngine.StartedHook = shell.OnEngineStarted;
                CoreEngine.StoppedHook = shell.OnEngineStopped;
                Sessions.Ticked += shell.OnSessionTick;
                Sessions.SessionLog.LogReady += shell.OnSessionLogReady;
                // WPF App.xaml.cs:529 (main fbe161de2): "See tiers" opens the vault gate card at the tier this door needs.
                CoreEntitlement.ShowDeniedHandler = verdict => global::Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                    shell.ShowTierDenied(verdict, Notifications));
                // WPF App.xaml.cs:618 (ArcademyHostService.DoorAvailable): the card shows once the Arcademy host is registered.
                Models.ExclusiveFeature.ArcademyDoorProvider = () => Views.Games.GameWindow.Games.ContainsKey("arcademy");
                // WPF App.xaml.cs:289: the palette row and the Premium card read the server door flag.
                SettingsPaletteIndex.JustDropDoorAvailableProvider = () => Services.JustDrop.JustDropService.DoorAvailable;
                Models.ExclusiveFeature.JustDropDoorProvider = SettingsPaletteIndex.JustDropDoorAvailable;
                Models.ExclusiveFeature.BreakoutFullProvider = () => TierGate.RequiresLab(Loc.Get("launcher_game_breakout_title")).Allowed;
                // WPF MainWindow.xaml.cs:484 (the ? box rolled over or its override landed) and
                // OnPatreonTierChanged: both move the veils, the Play bands and the lapse pass.
                // WPF MainWindow.xaml.cs:486 / UpdatePatreonUI also repaint the vault (RefreshExclusivesTab).
                var RepaintVeils = WireDailyRepaints(dailyFree, shell);
                // WPF NavPremiumTags.cs:118 / Lab.cs:435: a spent or refunded pass moves the star and the vault.
                // Not RepaintVeils: that persists the lapse pass, and sign-in/out raises this at startup.
                IntakePass.PassStateChanged += (_, _) => Dispatcher.UIThread.Post(() =>
                {
                    shell.RefreshExclusivesTab();
                    shell.RefreshNavPremiumTags();
                });
                Platform.AccountSeed.GraceClosed += RepaintVeils;   // WPF MainWindow.OnGraceClosed
                if (Platform.AccountSeed.Patreon is { } patreonSub) patreonSub.TierChanged += (_, _) => RepaintVeils();
                if (Platform.AccountSeed.SubscribeStar is { } substarSub) substarSub.TierChanged += (_, _) => RepaintVeils();
                // WPF App.xaml.cs: Patreon.TierChanged += EvaluateBridgeAsync. A Prime change opens or closes the VR home bridge.
                if (Platform.AccountSeed.Patreon is { } vrPatreon) vrPatreon.TierChanged += (_, _) => _ = Vr?.EvaluateBridgeAsync();
                if (Platform.AccountSeed.SubscribeStar is { } vrSubstar) vrSubstar.TierChanged += (_, _) => _ = Vr?.EvaluateBridgeAsync();
                Views.Controls.Invites.InvitePanel.ArmExpiry(); // WPF MainWindow.Patreon.cs: a running invite week's end repaints
                // OnLastWindowClose counts overlay windows too: closing the shell must take the
                // desktop overlays and their schedules down, or the process lives on UI-less.
                // WPF RequestExit (MainWindow.Launcher.cs:126) stops the engine first: the lock-card
                // schedule would otherwise keep the process alive.
                desktop.MainWindow.Closed += (_, _) =>
                {
                    Serilog.Log.Information("Shell closed: stopping the session and the engine");
                    CoreEngine.StartedHook = null;
                    CoreEngine.StoppedHook = null;   // the shell is gone; do not repaint it
                    Platform.DareHead.StopForSafety();
                    Sessions.Ticked -= shell.OnSessionTick;
                    Sessions.SessionLog.LogReady -= shell.OnSessionLogReady;
                    Sessions.Stop();   // restores the pre-session settings before exit
                    CoreEngine.Stop();
                    StopDesktopOverlays();
                    Views.Overlays.CornerGifOverlay.StopAll();   // WPF CornerGifService.OnMainWindowClosing / OnExit
                    Views.Overlays.SpeakCueOverlay.CloseActive();   // a topmost window must not outlive the shell
                    Views.Windows.LockCardWindow.ForceResetQueue();   // nothing queued outlives the shell
                    Views.Windows.LockCardWindow.ForceCloseAll();
                    CloseCardsWithShell();
                };
                // WPF App.xaml.cs:2602: restore at ApplicationIdle, once startup has settled (#709).
                Dispatcher.UIThread.Post(() =>
                {
                    try { Views.Overlays.CornerGifOverlay.RestoreOnStartup(shell); }
                    catch (Exception ex) { Serilog.Log.Error(ex, "Deferred corner-GIF restore failed"); }
                }, DispatcherPriority.ApplicationIdle);
                // Boot surface (WPF App.xaml.cs:3403-3419): the launcher, a game or the panel. A boot
                // into the launcher shows the panel unactivated and off the taskbar only so its Opened
                // work runs (WPF ShowHiddenForBoot), then RouteBoot tucks it away. A Lockdown in force
                // keeps the panel up (PanelStartsHidden); any routing failure shows it.
                try
                {
                    Views.Windows.LauncherWindow.Boot = Services.Launcher.LauncherBoot.Decide(desktop.Args, welcomed,
                        Settings.Current.HasAcceptedAgeVerification, Settings.Current.LauncherSkipToPanel);
                }
                catch (Exception ex)
                {
                    Serilog.Log.Warning(ex, "[Launcher] boot decision failed; booting the panel");
                    Views.Windows.LauncherWindow.Boot = Services.Launcher.BootDecision.PanelFirst;
                }
                QueuePendingDeeperFileOpen(shell, desktop.Args);
                RouteHandoffsOnceOpened(shell);
                Dispatcher.UIThread.Post(() =>
                {
                    try { Views.Games.GameWindow.LaunchDtrhFromArgs(desktop.Args); }
                    catch (Exception ex) { Serilog.Log.Warning(ex, "--dtrh launch failed"); }
                    // WPF App.xaml.cs:4105-4234, after --dtrh: --race, --race-track, --race-cloud, --goon, --fyp, --arcademy.
                    Views.Games.GameWindow.LaunchShortcutsFromArgs(desktop.Args);
                }, DispatcherPriority.ApplicationIdle);
                var boot = Views.Windows.LauncherWindow.Boot;
                bool panelHidden = Services.Launcher.LauncherBoot.PanelStartsHidden(boot, Views.Windows.MainShellWindow.LockdownActive);
                Serilog.Log.Information("[Launcher] boot surface {Surface} game {GameId}, panel shown: {Shown}", boot.Surface, boot.GameId, !panelHidden);
                if (panelHidden)
                {
                    shell.PrepareLauncherBoot();
                }
                // Tray: restore, wake, Stop everything (the no-hotkey panic control) and the real Exit.
                try
                {
                    shell.CreateTray();
                    if (!panelHidden && Settings.Current.StartMinimized)
                    {
                        void ToTray(object? s, EventArgs e) { shell.Opened -= ToTray; _ = shell.HideToTrayOnceHeld(); }
                        shell.Opened += ToTray;
                    }
                }
                catch (Exception ex) { Serilog.Log.Warning(ex, "Tray icon unavailable; X closes the app"); }
                if (Views.Windows.MainShellWindow.TrayCheck) shell.RunTrayCheck();
                // The panic key (WPF MainWindow.xaml.cs:363 installs its hook at startup the same way).
                shell.StartPanicKey();
                shell.StartSchedulerClock();
                shell.Opened += (_, _) => shell.StartQuickRecalHotkey();
                shell.Opened += (_, _) => shell.StartPauseKeyPortal();
                // EMI Desk summon chord (WPF MainWindow.xaml.cs:246 arms it from the shell's Loaded).
                shell.Opened += (_, _) => Views.Windows.EmiDesk.EmiDeskService.Instance.ApplyHotkey();
                Views.Windows.EmiDesk.EmiDeskService.Instance.WireAppEvents(shell.Autonomy, Platform.PulseMicSource.Speech, dailyFree);
                // Do-not-disturb reads the foreground app: user32 on Windows (as WPF DoNotDisturbGuard), X elsewhere.
                ConditioningControlPanel.Services.UI.DndGuard.ForegroundProcess = Platform.Win32Windows.ForegroundSource;
                // Linux: one toast naming the distro's install command for any missing runtime library
                // (docs/avalonia-linux-install.html). dlopen off the UI thread; nothing when all load.
                Platform.AfterFirstFrame.Schedule(shell, async () =>
                {
                    if (await System.Threading.Tasks.Task.Run(() => LinuxDependencies.Check(
                        // CCP_LINUX_WEBVIEW=off: web view packages are not missing, they are not wanted.
                        Views.Controls.WebHost.LinuxChoice == "off" ? LinuxDependencies.All.Except(LinuxDependencies.WebViews) : null, audioFailed: Platform.LibVlcAudio.Shared is null)) is not { } missing) return;
                    Serilog.Log.Warning("Missing Linux dependencies: {Text}", missing.Text);
                    var command = missing.Command;
                    Notifications.Show(missing.Text, Helpers.NotificationType.Warning, TimeSpan.FromSeconds(20),
                        command is null ? null : "Copy command",
                        command is null ? null : () => _ = shell.Clipboard?.SetTextAsync(command));
                });
                // The startup art list for the next launch: what the shell, the boot surface and their first
                // repaints loaded. Nothing is recorded without a splash (tests, renders, checks).
                if (Helpers.StartupArt.Recording)
                    DispatcherTimer.RunOnce(() => Helpers.StartupArt.Finish(StartupArtManifest), TimeSpan.FromSeconds(8));
            }
        }

        private static string StartupArtManifest => Path.Combine(CorePaths.UserData, Helpers.StartupArt.ManifestName);

        /// <summary>Stops every desktop overlay and its schedule. <paramref name="final"/> is the shell
        /// closing; the tray's Stop everything passes false so the overlays can be started again.</summary>
        internal static void StopDesktopOverlays(bool final = true)
        {
            Views.Overlays.OverlayPulse.Cancel();
            CoreFlash.Stop();
            Services.Flash.FlashCelebrationVoice.Stop();
            CoreSubliminal.Stop();
            Views.Overlays.FlashOverlay.CloseAll(final);
            Views.Overlays.SubliminalWhisperShow.StopAll();
            Views.Overlays.SubliminalOverlay.CloseAll();
            Views.Overlays.BouncingTextOverlay.Stop();
            Views.Overlays.ChaosFlashOverlay.CloseActive();
            Views.Overlays.CornerGifOverlay.StopAll();
            Views.Overlays.BubbleOverlay.Stop();   // ambient trigger payloads stop with it (BubblePayloadHost)
            Views.Overlays.SpiralOverlay.Stop();
            if (final) Views.Overlays.SpiralOverlay.CloseAll();
            Views.Overlays.PinkFilterOverlay.Stop();   // WPF MainWindow.StartStop.cs:527 Overlay.Stop
            Views.Overlays.BrainDrainOverlay.CloseAll(); // WPF OverlayService.StopBrainDrainBlur :2571
        }

        // WPF ProgressionService.cs:104,162: achievements count settled XP from awards and claims.
        internal static Action<ProgressionBank.XpAward> SeedAchievementXp(AchievementEngine engine)
        {
            Action<ProgressionBank.XpAward> onXp = award => engine.TrackXPEarned(award.Amount);
            ProgressionBank.XPAwarded += onXp;
            return onXp;
        }

        /// <summary>WPF ProgressionService.cs:285 and App.xaml.cs:3174. Returns the handler for tests.</summary>
        internal static Action<int> SeedLevelAchievements(AchievementEngine engine)
        {
            Action<int> onLevel = engine.CheckLevelAchievements;
            ProgressionBank.LevelUp += onLevel;
            var was = engine.SuppressPopups;
            engine.SuppressPopups = true;
            try { engine.CheckLevelAchievements(CoreSettings.Current.PlayerLevel); }
            finally { engine.SuppressPopups = was; }
            return onLevel;
        }

        /// <summary>WPF App.ShowWardrobeRewardToasts (App.xaml.cs:3987): every item gated on this achievement gets an
        /// ItemUnlockedPopup 900ms after the achievement popup, at most three, stacked upward.
        /// Inside the quiet window the column collapses to ONE Inbox row (WPF App.xaml.cs:4200).</summary>
        internal static void ShowWardrobeRewardToasts(Models.Achievement a)
        {
            var rewards = WardrobeCatalog.Items
                .Where(i => string.Equals(i.RequiredAchievementId, a.Id, StringComparison.OrdinalIgnoreCase)).Take(3).ToList();
            if (rewards.Count == 0) return;
            Serilog.Log.Information("Achievement '{Id}' unlocked {Count} wardrobe item(s); queuing item toast(s)", a.Id, rewards.Count);
            void ShowAll()
            {
                for (int i = 0; i < rewards.Count; i++)
                {
                    try { new Views.Windows.ItemUnlockedPopup(rewards[i], i).Show(); }
                    catch (Exception ex) { Serilog.Log.Error(ex, "Failed to show item unlocked popup for: {Id}", rewards[i].Id); }
                }
            }
            Dispatcher.UIThread.Post(() => DispatcherTimer.RunOnce(() => Platform.StartupLadder.PresentOrInbox(new Services.Startup.InboxItem
            {
                Key = "wardrobe-unlock:" + a.Id,
                Glyph = "👗",
                Title = rewards.Count == 1 ? "A new wardrobe item is yours" : rewards.Count + " new wardrobe items are yours",
                Summary = string.Join(", ", rewards.Select(static r => r.Name)),
                Open = ShowAll,
            }), TimeSpan.FromMilliseconds(900)));
        }

        /// <summary>WPF App.OnAchievementUnlocked (App.xaml.cs:4160-4205): popup, wardrobe item toasts,
        /// achievement sound, opt-in community post - in that order. <paramref name="discord"/> is for tests;
        /// startup leaves it null and the seeded account is read at unlock time.</summary>
        internal static void WireAchievementUnlocks(AchievementEngine engine, DiscordAccount? discord = null)
        {
            // WPF AchievementService.cs:69-78: on the UI thread, the unlock event then ONE achievement pattern.
            engine.Unlocked += (_, a) => Dispatcher.UIThread.Post(() =>
            {
                ShowAchievementPopup(a);
                try { AchievementHaptic(); }
                catch (Exception ex) { Serilog.Log.Debug("Achievement haptic failed: {E}", ex.Message); }
            });
            engine.Unlocked += (_, a) => ShowWardrobeRewardToasts(a);
            engine.Unlocked += (_, a) => AnnounceAchievement(a, discord ?? Platform.AccountSeed.Discord);
            engine.BubbleMilestone += total => Dispatcher.UIThread.Post(() => ShowBubbleMilestonePopup(total));
        }

        /// <summary>WPF <c>_ = App.Haptics?.AchievementPatternAsync()</c>: the service gates it (its Achievement rule,
        /// the mixer's HapticsAccess door, panic). Tests swap it.</summary>
        internal static Action AchievementHaptic = () => _ = CoreHaptics.Service?.AchievementPatternAsync();

        /// <summary>WPF AchievementService.ShowBubbleMilestoneNotification (AchievementService.cs:468-490): the
        /// same card the race shows for a crossed hundred (GameWindow.Race.cs RaceCreateMilestonePopup).</summary>
        internal static Func<int, Views.Windows.AchievementPopup> CreateBubbleMilestonePopup = total =>
        {
            var popup = new Views.Windows.AchievementPopup(Loc.GetF("achievement_bubble_milestone_name", total / 100 * 100),
                Loc.Get("achievement_bubble_milestone_flavor"), "bubble_pop.png",
                headerText: Loc.Get("achievement_bubble_milestone_header"));
            global::Avalonia.Controls.ControlExtensions.FindControl<Controls.IconGlyph>(popup, "TxtHeaderIcon")!.Kind = IconKind.Sparkle;
            return popup;
        };

        internal static void ShowBubbleMilestonePopup(int total)
        {
            try { CreateBubbleMilestonePopup(total).Show(); }
            catch (Exception ex) { Serilog.Log.Warning("Bubble milestone popup: {E}", ex.Message); }
        }

        /// <summary>WPF PlayAchievementSound + the DiscordShareAchievements post (App.xaml.cs:4180-4205).
        /// WPF plays SystemSounds.Asterisk: so does Windows here; Linux has no stock one, so the bundled chime2.
        /// The name is always CustomDisplayName-first for privacy, as WPF.</summary>
        internal static Task<bool>? AnnounceAchievement(Models.Achievement a, DiscordAccount? discord)
        {
            Platform.SystemSound.Play(Platform.SystemSound.Kind.Asterisk, "system:achievement", "chime2.mp3", "achievement");
            if (!CoreSettings.Current.DiscordShareAchievements)
            {
                Serilog.Log.Information("Achievement '{Name}' not shared to Discord: DiscordShareAchievements is off", a.Name);
                return null;
            }
            var task = discord?.SendAchievementWebhookAsync(a,
                discord.CustomDisplayName ?? Platform.AccountSeed.Patreon?.DisplayName ?? "Someone",
                CoreAccount.UnifiedUserId, () => CoreSettings.Current.AuthToken, DiscordAccount.ModThemeId(CoreMods.ActiveModId));
            task?.ContinueWith(t =>
            {
                if (t.IsFaulted || t.IsCanceled || !t.Result)
                    Serilog.Log.Warning(t.Exception?.GetBaseException(), "Achievement '{Name}' did NOT post to Discord", a.Name);
            }, TaskContinuationOptions.ExecuteSynchronously);
            return task;
        }

        /// <summary>WPF ProgressionService.SpendXPOnLevels:290-302 with DiscordService.SendLevelUpWebhookAsync: outside
        /// offline mode, with DiscordShareLevelUps on and a milestone level, post the level to the community channel.
        /// The name is always CustomDisplayName-first for privacy, as WPF. Null when nothing is sent.</summary>
        internal static Task<bool>? AnnounceLevelUp(int level, DiscordAccount? discord)
        {
            var s = CoreSettings.Current;
            if (ProgressionBank.InOfflineMode(s) || !s.DiscordShareLevelUps || !ProgressionBank.IsLevelMilestone(level)) return null;
            var task = discord?.SendLevelUpWebhookAsync(level,
                discord.CustomDisplayName ?? Platform.AccountSeed.Patreon?.DisplayName ?? "Someone",
                CoreAccount.UnifiedUserId, () => CoreSettings.Current.AuthToken, DiscordAccount.ModThemeId(CoreMods.ActiveModId));
            task?.ContinueWith(t =>
            {
                if (t.IsFaulted || t.IsCanceled || !t.Result)
                    Serilog.Log.Warning(t.Exception?.GetBaseException(), "Level {Level} did NOT post to Discord", level);
            }, TaskContinuationOptions.ExecuteSynchronously);
            return task;
        }

        internal static void ShowAchievementPopup(Models.Achievement a)
        {
            try { new Views.Windows.AchievementPopup(a.Name, a.FlavorText, a.ImageName).Show(); }
            catch (Exception ex) { Serilog.Log.Error(ex, "Failed to show achievement popup for: {Name}", a.Name); }
            // WPF App.xaml.cs:3701: file quietly, independently of the toast.
            Views.Windows.MainShellWindow.Current?.PostPatronGalleryRow(a);
        }

        // The Linux default creates a directory under home. Resolve it only if it is needed.
        internal static string LaunchAssetsPath(bool linux, string? custom, Func<string> getDefault) =>
            linux && !string.IsNullOrWhiteSpace(custom) && Directory.Exists(custom) ? custom : getDefault();

        private string ResolveEffectiveAssetsPath()
        {
            var customPath = Settings?.Current.CustomAssetsPath;
            if (!string.IsNullOrWhiteSpace(customPath))
            {
                if (Directory.Exists(customPath)) return customPath;
                if (Interlocked.Exchange(ref _warnedMissingCustomAssetsPath, 1) == 0)
                {
                    Serilog.Log.Warning("CustomAssetsPath '{Path}' does not exist — falling back to default assets folder. Imports/extractions will go to the default location.", customPath);
                    // Only recorded here, drained once the shell is open (WPF App.xaml.cs:228).
                    Platform.RemoteMediaOffer.Park("custom-assets-path-missing");
                }
            }
            return DefaultAssetsRoot;
        }

        internal string DefaultAssetsRoot => _defaultAssetsPath ??= DefaultAssetsPath(OperatingSystem.IsLinux(),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), CorePaths.UserData,
            sandboxed: !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CCP_USERDATA_DIR")));

        internal string PeekDefaultAssetsRoot => _defaultAssetsPath ?? DefaultAssetsPath(OperatingSystem.IsLinux(),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), CorePaths.UserData,
            sandboxed: !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CCP_USERDATA_DIR")),
            createIfMissing: false);

        private string? _defaultAssetsPath;

        /// <summary>
        /// The media folder used while CustomAssetsPath is empty. Windows keeps WPF's
        /// UserData/assets; Linux uses ~/ccp media (user request), created with its subfolders on
        /// first use (unless <paramref name="createIfMissing"/> is false, used when peeking before
        /// the user confirms a folder pick). A Linux profile that already has files in UserData/assets
        /// keeps using it - nothing is moved and nothing switches silently. A CCP_USERDATA_DIR sandbox
        /// (tests, live checks), an unknown home or an unreadable legacy folder also keep UserData/assets,
        /// so nothing outside the sandbox is created; so does a home where ~/ccp media cannot be
        /// created (read-only or Flatpak-confined). Decided once per process.
        /// </summary>
        internal static string DefaultAssetsPath(bool isLinux, string home, string userData, bool sandboxed,
            bool createIfMissing = true)
        {
            var legacy = Path.Combine(userData, "assets");
            if (!isLinux || sandboxed || string.IsNullOrWhiteSpace(home)) return legacy;
            try
            {
                if (Directory.Exists(legacy) && Directory.EnumerateFiles(legacy, "*",
                        new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }).Any())
                {
                    Serilog.Log.Information("Media folder: keeping {Legacy} (it already holds files) instead of ~/ccp media", legacy);
                    return legacy;
                }
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "Media folder: could not read {Legacy}; keeping it", legacy);
                return legacy;
            }
            var media = Path.Combine(home, "ccp media");
            if (!createIfMissing) return Directory.Exists(media) ? media : legacy;
            CorePaths.EnsureCustomAssetsDirectories(media);
            if (Directory.Exists(media)) return media;
            Serilog.Log.Warning("Media folder: could not create {Media}; keeping {Legacy}", media, legacy);
            return legacy;
        }

        // WPF App.xaml.cs:4016-4031: queue once, independently of the boot surface (:3626-3641).
        internal static void QueuePendingDeeperFileOpen(Views.Windows.MainShellWindow shell, string[]? args)
        {
            var fileOpen = Services.Deeper.DeeperFileOpen.Parse(args);
            if (fileOpen.Action != null && fileOpen.Path != null)
            {
                // WPF App.xaml.cs:4016-4027 consumes the pending request once.
                void OpenMediaOnce(object? sender, EventArgs e)
                {
                    shell.Opened -= OpenMediaOnce;
                    Dispatcher.UIThread.Post(() => shell.HandlePendingFileOpen(fileOpen.Action, fileOpen.Path), DispatcherPriority.Background);
                }
                shell.Opened += OpenMediaOnce;
            }
        }

        /// <summary>Second launches that arrived during startup are routed once the shell has opened, later ones
        /// as they come (WPF App.xaml.cs:2226-2248 routes through the main window).</summary>
        internal static void RouteHandoffsOnceOpened(Views.Windows.MainShellWindow shell)
        {
            void Route(object? sender, EventArgs e)
            {
                shell.Opened -= Route;
                Handoffs?.Ready(payload => Dispatcher.UIThread.InvokeAsync(
                    () => Views.Windows.LauncherWindow.RouteHandoff(shell, payload)).GetTask());
            }
            shell.Opened += Route;
        }

        /// <summary>The exit save, after Takeover hands back what a pulse borrowed - else a boosted
        /// pink tint is saved as the user's own (WPF StopEngine cancels pulses before the save).</summary>
        internal static void SaveSettingsOnExit(Views.Windows.MainShellWindow? shell, Action save)
        {
            try { shell?.CancelAutonomyPulses(); } catch (Exception ex) { Serilog.Log.Debug("Exit pulse cancel failed: {E}", ex.Message); }
            // WPF SettleTemporarySettingsForExit (WindowChrome.cs:406): a connected controller's strict lock goes back too.
            try { if (Views.Tabs.RemoteControlTabView.Relay is { IsValueCreated: true } relay)
                {
                    try { relay.Value.ReleaseHoldingsForExit(); }
                    finally { _ = relay.Value.NotifyExitOnce(); }
                } }
            catch (Exception ex) { Serilog.Log.Warning(ex, "Exit: remote holdings release failed"); }
            try { save(); }
            catch { /* SettingsService logs save failures; exit must continue */ }
        }

        /// <summary>Exit path (tray Exit and every other shutdown): close any MantraWindow, whose OnClosed
        /// stops the drone and ends the session, end the service as WPF App.OnExit's Mantra?.Dispose(),
        /// and delete the synthesised WAVs.</summary>
        internal static void StopMantra(System.Collections.Generic.IEnumerable<global::Avalonia.Controls.Window> windows)
        {
            foreach (var w in windows.OfType<Views.Windows.MantraWindow>().ToList())
                try { w.Close(); } catch (Exception ex) { Serilog.Log.Debug(ex, "MantraWindow close on exit"); }
            Mantra.Dispose();
            Platform.ToneWav.DeleteFiles();
        }

        /// <summary>Launch: consume a sentinel the last session left (the shell's OnEngineStarted marks it,
        /// OnEngineStopped clears it, WPF MainWindow.StartStop.cs:426,582) and, only when one was found,
        /// let EMI say so (WPF App.xaml.cs:2424,2856 "crashRecovered").</summary>
        internal static void RecoverEngineCrash(Action? fire = null)
        {
            if (Services.EngineCrashSentinel.ConsumeAndReport(Serilog.Log.Logger) && fire != null)
                try { fire(); } catch (Exception ex) { Serilog.Log.Debug(ex, "EMI crash recovery failed"); }
        }

        /// <summary>
        /// WPF App.xaml.cs:2582-2589 (default assets scaffold), 2612-2624 (FlashClickable/gaze decoupling),
        /// 2787 (CompanionService.MigrateFromLegacy: an empty progress map starts OG Bambi Sprite at
        /// min(50, PlayerLevel/2), made active) and 2797-2798 (PersonalityService.MigrateFromLegacy).
        /// Runs before anything reads ActiveCompanionProgress, which would otherwise create level-1
        /// progress and skip the migration for good.
        /// </summary>
        internal static void RunLaunchMigrations(SettingsService settings, string assetsRoot, string userData)
        {
            try
            {
                foreach (var sub in new[] { "images", "videos", "audio", "wallpapers", "mindwipe" })
                    Directory.CreateDirectory(Path.Combine(assetsRoot, sub));
                Directory.CreateDirectory(Path.Combine(userData, "Spirals"));
            }
            catch (Exception ex) { Serilog.Log.Warning(ex, "Default assets scaffold failed (non-fatal)"); }
            try
            {
                var s = settings.Current;
                // WPF saves on every launch; here only a real migration writes, so a returning profile's
                // startup leaves settings.json alone (LanguageSelectorTests' no-startup-save check).
                bool changed = !s.MigratedFlashClickableDecoupling || s.CompanionProgressData.Count == 0;
                s.RunFlashClickableDecouplingMigration();
                if (s.CompanionProgressData.Count == 0)
                {
                    var og = ConditioningControlPanel.Models.CompanionProgress.CreateNew(ConditioningControlPanel.Models.CompanionId.OGBambiSprite);
                    og.Level = Math.Max(1, Math.Min(50, s.PlayerLevel / 2));
                    og.FirstActivated = DateTime.Now;
                    s.CompanionProgressData[(int)og.CompanionId] = og;
                    s.ActiveCompanionId = (int)og.CompanionId;
                }
                // WPF App.xaml.cs:2797-2798: runs on every launch when a legacy flag is active on a default preset.
                if (s.SlutModeEnabled || s.CompanionPrompt?.UseCustomPrompt == true)
                {
                    var prevPreset = s.ActivePersonalityPresetId;
                    var prevCustom = s.CompanionPrompt?.UseCustomPrompt == true;
                    PersonalityService.Shared.MigrateFromLegacy(s);
                    if (s.ActivePersonalityPresetId != prevPreset || (s.CompanionPrompt?.UseCustomPrompt == true) != prevCustom)
                        changed = true;
                }
                // Owner 2026-12-10, "3D by default": once per profile, a generation never picked on the pill moves to 3D.
                if (ConditioningControlPanel.Services.Companion.AvatarGenerationRule.ApplyThreeDDefault(s)) changed = true;
                if (changed) settings.Save();
                // WPF App.xaml.cs:2798 retries legacy personality migration on every launch; saves only on a change.
                new ConditioningControlPanel.Services.PersonalityService().MigrateFromLegacy(s, saveWhenUnchanged: false);
            }
            catch (Exception ex) { Serilog.Log.Warning(ex, "Settings migration failed (non-fatal, defaults apply)"); }
        }

        /// <summary>WPF App.xaml.cs:333: TubeFitDialog's portrait mode asks whether the active mod's portraits are on disk.</summary>
        internal static void SeedPortraitProbe() =>
            CoreModArt.HasAvatarPortraitsProvider = () => Platform.AvatarPortraitLoader.Load() != null;

        /// <summary>WPF App.OnExit:6480 fires the wordless appClosing flinch, then :6515 EmiDesk.Dispose
        /// (EmiDeskService.cs:2121) writes emi-desk.json now so a pending debounced save is not lost.</summary>
        internal static void FlushEmiDeskOnExit()
        {
            try { Views.Windows.EmiDesk.EmiDeskService.Instance.Fire("appClosing", null); } catch { }
            try { Views.Windows.EmiDesk.EmiDeskService.Instance.Shutdown(); } catch { }
            try { ConditioningControlPanel.Services.EmiDesk.EmiState.SaveNow(); } catch { }
        }

        // WPF App.OnExit:6571-6572: a clean exit, even mid-run, is not a crash; clear both sentinels.
        internal static void ClearCrashSentinelsOnExit()
        {
            try { Services.Chaos.ChaosCrashSentinel.Clear(); } catch (Exception ex) { Serilog.Log.Debug(ex, "Chaos sentinel clear failed"); }
            Services.EngineCrashSentinel.Clear();
        }

        private static volatile string _exitStep = "start";
        /// <summary>ccp-bugs #1704: what the exit is doing now, for the backstop's log line.</summary>
        internal static void ExitStep(string step)
        {
            _exitStep = step;
            try { Serilog.Log.Information("Exit: {Step}", step); } catch { }
        }

        /// <summary>Covers the bounded waits below (about 10 s worst case) with margin.</summary>
        internal const int ExitBackstopMs = 15000;

        /// <summary>ccp-bugs #1704 (WPF App.xaml.cs:6740-6751 ends OnExit with TerminateProcess): a teardown step
        /// or ProcessExit handler that hangs froze the app for good. Armed only after the toys are stopped; a
        /// background thread, so a normal exit simply ends it.</summary>
        internal static void ArmExitBackstop(Action<int>? terminate = null, int graceMs = ExitBackstopMs)
            => global::ConditioningControlPanel.Services.Reset.UiThreadExit.Begin(0,
                () =>
                {
                    Serilog.Log.Warning("Exit still running after {Ms} ms at step {Step}; killing the process", graceMs, _exitStep);
                    try { Platform.LibVlcAudio.Instance?.RestoreDucksForBackstop(1500); } catch { }
                },
                exit: _ => { },   // the lifetime is already exiting; only the backstop is wanted
                terminate: terminate ?? (_ => { Platform.LogPipeline.WriteSessionFooter(); System.Diagnostics.Process.GetCurrentProcess().Kill(); }),
                graceMs: graceMs);

        private void OnDesktopExit(object? sender, ControlledApplicationLifetimeExitEventArgs e)
        {
            // Row C89: a copy running without the instance mutex lets go of its marker first, so a relaunch during
            // this exit runs as the new copy and never ends this one.
            try { DesktopExiting?.Invoke(); }
            catch (Exception ex) { Serilog.Log.Warning(ex, "Exit: the single-instance step-down failed"); }
            try { Platform.RaceEngineDownload.Cancel(); } catch (AggregateException) { }
            // Row B219: a throw in these two bare lines skipped the whole exit, the toys' stop included.
            try { Views.Games.LinuxRaceHost.DisposeAll(); }
            catch (Exception ex) { Serilog.Log.Warning(ex, "Exit: the Linux race host dispose failed"); }
            if (Interlocked.Exchange(ref _exitHandled, 1) != 0) return;
            _exiting = true;
            try { Platform.LoginStreakHead.Stop(); }
            catch (Exception ex) { Serilog.Log.Warning(ex, "Exit: the login streak stop failed"); }
            ClearCrashSentinelsOnExit();
            Platform.UiHangWatchdog.ClearSentinelOnCleanExit();

            // WPF App.OnExit:5965: haptics FIRST and synchronously (bounded ~2 s). A Lovense level has no
            // server-side watchdog, so a toy not countermanded here keeps running after the app is gone.
            Services.Haptics.Core.MockProviderV2.Toast = null;
            StopHapticsForExit();
            Views.Windows.MainShellWindow.FinishPackMoveOnExit();
            try { Views.Overlays.HapticMockToast.Close(); } catch (Exception ex) { Serilog.Log.Debug(ex, "Mock haptics feedback close failed"); }

            // #1704: save now, so a teardown step that hangs below cannot lose the session; the saves further
            // down stay for what teardown still changes (quest minutes, a late achievement).
            var shell = (ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow as Views.Windows.MainShellWindow;
            SaveSettingsOnExit(shell, () => Settings?.SaveImmediate());
            _achievementEffectsTimer?.Stop();
            try { SaveAchievementsOnExit(_achievementSaveTimer, Achievements); } catch { /* the store logs write failures */ }
            ArmExitBackstop();
            // ccp-bugs #1879: restore other apps' ducked audio first after arming the backstop and before
            // wallpaper/video/playlist teardown so a stalled player disposal cannot leave apps ducked.
            try { Platform.LibVlcAudio.Instance?.RestoreDucksOnExit(); } catch { }
            // WPF App.xaml.cs:5936 restores the desktop before slow teardown.
            // The collage first, then the Takeover picture; then WPF StopAndFlush's wait for the moving one.
            try { Platform.WallpaperHead.Service?.ShutdownAsync().Wait(TimeSpan.FromSeconds(3)); } catch { }
            try { Platform.WallpaperHead.Service?.Dynamic?.WaitStopped(TimeSpan.FromSeconds(3)); } catch { }
            ExitStep("media and libvlc teardown");

            FlushEmiDeskOnExit();   // #5632: appClosing flinch, unwire, then save emi-desk.json now
            // WPF App.OnExit: the VR home bridge closes (the website hears bridge: null), waited for at most 2 s.
            try { Vr?.Shutdown(); } catch (Exception ex) { Serilog.Log.Debug(ex, "VR shutdown failed"); }
            try { (((IClassicDesktopStyleApplicationLifetime)ApplicationLifetime!).MainWindow as Views.Windows.MainShellWindow)?.Tray?.Dispose(); } catch { }

            // Gaze round players still stopping off-thread finish before exit continues (bounded).
            Views.Lab.GazeMinigame.GazeMinigameWindow.WaitForRoundCleanupOnExit(TimeSpan.FromSeconds(2));
            // Before libvlc goes: close the Mantra Lab (stops and disposes its drone), then its temp WAVs.
            try { StopMantra(((IClassicDesktopStyleApplicationLifetime)ApplicationLifetime!).Windows); } catch { }

            // Release pack players before libvlc shuts down, then retry retained temp deletes.
            try { CoreEngine.BubbleCount?.Dispose(); } catch { }
            try { CoreEngine.Video?.Dispose(); } catch { }
            // WPF App.xaml.cs:6609: the audio player's own libvlc player goes before libvlc does.
            Platform.Deeper.PlaylistEnhancementBridge.Uninstall();
            try { (AudioPlaylist as IDisposable)?.Dispose(); } catch (Exception ex) { Serilog.Log.Debug("AudioPlaylist dispose error: {Error}", ex.Message); }
            StopRadioOnExit();
            // After the first save and ArmExitBackstop: a libvlc Stop that hangs here cannot lose settings.
            try { _winterSounds?.Dispose(); } catch { }

            // Restore any app we ducked; a pending Unduck would otherwise die with the process.
            try { Platform.KeywordTriggerHead.Stop(); } catch { }
            try { StopBrainDrainQuestMinutes(); } catch { }
            try { Platform.BrainDrainPlayer.Instance?.Stop(); } catch { }
            try { MantraChant.Dispose(); } catch { } // WPF App.xaml.cs:6529
            try { ConditioningControlPanel.CoreMindWipe.Stop(); } catch { } // WPF App.xaml.cs:6543: the mind wipe timer and voices go before libvlc
            try { Platform.AudioSyncHost.Stop(); } catch { }
            try { Platform.LibVlcAudio.Instance?.Shutdown(); } catch { }
            try { Platform.LayeredAudio.Instance?.Shutdown(); } catch { }
            try { ReleaseContent?.Dispose(); } catch { }
            try { Platform.ChasterHead.Service?.Dispose(); } catch { }
            // WPF ShutdownFlush (BackRoomRemotePool.ReleaseShared): the room's warm Scrolller clips outlive a room close
            // for a quick re-open, never the app: every materialized file goes back now.
            try { Views.BackRoom.RoomClipPool.ReleaseShared(); } catch { }

            ExitStep("final sync push and saves");
            // WPF App.OnExit: a best-effort final push, capped at 2 s (off the UI thread, as WPF's Task.Run).
            try
            {
                var push = Platform.AccountSeed.Sync is { Loaded: true } sync
                    ? System.Threading.Tasks.Task.Run(() => sync.PushOnExitAsync())
                    : System.Threading.Tasks.Task.CompletedTask;
                var stop = Views.Tabs.RemoteControlTabView.Relay is { IsValueCreated: true } relay
                    ? relay.Value.NotifyExitOnce() : System.Threading.Tasks.Task.CompletedTask;
                System.Threading.Tasks.Task.WhenAll(push, stop).Wait(TimeSpan.FromSeconds(2));
            }
            catch { /* never block exit */ }
            Platform.AccountSeed.Sync?.StopHeartbeat();
            Platform.ActivityIdleSource.Stop();   // WPF App.OnExit: ActivityTracker?.Dispose()

            // Flush while the dispatcher is still usable. In particular, a serialize retry from a
            // background save must not see the shutdown-safe drop provider below.
            SaveSettingsOnExit(shell, () => Settings?.SaveImmediate());

            // WPF AchievementService.Dispose always saves synchronously, including a queued autosave.
            _achievementEffectsTimer?.Stop();
            try { SaveAchievementsOnExit(_achievementSaveTimer, Achievements); } catch { /* the store logs write failures */ }
            try { IntakePunchCard?.Dispose(); } catch { /* flush pending intake credit */ }
            try { Quests?.Dispose(); } catch { /* WPF App.OnExit:6104; saves only when dirty */ }
            try { FeatureDayLog?.Dispose(); } catch (Exception ex) { Serilog.Log.Debug(ex, "FeatureDayLog flush on shutdown failed"); } // WPF App.OnExit:6270
            try { ProgramRewards?.Dispose(); } catch { /* WPF App.OnExit:6808 */ }
            try { Programs?.Dispose(); } catch { /* WPF App.OnExit:6309; flushes unsaved program state */ }
            try { MediaHistory?.Dispose(); } catch { /* WPF App.OnExit:6231; flushes the final entries */ }
            ExitStep("service shutdown");
            try { StopDeeperLibrary(); } catch (Exception ex) { Serilog.Log.Debug(ex, "Deeper library shutdown failed"); } // WPF App.OnExit:6035
            Platform.RainWardrobeHost.Active?.Dispose();
            Platform.ScrolllerHead.Stop();   // WPF App.OnExit:6284-6285: the share's ledger and the cache index
            try { Platform.ScrolllerAwayHost.Stop(); } catch { /* WPF App.OnExit:6308 */ }
            try { Platform.WinterGiftHead.Stop(); } catch { /* the gift poll timer and its static hooks */ }
            try { Platform.DareHead.Shutdown(); } catch { }
            try { Platform.DareMeterHead.Stop(); } catch { /* WPF App.OnExit:6726 _dareHooks.Dispose */ }
            try { Platform.LeashTaskHost.Stop(); } catch { /* WPF App.OnExit: the task and its window go first */ }
            try { Platform.LeashHead.Stop(); } catch { /* WPF App.OnExit:6289-6292, before the friends poll it rides */ }
            try { Platform.ScreenMirrorHead.Shutdown(); } catch { /* WPF App.OnExit:6505 */ }
            try { DiscordRpc?.Dispose(); } catch { /* WPF App.OnExit:6296 */ }
            try { Platform.LobbyHead.Stop(); } catch { /* WPF App.OnExit: cleanup continues if a service fails */ }
            try { Platform.FriendsLanding.Stop(); } catch { /* WPF FriendsLanding.Stop on the panel's Closed: no card outlives the app */ }
            try { (Platform.FriendsHead.Service as IDisposable)?.Dispose(); } catch { /* WPF App.OnExit: the friends poll stops */ }
            ReleaseAwarenessObserver();
            ReleasePrivacyLedger();
            ExitStep("companion, AI and Ollama");
            try { Brain?.Dispose(); } catch { /* WPF App.OnExit:6121; flushes the turn log */ }
            try { Ai?.Dispose(); } catch { /* WPF App.OnExit:6250 (#629): unloads the local Ollama model */ }
            // WPF App.OnExit:6336: only the `ollama serve` this app spawned; a user's own server is untouched.
            try { ConditioningControlPanel.Services.AIService.OllamaSetupService.StopSpawnedServer(); }
            catch (Exception ex) { Serilog.Log.Warning(ex, "Failed to stop spawned Ollama server"); }
            ExitStep("haptics, overlays, games and webcam");
            // WPF App.OnExit:6013/6173: zero the toys first (a Lovense level has no timeout), then dispose.
            try { CoreHaptics.Service?.Dispose(); } catch { }
            try { Views.Overlays.KeywordHighlightOverlay.CloseAll(); } catch { }
            try { Views.Overlays.BlinkTrainerSession.Stop(); } catch { /* WPF Application.Exit += Stop */ }
            try { Views.Chaos.ChaosRunHost.ForceShutdown(); } catch { /* WPF App.OnExit:6241 Chaos.ForceShutdown */ }
            try { Views.Games.GameWindow.CloseDtrhForExit(); } catch { /* WPF App.OnExit:5948 DtrhHostService.CloseActive */ }
            try { Views.Games.GameWindow.CloseArcademyForExit(); } catch { /* WPF App.OnExit:6664 ArcademyHostService.ShutdownFlush */ }
            try { Views.Games.GameWindow.CloseCounterForExit(); } catch { /* WPF App.OnExit:6433 CloseFor(CloseAppExit) */ }
            try { Views.Games.GameWindow.DrainGoonInboxForExit(TimeSpan.FromSeconds(3)); } catch { /* partner media never outlives the app */ }
            try { global::ConditioningControlPanel.Avalonia.Possession.PossessionAvaloniaHead.Warden?.Dispose(); } catch { }
            try { Possession?.Dispose(); } catch { /* WPF App.OnExit:6527: every haunted control back, ember stripped */ }
            // WPF CleanupTempPackFiles (FlashService.cs:4322, VideoService.cs:8508, BubbleCountService.cs:83):
            // a clean exit leaves no decrypted pack file (a crash's leftovers go at the next startup sweep).
            try { ContentPackStore.Current?.CleanupTempFiles(); } catch { }
            try { _gazeDrift?.Dispose(); } catch { }
            try { Platform.WebcamTracker.Instance.Shutdown(); } catch { /* WPF App.OnExit:6185 Webcam.Dispose */ }
            try { Platform.Win32PanicKey.Stop(); } catch { /* WPF GlobalKeyboardHook.Dispose; no-op off Windows */ }

            // Roadmap is lazy: do not construct it merely to dispose it on a profile that never
            // opened the quest page.
            try { Views.Windows.MainShellWindow.DisposeRoadmapIfCreated(); }
            catch { /* one service cannot prevent the head from exiting */ }

            Descent?.Reset();
            Views.Windows.EmiDesk.EmiBookOffer.Stop();   // its dispatcher timer must not fire past exit
            DescentCountdown?.Dispose();   // its pool timer outlives the dispatcher otherwise
            ConditioningControlPanel.Services.Companion.Asks.CompanionAskService.Instance.Stop();   // same
            Platform.WebProcessMemoryGuard.Stop();   // same: Linux /proc poll timer must not outlive desktop exit
            _desktopDispatch?.Stop();
            Platform.SecretStore.ClearCache();   // WPF App.OnExit:6785-6786: drop in-memory secrets last
            ExitStep("after OnDesktopExit (Program end, ProcessExit handlers)");
        }
    }
}
