using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Awareness;
using ConditioningControlPanel.Services.Bark;
using ConditioningControlPanel.Services.EmiDesk;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>
/// The head half of WPF 7.1.5 <c>Services/Companion/BarkService.cs</c>: one Core <see cref="BarkEngine"/>, its
/// mouth (the tube), and the seams WPF App.xaml.cs:313/336-346/604/2826 points at its BarkService.
/// Subscription lifetime follows the app; Stop detaches every source for headless tests.
/// </summary>
internal static class BarkHead
{
    internal static BarkEngine? Engine { get; set; }   // set: tests

    internal static void Start()
    {
        if (Engine != null) return;
        var e = Engine = new BarkEngine();
        Seed(e);
        AttachEcho(e);
        e.Start();
        WireSources(e);
        App.Brain?.AttachBarkSource(h => e.BarkSpoken += h, h => e.BarkSpoken -= h);   // App.xaml.cs:2826, the echo
        // The two WireSubscriptions the engine's own state needs: chat suppression (:806) and, on a mod switch,
        // the switch bark off the OLD set then the new mod's manifest (:903).
        App.UserMessageSent += _onUserMessage = () => { e.NoteUserMessage(); e.Raise("UserMessageSent"); };
        if ((_mods = App.Mods) is { } mods)
            mods.ModChanged += _onModChanged = (_, mod) =>
            {
                e.RegisterModSwitch();
                e.Raise("ModChanged", c => c.Set("mod", mod?.Id ?? "").Set("mod_switches_60s", e.ModSwitchesWithin(BarkEngine.RapidModSwitchWindow)));
                e.ReloadRules();
            };
    }

    // WPF BarkService.cs:1972,2008 (SelfEchoMuteMs :128): the spoken line can never trip the keyword
    // triggers (typed or read off the screen) for eight seconds, loop protection on or off.
    internal static Func<KeywordAudioRuntime> EchoTarget = () => KeywordTriggerHead.Engine;   // tests
    internal static void AttachEcho(BarkEngine e) => e.BarkSpoken += OnBarkSpoken;
    private static void OnBarkSpoken(BarkRule _, string line) => EchoTarget().MuteKeywordEcho(line, 8000);

    private static readonly List<Action> _unsubscribe = new();

    private static void Wire<T>(Action<T> add, Action<T> remove, T handler) where T : Delegate
    {
        add(handler);
        _unsubscribe.Add(() => remove(handler));
    }

    // WPF BarkService.cs:715, :795-804, :822-840, :876-894. Preserve context and event order.
    internal static void WireSources(BarkEngine e)
    {
        // WPF BarkService.cs:656-674: keep the lost interval until FaceFound is evaluated.
        var webcam = WebcamTracker.Instance;
        Wire<Action>(h => webcam.OnBlink += h, h => webcam.OnBlink -= h,
            () => { e.RegisterBlink(); e.Raise("Blink", c => c.Set("blink_count", e.BlinkCount)); });
        Wire<Action>(h => webcam.OnMouthOpen += h, h => webcam.OnMouthOpen -= h, () => e.Raise("MouthOpen"));
        Wire<Action>(h => webcam.OnTongueOut += h, h => webcam.OnTongueOut -= h, () => e.Raise("TongueOut"));
        Wire<Action<global::Avalonia.Point>>(h => webcam.OnLongStare += h, h => webcam.OnLongStare -= h, _ => e.Raise("LongStare"));
        Wire<Action>(h => webcam.OnFaceLost += h, h => webcam.OnFaceLost -= h, () => { e.FaceLost(); e.Raise("FaceLost"); });
        Wire<Action>(h => webcam.OnFaceFound += h, h => webcam.OnFaceFound -= h, () => { e.Raise("FaceFound"); e.FaceFound(); });
        Wire<Action<ConditioningControlPanel.Services.WebcamTrackingState>>(h => webcam.OnTrackingStateChanged += h, h => webcam.OnTrackingStateChanged -= h,
            state => e.Raise("TrackingStateChanged", c => c.Set("state", state.ToString())));
        Wire<Action<int>>(h => ProgressionBank.LevelUp += h, h => ProgressionBank.LevelUp -= h,
            level => e.Raise("LevelUp", c => c.Set("level", level)));
        Wire<Action<double, string>>(h => ProgressionBank.Awarded += h, h => ProgressionBank.Awarded -= h,
            (_, _) => e.Raise("XPChanged", c => c.Set("xp", CoreSettings.Current.PlayerXP)));
        Wire<Action<CompanionId, int>>(h => global::ConditioningControlPanel.Services.Companion.CompanionCore.LevelUp += h,
            h => global::ConditioningControlPanel.Services.Companion.CompanionCore.LevelUp -= h, (_, level) => e.Raise("CompanionLevelUp", c => c.Set("level", level)));
        Wire<Action<string, int>>(h => Views.Overlays.FlashOverlay.LuckyProc += h,
            h => Views.Overlays.FlashOverlay.LuckyProc -= h, (_, _) => e.Raise("LuckyProc"));
        if (App.Achievements is { } a)
            Wire<EventHandler<Achievement>>(h => a.Unlocked += h, h => a.Unlocked -= h,
                (_, achievement) => e.Raise("AchievementUnlocked", c => c.Set("achievement", achievement.Id)));
        if (App.Quests is { } q)
        {
            Wire<EventHandler<QuestCompletedEventArgs>>(h => q.QuestCompleted += h, h => q.QuestCompleted -= h, (_, _) => e.Raise("QuestCompleted"));
            Wire<EventHandler<QuestProgressEventArgs>>(h => q.QuestProgressChanged += h, h => q.QuestProgressChanged -= h, (_, _) => e.Raise("QuestProgressChanged"));
            Wire<EventHandler>(h => q.QuestsRefreshed += h, h => q.QuestsRefreshed -= h, (_, _) => e.Raise("QuestsRefreshed"));
        }
        Wire<Action>(h => App.Mantra.MantraCompleted += h, h => App.Mantra.MantraCompleted -= h, () => e.Raise("MantraCompleted"));
        Wire<Action<int>>(h => App.Mantra.StreakChanged += h, h => App.Mantra.StreakChanged -= h,
            streak => e.Raise("MantraStreakChanged", c => c.Set("streak", streak)));
        Wire<Action>(h => App.Mantra.StreakBroken += h, h => App.Mantra.StreakBroken -= h, () => e.Raise("MantraStreakBroken"));
        if (global::ConditioningControlPanel.Services.LockdownService.Current is { } ld)
        {
            Wire<Action>(h => ld.LockdownActivated += h, h => ld.LockdownActivated -= h, () => e.Raise("LockdownActivated"));
            Wire<Action>(h => ld.LockdownDeactivated += h, h => ld.LockdownDeactivated -= h, () => e.Raise("LockdownDeactivated"));
            Wire<Action<TimeSpan>>(h => ld.CountdownTick += h, h => ld.CountdownTick -= h,
                ts => e.Raise("LockdownCountdownTick", c => c.Set("remaining_sec", ts.TotalSeconds)));
        }
        if (BrainDrainPlayer.Instance is { } brainDrain)
            Wire<EventHandler>(h => brainDrain.Triggered += h, h => brainDrain.Triggered -= h,
                (_, _) => e.Raise("BrainDrainTriggered")); // WPF BarkService.cs:749-751
        var keywords = KeywordTriggerHead.Engine;   // WPF BarkService.cs:757-761
        Wire<Action<KeywordTrigger>>(h => keywords.TriggerFired += h, h => keywords.TriggerFired -= h,
            kt => e.Raise("KeywordTriggerFired", c => c.Set("keyword", kt?.Keyword ?? "").Set("kw_effect", kt?.VisualEffect.ToString() ?? "")));
        Wire<Action<string, int, int>>(h => Views.Windows.LockCardWindow.ReactionCompleted += h,
            h => Views.Windows.LockCardWindow.ReactionCompleted -= h,
            (phrase, mistakes, repeats) => _ = LockCardReactionAsync(e, phrase, mistakes, repeats, Random.Shared.Next(2) == 0));
        // WPF BarkService.cs:690-699: video lifecycle events (also mirrored to EmiBarkBridge).
        if (CoreEngine.Video is { } video)
        {
            Wire<Action>(h => video.VideoAboutToStart += h, h => video.VideoAboutToStart -= h, () => e.Raise("VideoAboutToStart"));
            Wire<Action>(h => video.VideoStarted += h, h => video.VideoStarted -= h, () => e.Raise("VideoStarted"));
            Wire<Action>(h => video.VideoEnded += h, h => video.VideoEnded -= h, () => e.Raise("VideoEnded"));
        }
        // WPF BarkService.cs:720-725: only the completed round reaches the companion.
        if (CoreEngine.BubbleCount is { } game)
        {
            Wire<Action>(h => game.GameCompleted += h, h => game.GameCompleted -= h, () => e.Raise("BubbleCountCompleted"));
            Wire<Action>(h => game.GameFailed += h, h => game.GameFailed -= h, () => e.Raise("BubbleCountFailed"));
        }
        // WPF BarkService.cs:896-902: the app-lifetime relay, wired whether or not it is connected.
        var relay = Views.Tabs.RemoteControlTabView.Relay.Value;
        Wire<EventHandler<string>>(h => relay.CommandReceived += h, h => relay.CommandReceived -= h,
            (_, action) => e.Raise("RemoteCommandReceived", c => c.Set("command", action ?? "")));
        Wire<EventHandler>(h => relay.ControllerConnectedChanged += h, h => relay.ControllerConnectedChanged -= h,
            (_, _) => e.Raise("ControllerConnectedChanged"));
        // WPF BarkService.cs:939-941: TutorialHead.Service is the head's App.Tutorial singleton.
        var tutorial = Tours.TutorialHead.Service;
        Wire<EventHandler>(h => tutorial.TutorialCompleted += h, h => tutorial.TutorialCompleted -= h,
            (_, _) => e.Raise("TutorialCompleted"));
        Wire<Action>(h => Views.Overlays.BubbleOverlay.Popped += h, h => Views.Overlays.BubbleOverlay.Popped -= h, () => e.Raise("BubblePopped"));
        Wire<Action>(h => Views.Overlays.BubbleOverlay.Missed += h, h => Views.Overlays.BubbleOverlay.Missed -= h, () => e.Raise("BubbleMissed"));
        // WPF BarkService.cs:681-682 and :686-688: the Focus Gaze switch and the blink trainer. Neither has a
        // shipped rule; both reach EMI through the bridge mirror at the top of Raise. The trainer raises on
        // a refused start too here, which WPF never does, so only a real flip is passed on.
        var gaze = GazeFocus.Instance;
        Wire<Action<bool>>(h => gaze.ActiveChanged += h, h => gaze.ActiveChanged -= h,
            active => e.Raise("GazeActiveChanged", c => c.Set("active", active)));
        _blinkRunning = Views.Overlays.BlinkTrainerSession.IsRunning;
        Wire<Action>(h => Views.Overlays.BlinkTrainerSession.StateChanged += h, h => Views.Overlays.BlinkTrainerSession.StateChanged -= h, () =>
        {
            var running = Views.Overlays.BlinkTrainerSession.IsRunning;
            if (running == _blinkRunning) return;
            _blinkRunning = running;
            e.Raise("BlinkTrainerStateChanged", c => c.Set("running", running));
        });
        // WPF BarkService.cs:752-754: interval and TriggerOnce playback, never the loop.
        Wire<Action>(h => MindWipePlayer.Triggered += h, h => MindWipePlayer.Triggered -= h,
            () => RaiseUnprompted(e, "MindWipeTriggered"));
        // WPF BarkService.cs:814-817 (SkillTreeService.PinkRushStarted/Ended). Ended also fires from the
        // engine stop a panic runs, so it stays quiet while the panic quiet lasts.
        Wire<Action>(h => Views.Windows.PinkRushHost.Started += h, h => Views.Windows.PinkRushHost.Started -= h,
            () => RaiseUnprompted(e, "PinkRushStarted"));
        Wire<Action>(h => Views.Windows.PinkRushHost.Ended += h, h => Views.Windows.PinkRushHost.Ended -= h,
            () => RaiseUnprompted(e, "PinkRushEnded"));
        // WPF BarkService.cs:842-875: quiz_done is written for a run that went well, and never over the
        // intake's or the Arcademy's own ceremony.
        Wire<EventHandler<QuizCompletedEventArgs>>(h => QuizService.QuizCompleted += h, h => QuizService.QuizCompleted -= h, (_, q) =>
        {
            if (!q.Perfect && !q.Passed) return;
            if (Views.Windows.IntakeHostWindow.IsAnyOpen()) return;
            if (Views.Games.GameWindow.IsArcademyOpen()) return;
            e.Raise("QuizCompleted", c => c.Set("passed", q.Passed).Set("perfect", q.Perfect));
        });
        // WPF BarkService.cs:917-919: the activity tracker's idle flip (180 s without input), through Core's IdleSignal.
        Wire<EventHandler<bool>>(h => IdleSignal.IdleStateChanged += h, h => IdleSignal.IdleStateChanged -= h,
            (_, idle) => RaiseUnprompted(e, "IdleStateChanged", c => c.Set("idle", idle)));
        // WPF BarkService.cs:920-922.
        Wire<Action<UpdateInfo>>(h => AppUpdater.UpdateAvailable += h, h => AppUpdater.UpdateAvailable -= h,
            _ => RaiseUnprompted(e, "UpdateAvailable"));
        // WPF BarkService.cs:923-935: App.Patreon only (never SubscribeStar); an invite week is a trial, not a tier.
        if (AccountSeed.Patreon is { } patreon)
        {
            var lastTier = patreon.CurrentTier;   // WPF Start :206
            Wire<EventHandler<PatreonTier>>(h => patreon.TierChanged += h, h => patreon.TierChanged -= h, (_, tier) =>
            {
                if (ProviderSubscription.IsInviteWeekOnly(patreon, AccountSeed.SubscribeStar, CoreSettings.Current)) return;
                if (tier == PatreonTier.None && lastTier == PatreonTier.None) return;
                bool up = tier > lastTier;
                lastTier = tier;
                e.Raise("PatreonTierChanged", c => c.Set("tier", tier.ToString()).Set("tier_up", up));
            });
        }
        // WPF BarkService.cs:936-938.
        if (AccountSeed.Discord is { } discord)
            Wire<EventHandler<bool>>(h => discord.AuthenticationChanged += h, h => discord.AuthenticationChanged -= h,
                (_, ok) => e.Raise("DiscordAuthChanged", c => c.Set("authenticated", ok)));
        // WPF BarkService.cs:943-948.
        Wire<EventHandler>(h => ConditioningControlPanel.Services.AIService.LocalAiService.PersistentMemoryRecalled += h,
            h => ConditioningControlPanel.Services.AIService.LocalAiService.PersistentMemoryRecalled -= h,
            (_, _) => e.Raise("PersistentMemoryRecalled"));
        // WPF BarkService.AttachTray (:1059-1071): the tray's Wake item.
        Wire<Action>(h => Views.Windows.MainShellWindow.TrayWakeRequested += h, h => Views.Windows.MainShellWindow.TrayWakeRequested -= h,
            () => e.Raise("WakeBambiRequested"));
        // WPF BarkService.Start :214: the Descent's four block-driven barks.
        DescentBarkWatcher.Speak = (trigger, fill) => RaiseUnprompted(e, trigger, fill);
        DescentBarkWatcher.Attach(App.Descent);
        _unsubscribe.Add(() => { DescentBarkWatcher.Detach(); DescentBarkWatcher.Speak = null; });
        // WPF AttachSessionEngine (BarkService.cs:956-1003, MainWindow.Presets.cs:1627). Stopped fuses WPF's
        // SessionStopped and SessionCompleted, which WPF raises in that order (SessionEngine.cs:395, :438).
        if (App.Sessions is { } run)
        {
            Wire<Action>(h => run.Started += h, h => run.Started -= h, () =>
            {
                // WPF :964-970: the setup screen is gone, the session-scoped counters reset, and the main
                // window's focus is watched for SessionRefocused (WPF attaches it with the engine, :1011).
                StopSetupReady();
                AttachMainWindowFocus(e);
                e.ResetSessionScoped();
                _phaseName = "";
                e.Raise("SessionStarted");
            });
            Wire<Action<Session, bool>>(h => run.Stopped += h, h => run.Stopped -= h, (_, completed) =>
            {
                e.Raise("SessionStopped");
                if (completed) e.Raise("SessionCompleted");
            });
            Wire<Action<int>>(h => run.PhaseChanged += h, h => run.PhaseChanged -= h, i =>
            {
                _phaseName = run.CurrentSession?.Phases is { } p && i >= 0 && i < p.Count ? p[i].Name ?? "" : "";
                e.Raise("SessionPhaseChanged", c => c.Set("phase_index", i).Set("phase_name", _phaseName).Set("phase_is_deepener", PhaseIsDeepener));
            });
            Wire<Action>(h => run.Progressed += h, h => run.Progressed -= h,
                () => e.Raise("SessionProgress", c => c.Set("session_elapsed_sec", run.Elapsed.TotalSeconds)));
            Wire<Action<int>>(h => run.Paused += h, h => run.Paused -= h, n => e.Raise("SessionPaused", c => c.Set("pause_n", (double)n)));
            Wire<Action<TimeSpan>>(h => run.Resumed += h, h => run.Resumed -= h,
                gap => e.Raise("SessionResumed", c => c.Set("pause_n", (double)run.PauseCount).Set("paused_sec", gap.TotalSeconds)));
        }
    }

    private static bool _blinkRunning;

    internal static bool AllSkillsUnlocked()
    {
        var total = SkillDefinition.All?.Count ?? 0;
        var owned = CoreSettings.Current.UnlockedSkills ?? new List<string>();
        return total > 0 && SkillDefinition.All!.Count(skill => owned.Contains(skill.Id)) >= total;
    }

    /// <summary>
    /// A bark nobody asked for this moment (a timer, a poll, the input tracker, or the stop pass of a panic
    /// itself) stays silent while the panic quiet lasts (PanicAftermath, five minutes or the user's Start).
    /// WPF has no such gate: there the Panic bark's 6 s safety hold is the only cover. Stricter on purpose.
    /// </summary>
    internal static bool RaiseUnprompted(BarkEngine e, string trigger, Action<ConditioningControlPanel.Services.Bark.BarkContext>? fill = null)
    {
        if (ConditioningControlPanel.Services.Safety.PanicAftermath.TriggersSilenced()) return false;
        return e.Raise(trigger, fill);
    }

    /// <summary>WPF BarkService.cs:824-832 for this head's lazily built RoadmapService (MainShellWindow.Roadmap).</summary>
    internal static void AttachRoadmap(RoadmapService roadmap)
    {
        roadmap.StepCompleted += (_, _) => Engine?.Raise("RoadmapStepCompleted");
        roadmap.TrackUnlocked += (_, _) => Engine?.Raise("RoadmapTrackUnlocked");
        roadmap.BadgeEarned += (_, _) => Engine?.Raise("RoadmapBadgeEarned");
    }

    // ---- SessionRefocused (WPF AttachMainWindowFocus :1025-1052) ----

    /// <summary>The window whose focus counts; the desktop lifetime's main window (tests supply theirs).</summary>
    internal static Func<global::Avalonia.Controls.Window?> MainWindowProvider = () =>
        (global::Avalonia.Application.Current?.ApplicationLifetime as global::Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.MainWindow;
    private static global::Avalonia.Controls.Window? _focusWindow;
    internal static Func<bool> SessionRunningProbe = () => App.Sessions?.IsRunning == true;   // tests
    private static bool SessionRunning => SessionRunningProbe();

    internal static void AttachMainWindowFocus(BarkEngine e)
    {
        try
        {
            if (MainWindowProvider() is not { } window || ReferenceEquals(window, _focusWindow)) return;
            DetachMainWindowFocus();
            EventHandler deactivated = (_, _) => OnMainWindowDeactivated(e);
            EventHandler activated = (_, _) => OnMainWindowActivated(e);
            window.Deactivated += deactivated;
            window.Activated += activated;
            _focusWindow = window;
            _detachFocus = () => { window.Deactivated -= deactivated; window.Activated -= activated; };
        }
        catch (Exception ex) { Serilog.Log.Debug("BarkHead: main window focus wiring skipped: {E}", ex.Message); }
    }

    private static Action? _detachFocus;
    private static void DetachMainWindowFocus()
    {
        _detachFocus?.Invoke();
        (_detachFocus, _focusWindow) = (null, null);
    }

    internal static void OnMainWindowDeactivated(BarkEngine e) { if (SessionRunning) e.RegisterUnfocus(); }

    internal static void OnMainWindowActivated(BarkEngine e)
    {
        if (!SessionRunning) return;
        var away = e.RegisterRefocus();
        if (away < 0) return;
        RaiseUnprompted(e, "SessionRefocused", c => c.Set("away_sec", away).Set("refocus_n", (double)e.RefocusCount));
    }

    // ---- SessionSetupReady (WPF :173-178, ArmSetupReadyDebounce :1235, OnSetupReadyTick :1254, SetupConditionsMet :1286) ----

    internal const int SetupReadyDebounceMinSec = 8, SetupReadyDebounceMaxSec = 12, SetupReadyStallSec = 45;
    private static global::Avalonia.Threading.DispatcherTimer? _setupReadyTimer;
    private static bool _setupReadyStallPending;
    private static BarkEngine? _setupEngine;

    /// <summary>A setup action: (re)start the 8-12 s debounce, never while a session runs. UI thread.</summary>
    internal static void ArmSetupReady(BarkEngine e)
    {
        if (SessionRunning) return;
        global::Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(Engine, e)) return;   // WPF `if (!_started) return`
            _setupEngine = e;
            _setupReadyStallPending = false;
            if (_setupReadyTimer == null)
            {
                _setupReadyTimer = new global::Avalonia.Threading.DispatcherTimer();
                _setupReadyTimer.Tick += (_, _) => { if (_setupEngine is { } owner) OnSetupReadyTick(owner); };
            }
            _setupReadyTimer.Stop();
            _setupReadyTimer.Interval = TimeSpan.FromSeconds(Random.Shared.Next(SetupReadyDebounceMinSec, SetupReadyDebounceMaxSec + 1));
            _setupReadyTimer.Start();
        });
    }

    /// <summary>The interval the next tick waits, for tests; null when nothing is pending.</summary>
    internal static TimeSpan? SetupReadyPending => _setupReadyTimer is { IsEnabled: true } t ? t.Interval : null;

    internal static void OnSetupReadyTick(BarkEngine e)
    {
        _setupReadyTimer?.Stop();
        try
        {
            if (!SetupConditionsMet(e)) { _setupReadyStallPending = false; return; }
            RaiseUnprompted(e, "SessionSetupReady");
            // setup_ready_stall needs ~45 s of quiet but the first fire lands at ~10 s: one more raise once the
            // stall window has passed (each line's session latch keeps it one-shot).
            if (!_setupReadyStallPending && e.SetupIdleSeconds < SetupReadyStallSec && _setupReadyTimer != null)
            {
                _setupReadyStallPending = true;
                _setupReadyTimer.Interval = TimeSpan.FromSeconds(Math.Max(5, SetupReadyStallSec - e.SetupIdleSeconds + 2));
                _setupReadyTimer.Start();
            }
            else _setupReadyStallPending = false;
        }
        catch (Exception ex) { Serilog.Log.Warning(ex, "BarkHead: setup-ready tick failed"); }
    }

    /// <summary>Engine not running a session, two or more setting changes this app open, flash or mandatory
    /// videos on, and at least one file in the assets images or videos folder.</summary>
    internal static bool SetupConditionsMet(BarkEngine e)
    {
        var s = CoreSettings.Current;
        if (SessionRunning || e.SettingsChangedThisSession < 2) return false;
        if (!(s.FlashEnabled || s.MandatoryVideosEnabled)) return false;
        return HasAnyMedia();
    }

    internal static Func<string> AssetsRoot = () => CorePaths.EffectiveAssets;

    private static bool HasAnyMedia()
    {
        try
        {
            var root = AssetsRoot();
            if (string.IsNullOrEmpty(root)) return false;
            foreach (var sub in new[] { "images", "videos" })
            {
                var dir = System.IO.Path.Combine(root, sub);
                if (System.IO.Directory.Exists(dir) && System.IO.Directory.EnumerateFiles(dir).Any()) return true;
            }
            return false;
        }
        catch { return false; }
    }

    private static void StopSetupReady()
    {
        try { _setupReadyTimer?.Stop(); } catch { }
        _setupReadyStallPending = false;
    }

    // WPF BarkService.cs:1315-1368: one coin flip, with pool fallback when AI is silent.
    internal static async System.Threading.Tasks.Task LockCardReactionAsync(BarkEngine e, string phrase, int mistakes, int repeats, bool heads)
    {
        if (ConditioningControlPanel.Services.Safety.PanicAftermath.TriggersSilenced()) return;
        var tube = TubeProvider();
        var generation = tube?.LockReactionGeneration ?? 0;
        if (heads && tube != null && CoreSettings.Current.AiChatEnabled
            && (tube.LockReactionRequest != null || App.Ai?.IsAvailable == true))
        {
            if (e.DryRun) return;
            if (await tube.PlayLockCardAiReactionAsync(phrase, mistakes, repeats, generation)) return;
            if (generation != tube.LockReactionGeneration || !ReferenceEquals(tube, TubeProvider())
                || ConditioningControlPanel.Services.Safety.PanicAftermath.TriggersSilenced()) return;
        }
        e.Raise("LockCardCompleted", c => c.Set("phrase", phrase ?? "").Set("mistakes", mistakes).Set("repeats", repeats), guaranteed: true);
    }
    // WPF BarkState.cs:139-143: the last announced phase, kept after the session ends, cleared on the next start.
    private static string _phaseName = "";
    private static bool PhaseIsDeepener => _phaseName.Contains("deep", StringComparison.OrdinalIgnoreCase);

    private static Action? _onUserMessage;
    private static EventHandler<ModPackage>? _onModChanged;
    private static ModService? _mods;

    /// <summary>Drops the engine and detaches sources (tests; the seams are the caller's to restore).</summary>
    internal static void Stop()
    {
        AvatarAwarenessSpeaker.ForegroundTitle = null;
        EmiBarkBridge.DeskFire = null;
        EmiBarkBridge.VideoTitleProbe = null;
        WindowAwarenessService.V2OwnsReactionsProvider = null;
        (AvatarAwarenessSpeaker.RaiseBark, AvatarAwarenessSpeaker.DeliverLine, AvatarAwarenessSpeaker.CompanionBusy) = (null, null, null);
        (AvatarAwarenessSpeaker.LineSpoken, AvatarAwarenessSpeaker.MuteKeywordEcho) = (null, null);
        (BrainAwarenessLineSource.BrainProvider, BrainAwarenessLineSource.AiProvider) = (null, null);
        if (Engine != null) Engine.BarkSpoken -= OnBarkSpoken;
        foreach (var detach in _unsubscribe) detach();
        _unsubscribe.Clear();
        StopSetupReady();
        _setupEngine = null;
        DetachMainWindowFocus();
        App.UserMessageSent -= _onUserMessage;
        if (_mods != null) _mods.ModChanged -= _onModChanged;
        (_onUserMessage, _onModChanged, _mods, Engine) = (null, null, null, null);
    }

    /// <summary>The mouth, live reads and Core seams; split from Start so a test can seed its own engine.</summary>
    internal static void Seed(BarkEngine e)
    {
        EmiBarkBridge.DeskFire = () => Views.Windows.EmiDesk.EmiDeskService.Instance.Fire;
        EmiBarkBridge.VideoTitleProbe = () => CoreEngine.Video?.LastVideoPath;
        e.NoteAwarenessReaction = () => Views.Windows.EmiDesk.EmiDeskService.Instance.NoteAwarenessReaction();
        SeedAwarenessMouth(e);
        e.Speak = Speak;
        e.IsWhisperStarting = () => Views.Overlays.FlashOverlay.VoiceStarting;
        e.IsNarratorPlaying = () => Views.Chaos.ChaosNarrator.IsPlaying;
        // WPF App.xaml.cs:3006: a held idle line is not recorded as spoken (#1468), same policy as the tube.
        ConditioningControlPanel.Services.Companion.Brain.CompanionBrain.IdleLineVoiced = trigger =>
            Views.AvatarTube.AvatarTubeWindow.MayVoice(ConditioningControlPanel.Services.Companion.CompanionVoicePolicy.IsUnprompted(trigger));
        e.IsSpeaking = () => Views.AvatarTube.AvatarTubeWindow.Live?.IsSpeaking == true;
        e.IsCompanionBusy = ms => Views.AvatarTube.AvatarTubeWindow.Live?.IsCompanionBusy(ms) == true;
        e.EmiDeskAvatarMuted = () => Views.Windows.EmiDesk.EmiDeskService.Instance.AvatarMuted;
        e.FocusedAppName = () => App.WindowAwareness.CurrentServiceName is { Length: > 0 } svc
            ? svc : App.WindowAwareness.CurrentDetectedName;
        e.LiveField = field => field switch
        {
            "webcam_running" => WebcamTracker.Instance.IsRunning,
            "video_playing" => CoreEngine.Video?.IsPlaying == true,
            // WPF ResolveField :1446: the free collection's 100%, the ceiling the tab shows.
            "achievements_all_unlocked" => App.Achievements is { } a && a.GetTotalCount(false) is var total
                && total > 0 && a.GetUnlockedCount(false) >= total,
            // WPF ResolveField :1456-1460 (SkillTreeService.GetUnlockedSkills): every defined skill is owned.
            "all_skills_unlocked" => AllSkillsUnlocked(),
            // WPF BarkState.cs:26-28, :146-147: zero (or -1) once the session is not running.
            "session_elapsed_sec" => App.Sessions is { IsRunning: true } r ? r.Elapsed.TotalSeconds : 0d,
            "session_phase_index" => App.Sessions is { IsRunning: true } r ? r.CurrentPhaseIndex : -1,
            "pauses_this_session" => App.Sessions is { IsRunning: true } r ? (double)r.PauseCount : 0d,
            "session_planned_min" => App.Sessions is { IsRunning: true } r ? (double)(r.CurrentSession?.DurationMinutes ?? 0) : 0d,
            "phase_name" => _phaseName,
            "phase_is_deepener" => PhaseIsDeepener,
            _ => null,
        };

        CoreBark.UiAction = a => { if (!string.IsNullOrEmpty(a)) e.Raise("UiAction", c => c.Set("action", a!)); };
        CoreBark.TabNavigated = t => { if (!string.IsNullOrEmpty(t)) e.Raise("TabNavigated", c => c.Set("tab", t!)); };
        CoreBark.FeatureOpened = f => { if (!string.IsNullOrEmpty(f)) e.Raise("FeatureOpened", c => c.Set("feature", f!)); };
        CoreBark.AvatarClicked = () =>
        {
            e.RegisterAvatarClick();
            e.Raise("AvatarClicked", c => c.Set("clicks_60s", (double)e.AvatarClicksWithin(BarkEngine.RapidClickWindow)));
        };
        // WPF ChaosLessons.cs:187 -> BarkService.cs:583 NotifyChaosFirstTime (#3505).
        Services.Chaos.ChaosLessons.GiftGivenBark = () => e.Raise("ChaosGiftGiven");
        Services.Chaos.ChaosLessons.FirstTimeBark = id => e.Raise("ChaosFirstTime", c => c.Set("bonus_id", id));
        // WPF App.xaml.cs:2905 -> BarkService.cs:579 NotifyChaosLessonComplete: a finished Chaos lesson.
        Services.Chaos.ChaosLessons.LessonBark = id => e.Raise("ChaosLessonComplete", c => c.Set("lesson_id", id));
        CoreBark.ChaosDraftAutopick = () => e.Raise("ChaosDraftAutopick");
        CoreBark.ChaosRankUp = rank => e.Raise("ChaosRankUp", c => c.Set("rank", rank));
        CoreBark.ChaosResultsShown = (score, best, pbDelta, isPb, defused, detonated, bestCombo, difficulty) =>
            e.Raise("ChaosResultsShown", c => c.Set("score", score).Set("best_score", best).Set("pb_delta", pbDelta).Set("is_pb", isPb)
                .Set("defused", defused).Set("detonated", detonated).Set("best_combo", (double)bestCombo).Set("difficulty", difficulty));
        // WPF BarkService.cs:438 NotifyLeaderboardViewed, raised by MainWindow.Leaderboard.cs:1017 after a good refresh.
        CoreBark.LeaderboardViewed = (rank, total) =>
            e.Raise("LeaderboardViewed", c => c.Set("rank", (double)rank).Set("total", (double)total));
        CoreBark.AllLinesProvider = e.GetAllBarkLines;
        CoreModsHooks.ReloadBarkRules = e.ReloadRules;
        CoreSettingsHooks.SettingChangedSink = name => OnSettingChanged(e, name);
    }

    /// <summary>WPF App.xaml.cs:3086 and the App.* reads of the moved AwarenessRouting.cs. The observer lane
    /// attaches the arbiter; until then IsActive is false and nothing here speaks.</summary>
    internal static void SeedAwarenessMouth(BarkEngine e)
    {
        AvatarAwarenessSpeaker.ForegroundTitle = () => OperatingSystem.IsWindows()
            ? Win32Windows.ReadAwarenessForeground().Title : X11ActiveWindow.ReadForeground().Title;
        WindowAwarenessService.V2OwnsReactionsProvider = () => AwarenessV2Routing.IsActive;
        AvatarAwarenessSpeaker.RaiseBark = e.RaiseAwarenessBark;
        AvatarAwarenessSpeaker.DeliverLine = (line, doubleBounce) =>
        {
            if (App.AwarenessObserverHost is { IsRunning: false } || TubeProvider() is not { } tube || tube.IsClosedForSpeech) return false;
            tube.SpeakAwarenessLine(line, doubleBounce);
            return true;
        };
        AvatarAwarenessSpeaker.CompanionBusy = ms => TubeProvider()?.IsCompanionBusy(ms) == true;
        AvatarAwarenessSpeaker.LineSpoken = e.NotifyExternalLineSpoken;
        AvatarAwarenessSpeaker.MuteKeywordEcho = (line, ms) => EchoTarget().MuteKeywordEcho(line, ms);
        BrainAwarenessLineSource.BrainProvider = () => App.Brain;
        BrainAwarenessLineSource.AiProvider = () => App.Ai;
    }

    // The desktop lifetime owns the live tube; headless tests supply their shown tube.
    internal static Func<Views.AvatarTube.AvatarTubeWindow?> TubeProvider = () => Views.AvatarTube.AvatarTubeWindow.Live;

    /// <summary>WPF Speak (BarkService.cs:1996-2004): priority barks preempt through GigglePriority; ordinary
    /// barks queue as presets through Giggle, a voiced one carrying its clip (a queued line drops it, as WPF).</summary>
    internal static void Speak(BarkSpeech s) => Speak(s, TubeProvider());

    internal static void Speak(BarkSpeech s, Views.AvatarTube.AvatarTubeWindow? tube)
    {
        if (tube == null) return;
        if (s.SilentEgg || !s.Priority)
        {
            var voiced = !s.SilentEgg && s.AudioPath != null;
            tube.Giggle(s.Text, unprompted: s.Unprompted, phraseAudioPath: voiced ? s.AudioPath : null, barkVoice: voiced, mood: s.Mood);
            return;
        }
        tube.GigglePriority(s.Text, playSound: s.AudioPath == null, aiGenerated: false,
            phraseAudioPath: s.AudioPath, barkVoice: s.AudioPath != null, mood: s.Mood, unprompted: s.Unprompted);
    }

    private static readonly Dictionary<string, PropertyInfo?> SettingProps = new(StringComparer.Ordinal);

    /// <summary>WPF NotifySettingChanged (:357) + TryGetSettingNumber (:596). Any setting, numeric or not, is a
    /// setup action for the SessionSetupReady debounce.</summary>
    internal static void OnSettingChanged(BarkEngine e, string? name)
    {
        if (string.IsNullOrEmpty(name)) return;
        e.MarkSettingChanged();
        ArmSetupReady(e);
        PropertyInfo? pi;
        lock (SettingProps)
            if (!SettingProps.TryGetValue(name!, out pi)) SettingProps[name!] = pi = typeof(AppSettings).GetProperty(name!);
        object? raw;
        try { raw = pi?.GetValue(CoreSettings.Current); } catch { return; }
        double? value = raw switch { bool b => b ? 1 : 0, int i => i, long l => l, double d => d, float f => f, Enum en => Convert.ToDouble(en), _ => null };
        if (value is { } v) e.Raise("SettingChanged", c => c.Set("setting", name!).Set("value", v));
    }
}
