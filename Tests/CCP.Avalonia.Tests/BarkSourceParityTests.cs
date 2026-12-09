using App = ConditioningControlPanel.Avalonia.App;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Headless;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Bark;
using ConditioningControlPanel.Services.Descent;
using ConditioningControlPanel.Services.Safety;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// The bark triggers WPF 7.4.5 BarkService raises and this head did not: each source event raises its trigger
/// with WPF's payload, and the shipped rule for it (the same bark_rules.json files WPF ships) picks a line on a
/// built-in mod. One fresh engine per raise, so the 60 s global gap never hides the second.
/// </summary>
public sealed class BarkSourceParityTests
{
    private const BindingFlags AnyStatic = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
    private const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Heard
    {
        public readonly List<string> Rules = new();
        public readonly List<BarkContext> Contexts = new();
        public string? Rule => Rules.LastOrDefault();
    }

    private static string Root([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));

    private static BarkRuleSet Shipped(string mod) => BarkRuleManifest.Load(
        Path.Combine(Root(), "Assets", "sounds", "companion_audio", "bark_rules.json"),
        Path.Combine(Root(), "Assets", "sounds", "companion_audio", "mods", mod, "bark_rules.json"));

    /// <summary>A started engine over the shipped rules of <paramref name="mod"/>, wired to every head source.</summary>
    private static BarkEngine Wired(string mod, Heard heard, Clock? clock = null)
    {
        BarkHead.Stop();
        var e = new BarkEngine(() => Shipped(mod), new Random(5)) { Speak = _ => { } };
        if (clock != null) e.Clock = clock;
        e.BarkSpoken += (rule, _) => heard.Rules.Add(rule.Id);
        e.Start();
        BarkHead.Engine = e;
        BarkHead.WireSources(e);
        return e;
    }

    private static void FireEvent(Type type, string name, object? target, params object?[] args)
    {
        var field = type.GetField(name, target == null ? AnyStatic : AnyInstance)!;
        ((Delegate?)field.GetValue(target))?.DynamicInvoke(args);
    }

    /// <summary>Every engine-owned setting and seam these tests move, restored; the panic quiet is off going in.</summary>
    private static void Run(Action<AppSettings> body) => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().WithInterFont()
                .With(global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Options())
                .ConfigureFonts(global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Register).UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var s = CoreSettings.Current;
        var oldEngine = BarkHead.Engine;
        var emi = (ConditioningControlPanel.Services.EmiDesk.EmiBarkBridge.DeskFire, ConditioningControlPanel.Services.EmiDesk.EmiBarkBridge.VideoTitleProbe);
        using var emiScope = new EmiTestScope();
        var saved = (s.AvatarEnabled, s.BarkChatSuppressionMs, s.MasterVolume, s.TotalSessions, s.FlashEnabled, s.MandatoryVideosEnabled,
            new List<string>(s.BarkLifetimeFired), new Dictionary<string, List<string>>(s.BarkVariantRotation));
        var seams = (BarkHead.SessionRunningProbe, BarkHead.AssetsRoot, BarkHead.MainWindowProvider, DescentBarkWatcher.FilePath, IdleSignal.Source);
        try
        {
            if (PanicAftermath.TriggersSilenced()) PanicAftermath.EndQuiet();
            (s.AvatarEnabled, s.BarkChatSuppressionMs, s.MasterVolume, s.TotalSessions) = (true, 0, 50, 20);
            s.BarkLifetimeFired = new();
            body(s);
        }
        finally
        {
            BarkHead.Stop();
            BarkHead.Engine = oldEngine;
            (ConditioningControlPanel.Services.EmiDesk.EmiBarkBridge.DeskFire, ConditioningControlPanel.Services.EmiDesk.EmiBarkBridge.VideoTitleProbe) = emi;
            (s.AvatarEnabled, s.BarkChatSuppressionMs, s.MasterVolume, s.TotalSessions, s.FlashEnabled, s.MandatoryVideosEnabled) =
                (saved.AvatarEnabled, saved.BarkChatSuppressionMs, saved.MasterVolume, saved.TotalSessions, saved.FlashEnabled, saved.MandatoryVideosEnabled);
            s.BarkLifetimeFired = saved.Item7;
            s.BarkVariantRotation.Clear();
            foreach (var kv in saved.Item8) s.BarkVariantRotation[kv.Key] = kv.Value;
            (BarkHead.SessionRunningProbe, BarkHead.AssetsRoot, BarkHead.MainWindowProvider, DescentBarkWatcher.FilePath, IdleSignal.Source) = seams;
            DescentBarkWatcher.ResetCacheForTests();
            if (PanicAftermath.TriggersSilenced()) PanicAftermath.EndQuiet();
        }
    });

    [Theory]
    [InlineData("builtin-bambisleep")]
    [InlineData("builtin-ccp-default")]
    [InlineData("builtin-locked")]
    [InlineData("builtin-sissyhypno")]
    public void MindWipePinkRushWakeAndMemoryRecallSpeakTheirShippedLines(string mod) => Run(s =>
    {
        var heard = new Heard();
        Wired(mod, heard);
        FireEvent(typeof(MindWipePlayer), "Triggered", null);
        Assert.Equal("mindwipe", heard.Rule);

        var oldWash = PinkRushHost.Wash;
        var oldPerks = s.PerkEffects;
        try
        {
            PinkRushHost.Wash = () => { };
            s.PerkEffects = PerkEffectsMode.NoCards;
            Wired(mod, heard);
            PinkRushHost.Begin();
            Assert.Equal("pinkrush", heard.Rule);
            Wired(mod, heard);
            PinkRushHost.End();
            Assert.Equal("pinkrush_end", heard.Rule);
        }
        finally { PinkRushHost.Wash = oldWash; s.PerkEffects = oldPerks; PinkRushHost.Stop(); }

        Wired(mod, heard);
        MainShellWindow.RaiseTrayWake();
        Assert.Equal("egg_tray_wake", heard.Rule);

        Wired(mod, heard);
        typeof(ConditioningControlPanel.Services.AIService.LocalAiService).GetMethod("RaisePersistentMemoryRecalled", AnyStatic)!.Invoke(null, null);
        Assert.Equal("memory_recall", heard.Rule);
    });

    [Fact]
    public void QuizCompletedSpeaksOnlyForAGoodRun() => Run(_ =>
    {
        var heard = new Heard();
        Wired("builtin-bambisleep", heard);
        QuizService.RaiseQuizCompleted(3, passed: false, perfect: false, "Bambi");   // WPF :845: a failed run says nothing
        Assert.Empty(heard.Rules);
        QuizService.RaiseQuizCompleted(9, passed: true, perfect: false, "Bambi");
        Assert.Equal("quiz_done", heard.Rule);
    });

    [Theory]
    [InlineData("builtin-bambisleep")]
    [InlineData("builtin-ccp-default")]
    public void IdleFlipsSpeakIdleAndResume(string mod) => Run(_ =>
    {
        var heard = new Heard();
        var idle = new FakeIdle();
        IdleSignal.Source = idle;
        Wired(mod, heard);
        idle.Flip(true);
        Assert.Equal("idle", heard.Rule);
        Wired(mod, heard);
        idle.Flip(false);
        Assert.Equal("idle_resume", heard.Rule);
        IdleSignal.Source = null;
        Wired(mod, heard);
        idle.Flip(true);                                   // a detached tracker reaches nothing
        Assert.Equal(2, heard.Rules.Count);
    });

    private sealed class FakeIdle : IIdleSource
    {
        public bool IsIdle { get; private set; }
        public event EventHandler<bool>? IdleStateChanged;
        public void Flip(bool idle) { IsIdle = idle; IdleStateChanged?.Invoke(this, idle); }
    }

    [Fact]
    public void UpdatePatreonAndDiscordSpeakTheirEggs() => Run(s =>
    {
        var heard = new Heard();
        Wired("builtin-bambisleep", heard);
        FireEvent(typeof(AppUpdater), "UpdateAvailable", null, new UpdateInfo { Version = "99.1.0", IsNewer = true });
        Assert.Equal("egg_update", heard.Rule);

        var seat = typeof(AccountSeed);
        var patreonProp = seat.GetProperty("Patreon", AnyStatic)!;
        var discordProp = seat.GetProperty("Discord", AnyStatic)!;
        var (oldPatreon, oldDiscord) = (patreonProp.GetValue(null), discordProp.GetValue(null));
        var patreon = new ProviderSubscription("patreon", () => s);
        var discord = new DiscordAccount(settings: () => s);
        try
        {
            patreonProp.SetValue(null, patreon);
            discordProp.SetValue(null, discord);
            var e = Wired("builtin-bambisleep", heard);
            patreon.NotifyEntitlementRaised(PatreonTier.Level1);
            Assert.Equal("egg_patreon_up", heard.Rule);
            var up = Shipped("builtin-bambisleep").ForTrigger("PatreonTierChanged").Single(r => r.Id == "egg_patreon_up");
            Assert.False(e.ConditionsPass(up, new BarkContext("PatreonTierChanged").Set("tier", "None").Set("tier_up", false)));

            Wired("builtin-bambisleep", heard);
            typeof(DiscordAccount).GetMethod("RaiseAuthenticationChanged", AnyInstance)!.Invoke(discord, new object[] { true });
            Assert.Equal("egg_discord", heard.Rule);
            Wired("builtin-bambisleep", heard);
            var before = heard.Rules.Count;
            discord.Logout();                                // authenticated=false matches no rule
            Assert.Equal(before, heard.Rules.Count);
        }
        finally
        {
            patreonProp.SetValue(null, oldPatreon);
            discordProp.SetValue(null, oldDiscord);
            patreon.Dispose();
        }
    });

    [Fact]
    public void RoadmapEventsSpeakRoadmapLines() => Run(_ =>
    {
        var heard = new Heard();
        var roadmap = (RoadmapService)RuntimeHelpers.GetUninitializedObject(typeof(RoadmapService));
        BarkHead.AttachRoadmap(roadmap);
        Wired("builtin-bambisleep", heard);
        FireEvent(typeof(RoadmapService), "StepCompleted", roadmap, roadmap, null);
        Assert.Equal("roadmap", heard.Rule);
        Wired("builtin-bambisleep", heard);
        FireEvent(typeof(RoadmapService), "TrackUnlocked", roadmap, roadmap, default(RoadmapTrack));
        Assert.Equal("roadmap_track", heard.Rule);
        Wired("builtin-bambisleep", heard);
        FireEvent(typeof(RoadmapService), "BadgeEarned", roadmap, roadmap, EventArgs.Empty);
        Assert.Equal("roadmap_badge", heard.Rule);
    });

    [Fact]
    public void SetupReadyNeedsTwoChangesFlashAndMediaThenStalls() => Run(s =>
    {
        var heard = new Heard();
        var clock = new Clock();
        var assets = Path.Combine(Path.GetTempPath(), "ccp-s4-setup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(assets, "images"));
        try
        {
            BarkHead.SessionRunningProbe = () => false;
            BarkHead.AssetsRoot = () => assets;
            s.TotalSessions = 1;                             // setup_ready_new
            s.FlashEnabled = true;
            var e = Wired("builtin-bambisleep", heard, clock);
            BarkHead.OnSettingChanged(e, nameof(AppSettings.FlashEnabled));
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.InRange(BarkHead.SetupReadyPending!.Value.TotalSeconds, BarkHead.SetupReadyDebounceMinSec, BarkHead.SetupReadyDebounceMaxSec);
            BarkHead.OnSetupReadyTick(e);
            Assert.Empty(heard.Rules);                       // one change is not a setup
            BarkHead.OnSettingChanged(e, nameof(AppSettings.FlashEnabled));
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            BarkHead.OnSetupReadyTick(e);
            Assert.Empty(heard.Rules);                       // no media in the folder yet
            File.WriteAllBytes(Path.Combine(assets, "images", "a.png"), new byte[] { 1 });
            clock.Now = clock.Now.AddSeconds(10);
            BarkHead.OnSetupReadyTick(e);
            Assert.Equal("setup_ready_new", heard.Rule);
            // The stall follow-up re-arms for the rest of the 45 s window (WPF OnSetupReadyTick :1270-1277).
            Assert.Equal(TimeSpan.FromSeconds(45 - 10 + 2), BarkHead.SetupReadyPending);

            BarkHead.SessionRunningProbe = () => true;
            Assert.False(BarkHead.SetupConditionsMet(e));    // never over a running session
        }
        finally { try { Directory.Delete(assets, true); } catch { } }
    });

    [Fact]
    public void RefocusAfterTwentySecondsAwaySpeaksBarnumRefocus() => Run(_ =>
    {
        var heard = new Heard();
        var clock = new Clock();
        var running = true;
        BarkHead.SessionRunningProbe = () => running;
        var e = Wired("builtin-bambisleep", heard, clock);
        BarkHead.OnMainWindowDeactivated(e);
        clock.Now = clock.Now.AddSeconds(5);
        BarkHead.OnMainWindowActivated(e);
        Assert.Empty(heard.Rules);                           // a five second glance away
        BarkHead.OnMainWindowDeactivated(e);
        clock.Now = clock.Now.AddSeconds(30);
        BarkHead.OnMainWindowActivated(e);
        Assert.Equal("barnum_refocus", heard.Rule);
        Assert.Equal(1, e.RefocusCount);

        running = false;
        e = Wired("builtin-bambisleep", heard, clock);
        BarkHead.OnMainWindowDeactivated(e);
        clock.Now = clock.Now.AddSeconds(60);
        BarkHead.OnMainWindowActivated(e);
        Assert.Single(heard.Rules);                          // focus outside a session is not counted
    });

    [Fact]
    public void DescentBlockChangesSpeakTheFourMoments() => Run(_ =>
    {
        var heard = new Heard();
        var file = Path.Combine(Path.GetTempPath(), "ccp-s4-descent-" + Guid.NewGuid().ToString("N") + ".json");
        DescentBarkWatcher.FilePath = () => file;
        DescentBarkWatcher.ResetCacheForTests();
        var today = DescentBarkPolicy.TodayUtc(DateTime.UtcNow);
        DescentBlock Block(double fill, int stage, string? lastDay = null, DescentRelapse? relapse = null) => new()
        {
            DevotionDays = 4, DevotionLastDay = lastDay, Relapse = relapse,
            Stage = new DescentStage { N = stage, BankedDays = 4, DaysToNext = 3 },
            Vat = new DescentVat { Cap = 1000, TodayXp = (int)(fill * 10), FillPct = fill },
        };
        try
        {
            var descent = new DescentService(fetch: _ => System.Threading.Tasks.Task.FromResult<Newtonsoft.Json.Linq.JObject?>(null));
            var current = typeof(DescentService).GetProperty("Current")!;
            void Push(DescentBlock b)
            {
                current.SetValue(descent, b);
                descent.NotifySurfaces("test");
                global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            }
            Wired("builtin-bambisleep", heard);
            DescentBarkWatcher.Attach(descent);
            Push(Block(2, 1));                               // first sight only seeds the memory
            Assert.Empty(heard.Rules);
            Push(Block(15, 1));
            Assert.Equal("descent_near_bank", heard.Rule);
            Wired("builtin-bambisleep", heard);
            DescentBarkWatcher.Attach(descent);
            Push(Block(21, 1, today));
            Assert.Equal("descent_day_banked", heard.Rule);
            Wired("builtin-bambisleep", heard);
            DescentBarkWatcher.Attach(descent);
            Push(Block(21, 2, today));
            Assert.Equal("descent_stage_crossed", heard.Rule);
            Wired("builtin-bambisleep", heard);
            DescentBarkWatcher.Attach(descent);
            Push(Block(21, 2, today, new DescentRelapse { SurgeActive = true, SurgeMultiplier = 1.5, Multiplier = 1.5, DaysAway = 0, SurgeEndsAt = "x" }));
            Assert.Equal("descent_lapse_return", heard.Rule);
            Assert.True(File.Exists(file));
        }
        finally { try { File.Delete(file); } catch { } }
    });

    [Fact]
    public void ThePanicQuietSilencesUnpromptedBarksButNotTheUsersOwn() => Run(_ =>
    {
        var heard = new Heard();
        Wired("builtin-bambisleep", heard);
        PanicAftermath.ArmQuiet();
        FireEvent(typeof(MindWipePlayer), "Triggered", null);
        FireEvent(typeof(AppUpdater), "UpdateAvailable", null, new UpdateInfo { Version = "99.1.0", IsNewer = true });
        Assert.Empty(heard.Rules);
        MainShellWindow.RaiseTrayWake();                     // a click on the tray is the user's own
        Assert.Equal("egg_tray_wake", heard.Rule);
        PanicAftermath.EndQuiet();
    });

    [Fact]
    public void BlinkTrainerAndGazePassOnRealFlipsOnly() => Run(_ =>
    {
        var heard = new Heard();
        Wired("builtin-bambisleep", heard);
        var raised = new List<string>();
        ConditioningControlPanel.Services.EmiDesk.EmiBarkBridge.DeskFire = () => (name, _) => raised.Add(name);
        FireEvent(typeof(BlinkTrainerSession), "StateChanged", null);      // a refused start: no flip, no raise
        Assert.Empty(raised);
        var flag = typeof(BarkHead).GetField("_blinkRunning", AnyStatic)!;
        flag.SetValue(null, !BlinkTrainerSession.IsRunning);
        FireEvent(typeof(BlinkTrainerSession), "StateChanged", null);
        Assert.Equal(BlinkTrainerSession.IsRunning, (bool)flag.GetValue(null)!);   // the flip went through
        FireEvent(typeof(GazeFocus), "ActiveChanged", GazeFocus.Instance, true);
        Assert.Empty(heard.Rules);                           // neither has a shipped rule (WPF the same)
    });

    /// <summary>
    /// The five desk moments that reach EMI only through the bark mirror (Core EmiBarkBridge, rows equal to WPF
    /// 7.4.5 ConditioningControlPanel/Services/EmiDesk/EmiBarkBridge.cs): each head source, raised for real, ends
    /// in WPF's moment id with WPF's payload fields. The mirror runs at the top of Raise, before any rule.
    /// </summary>
    [Fact]
    public void DeskMomentsFedByTheBarkMirrorReachTheDesk() => Run(s =>
    {
        var fired = new List<(string Moment, Dictionary<string, object?> Ctx)>();
        // Stop (inside Wired) unseeds the bridge, so the capture is put back after every wiring.
        void Arm() => ConditioningControlPanel.Services.EmiDesk.EmiBarkBridge.DeskFire = () => (moment, payload) =>
            fired.Add((moment, payload == null ? new() : ConditioningControlPanel.Services.EmiDesk.EmiLineEngine.ToCtx(payload)
                .ToDictionary(k => k.Key, k => (object?)k.Value)));
        Wired("builtin-ccp-default", new Heard());
        Arm();

        var (oldWash, oldPerks) = (PinkRushHost.Wash, s.PerkEffects);
        var seat = typeof(AccountSeed).GetProperty("Patreon", AnyStatic)!;
        var oldPatreon = seat.GetValue(null);
        var running = typeof(BlinkTrainerSession).GetProperty(nameof(BlinkTrainerSession.IsRunning))!;
        var patreon = new ProviderSubscription("patreon", () => s);
        try
        {
            PinkRushHost.Wash = () => { };
            s.PerkEffects = PerkEffectsMode.NoCards;
            PinkRushHost.Begin();
            PinkRushHost.End();
            Assert.Equal(new[] { "pinkRushStarted", "pinkRushEnded" }, fired.Select(f => f.Moment));
            Assert.All(fired, f => Assert.Empty(f.Ctx));   // WPF: no {minutes}, a rush is a flat 60 s

            fired.Clear();
            seat.SetValue(null, patreon);
            Wired("builtin-ccp-default", new Heard());
            Arm();
            patreon.NotifyEntitlementRaised(PatreonTier.Level2);
            patreon.NotifyEntitlementRaised(PatreonTier.None);
            Assert.Equal(new[] { "tierUp", "tierLapse" }, fired.Select(f => f.Moment));
            Assert.Equal("level2", fired[0].Ctx["target"]);
            Assert.Equal("none", fired[1].Ctx["target"]);

            fired.Clear();
            running.SetValue(null, true);
            Wired("builtin-ccp-default", new Heard());     // wiring reads the trainer as running
            Arm();
            running.SetValue(null, false);
            FireEvent(typeof(BlinkTrainerSession), "StateChanged", null);
            Assert.Empty(fired);                            // the off edge is not a moment (WPF Pick)
            running.SetValue(null, true);
            FireEvent(typeof(BlinkTrainerSession), "StateChanged", null);
            FireEvent(typeof(BlinkTrainerSession), "StateChanged", null);   // a refused re-start: no second fire
            var started = Assert.Single(fired);
            Assert.Equal("blinkTrainerStarted", started.Moment);
            Assert.Equal(true, started.Ctx["running"]);
        }
        finally
        {
            running.SetValue(null, false);
            seat.SetValue(null, oldPatreon);
            patreon.Dispose();
            (PinkRushHost.Wash, s.PerkEffects) = (oldWash, oldPerks);
            PinkRushHost.Stop();
        }
    });

    [Fact]
    public void AllSkillsUnlockedReadsTheSkillTree() => Run(s =>
    {
        var old = s.UnlockedSkills;
        try
        {
            s.UnlockedSkills = new();
            Assert.False(BarkHead.AllSkillsUnlocked());
            s.UnlockedSkills = SkillDefinition.All.Select(k => k.Id).ToList();
            Assert.True(BarkHead.AllSkillsUnlocked());
        }
        finally { s.UnlockedSkills = old; }
    });
}
