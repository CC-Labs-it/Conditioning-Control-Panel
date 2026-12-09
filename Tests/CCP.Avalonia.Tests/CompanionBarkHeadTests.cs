using App = ConditioningControlPanel.Avalonia.App;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Controls;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services.Bark;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>The companion / bark head adapters: App startup starts both, Start seeds every seam WPF pointed at
/// App.Companion / App.Bark over the shipped rules, and the CoreBark doorbell reaches the engine.</summary>
public sealed class CompanionBarkHeadTests
{
    [Fact]
    public void LevelUpReachesEmiAndStopUnseedsBridge() => WithSeamsRestored(_ =>
    {
        BarkHead.Stop();
        var oldFire = ConditioningControlPanel.Services.EmiDesk.EmiBarkBridge.DeskFire;
        var oldVideo = ConditioningControlPanel.Services.EmiDesk.EmiBarkBridge.VideoTitleProbe;
        try
        {
            BarkHead.Start();
            Assert.NotNull(ConditioningControlPanel.Services.EmiDesk.EmiBarkBridge.VideoTitleProbe);
            var fire = ConditioningControlPanel.Services.EmiDesk.EmiBarkBridge.DeskFire!()!;
            Assert.Same(ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk.EmiDeskService.Instance, fire.Target);
            Assert.Equal("Fire", fire.Method.Name);
            string? moment = null;
            ConditioningControlPanel.Services.EmiDesk.EmiBarkBridge.DeskFire = () => (name, ctx) => { moment = name; fire(name, ctx); };
            var field = typeof(ProgressionBank).GetField("LevelUp", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
            ((System.Action<int>)field.GetValue(null)!)(7);
            Assert.Equal("levelUp", moment);
            BarkHead.Stop();
            Assert.Null(ConditioningControlPanel.Services.EmiDesk.EmiBarkBridge.DeskFire);
            Assert.Null(ConditioningControlPanel.Services.EmiDesk.EmiBarkBridge.VideoTitleProbe);
        }
        finally
        {
            BarkHead.Stop();
            ConditioningControlPanel.Services.EmiDesk.EmiBarkBridge.DeskFire = oldFire;
            ConditioningControlPanel.Services.EmiDesk.EmiBarkBridge.VideoTitleProbe = oldVideo;
        }
    });

    [Fact]
    public void AwarenessBarkArmsEmiVoiceHold() => WithSeamsRestored(_ =>
    {
        var desk = ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk.EmiDeskService.Instance;
        var lines = ConditioningControlPanel.Services.EmiDesk.EmiLineEngine.Instance;
        var oldFire = ConditioningControlPanel.Services.EmiDesk.EmiBarkBridge.DeskFire;
        var oldVideo = ConditioningControlPanel.Services.EmiDesk.EmiBarkBridge.VideoTitleProbe;
        try
        {
            lines.ResetForTests();
            var e = new BarkEngine(() => BarkRuleSet.Empty);
            BarkHead.Seed(e);
            e.Start();
            e.RaiseAwarenessBark(new ConditioningControlPanel.Services.Awareness.ContextFrame());
            Assert.Equal("awarenessReaction", lines.HeldBy);
        }
        finally
        {
            desk.CheckAvatarVoiceHold();
            lines.ResetForTests();
            ConditioningControlPanel.Services.EmiDesk.EmiBarkBridge.DeskFire = oldFire;
            ConditioningControlPanel.Services.EmiDesk.EmiBarkBridge.VideoTitleProbe = oldVideo;
        }
    });

    [Fact] // A seeded test must not leave the real desk wired or its lockdown hold armed on the shared engine.
    public void SeededTestsLeaveNoEmiStateBehind()
    {
        var oldFire = ConditioningControlPanel.Services.EmiDesk.EmiBarkBridge.DeskFire;
        var lines = ConditioningControlPanel.Services.EmiDesk.EmiLineEngine.Instance;
        var heldBefore = lines.HeldBy;
        WithSeamsRestored(_ =>
        {
            var e = Seeded(Rule("LockdownCountdownTick", "tick"), out var spoken);
            e.Raise("LockdownCountdownTick");
            Assert.Equal("lockdownCountdown", lines.HeldBy);
        });
        Assert.Same(oldFire, ConditioningControlPanel.Services.EmiDesk.EmiBarkBridge.DeskFire);
        Assert.Equal(heldBefore, lines.HeldBy);
    }

    [Fact]
    public void AppStartupStartsBothHeadsOnceQuestsExist()
    {
        var src = Regex.Replace(File.ReadAllText(Path.Combine(Root(), "CCP.Avalonia", "App.axaml.cs")),
            @"//[^\n]*|/\*.*?\*/|@?""(?:[^""\\]|\\.)*""", " ", RegexOptions.Singleline);
        Assert.Matches(@"StartQuests\(\);\s*Platform\.CompanionHead\.Start\(\);\s*Platform\.BarkHead\.Start\(\);", src);
    }

    [Fact]
    public void StartSeedsTheSeamsAndTheDoorbellReachesTheEngine() => WithSeamsRestored(s =>
    {
        bool ownCompanion = !CompanionHead.Started, ownBark = BarkHead.Engine == null;
        try
        {
            CompanionHead.Start();
            BarkHead.Start();
            Assert.True(CompanionHead.Started);
            Assert.Equal(s.ActiveCompanionId, (int)CoreModsHooks.ActiveCompanionProvider!()!);
            Assert.NotNull(CoreModsHooks.SwitchCompanion);
            Assert.NotNull(CoreModsHooks.ReloadBarkRules);
            Assert.NotNull(CoreSettingsHooks.SettingChangedSink);
            Assert.NotNull(CoreBark.AvatarClicked);
            Assert.True(BarkHead.Engine!.RuleCount > 0);   // the shipped bark_rules.json
            Assert.NotEmpty(CoreBark.AllLines);            // the Phrase Manager's bark rows

            var e = Seeded(Rule("UiAction", "bye", ("action", "minimize")), out var spoken);
            CoreBark.NotifyUiAction("minimize");
            Assert.Equal("bye", spoken());
        }
        finally
        {
            if (ownCompanion) CompanionHead.Stop();
            if (ownBark) BarkHead.Stop();
        }
    });

    [Fact]
    public void PickingAssetsRaisesTheCompanionAction() => WithSeamsRestored(_ =>
    {
        var old = BarkHead.Engine;
        var owner = new Window();
        try
        {
            BarkHead.Engine = Seeded(Rule("UiAction", "assets", ("action", "pick_assets")), out var spoken);
            var picker = MainShellWindow.PickAssetsFolder(owner);
            Assert.Equal("assets", spoken());
        }
        finally { owner.Close(); BarkHead.Engine = old; }
    });

    [Fact]   // WPF MainWindow.xaml.cs:1755: a ladder-mode panic press raises her safety line before the stop pass
    public void ALadderPanicPressRaisesThePanicBark() => WithSeamsRestored(s =>
    {
        var old = (BarkHead.Engine, s.PanicKeyEnabled, s.PanicKey, s.PanicOverridesAll);
        var rule = Rule("Panic", "breathe");
        rule.ClassRaw = "safety";
        BarkHead.Engine = Seeded(rule, out var spoken);
        var shell = new MainShellWindow();
        try
        {
            (s.PanicKeyEnabled, s.PanicKey, s.PanicOverridesAll) = (true, "F8", false);
            shell.HandlePanicKeyPress(new System.DateTime(2026, 1, 1, 12, 0, 0));
            Assert.Equal("breathe", spoken());
        }
        finally
        {
            shell.Close();
            (BarkHead.Engine, s.PanicKeyEnabled, s.PanicKey, s.PanicOverridesAll) = old;
        }
    });

    [Fact]   // WPF BarkService.cs:728-733: a bouncing-text wall bounce and a corner hit each raise their bark
    public void ABounceAndACornerHitEachRaiseTheirBark() => WithSeamsRestored(_ =>
    {
        var old = (BarkHead.Engine, BouncingTextOverlay.CornerHit);
        var eng = BouncingTextOverlay.Engine;
        try
        {
            BouncingTextOverlay.CornerHit = () => { };
            BouncingTextOverlay.Stop();
            eng.SetBounds(0, 0, 1000, 800);
            eng.Measure = (_, _) => (200, 60);
            eng.Start(new ConditioningControlPanel.Models.AppSettings());
            var l = eng.Logos[0];

            BarkHead.Engine = Seeded(Rule("BouncingTextBounce", "boing"), out var spoken);
            (l.PosX, l.PosY, l.VelX, l.VelY) = (400, 300, 100, 100);
            BouncingTextOverlay.Advance(0.05);                       // mid-screen: no bounce, no bark
            Assert.Null(spoken());
            (l.PosX, l.PosY, l.VelX, l.VelY) = (2, 300, -100, 0);
            BouncingTextOverlay.Advance(0.05);                       // left wall
            Assert.Equal("boing", spoken());

            BarkHead.Engine = Seeded(Rule("BouncingTextCorner", "corner!"), out spoken);   // fresh engine: the 60 s gap is per engine
            (l.PosX, l.PosY, l.VelX, l.VelY) = (2, 2, -100, -100);
            BouncingTextOverlay.Advance(0.05);                       // both walls: a corner hit
            Assert.Equal("corner!", spoken());
        }
        finally
        {
            BouncingTextOverlay.Stop();
            eng.Measure = null;
            (BarkHead.Engine, BouncingTextOverlay.CornerHit) = old;
        }
    });

    [Fact]
    public void LuckyProcsReachBarkOnceEachAndStopDetaches() => WithSeamsRestored(settings =>
    {
        BarkHead.Stop();
        var oldPerkEffects = settings.PerkEffects;
        var oldProc = FlashOverlay.LuckyProc;
        var engine = new BarkEngine(() => BarkRuleSet.Empty);
        var moments = new List<string>();
        ConditioningControlPanel.Services.EmiDesk.EmiBarkBridge.DeskFire = () => (name, _) => moments.Add(name);
        try
        {
            settings.PerkEffects = ConditioningControlPanel.Models.PerkEffectsMode.NoCards;
            FlashOverlay.LuckyProc = LuckyFlashToast.ShowLucky;
            BarkHead.WireSources(engine);

            FlashOverlay.LuckyProc("Lucky Flash", 10);
            Assert.Equal(new[] { "luckyProc" }, moments);
            BubbleOverlay.Field.LuckyProc?.Invoke(20);
            Assert.Equal(new[] { "luckyProc", "luckyProc" }, moments);

            BarkHead.Stop();
            ConditioningControlPanel.Services.EmiDesk.EmiBarkBridge.DeskFire = () => (name, _) => moments.Add(name);
            FlashOverlay.LuckyProc("Lucky Flash", 10);
            Assert.Equal(new[] { "luckyProc", "luckyProc" }, moments);
        }
        finally
        {
            BarkHead.Stop();
            FlashOverlay.LuckyProc = oldProc;
            settings.PerkEffects = oldPerkEffects;
        }
    });

    [Fact]   // WPF BarkService.cs:917-919: the idle tracker's edge raises IdleStateChanged (EMI's appIdleLong on idle)
    public void IdleEdgeReachesBarkAndStopDetaches() => WithSeamsRestored(_ =>
    {
        BarkHead.Stop();
        var previous = ConditioningControlPanel.Services.ActivityIdleTracker.Current;
        int? idle = 0;
        var tracker = ConditioningControlPanel.Services.ActivityIdleTracker.Current = new ConditioningControlPanel.Services.ActivityIdleTracker(() => idle);
        var engine = new BarkEngine(() => BarkRuleSet.Empty);
        var moments = new List<string>();
        ConditioningControlPanel.Services.EmiDesk.EmiBarkBridge.DeskFire = () => (name, _) => moments.Add(name);
        try
        {
            BarkHead.WireSources(engine);
            idle = ConditioningControlPanel.Services.ActivityIdleTracker.IdleThresholdSeconds; tracker.Tick();
            Assert.Equal(new[] { "appIdleLong" }, moments);
            idle = 0; tracker.Tick();   // back to active: raised, but no idle moment
            Assert.Equal(new[] { "appIdleLong" }, moments);
            BarkHead.Stop();
            idle = 999; tracker.Tick();
            Assert.Equal(new[] { "appIdleLong" }, moments);
        }
        finally { BarkHead.Stop(); ConditioningControlPanel.Services.ActivityIdleTracker.Current = previous; }
    });

    [Theory]
    [InlineData("GameCompleted", "BubbleCountCompleted")]
    [InlineData("GameFailed", "BubbleCountFailed")]
    public void BubbleCountResultsReachBarkAndDetach(string source, string trigger) => WithSeamsRestored(_ =>
    {
        BarkHead.Stop();
        var previous = CoreEngine.BubbleCount;
        var game = new ConditioningControlPanel.Services.BubbleCountScheduler(new PanicSurfacesTests.CountHost());
        CoreEngine.BubbleCount = game;
        var rule = Rule(trigger, "reacted"); rule.ClassRaw = "safety";
        var engine = Seeded(rule, out var spoken); int count = 0;
        engine.BarkSpoken += (_, _) => count++;
        try
        {
            BarkHead.WireSources(engine);
            var field = game.GetType().GetField(source, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            ((System.Action?)field.GetValue(game))?.Invoke();
            Assert.Equal("reacted", spoken()); Assert.Equal(1, count);
            BarkHead.Stop();
            Assert.Null(field.GetValue(game));
        }
        finally { BarkHead.Stop(); CoreEngine.BubbleCount = previous; game.Dispose(); }
    });

    [Fact]   // WPF BarkService.cs:757-761
    public void KeywordTriggerFiredReachesBarkWithKeywordAndEffect() => WithSeamsRestored(_ =>
    {
        BarkHead.Stop();
        var rule = Rule("KeywordTriggerFired", "heard", ("keyword", "good girl"));
        rule.Conditions!["kw_effect"] = "ImageFlash";
        var e = Seeded(rule, out var spoken);
        var field = typeof(KeywordAudioRuntime).GetField("TriggerFired", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        try
        {
            BarkHead.WireSources(e);
            ((System.Action<ConditioningControlPanel.Models.KeywordTrigger>?)field.GetValue(KeywordTriggerHead.Engine))?.Invoke(
                new ConditioningControlPanel.Models.KeywordTrigger { Keyword = "good girl", VisualEffect = ConditioningControlPanel.Models.KeywordVisualEffect.ImageFlash });
            Assert.Equal("heard", spoken());
        }
        finally { BarkHead.Stop(); }
        Assert.Null(field.GetValue(KeywordTriggerHead.Engine));
    });

    [Theory]   // WPF BarkService.cs:896-902; the relay is never started, so remote control stays off
    [InlineData("CommandReceived", "RemoteCommandReceived")]
    [InlineData("ControllerConnectedChanged", "ControllerConnectedChanged")]
    public void RemoteEventsReachBarkAndStopDetaches(string source, string trigger) => WithSeamsRestored(_ =>
    {
        BarkHead.Stop();
        var old = ConditioningControlPanel.Avalonia.Views.Tabs.RemoteControlTabView.Relay;
        var relay = new ConditioningControlPanel.Services.RemoteRelay(() => null, () => null, "test", (_, _) => null, _ => { });
        ConditioningControlPanel.Avalonia.Views.Tabs.RemoteControlTabView.Relay = new(() => relay);
        // The command rule only matches when the command text reaches the bark context.
        var rule = Rule(trigger, "reacted", source == "CommandReceived" ? ("command", "pink_filter") : null); rule.ClassRaw = "safety";
        var e = Seeded(rule, out var spoken);
        try
        {
            BarkHead.WireSources(e);
            var field = typeof(ConditioningControlPanel.Services.RemoteRelay).GetField(source, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            if (field.GetValue(relay) is System.EventHandler<string> cmd) cmd(relay, "pink_filter");
            else ((System.EventHandler?)field.GetValue(relay))?.Invoke(relay, System.EventArgs.Empty);
            Assert.Equal("reacted", spoken());
            BarkHead.Stop();
            Assert.Null(field.GetValue(relay));
        }
        finally { BarkHead.Stop(); ConditioningControlPanel.Avalonia.Views.Tabs.RemoteControlTabView.Relay = old; }
    });

    [Theory]   // WPF BarkService.cs:939-941 and TutorialService.cs:254,548-560: finish and skip both raise TutorialCompleted
    [InlineData(true)]
    [InlineData(false)]
    public void TutorialCompletionReachesBarkAndStopDetaches(bool walkToEnd) => WithSeamsRestored(_ =>
    {
        BarkHead.Stop();
        var service = ConditioningControlPanel.Avalonia.Tours.TutorialHead.Service;
        if (service.IsActive) service.Skip();
        // A finished tour latches into EMI's state file; keep it and the live shell out of this test.
        var oldStore = ConditioningControlPanel.Avalonia.Tours.TutorialService.CompletionStore;
        var oldShell = ConditioningControlPanel.Avalonia.Tours.TutorialHeadHooks.ShellProvider;
        var rule = Rule("TutorialCompleted", "understood");
        rule.ClassRaw = "safety";
        var e = Seeded(rule, out var spoken);
        int count = 0;
        e.BarkSpoken += (_, _) => count++;
        try
        {
            ConditioningControlPanel.Avalonia.Tours.TutorialService.CompletionStore = new NoTourStore();
            ConditioningControlPanel.Avalonia.Tours.TutorialHeadHooks.ShellProvider = () => null;
            BarkHead.WireSources(e);
            service.Start(ConditioningControlPanel.Avalonia.Tours.TutorialType.Achievements);
            if (walkToEnd) while (service.IsActive) service.Next();
            else service.Skip();
            Assert.Equal("understood", spoken());
            Assert.Equal(1, count);

            BarkHead.Stop();
            e.ReloadRules();
            service.Start(ConditioningControlPanel.Avalonia.Tours.TutorialType.Achievements);
            if (walkToEnd) while (service.IsActive) service.Next();
            else service.Skip();
            Assert.Equal(1, count);
        }
        finally
        {
            BarkHead.Stop();
            if (service.IsActive) service.Skip();
            ConditioningControlPanel.Avalonia.Tours.TutorialService.CompletionStore = oldStore;
            ConditioningControlPanel.Avalonia.Tours.TutorialHeadHooks.ShellProvider = oldShell;
        }
    });

    private sealed class NoTourStore : ConditioningControlPanel.Avalonia.Tours.TutorialService.ITourCompletionStore
    {
        public bool Has(string name) => false;
        public void Latch(string name) { }
    }

    [Fact]   // WPF BarkService.cs:690-699: video lifecycle events reach bark and EmiBarkBridge, and Stop detaches them
    public void VideoEventsReachBarkAndEmiAndStopDetaches() => WithSeamsRestored(s =>
    {
        BarkHead.Stop();
        var old = (CoreEngine.Video, CoreDispatch.PostProvider, CoreSubliminal.BambiFreezeProvider, s.AttentionChecksEnabled);
        var clock = new VideoStepClock();
        var video = new ConditioningControlPanel.Services.MandatoryVideoScheduler(new VideoStubHost(), clock, () => new[] { "/v/pink_dream.mp4" });
        CoreEngine.Video = video;
        CoreDispatch.PostProvider = a => a();
        CoreSubliminal.BambiFreezeProvider = null;
        s.AttentionChecksEnabled = false;
        var rules = new[] { Rule("VideoAboutToStart", "about"), Rule("VideoStarted", "started"), Rule("VideoEnded", "ended") };
        foreach (var r in rules) r.ClassRaw = "safety";
        var e = new BarkEngine(() => new BarkRuleSet(rules));
        BarkHead.Seed(e);
        e.Start();
        var spoken = new List<string>();
        var moments = new List<(string Moment, string? Target)>();
        e.BarkSpoken += (_, line) => spoken.Add(line);
        System.Action<string, object?> record = (name, ctx) =>
            moments.Add((name, ctx?.GetType().GetProperty("target")?.GetValue(ctx)?.ToString()));
        ConditioningControlPanel.Services.EmiDesk.EmiBarkBridge.DeskFire = () => record;
        try
        {
            BarkHead.WireSources(e);
            Assert.True(video.Trigger(userEarned: true, path: "/v/pink_dream.mp4"));
            Assert.Equal(new[] { "about" }, spoken);
            Assert.Empty(moments);
            clock.Fire();
            Assert.Equal(new[] { "about", "started" }, spoken);
            Assert.Equal(new[] { ("videoRunning", (string?)"pink dream") }, moments);
            video.End();
            Assert.Equal(new[] { "about", "started", "ended" }, spoken);
            Assert.Equal(new[] { ("videoRunning", (string?)"pink dream"), ("videoEnded", (string?)null) }, moments);

            BarkHead.Stop();
            ConditioningControlPanel.Services.EmiDesk.EmiBarkBridge.DeskFire = () => record;
            Assert.True(video.Trigger(userEarned: true, path: "/v/pink_dream.mp4"));
            clock.Fire();
            video.End();
            Assert.Equal(3, spoken.Count);
            Assert.Equal(2, moments.Count);

            CoreEngine.Video = null;
            BarkHead.WireSources(e);
        }
        finally
        {
            BarkHead.Stop();
            video.ForceCleanup();
            (CoreEngine.Video, CoreDispatch.PostProvider, CoreSubliminal.BambiFreezeProvider, s.AttentionChecksEnabled) = old;
        }
    });

    private sealed class VideoStubHost : ConditioningControlPanel.Services.IMandatoryVideoHost
    {
        public int FloatingLimit => 1;
        public int FloatingUp => 0;
        public void Show(string path, bool strict) { }
        public double CloseAll() => 0;
        public void ShowMessage(ConditioningControlPanel.Services.AttentionVerdict verdict, int ms, System.Action then) => then();
    }

    private sealed class VideoStepClock : System.TimeProvider
    {
        private StepTimer? _timer;
        public void Fire() => _timer?.Fire();
        public override System.Threading.ITimer CreateTimer(System.Threading.TimerCallback callback, object? state, System.TimeSpan dueTime, System.TimeSpan period)
            => _timer = new StepTimer(() => callback(state));
        private sealed class StepTimer(System.Action callback) : System.Threading.ITimer
        {
            private bool _disposed;
            public void Fire() { if (!_disposed) callback(); }
            public bool Change(System.TimeSpan dueTime, System.TimeSpan period) => !_disposed;
            public void Dispose() => _disposed = true;
            public System.Threading.Tasks.ValueTask DisposeAsync() { Dispose(); return default; }
        }
    }

    [Fact]
    public void BrainDrainTriggerReachesBarkAndStopDetaches() => WithSeamsRestored(_ =>
    {
        BarkHead.Stop();
        var old = BrainDrainPlayer.Instance;
        var player = new BrainDrainPlayer((_, _) => null);
        BrainDrainPlayer.Instance = player;
        var rule = Rule("BrainDrainTriggered", "reacted");
        rule.ClassRaw = "safety";
        var e = Seeded(rule, out var spoken);
        int count = 0;
        e.BarkSpoken += (_, _) => count++;
        try
        {
            BarkHead.WireSources(e);
            var field = typeof(BrainDrainPlayer).GetField("Triggered", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            ((System.EventHandler?)field.GetValue(player))?.Invoke(player, System.EventArgs.Empty);
            Assert.Equal("reacted", spoken());
            Assert.Equal(1, count);
            BarkHead.Stop();
            Assert.Null(field.GetValue(player));
        }
        finally { BarkHead.Stop(); BrainDrainPlayer.Instance = old; }
    });

    [Theory]
    [InlineData("LevelUp", "LevelUp")]
    [InlineData("Awarded", "XPChanged")]
    [InlineData("CompanionLevelUp", "CompanionLevelUp")]
    [InlineData("MantraCompleted", "MantraCompleted")]
    [InlineData("StreakChanged", "MantraStreakChanged")]
    [InlineData("StreakBroken", "MantraStreakBroken")]
    public void ExistingServiceEventsReachBarksAndStopDetaches(string source, string trigger) => WithSeamsRestored(_ =>
    {
        BarkHead.Stop();
        var rule = Rule(trigger, "reacted");
        rule.ClassRaw = "safety"; // repeated events bypass timing, exposing duplicate or dangling handlers
        var e = Seeded(rule, out var spoken);
        int count = 0;
        e.BarkSpoken += (_, _) => count++;
        BarkHead.WireSources(e);
        // Raise the service's event itself: tests the adapter without banking XP or mutating a live mantra session.
        var type = source == "CompanionLevelUp" ? typeof(ConditioningControlPanel.Services.Companion.CompanionCore)
            : source is "LevelUp" or "Awarded" ? typeof(ProgressionBank) : App.Mantra.GetType();
        var name = source == "CompanionLevelUp" ? "LevelUp" : source;
        var field = type.GetField(name, System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        object? target = type == App.Mantra.GetType() ? App.Mantra : null;
        object?[] args = source switch
        {
            "LevelUp" or "StreakChanged" => new object?[] { 7 },
            "Awarded" => new object?[] { 4d, "test" },
            "CompanionLevelUp" => new object?[] { ConditioningControlPanel.Models.CompanionId.OGBambiSprite, 7 },
            _ => System.Array.Empty<object?>(),
        };
        try
        {
            ((System.Delegate?)field.GetValue(target))?.DynamicInvoke(args);
            Assert.Equal("reacted", spoken());
            Assert.Equal(1, count);
            BarkHead.Stop();
            // A fresh safety rule bypasses timing so a dangling subscription would be visible.
            e.ReloadRules();
            ((System.Delegate?)field.GetValue(target))?.DynamicInvoke(args);
            Assert.Equal(1, count);
        }
        finally { BarkHead.Stop(); }
    });

    // WPF BarkService.cs:956-1003: the session runner's events raise the session barks, with the WPF context and
    // live reads, and Stop detaches them.
    [Theory]
    [InlineData("Started", "SessionStarted", null, null)]
    [InlineData("Stopped", "SessionStopped", null, null)]
    [InlineData("Completed", "SessionCompleted", null, null)]
    [InlineData("PhaseChanged", "SessionPhaseChanged", "phase_is_deepener", true)]
    [InlineData("Progressed", "SessionProgress", "session_elapsed_sec_lt", 1)]
    [InlineData("Paused", "SessionPaused", "pause_n_eq", 2)]
    [InlineData("Resumed", "SessionResumed", "paused_sec_gte", 30)]
    public void SessionEventsRaiseTheirBarksAndStopDetaches(string source, string trigger, string? key, object? value) => WithSeamsRestored(_ =>
    {
        BarkHead.Stop();
        var old = (App.Sessions, CoreSession.IsSessionRunningProvider, CoreSession.IsSessionPausedProvider);
        var phaseField = typeof(BarkHead).GetField("_phaseName", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        var oldPhase = phaseField.GetValue(null);
        var runner = App.Sessions = new ConditioningControlPanel.Services.SessionRunner(new ConditioningControlPanel.Services.SessionLogService());
        typeof(ConditioningControlPanel.Services.SessionRunner).GetProperty("CurrentSession")!.SetValue(runner, new ConditioningControlPanel.Models.Session
            { Phases = { new() { Name = "Intro" }, new() { Name = "Deepener" } } });
        var rule = Rule(trigger, "reacted", key is null ? null : (key, value!));
        rule.ClassRaw = "safety";
        var e = Seeded(rule, out var spoken);
        int count = 0;
        e.BarkSpoken += (_, _) => count++;
        var name = source == "Completed" ? "Stopped" : source;
        var field = typeof(ConditioningControlPanel.Services.SessionRunner).GetField(name, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        object?[] args = source switch
        {
            "Stopped" or "Completed" => new object?[] { new ConditioningControlPanel.Models.Session(), source == "Completed" },
            "PhaseChanged" => new object?[] { 1 },
            "Paused" => new object?[] { 2 },
            "Resumed" => new object?[] { System.TimeSpan.FromSeconds(45) },
            _ => System.Array.Empty<object?>(),
        };
        try
        {
            BarkHead.WireSources(e);
            ((System.Delegate?)field.GetValue(runner))?.DynamicInvoke(args);
            Assert.Equal("reacted", spoken());
            Assert.Equal(1, count);
            BarkHead.Stop();
            e.ReloadRules();
            ((System.Delegate?)field.GetValue(runner))?.DynamicInvoke(args);
            Assert.Equal(1, count);
        }
        finally
        {
            BarkHead.Stop();
            phaseField.SetValue(null, oldPhase);
            (App.Sessions, CoreSession.IsSessionRunningProvider, CoreSession.IsSessionPausedProvider) = old;
        }
    });

    [Fact]   // WPF ResolveField :1428-1482 over BarkState.cs:26-28, :139-147: live reads, zeroed once the session is not running
    public void SessionConditionsReadTheRunnerLive() => WithSeamsRestored(_ =>
    {
        BarkHead.Stop();
        var old = (App.Sessions, CoreSession.IsSessionRunningProvider, CoreSession.IsSessionPausedProvider);
        var phaseField = typeof(BarkHead).GetField("_phaseName", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        var oldPhase = phaseField.GetValue(null);
        var type = typeof(ConditioningControlPanel.Services.SessionRunner);
        var runner = App.Sessions = new ConditioningControlPanel.Services.SessionRunner(new ConditioningControlPanel.Services.SessionLogService());
        type.GetProperty("CurrentSession")!.SetValue(runner, new ConditioningControlPanel.Models.Session
            { DurationMinutes = 20, Phases = { new() { Name = "Intro" }, new() { Name = "Deepener" } } });
        var e = Seeded(Rule("Idle", "unused"), out var unused);
        BarkRule Live(params (string, object)[] c) => new() { Conditions = c.ToDictionary(x => x.Item1, x => x.Item2) };
        try
        {
            BarkHead.WireSources(e);
            foreach (var (p, v) in new (string, object)[] { ("IsRunning", true), ("CurrentPhaseIndex", 1), ("PauseCount", 3) })
                type.GetProperty(p)!.SetValue(runner, v);
            ((System.Delegate?)type.GetField("PhaseChanged", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(runner))!.DynamicInvoke(1);
            var running = Live(("phase_name", "Deepener"), ("phase_is_deepener", true), ("session_phase_index", 1),
                ("pauses_this_session", 3), ("session_planned_min", 20), ("session_elapsed_sec_gte", 0));
            Assert.True(e.ConditionsPass(running, new BarkContext("Idle")));
            type.GetProperty("IsRunning")!.SetValue(runner, false);
            Assert.False(e.ConditionsPass(running, new BarkContext("Idle")));
            Assert.True(e.ConditionsPass(Live(("pauses_this_session", 0), ("session_phase_index", -1), ("phase_is_deepener", true)),
                new BarkContext("Idle")));
        }
        finally
        {
            BarkHead.Stop();
            phaseField.SetValue(null, oldPhase);
            (App.Sessions, CoreSession.IsSessionRunningProvider, CoreSession.IsSessionPausedProvider) = old;
        }
    });

    [Fact]
    public void EscapingAmbientBubbleRaisesMissedBark() => WithSeamsRestored(_ =>
    {
        var field = BubbleOverlay.Field;
        BarkHead.Stop();
        field.Bubbles.Clear();
        try
        {
            var e = Seeded(Rule("BubbleMissed", "missed"), out var spoken);
            BarkHead.WireSources(e);
            field.Bubbles.Add(new ConditioningControlPanel.Services.AmbientBubble { Y = -1000, Size = 100 });
            BubbleOverlay.StepChaosField();
            Assert.Empty(field.Bubbles);
            Assert.Equal("missed", spoken());
        }
        finally
        {
            field.Bubbles.Clear();
            BarkHead.Stop();
        }
    });

    [Theory]
    [InlineData("QuestsRefreshed", "QuestsRefreshed")]
    [InlineData("QuestCompleted", "QuestCompleted")]
    [InlineData("QuestProgressChanged", "QuestProgressChanged")]
    [InlineData("Unlocked", "AchievementUnlocked")]
    [InlineData("LockdownActivated", "LockdownActivated")]
    [InlineData("LockdownDeactivated", "LockdownDeactivated")]
    [InlineData("CountdownTick", "LockdownCountdownTick")]
    [InlineData("Popped", "BubblePopped")]
    public void HostedEventsReachTheEngine(string source, string trigger) => WithSeamsRestored(_ =>
    {
        var oldQuest = App.Quests;
        var oldLock = ConditioningControlPanel.Services.LockdownService.Current;
        var achievementField = typeof(App).GetField("<Achievements>k__BackingField", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        var oldAchievements = achievementField.GetValue(null);
        var dir = Directory.CreateTempSubdirectory();
        using var quests = new ConditioningControlPanel.Services.QuestService(null, dir.FullName);
        using var lockdown = new ConditioningControlPanel.Services.LockdownService();
        var achievements = new ConditioningControlPanel.Services.AchievementEngine(new ConditioningControlPanel.Services.AchievementStore(Path.Combine(dir.FullName, "achievements.json")));
        try
        {
            BarkHead.Stop();
            App.Quests = quests;
            ConditioningControlPanel.Services.LockdownService.Current = lockdown;
            achievementField.SetValue(null, achievements);
            var e = Seeded(Rule(trigger, "event"), out var spoken);
            BarkHead.WireSources(e);
            object? target = source == "Unlocked" ? achievements : source.StartsWith("Lockdown") || source == "CountdownTick" ? lockdown : source == "Popped" ? null : quests;
            var type = target?.GetType() ?? typeof(BubbleOverlay);
            var field = type.GetField(source, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static)!;
            var handler = (System.Delegate)field.GetValue(target)!;
            var parameters = handler.GetType().GetMethod("Invoke")!.GetParameters();
            var args = new object?[parameters.Length];
            for (int i = 0; i < args.Length; i++)
            {
                var t = parameters[i].ParameterType;
                args[i] = t == typeof(object) ? target : t.IsValueType ? System.Activator.CreateInstance(t)
                    : System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(t);
            }
            handler.DynamicInvoke(args);
            Assert.Equal("event", spoken());
        }
        finally
        {
            BarkHead.Stop();
            App.Quests = oldQuest;
            ConditioningControlPanel.Services.LockdownService.Current = oldLock;
            achievementField.SetValue(null, oldAchievements);
            dir.Delete(true);
        }
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DisplayedVisualsRaiseTheirBark(bool flash) => WithSeamsRestored(s =>
    {
        var old = BarkHead.Engine;
        var card = new global::Avalonia.Controls.Window();
        try
        {
            var rule = Rule(flash ? "FlashDisplayed" : "SubliminalDisplayed", "shown");
            rule.ClassRaw = "safety"; // bypasses timing, so a per-image raise would speak once per image
            BarkHead.Engine = Seeded(rule, out var spoken);
            int count = 0;
            BarkHead.Engine.BarkSpoken += (_, _) => count++;
            if (flash)
            {
                // A three-image batch whose generation is already stale: queued, never shown (WPF FlashService.cs:1672).
                var batch = Enumerable.Range(0, 3).Select(_ => ((global::Avalonia.Media.Imaging.Bitmap)new global::Avalonia.Media.Imaging.WriteableBitmap(
                    new global::Avalonia.PixelSize(1, 1), new global::Avalonia.Vector(96, 96)), default(global::Avalonia.PixelRect), "synthetic.png",
                    (global::Avalonia.Platform.Screen)null!)).ToList();
                FlashOverlay.Schedule(batch, 0, 0, int.MinValue, 1, System.TimeSpan.Zero, System.TimeSpan.Zero, false, false, 0, null);
            }
            else SubliminalOverlay.Present(card);
            Assert.Equal("shown", spoken());
            Assert.Equal(1, count);
        }
        finally { card.Close(); BarkHead.Engine = old; }
    });

    [Fact]
    public void IdleTickCallsTheEngineOnlyWhenSpeechIsReady() => WithSeamsRestored(_ =>
    {
        var old = BarkHead.Engine;
        var tube = new ConditioningControlPanel.Avalonia.Views.AvatarTube.AvatarTubeWindow(null);
        try
        {
            BarkHead.Engine = Seeded(Rule("Idle", "idle"), out var spoken);
            tube.Giggle("busy");   // a line on screen: not ready, so the tick stays silent
            tube.IdleTick();
            Assert.Null(spoken());
            tube.Close();
            tube = new ConditioningControlPanel.Avalonia.Views.AvatarTube.AvatarTubeWindow(null);
            tube.IdleTick();
            Assert.Equal("idle", spoken());
        }
        finally { tube.Close(); BarkHead.Engine = old; }
    });

    [Fact]
    public void OwnVoiceLinesTakeAnIdleTurnOnlyWithAClipOnDisk() => WithSeamsRestored(s =>
    {
        var tube = new ConditioningControlPanel.Avalonia.Views.AvatarTube.AvatarTubeWindow(null);
        var folder = ConditioningControlPanel.Models.CompanionPhrase.DefaultAudioFolder;
        var clip = Path.Combine(folder, "own-idle-test.mp3");
        var old = s.CustomCompanionPhrases.ToList();
        var oldVoice = (s.AvatarMuted, s.CompanionSpeaksIdleWhenEngineOff);
        string? playedPath = null;
        bool barkVoice = false;
        tube.SpeechAudioPlayer = (_, path, bark, done) => { playedPath = path; barkVoice = bark; done?.Invoke(); };
        try
        {
            s.AvatarMuted = false;
            s.CompanionSpeaksIdleWhenEngineOff = true;
            s.CustomCompanionPhrases.Clear();
            s.CustomCompanionPhrases.Add(new ConditioningControlPanel.Models.CustomCompanionPhrase
                { Text = "mine", Category = "VoiceLine", AudioFileName = "own-idle-test.mp3" });
            for (int i = 0; i < 30; i++) Assert.False(tube.TrySpeakOwnVoiceLine());
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(clip, new byte[] { 0 });
            tube.StartThinkingAnimation();
            var frame = tube.ThinkingFrame;
            var historyCount = tube.ChatHistory.Count;
            var turns = 0;
            while (!tube.TrySpeakOwnVoiceLine() && ++turns < 200) { }
            Assert.True(turns < 200);
            Assert.Same(frame, tube.ThinkingFrame);
            Assert.Null(playedPath);
            Assert.Equal(historyCount, tube.ChatHistory.Count);
            tube.StopThinkingAnimation();
            tube.Close();
            tube = new ConditioningControlPanel.Avalonia.Views.AvatarTube.AvatarTubeWindow(null);
            tube.SpeechAudioPlayer = (_, path, bark, done) => { playedPath = path; barkVoice = bark; done?.Invoke(); };
            tube.Show();   // a hidden avatar skips every bubble (WPF Speech.cs:481, trunk IsAvatarVisibleOnScreen)
            historyCount = tube.ChatHistory.Count;
            turns = 0;
            while (!tube.TrySpeakOwnVoiceLine() && ++turns < 200) { }
            Assert.True(turns < 200);
            Assert.True(tube.IsSpeaking);
            Assert.Equal(clip, playedPath);
            Assert.True(barkVoice);
            Assert.Equal(historyCount, tube.ChatHistory.Count);
            tube.EndSpeechBubble();
            var source = tube.GetType().GetField("_lastSpeechSource", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(tube);
            Assert.Equal(ConditioningControlPanel.Avalonia.Views.AvatarTube.AvatarTubeWindow.SpeechSource.Preset, source);
        }
        finally
        {
            tube.Close();
            File.Delete(clip);
            (s.AvatarMuted, s.CompanionSpeaksIdleWhenEngineOff) = oldVoice;
            s.CustomCompanionPhrases.Clear();
            s.CustomCompanionPhrases.AddRange(old);
        }
    });

    [Fact]
    public void IdleTickClearsAWedgedSpeechLatch() => WithSeamsRestored(_ =>
    {
        var tube = new ConditioningControlPanel.Avalonia.Views.AvatarTube.AvatarTubeWindow(null);
        try
        {
            // WPF Speech.cs:1612-1614: latched, no bubble, empty queue, no gap pending -> nothing will ever lower it.
            typeof(ConditioningControlPanel.Avalonia.Views.AvatarTube.AvatarTubeWindow)
                .GetField("_isGiggling", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(tube, true);
            tube.IdleTick();
            Assert.False(tube.IsSpeaking);
        }
        finally { tube.Close(); }
    });

    [Fact]
    public void ListeningOpenedBeforeAnIdleTickCancelsThatTick() => WithSeamsRestored(s =>
    {
        // WPF AvatarTubeWindow.Speech.cs:789 resets the cadence after showing the mic prompt.
        var oldEngine = BarkHead.Engine;
        var tube = new ConditioningControlPanel.Avalonia.Views.AvatarTube.AvatarTubeWindow(null);
        var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        var timerField = tube.GetType().GetField("_idleTimer", flags)!;
        try
        {
            s.AvatarMuted = false;
            s.IdleGiggleIntervalSeconds = 120;
            BarkHead.Engine = Seeded(Rule("Idle", "idle"), out var spoken);
            tube.RestartIdleTimer();
            var pending = (global::Avalonia.Threading.DispatcherTimer)timerField.GetValue(tube)!;
            // Make the existing tick runnable, as if its interval just elapsed, without waiting.
            typeof(global::Avalonia.Threading.DispatcherTimer).GetMethod("Promote", flags)!.Invoke(pending, null);
            tube.ShowListeningBubble("listening");
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Null(spoken());
            Assert.StartsWith("listening", tube.FindControl<TextBlock>("TxtSpeech")!.Text);
            Assert.False(pending.IsEnabled);
            var restarted = (global::Avalonia.Threading.DispatcherTimer)timerField.GetValue(tube)!;
            Assert.NotSame(pending, restarted);
            Assert.True(restarted.IsEnabled);
            Assert.Equal(System.TimeSpan.FromSeconds(120), restarted.Interval);
        }
        finally { tube.Close(); BarkHead.Engine = oldEngine; }
    });

    [Fact]
    public void IdleTimerFollowsTheSliderAndSpeechAndStopsOnClose() => WithSeamsRestored(s =>
    {
        // WPF Speech.cs:1571-1623 and MainWindow.Patreon.cs:1459: slider restart.
        var lifetime = Application.Current!.ApplicationLifetime;
        var lifetimeField = typeof(Application).GetFields(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
            .Single(f => typeof(global::Avalonia.Controls.ApplicationLifetimes.IApplicationLifetime).IsAssignableFrom(f.FieldType));
        using var desktop = new global::Avalonia.Controls.ApplicationLifetimes.ClassicDesktopStyleApplicationLifetime
        { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        lifetimeField.SetValue(Application.Current, desktop);
        var tube = new ConditioningControlPanel.Avalonia.Views.AvatarTube.AvatarTubeWindow(null);
        var timerField = tube.GetType().GetField("_idleTimer", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        try
        {
            s.IdleGiggleIntervalSeconds = 120;
            ((IList<Window>)desktop.Windows).Add(tube); // Headless setup does not run the desktop window tracker.
            tube.Show();
            Assert.Same(tube, ConditioningControlPanel.Avalonia.Views.AvatarTube.AvatarTubeWindow.Live);
            var first = (global::Avalonia.Threading.DispatcherTimer)timerField.GetValue(tube)!;
            Assert.True(first.IsEnabled);
            s.IdleGiggleIntervalSeconds = 90;
            var cell = new ConditioningControlPanel.Avalonia.Views.Controls.Companion.Runtime.WorkshopBehaviorCell();
            cell.FindControl<global::Avalonia.Controls.Slider>("SliderIdleIntervalCompanion")!.Value = 60;
            var changed = (global::Avalonia.Threading.DispatcherTimer)timerField.GetValue(tube)!;
            Assert.False(first.IsEnabled);
            Assert.Equal(System.TimeSpan.FromSeconds(60), changed.Interval);
            tube.Giggle("busy");
            var spoken = (global::Avalonia.Threading.DispatcherTimer)timerField.GetValue(tube)!;
            Assert.False(changed.IsEnabled);
            Assert.True(spoken.IsEnabled);
            s.IdleGiggleIntervalSeconds = 75;
            tube.IdleTick();
            Assert.Equal(System.TimeSpan.FromSeconds(75), spoken.Interval);
            tube.Close();
            Assert.False(spoken.IsEnabled);
        }
        finally { tube.Close(); lifetimeField.SetValue(Application.Current, lifetime); }
    });

    [Fact] // WPF ChaosLessons.cs:187 and BarkService.cs:583 (#3505).
    public void FirstTimeBarkPassesTheBonusIdToTheEngine() => WithSeamsRestored(_ =>
    {
        Seeded(Rule("ChaosFirstTime", "first play", ("bonus_id", "first_play")), out var spoken);
        ConditioningControlPanel.Services.Chaos.ChaosLessons.FirstTimeBark!("first_taste");
        Assert.Null(spoken());
        ConditioningControlPanel.Services.Chaos.ChaosLessons.FirstTimeBark!("first_play");
        Assert.Equal("first play", spoken());
    });

    [Theory]   // WPF BarkService.cs:438: rank and total reach the rules (the shipped lb_* rules match on rank; 0 = unranked)
    [InlineData(2, "top3")]
    [InlineData(0, "unranked")]
    [InlineData(40, "field")]
    public void LeaderboardViewedPassesRankAndTotalToTheEngine(int rank, string expected) => WithSeamsRestored(_ =>
    {
        BarkRule R(string id, string line, params (string, object)[] c)
        {
            var r = Rule("LeaderboardViewed", line);
            r.Id = id;
            r.ClassRaw = "safety";   // bypasses timing so every case speaks
            r.Conditions = c.ToDictionary(x => x.Item1, x => x.Item2);
            return r;
        }
        var e = new BarkEngine(() => new BarkRuleSet(new[]
        {
            R("lb_top3", "top3", ("rank_gte", 1), ("rank_lte", 3), ("total_eq", 1234)),
            R("lb_unranked", "unranked", ("rank_eq", 0), ("total_eq", 1234)),
            R("lb_field", "field", ("rank_gt", 10), ("total_eq", 1234)),
        }));
        BarkHead.Seed(e);
        e.Start();
        string? said = null;
        e.BarkSpoken += (_, line) => said = line;
        CoreBark.NotifyLeaderboardViewed(rank, 1234);
        Assert.Equal(expected, said);
    });

    [Fact]
    public void GiftGivenBarkReachesTheEngine() => WithSeamsRestored(_ =>
    {
        Seeded(Rule("ChaosGiftGiven", "gift"), out var spoken);
        ConditioningControlPanel.Services.Chaos.ChaosLessons.GiftGivenBark!();
        Assert.Equal("gift", spoken());
    });

    private sealed class WebcamBarkClock : System.TimeProvider
    {
        private global::System.DateTimeOffset _now = global::System.DateTimeOffset.UtcNow;
        public override System.DateTimeOffset GetUtcNow() => _now;
        public void Advance(System.TimeSpan by) => _now += by;
    }

    [Theory]
    [InlineData("Blink")]
    [InlineData("MouthOpen")]
    [InlineData("TongueOut")]
    [InlineData("LongStare")]
    [InlineData("FaceLost")]
    [InlineData("FaceFound")]
    [InlineData("TrackingStateChanged")]
    public void WebcamEventsReachBarksAndDetach(string trigger) => WithSeamsRestored(settings =>
    {
        BarkHead.Stop();
        var rule = Rule(trigger, "camera");
        rule.ClassRaw = "safety";
        rule.Conditions = trigger switch
        {
            "Blink" => new() { ["blink_count_gte"] = 2 },
            "FaceFound" => new() { ["face_lost_sec_gt"] = 0 },
            "TrackingStateChanged" => new() { ["state"] = WebcamTracker.Instance.State.ToString() },
            _ => null,
        };
        var e = Seeded(rule, out _);
        var clock = new WebcamBarkClock();
        e.Clock = clock;
        int count = 0;
        e.BarkSpoken += (_, _) => count++;
        var camera = WebcamTracker.Instance;
        System.Action fire = trigger switch
        {
            "Blink" => camera.RaiseBlinkForTest,
            "MouthOpen" => camera.RaiseMouthForTest,
            "TongueOut" => camera.RaiseTongueForTest,
            "LongStare" => camera.RaiseLongStareForTest,
            "FaceLost" => camera.RaiseFaceLostForTest,
            "FaceFound" => camera.RaiseFaceFoundForTest,
            _ => camera.RaiseStateForTest,
        };
        try
        {
            BarkHead.WireSources(e);
            if (trigger == "Blink") { fire(); Assert.Equal(0, count); }
            if (trigger == "FaceFound") { camera.RaiseFaceLostForTest(); clock.Advance(System.TimeSpan.FromSeconds(2)); }
            fire();
            Assert.Equal(1, count);
            if (trigger == "FaceFound") Assert.Equal(0, e.FaceLostSeconds);
            BarkHead.Stop();
            if (trigger == "FaceFound") { e.FaceLost(); clock.Advance(System.TimeSpan.FromSeconds(2)); }
            fire();
            Assert.Equal(1, count);
        }
        finally { BarkHead.Stop(); }
    });

    [Fact]
    public void WebcamStateBarksCaptureTransitionsAndIgnoreCalibration() => WithSeamsRestored(settings =>
    {
        BarkHead.Stop();
        var camera = WebcamTracker.Instance;
        var original = camera.State;
        var calibration = camera.Calibration;
        var denied = Rule("TrackingStateChanged", "denied", ("state", "CameraDenied"));
        var inUse = Rule("TrackingStateChanged", "in use", ("state", "CameraInUse"));
        denied.ClassRaw = inUse.ClassRaw = "safety";
        var e = new BarkEngine(() => new BarkRuleSet(new[] { denied, inUse }));
        BarkHead.Seed(e);
        e.Start();
        var spoken = new List<string>();
        e.BarkSpoken += (_, line) => spoken.Add(line);
        try
        {
            camera.SetTrackingState(ConditioningControlPanel.Services.WebcamTrackingState.Stopped);
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            BarkHead.WireSources(e);
            camera.SetTrackingState(ConditioningControlPanel.Services.WebcamTrackingState.CameraDenied);
            camera.SetTrackingState(ConditioningControlPanel.Services.WebcamTrackingState.CameraInUse);
            camera.SetTrackingState(ConditioningControlPanel.Services.WebcamTrackingState.CameraInUse);
            camera.SetCalibrationLive(calibration);
            Assert.Empty(spoken);
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal(new[] { "denied", "in use" }, spoken);
            BarkHead.Stop();
            camera.SetTrackingState(ConditioningControlPanel.Services.WebcamTrackingState.CameraDenied);
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal(2, spoken.Count);
        }
        finally
        {
            BarkHead.Stop();
            camera.SetTrackingState(original);
            camera.SetCalibrationLive(calibration);
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        }
    });

    private static BarkRule Rule(string trigger, string line, (string Key, object Value)? condition = null) => new()
    {
        Id = "t_" + trigger, Trigger = trigger, VariantPool = new() { new BarkVariant(line) },
        Conditions = condition is { } c ? new Dictionary<string, object> { [c.Key] = c.Value } : null,
    };

    private static BarkEngine Seeded(BarkRule rule, out System.Func<string?> spoken)
    {
        var e = new BarkEngine(() => new BarkRuleSet(new[] { rule }));
        BarkHead.Seed(e);
        e.Start();
        string? said = null;
        e.BarkSpoken += (_, line) => said = line;
        spoken = () => said;
        return e;
    }

    /// <summary>Every seam BarkHead / CompanionHead set, and the settings the engine writes, restored (P02).</summary>
    private static void WithSeamsRestored(System.Action<ConditioningControlPanel.Models.AppSettings> body) => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().WithInterFont()
                .With(global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Options())
                .ConfigureFonts(global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Register).UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var s = CoreSettings.Current;
        var hooks = (CoreModsHooks.ActiveCompanionProvider, CoreModsHooks.SwitchCompanion, CoreModsHooks.ReloadBarkRules,
            CoreSettingsHooks.SettingChangedSink, CoreBark.UiAction, CoreBark.TabNavigated, CoreBark.FeatureOpened, CoreBark.AvatarClicked);
        var chaos = (CoreBark.ChaosDraftAutopick, CoreBark.ChaosRankUp, CoreBark.ChaosResultsShown, CoreBark.AllLinesProvider);
        var leaderboard = CoreBark.LeaderboardViewed;
        var firstTimeBark = ConditioningControlPanel.Services.Chaos.ChaosLessons.FirstTimeBark;
        var giftGivenBark = ConditioningControlPanel.Services.Chaos.ChaosLessons.GiftGivenBark;
        var emi = (ConditioningControlPanel.Services.EmiDesk.EmiBarkBridge.DeskFire, ConditioningControlPanel.Services.EmiDesk.EmiBarkBridge.VideoTitleProbe);
        // Seed points the bridge at the real desk, whose holds land on the shared line engine.
        using var emiScope = new EmiTestScope();
        var state = (s.AvatarEnabled, s.BarkChatSuppressionMs, new Dictionary<string, List<string>>(s.BarkVariantRotation));
        try
        {
            (s.AvatarEnabled, s.BarkChatSuppressionMs) = (true, 0);
            body(s);
        }
        finally
        {
            (CoreModsHooks.ActiveCompanionProvider, CoreModsHooks.SwitchCompanion, CoreModsHooks.ReloadBarkRules,
                CoreSettingsHooks.SettingChangedSink, CoreBark.UiAction, CoreBark.TabNavigated, CoreBark.FeatureOpened, CoreBark.AvatarClicked) = hooks;
            (CoreBark.ChaosDraftAutopick, CoreBark.ChaosRankUp, CoreBark.ChaosResultsShown, CoreBark.AllLinesProvider) = chaos;
            CoreBark.LeaderboardViewed = leaderboard;
            ConditioningControlPanel.Services.Chaos.ChaosLessons.FirstTimeBark = firstTimeBark;
            ConditioningControlPanel.Services.Chaos.ChaosLessons.GiftGivenBark = giftGivenBark;
            (ConditioningControlPanel.Services.EmiDesk.EmiBarkBridge.DeskFire, ConditioningControlPanel.Services.EmiDesk.EmiBarkBridge.VideoTitleProbe) = emi;
            (s.AvatarEnabled, s.BarkChatSuppressionMs) = (state.AvatarEnabled, state.BarkChatSuppressionMs);
            s.BarkVariantRotation.Clear();
            foreach (var kv in state.Item3) s.BarkVariantRotation[kv.Key] = kv.Value;
        }
    });

    private static string Root([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));
}
