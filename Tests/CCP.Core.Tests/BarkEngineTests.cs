using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ConditioningControlPanel;
using ConditioningControlPanel.Services.Bark;
using ConditioningControlPanel.Services.Awareness;
using ConditioningControlPanel.Services.EmiDesk;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>Core BarkEngine against WPF 7.1.5 BarkService: priority walk, conditions, gate, rotation, latches.</summary>
[Collection(SessionStatics.Name)]
public sealed class BarkEngineTests : IDisposable
{
    private readonly ConditioningControlPanel.Models.AppSettings _s = CoreSettings.Current;
    private readonly (bool, int, int) _old;
    private readonly List<BarkSpeech> _said = new();

    public BarkEngineTests()
    {
        _old = (_s.AvatarEnabled, _s.MasterVolume, _s.BarkChatSuppressionMs);
        (_s.AvatarEnabled, _s.MasterVolume, _s.BarkChatSuppressionMs) = (true, 50, 0);
    }

    public void Dispose() => (_s.AvatarEnabled, _s.MasterVolume, _s.BarkChatSuppressionMs) = _old;

    private static BarkRule Rule(string trigger, params string[] lines) => new()
    { Id = trigger + Guid.NewGuid().ToString("N"), Trigger = trigger, VariantPool = lines.Select(l => new BarkVariant(l)).ToList() };

    private BarkEngine Engine(params BarkRule[] rules)
    {
        var e = new BarkEngine(() => new BarkRuleSet(rules), new Random(7)) { Speak = _said.Add };
        e.Start();
        return e;
    }

    [Fact]
    public void MirrorRunsBeforeRuleLookupAndSurvivesDeskFailure()
    {
        var old = EmiBarkBridge.DeskFire;
        var fired = new List<(string, object?)>();
        try
        {
            EmiBarkBridge.DeskFire = () => (name, payload) => fired.Add((name, payload));
            var e = Engine();
            Assert.False(e.Raise("TabNavigated", c => c.Set("tab", "mirror-test-tab")));
            Assert.False(e.Raise("TabNavigated", c => c.Set("tab", "mirror-test-tab")));
            Assert.Equal("featureOpened", fired[0].Item1);
            Assert.Equal("featureOpenedRepeat", fired[1].Item1);
            Assert.Equal(2, EmiLineEngine.ToCtx(fired[1].Item2)["n"]);
            Assert.False(e.Raise("LevelUp", c => c.Set("level", 7), guaranteed: true));
            Assert.Equal("levelUp", fired[2].Item1);
            Assert.Equal(7, EmiLineEngine.ToCtx(fired[2].Item2)["level"]);
            EmiBarkBridge.DeskFire = () => (_, _) => throw new InvalidOperationException();
            Assert.True(Engine(Rule("LevelUp", "still speaks")).Raise("LevelUp", guaranteed: true));
        }
        finally { EmiBarkBridge.DeskFire = old; }
    }

    [Fact]
    public void AwarenessFramesCarryTheirWpfContextAndArmTheHold()
    {
        int holds = 0;
        var milestone = Engine(Rule("StillOnActivity", "{activity}|{still_minutes}|{app_cluster}|{app}"));
        milestone.NoteAwarenessReaction = () => holds++;
        Assert.True(milestone.RaiseAwarenessBark(new ContextFrame { Transition = TransitionKind.Milestone,
            DwellSeconds = 179, ServiceName = "Video", AppCluster = "media", AppId = "browser" }));
        Assert.Equal("Video|2|media|browser", _said.Last().Text);
        var changed = Engine(Rule("ActivityChanged", "{activity}|{category}|{app_cluster}|{app}"));
        changed.NoteAwarenessReaction = () => holds++;
        Assert.True(changed.RaiseAwarenessBark(new ContextFrame { ServiceName = "Video", Category = ActivityCategory.Unknown,
            AppCluster = "media", AppId = "browser" }));
        Assert.Equal("Video|Unknown|media|browser", _said.Last().Text);
        Assert.Equal(2, holds);
    }

    private sealed class RecordingArbiter : IReactionArbiter
    {
        public readonly List<ReactionSource> Lines = new();
        public System.Threading.Tasks.Task<ArbiterDecision> SubmitAsync(ContextFrame frame, System.Threading.CancellationToken cancellationToken = default) =>
            System.Threading.Tasks.Task.FromResult(ArbiterDecision.Silent("test"));
        public void RecordExternalLine(ReactionSource source, string? appId = null) => Lines.Add(source);
        public bool CanSpeak(ReactionSource source, string? appId = null) => true;
    }

    [Fact]
    public void ArbiterOnlyRecordsOrdinaryNonAwarenessLinesWhenV2Active()
    {
        var old = WindowAwarenessService.V2OwnsReactionsProvider;
        var arbiter = new RecordingArbiter();
        try
        {
            WindowAwarenessService.V2OwnsReactionsProvider = () => true;
            var e = Engine(Rule("Normal", "line")); e.AwarenessArbiter = arbiter;
            Assert.True(e.Raise("Normal", guaranteed: true));
            Assert.Equal(new[] { ReactionSource.Bark }, arbiter.Lines);
            var safety = Rule("Safety", "line"); safety.ClassRaw = "safety";
            e = Engine(safety); e.AwarenessArbiter = arbiter;
            Assert.True(e.Raise("Safety", guaranteed: true));
            e = Engine(Rule("Dry", "line")); e.AwarenessArbiter = arbiter; e.DryRun = true;
            Assert.False(e.Raise("Dry", guaranteed: true));
            e = Engine(Rule("ActivityChanged", "line")); e.AwarenessArbiter = arbiter;
            Assert.True(e.RaiseAwarenessBark(new ContextFrame()));
            WindowAwarenessService.V2OwnsReactionsProvider = () => false;
            e = Engine(Rule("Inactive", "line")); e.AwarenessArbiter = arbiter;
            Assert.True(e.Raise("Inactive", guaranteed: true));
            Assert.Equal(new[] { ReactionSource.Bark }, arbiter.Lines);
        }
        finally { WindowAwarenessService.V2OwnsReactionsProvider = old; }
    }

    [Fact]
    public void FiredBarkReportsToAttachedRoutingArbiterWhenNoFieldSet()
    {
        // WPF BarkService.cs:1786-1793 reports through AwarenessV2Routing.Arbiter.
        var old = WindowAwarenessService.V2OwnsReactionsProvider;
        var arbiter = new RecordingArbiter();
        try
        {
            WindowAwarenessService.V2OwnsReactionsProvider = () => true;
            AwarenessV2Routing.Attach(arbiter);
            Assert.True(Engine(Rule("Routed", "line")).Raise("Routed", guaranteed: true));
            Assert.Equal(new[] { ReactionSource.Bark }, arbiter.Lines);
        }
        finally { AwarenessV2Routing.Detach(); WindowAwarenessService.V2OwnsReactionsProvider = old; }
    }

    private sealed class DecisionSink : Serilog.Core.ILogEventSink
    {
        public readonly List<Serilog.Events.LogEvent> Events = new();
        public void Emit(Serilog.Events.LogEvent e) => Events.Add(e);
    }

    // Restack b76 (#3272): WPF LogDecision metadata, and tier latches on the raw account tier.
    [Fact]
    public void DecisionLogsHaveWpfMetadataAndLengthButNeverText()
    {
        var old = Serilog.Log.Logger; var sink = new DecisionSink();
        using var logger = new Serilog.LoggerConfiguration().MinimumLevel.Debug().WriteTo.Sink(sink).CreateLogger();
        Serilog.Log.Logger = logger;
        try
        {
            var r = Rule("Log", "private companion words"); r.Mood = "happy";
            var e = Engine(r); Assert.True(e.Raise("Log"));
            Assert.False(e.Raise("Log"));
            var fire = Assert.Single(sink.Events, x => x.Properties.ContainsKey("Chars"));
            Assert.Equal("23", fire.Properties["Chars"].ToString());
            Assert.Contains("Mood", fire.Properties.Keys); Assert.Contains("Priority", fire.Properties.Keys);
            Assert.Contains(sink.Events, x => x.Properties.ContainsKey("Reason"));
            Assert.DoesNotContain(sink.Events, x => x.RenderMessage().Contains("private companion words"));
        }
        finally { Serilog.Log.Logger = old; }
    }

    [Fact]
    public void TierLatchUsesTheRawAccountTierAndRetainsTheWpfSessionLatch()
    {
        var old = CoreAccount.CurrentTierProvider;
        try
        {
            var r = Rule("Tier", "hello"); (r.Repeatable, r.ScopeRaw) = (false, "tier");
            CoreAccount.CurrentTierProvider = () => ConditioningControlPanel.Models.PatreonTier.Level1;
            var e = Engine(r); Assert.True(e.Raise("Tier", guaranteed: true));
            Assert.True(_s.IsBarkFired(r.Id + "@Level1"));
            Assert.False(Engine(r).Raise("Tier", guaranteed: true));
            CoreAccount.CurrentTierProvider = () => ConditioningControlPanel.Models.PatreonTier.Level2;
            Assert.False(e.Raise("Tier", guaranteed: true)); // WPF also keeps a session latch
            Assert.True(Engine(r).Raise("Tier", guaranteed: true)); Assert.True(_s.IsBarkFired(r.Id + "@Level2"));
            CoreAccount.CurrentTierProvider = () => throw new InvalidOperationException();
            Assert.Equal(ConditioningControlPanel.Models.PatreonTier.None, CoreAccount.CurrentTier);
        }
        finally { CoreAccount.CurrentTierProvider = old; }
    }

    [Theory]
    [InlineData("FaceLost", true)]
    [InlineData("FaceFound", true)]
    [InlineData("Blink", true)]
    [InlineData("TrackingStateChanged", true)]
    [InlineData("IdleStateChanged", true)]
    [InlineData("ActivityChanged", true)]
    [InlineData("StillOnActivity", true)]
    [InlineData("TongueOut", false)]
    public void SensingClassificationReachesTheMouth(string trigger, bool unprompted)
    {
        Assert.True(Engine(Rule(trigger, "line")).Raise(trigger, guaranteed: true));
        Assert.Equal(unprompted, Assert.Single(_said).Unprompted);
    }

    [Fact]
    public void WebcamFieldsResolveFromLiveState()
    {
        var rule = Rule("Camera", "seen");
        rule.Conditions = new() { ["blink_count_gte"] = 2, ["face_lost_sec_gte"] = 3, ["webcam_running"] = true };
        var e = Engine(rule);
        var clock = new PopQuizSchedulerTests.FakeClock();
        e.Clock = clock;
        e.LiveField = field => field == "webcam_running";
        e.RegisterBlink();
        e.FaceLost();
        clock.Advance(TimeSpan.FromSeconds(4));
        Assert.False(e.Raise("Camera", guaranteed: true));
        e.RegisterBlink();
        e.LiveField = _ => false;
        Assert.False(e.Raise("Camera", guaranteed: true));
        e.LiveField = field => field == "webcam_running";
        Assert.True(e.Raise("Camera", guaranteed: true));
        e.FaceFound();
        Assert.False(e.Raise("Camera", guaranteed: true));
    }

    [Fact]
    public void IdleRotatesAcrossRulesAndPersistsWithoutImmediateCycleRepeat()
    {
        var old = _s.BarkIdleRotation;
        try
        {
            _s.BarkIdleRotation = new();
            var rules = Enumerable.Range(0, 4).Select(i => Rule("Idle", "idle" + i)).ToArray();
            var e = Engine(rules);
            var clock = new PopQuizSchedulerTests.FakeClock();
            e.Clock = clock;
            for (int i = 0; i < 4; i++) { Assert.True(e.DispatchIdle()); clock.Advance(TimeSpan.FromSeconds(61)); }
            Assert.Equal(4, _said.Select(x => x.Text).Distinct().Count());
            Assert.Equal(4, _s.BarkIdleRotation.Count);
            var last = _said.Last().Text;
            Assert.True(e.DispatchIdle());
            Assert.NotEqual(last, _said.Last().Text);
        }
        finally { _s.BarkIdleRotation = old; }
    }

    [Fact]
    public void IdleSkipsMuteAndSpeakingAndUsesConditions()
    {
        var rule = Rule("Idle", "eligible");
        rule.Conditions = new() { ["player_level_gte"] = _s.PlayerLevel + 1 };
        var e = Engine(rule);
        Assert.False(e.DispatchIdle());
        rule.Conditions = null;
        _s.MasterVolume = 0;
        Assert.False(e.DispatchIdle());
        _s.MasterVolume = 50;
        e.IsSpeaking = () => true;
        Assert.False(e.DispatchIdle());
        e.IsSpeaking = () => false;
        Assert.True(e.DispatchIdle());
    }

    [Fact]
    public void IdlePrefersEligibleGatedLinesDespiteAnUngatedMajority()
    {
        var old = _s.BarkIdleRotation;
        int gated = 0;
        try
        {
            var rules = Enumerable.Range(0, 32).Select(i => Rule("Idle", "plain")).ToList();
            var band = Rule("Idle", "band");
            band.Conditions = new() { ["player_level_gte"] = 0 };
            rules.Add(band);
            for (int seed = 0; seed < 200; seed++)
            {
                _s.BarkIdleRotation = new();
                var e = new BarkEngine(() => new BarkRuleSet(rules), new Random(seed))
                { Speak = speech => { if (speech.Text == "band") gated++; }, DryRun = false };
                e.Start();
                Assert.True(e.DispatchIdle());
            }
            Assert.InRange(gated, 45, 110); // uniform selection would yield only about six
        }
        finally { _s.BarkIdleRotation = old; }
    }

    [Fact]   // WPF BarkService.cs:1165,1196: an idle dry run spends the one-shot even with no mouth
    public void IdleDryRunWithoutAMouthStillCommits()
    {
        var rule = Rule("Idle", "once");
        rule.Repeatable = false;
        var e = Engine(rule);
        (e.Speak, e.DryRun) = (null, true);
        Assert.False(e.DispatchIdle());
        e.Speak = _said.Add;
        e.DryRun = false;
        Assert.False(e.DispatchIdle());
        Assert.Empty(_said);
    }

    [Fact]
    public void DryRunExercisesSessionGatesWithoutSpeechOrPersistedWrites()
    {
        var rule = Rule("T", "silent");
        rule.Repeatable = false;
        rule.ScopeRaw = "lifetime";
        var e = Engine(rule);
        e.DryRun = true;
        var before = _s.BarkVariantRotation.Count;
        Assert.False(e.Raise("T"));
        Assert.Empty(_said);
        Assert.False(_s.IsBarkFired(rule.Id));
        Assert.Equal(before, _s.BarkVariantRotation.Count);
        e.DryRun = false;
        Assert.False(e.Raise("T")); // dry-run still spends the in-memory one-shot
    }

    [Fact]
    public void TheHighestPriorityRuleWhoseConditionsPassSpeaksWithSubstitutions()
    {
        var high = Rule("T", "level {level} in {0}");
        (high.Priority, high.Conditions) = (100, new Dictionary<string, object> { ["level_gte"] = 10, ["mood_eq"] = "HAPPY" });
        var low = Rule("T", "low");
        Assert.True(Engine(low, high).Raise("T", c => c.Set("level", 12).Set("mood", "happy")));
        Assert.True(Engine(low, high).Raise("T", c => c.Set("level", 9.5).Set("mood", "happy")));
        Assert.Equal(new[] { "level 12 in that", "low" }, _said.Select(x => x.Text));
        Assert.True(_said[0].Priority);
        Assert.False(_said[1].Priority);
    }

    [Fact]
    public void TheGateHoldsCompanionOffTheSixtySecondFloorAndCooldownsButNotExemptOrGuaranteedLines()
    {
        var plain = Rule("T", "a");
        var check = Rule("AttentionCheckFail", "eyes");
        check.CooldownMs = 20000;
        var e = Engine(plain, check);
        _s.AvatarEnabled = false;
        Assert.False(e.Raise("T"));
        _s.AvatarEnabled = true;
        Assert.True(e.Raise("T"));
        Assert.False(e.Raise("T"));                     // 60 s floor
        Assert.True(e.Raise("T", guaranteed: true));    // guaranteed skips timing
        Assert.True(e.Raise("AttentionCheckFail"));     // exempt from the floor...
        Assert.False(e.Raise("AttentionCheckFail"));    // ...but not from its own cooldown
        Assert.Equal(new[] { "a", "a", "eyes" }, _said.Select(x => x.Text));
    }

    [Fact]
    public void AOneShotLatchOutlivesTheSessionAndASafetyBarkHoldsTheFloor()
    {
        var once = Rule("AttentionCheckFail", "once");
        (once.Repeatable, once.ScopeRaw) = (false, "lifetime");
        Assert.True(Engine(once).Raise("AttentionCheckFail"));
        Assert.False(Engine(once).Raise("AttentionCheckFail", guaranteed: true));   // a new session, still latched

        var panic = Rule("Panic", "safe");
        panic.ClassRaw = "safety";
        var check = Rule("AttentionCheckFail", "after");
        var e = Engine(panic, check);
        _s.AvatarEnabled = false;
        Assert.True(e.Raise("Panic"));
        _s.AvatarEnabled = true;
        Assert.False(e.Raise("AttentionCheckFail"));    // safety-active for 6 s
    }

    [Fact]
    public void VariantsRotateWithoutRepeatAcrossSessionsAndHiddenOrUnheardLinesSpendNothing()
    {
        var r = Rule("AttentionCheckFail", "a", "b", "c");
        Assert.True(Engine(r).Raise("AttentionCheckFail"));
        Assert.True(Engine(r).Raise("AttentionCheckFail"));   // restored from BarkVariantRotation
        Assert.True(Engine(r).Raise("AttentionCheckFail"));
        Assert.Equal(new[] { "a", "b", "c" }, _said.Select(x => x.Text).OrderBy(x => x));

        var hidden = Rule("AttentionCheckFail", "x");
        _s.DisabledPhraseIds.Add(BarkEngine.BarkLineId(hidden.Id, hidden.VariantPool![0]));
        Assert.False(Engine(hidden).Raise("AttentionCheckFail"));

        var once = Rule("AttentionCheckFail", "y");
        (once.Repeatable, once.ScopeRaw) = (false, "lifetime");
        var mute = new BarkEngine(() => new BarkRuleSet(new[] { once }));
        mute.Start();
        Assert.False(mute.Raise("AttentionCheckFail"));      // no mouth: the latch is not burned on silence
        Assert.False(_s.IsBarkFired(once.Id));
    }

    [Fact]   // WPF CommitFire (:1793): a safety line holds every other bark for 6 s on the engine's clock
    public void APanicSafetyLineHoldsEveryOtherBarkForSixSeconds()
    {
        var panic = Rule("Panic", "breathe");
        panic.ClassRaw = "safety";
        var clock = new PopQuizSchedulerTests.FakeClock();
        var e = Engine(panic, Rule("AttentionCheckFail", "eyes"));
        e.Clock = clock;
        Assert.True(e.Raise("Panic"));
        clock.Advance(TimeSpan.FromSeconds(5.9));
        Assert.False(e.Raise("AttentionCheckFail"));
        clock.Advance(TimeSpan.FromSeconds(0.2));
        Assert.True(e.Raise("AttentionCheckFail"));
    }

    [Fact]   // WPF AudioService.MarkWhisperAudio (:948) + EvaluateGate (:1668): a whisper holds the floor for its length + 0.25 s
    public void AnAudibleWhisperHoldsOrdinaryBarksButNotGuaranteedOrAttributionLines()
    {
        var clock = new PopQuizSchedulerTests.FakeClock();
        var e = Engine(Rule("AttentionCheckFail", "eyes"), Rule("PossessionEffect", "mine"), Rule("LockdownConscript", "drafted"));
        e.Clock = clock;
        e.MarkWhisperAudio(double.NaN);
        e.MarkWhisperAudio(-1);
        Assert.False(e.IsWhisperAudioPlaying);
        e.MarkWhisperAudio(3);
        e.MarkWhisperAudio(1);   // a shorter clip never cuts the longer window short
        Assert.False(e.Raise("AttentionCheckFail"));
        Assert.True(e.Raise("PossessionEffect"));   // text-only attribution, never a second voice
        Assert.True(e.Raise("LockdownConscript"));   // WPF BarkService.cs:114
        clock.Advance(TimeSpan.FromSeconds(3.2));
        Assert.True(e.IsWhisperAudioPlaying);
        Assert.False(e.Raise("AttentionCheckFail"));
        Assert.True(e.Raise("AttentionCheckFail", guaranteed: true));
        clock.Advance(TimeSpan.FromSeconds(0.1));
        Assert.False(e.IsWhisperAudioPlaying);
    }

    [Fact]   // WPF BarkService.cs:1704: Chaos narrator holds ordinary barks, not guaranteed or safety lines.
    public void NarratorHoldBlocksOrdinaryBarksButNotGuaranteedOrSafetyLines()
    {
        var clock = new PopQuizSchedulerTests.FakeClock();
        var panic = Rule("Panic", "safe"); panic.ClassRaw = "safety";
        var e = Engine(Rule("AttentionCheckFail", "eyes"), Rule("PossessionEffect", "mine"), panic);
        e.Clock = clock;
        bool speaking = true;
        e.IsNarratorPlaying = () => speaking;
        Assert.False(e.Raise("AttentionCheckFail"));
        Assert.False(e.Raise("PossessionEffect"));
        Assert.True(e.Raise("AttentionCheckFail", guaranteed: true));
        Assert.True(e.Raise("Panic"));
        speaking = false;
        clock.Advance(TimeSpan.FromSeconds(6.1));
        Assert.True(e.Raise("AttentionCheckFail"));
    }

    [Fact]
    public void IdleRotationPersistsAcrossEnginesAndHonorsSpeechAndVolumeGates()
    {
        var saved = _s.BarkIdleRotation;
        _s.BarkIdleRotation = new List<string>();
        try
        {
            var a = Rule("Idle", "a");
            var b = Rule("Idle", "b");
            a.Priority = b.Priority = 100;
            var e = Engine(a, b);
            e.IsSpeaking = () => true;
            Assert.False(e.DispatchIdle());
            e.IsSpeaking = () => false;
            _s.MasterVolume = 0;
            Assert.False(e.DispatchIdle());
            _s.MasterVolume = 50;
            Assert.True(e.DispatchIdle());
            Assert.Single(_s.BarkIdleRotation);
            Assert.True(Engine(a, b).DispatchIdle());
            Assert.Equal(2, _said.Select(x => x.Text).Distinct().Count());
            Assert.Equal(2, _s.BarkIdleRotation.Count);
        }
        finally { _s.BarkIdleRotation = saved; }
    }

    [Fact]
    public void AModOverlayMergesFieldByFieldOverTheBaseRule()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        File.WriteAllText(Path.Combine(dir, "base.json"),
            """[{"id":"r1","trigger":"LevelUp","priority":5,"conditions":{"level_gte":3},"variant_pool":["base"]}]""");
        File.WriteAllText(Path.Combine(dir, "mod.json"), """[{"id":"r1","priority":null,"variant_pool":["skin"]}]""");
        var rule = Assert.Single(BarkRuleManifest.Load(Path.Combine(dir, "base.json"), Path.Combine(dir, "mod.json")).AllRules);
        Assert.Equal(("LevelUp", 5, "skin"), (rule.Trigger, rule.Priority, rule.VariantPool![0].Text));
        Assert.True(rule.Conditions!.ContainsKey("level_gte"));
        Directory.Delete(dir, true);
    }

    // Preview bug 15: the shipped mod packs carry the phone app's lines (mobile_greeting on AppOpened: "yay, phone
    // time!"), and the desktop greeted its own launch with one. The desktop loader never takes a mobile_ rule,
    // from the base manifest or a mod overlay, whatever pack is installed.
    [Fact]
    public void TheDesktopNeverLoadsThePhoneAppsLines()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            File.WriteAllText(Path.Combine(dir, "base.json"),
                """[{"id":"app_open","trigger":"AppOpened","priority":5,"variant_pool":["desk"]},{"id":"mobile_idle_phone","trigger":"Idle","priority":5,"variant_pool":["pocket"]}]""");
            File.WriteAllText(Path.Combine(dir, "mod.json"),
                """[{"id":"mobile_greeting","trigger":"AppOpened","priority":260,"chance":0.4,"variant_pool":["yay, phone time!"]}]""");
            var set = BarkRuleManifest.Load(Path.Combine(dir, "base.json"), Path.Combine(dir, "mod.json"));
            Assert.Equal("app_open", Assert.Single(set.AllRules).Id);
            Assert.Equal("app_open", Assert.Single(set.ForTrigger("AppOpened")).Id);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Theory]
    [InlineData("builtin-bambisleep")]
    [InlineData("builtin-sissyhypno")]
    [InlineData("builtin-locked")]
    [InlineData("builtin-ccp-default")]
    public void NoShippedPackGreetsTheDesktopWithAPhoneLine(string mod)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !Directory.Exists(Path.Combine(root.FullName, "CCP.Core", "Services"))) root = root.Parent;
        Assert.NotNull(root);
        var audio = Path.Combine(root!.FullName, "Assets", "sounds", "companion_audio");
        var modFile = Path.Combine(audio, "mods", mod, "bark_rules.json");
        Assert.Contains("\"mobile_greeting\"", File.ReadAllText(modFile));   // the pack still carries it
        var set = BarkRuleManifest.Load(Path.Combine(audio, "bark_rules.json"), modFile);
        Assert.NotEmpty(set.ForTrigger("AppOpened"));
        Assert.DoesNotContain(set.AllRules, r => r.Id.StartsWith("mobile_", StringComparison.OrdinalIgnoreCase));
    }

    // Restack b192 (#3998): WPF BarkService.cs:197-200: only the exact value 1 enables the mode at startup.
    [Theory]
    [InlineData("1", true)]
    [InlineData("true", false)]
    [InlineData("0", false)]
    public void StartupReadsDryRunOptIn(string value, bool expected)
    {
        var old = Environment.GetEnvironmentVariable("CCP_BARK_DRYRUN");
        try
        {
            Environment.SetEnvironmentVariable("CCP_BARK_DRYRUN", value);
            Assert.Equal(expected, Engine().DryRun);
        }
        finally { Environment.SetEnvironmentVariable("CCP_BARK_DRYRUN", old); }
    }

    [Fact] // WPF BarkService.cs:1159-1166, 1772-1821, 1900-1907, 2006-2029.
    public void DryRunLogsAndAdvancesTheSessionWithoutSpeakingOrPersisting()
    {
        var once = Rule("AttentionCheckFail", "private once");
        (once.Repeatable, once.ScopeRaw) = (false, "lifetime");
        var repeat = Rule("PossessionEffect", "private a", "private b");
        var oldLogger = Serilog.Log.Logger;
        var sink = new BarkLogSink();
        Serilog.Log.Logger = new Serilog.LoggerConfiguration().MinimumLevel.Information().WriteTo.Sink(sink).CreateLogger();
        try
        {
            // Seed a fully used pool to exercise the recycle path as well as the commit path.
            var oldRotation = repeat.VariantPool!.Select(v => BarkEngine.BarkLineId(repeat.Id, v)).ToList();
            _s.BarkVariantRotation[repeat.Id] = new List<string>(oldRotation);
            var e = new BarkEngine(() => new BarkRuleSet(new[] { once, repeat }), new ZeroRandom())
                { Speak = _said.Add, DryRun = true };
            e.Start();
            int echoes = 0;
            e.BarkSpoken += (_, _) => echoes++;
            Assert.False(e.Raise("AttentionCheckFail"));
            Assert.False(e.Raise("AttentionCheckFail", guaranteed: true)); // session latch still applies
            e.Speak = null; // WPF dry-run also decides when no avatar mouth exists
            Assert.False(e.Raise("PossessionEffect"));
            Assert.False(e.Raise("PossessionEffect"));
            Assert.Empty(_said);
            Assert.Equal(0, echoes);
            Assert.False(_s.IsBarkFired(once.Id));
            Assert.False(_s.BarkVariantRotation.ContainsKey(once.Id));
            Assert.Equal(oldRotation, _s.BarkVariantRotation[repeat.Id]);
            var messages = sink.Events.Select(x => x.RenderMessage())
                .Where(m => m.Contains(once.Id) || m.Contains(repeat.Id)).ToList();
            Assert.Contains(messages, m => m.Contains("dry-run WOULD FIRE") && m.Contains(once.Id));
            Assert.Contains(messages, m => m.Contains("dry-run blocked") && m.Contains("already-fired"));
            Assert.Contains(sink.Events, ev => ev.Level == Serilog.Events.LogEventLevel.Information
                && ev.RenderMessage().Contains("dry-run blocked") && ev.RenderMessage().Contains(once.Id));
            var picks = messages.Where(m => m.Contains("WOULD FIRE") && m.Contains(repeat.Id)).ToList();
            Assert.Equal(2, picks.Count);
            Assert.NotEqual(picks[0].Split("variant#=")[1], picks[1].Split("variant#=")[1]);
            Assert.DoesNotContain(messages, m => m.Contains("private"));
            Assert.True(Engine(once).Raise("AttentionCheckFail")); // no lifetime latch survived the dry run
        }
        finally
        {
            Serilog.Log.Logger = oldLogger;
            _s.BarkVariantRotation.Remove(once.Id);
            _s.BarkVariantRotation.Remove(repeat.Id);
            _s.BarkLifetimeFired.Remove(once.Id);
        }
    }

    [Fact] // WPF BarkService.cs:2024-2028: ordinary blocked decisions remain Debug.
    public void OrdinaryBlockedDecisionsStayAtDebug()
    {
        var rule = Rule("AttentionCheckFail", "private line");
        var e = Engine(rule);
        e.DryRun = false;
        _s.AvatarEnabled = false;
        var oldLogger = Serilog.Log.Logger;
        var sink = new BarkLogSink();
        try
        {
            Serilog.Log.Logger = new Serilog.LoggerConfiguration().MinimumLevel.Information().WriteTo.Sink(sink).CreateLogger();
            Assert.False(e.Raise("AttentionCheckFail"));
            Assert.Empty(sink.Events); // the Avalonia default does not log ordinary blocks
            Serilog.Log.Logger = new Serilog.LoggerConfiguration().MinimumLevel.Debug().WriteTo.Sink(sink).CreateLogger();
            Assert.False(e.Raise("AttentionCheckFail"));
            var blocked = Assert.Single(sink.Events);
            Assert.Equal(Serilog.Events.LogEventLevel.Debug, blocked.Level);
            Assert.Contains("companion-off", blocked.RenderMessage());
            Assert.DoesNotContain("private line", blocked.RenderMessage());
        }
        finally { Serilog.Log.Logger = oldLogger; }
    }

    private sealed class ZeroRandom : Random
    {
        public override int Next(int maxValue) => 0;
    }

    private sealed class BarkLogSink : Serilog.Core.ILogEventSink
    {
        public System.Collections.Concurrent.ConcurrentQueue<Serilog.Events.LogEvent> Events { get; } = new();
        public void Emit(Serilog.Events.LogEvent e) => Events.Enqueue(e);
    }
}
