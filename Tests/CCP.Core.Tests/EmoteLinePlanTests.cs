using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ConditioningControlPanel.Services.Companion;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>
/// The spoken-line sequence the tube plays on an animated emote set, at WPF's numbers
/// (ConditioningControlPanel/AvatarTube/AvatarTubeWindow.CirceEmotes.cs:626-944, 1221-1376).
/// </summary>
public class EmoteLinePlanTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "CCP.Core", "Services")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
    }

    private static EmoteMap Shipped(string folder)
    {
        var dir = Path.Combine(RepoRoot(), "Assets", folder);
        var timing = Path.Combine(dir, "clip_timing.json");
        return EmoteMap.Parse(File.ReadAllText(Path.Combine(dir, "emotes.json")),
            File.Exists(timing) ? File.ReadAllText(timing) : null,
            clip => File.Exists(Path.Combine(dir, clip + ".gif")) || File.Exists(Path.Combine(dir, clip + ".webp")));
    }

    [Fact]
    public void Avatar0MapCarriesWpfPacingPoolsAndTimings()
    {
        var m = Shipped("avatar0_emotes");
        Assert.Equal(1000, m.FadeMs);
        Assert.Equal(new[] { "talkA", "talkB", "talkC", "talkD", "talkE", "talkF" }, m.TalkPool);
        Assert.Equal(3, m.MaxTalkClips);
        Assert.Equal((1000, 500, 2500), (m.TalkStartDelayMs, m.TalkLeadOutMs, m.MinClipMs));
        Assert.Equal(new[] { "giggle", "sultry", "wink", "tease", "blowkiss", "adoring", "flirt", "shy" }, m.Expressive);
        Assert.Equal(1.4, m.NonverbalMaxSec);
        Assert.Equal(new[] { "shy", "sultry", "adoring", "tender", "blowkiss" }, m.ClickEmotes);
        Assert.Equal((250, 7000, 7200), EmoteLinePlan.TalkTiming(m, "talkA"));
        Assert.Equal(10, m.Idle.Count); Assert.Equal(("idle", 6), m.Idle[0]);
        for (int i = 1; i < m.StemPrefix.Count; i++) Assert.True(m.StemPrefix[i - 1].Key.Length >= m.StemPrefix[i].Key.Length);
    }

    [Fact]
    public void CirceSetsMergeTheLegacyTalkListsAndPruneMissingPools()
    {
        var p1 = Shipped("circe_emotes");
        Assert.Equal(new[] { "talkA", "idle6" }, p1.TalkPool);
        Assert.Equal(800, p1.FadeMs);
        Assert.Empty(p1.Expressive);       // none of WPF's default expressive clips ship for Circe (#376/#377)
        Assert.Empty(p1.ClickEmotes);      // nor the default click emotes: a click leaves her idle
        Assert.Equal((600, 3100, 3100), EmoteLinePlan.TalkTiming(p1, "talkA"));   // untimed clip: WPF's fallback
        foreach (var f in new[] { "circe_emotes_p2", "circe_emotes_p3", "circe_emotes_p4" })
        {
            var m = Shipped(f);
            Assert.Equal(new[] { "talkA", "talkB" }, m.TalkPool);
            Assert.Equal(new[] { ("idle", 1) }, m.Idle);
            Assert.Equal("denial", EmoteLinePlan.ResolveReaction(m, null, "strict"));
        }
    }

    [Fact]
    public void ReactionResolvesLongestStemThenMoodThenNothing()
    {
        var m = Shipped("avatar0_emotes");
        Assert.Equal("celebrate", EmoteLinePlan.ResolveReaction(m, "LEVEL_UP_3", null));
        Assert.Equal("tender", EmoteLinePlan.ResolveReaction(m, "still_on_youtube", "teasing"));
        Assert.Equal("tease", EmoteLinePlan.ResolveReaction(m, "unmapped_line", " teasing , playful"));
        Assert.Null(EmoteLinePlan.ResolveReaction(m, "unmapped_line", "nonsense"));
        var nested = EmoteMap.Parse("{stemPrefix:{a:'one',ab:'two'}}", null, _ => true);
        Assert.Equal("two", EmoteLinePlan.ResolveReaction(nested, "abc", null));
        Assert.Equal("one", EmoteLinePlan.ResolveReaction(nested, "acb", null));
    }

    [Fact]
    public void DurationEstimateAndNonverbalReadAsWpf()
    {
        Assert.Equal(2.5, EmoteLinePlan.EstimateDurationSec(""));
        Assert.Equal(2.0, EmoteLinePlan.EstimateDurationSec("hi"));
        Assert.Equal(5.3, EmoteLinePlan.EstimateDurationSec("one two three four five six seven eight nine ten"), 6);
        Assert.Equal(7.0, EmoteLinePlan.EstimateDurationSec(string.Join(' ', Enumerable.Repeat("w", 20))));
        Assert.True(EmoteLinePlan.IsNonverbal("*giggles*", null, 2, 1.4));
        Assert.True(EmoteLinePlan.IsNonverbal("mmm~ giggles", null, 2, 1.4));
        Assert.False(EmoteLinePlan.IsNonverbal("giggle I love being yours", null, 2, 1.4));
        Assert.True(EmoteLinePlan.IsNonverbal(null, "x.mp3", 1.2, 1.4));
        Assert.False(EmoteLinePlan.IsNonverbal(null, "x.mp3", 1.5, 1.4));
        Assert.False(EmoteLinePlan.IsNonverbal(null, null, 1.2, 1.4));
    }

    [Fact]
    public void TalkClipsAreTimedToTheVoiceWithLateJoinAndEarlyBowOut()
    {
        var m = Shipped("avatar0_emotes");
        var d = EmoteLinePlan.PlanTalkSequence(m, new List<string> { "talkA", "talkB", "talkC" }, "celebrate", 10.0, 0);
        Assert.False(d.ReactionOnly);
        Assert.Equal("talkA", d.FirstClip);
        Assert.Equal(1000, d.StartDelayMs);   // talkStartDelayMs into the line
        Assert.Equal(0, d.AudioLeadInMs);     // voice first
        // talkB opens its mouth (250) where talkA's talking ends (7000); talkC would start after the deadline;
        // the reaction lands 500 ms before the line ends: 10000 - 500 - 1000.
        Assert.Equal(new[] { new EmoteStep(6750, "talkB", false), new EmoteStep(8500, "celebrate", true) }, d.Schedule);

        // The current clip still owes 1200 ms of its minimum: the join waits that instead of 1000.
        var held = EmoteLinePlan.PlanTalkSequence(m, new List<string> { "talkA" }, "tease", 3.0, 1200);
        Assert.Equal(1200, held.StartDelayMs);
        Assert.Equal(new[] { new EmoteStep(1300, "tease", true) }, held.Schedule);

        // Too short for a 500 ms talk window: the reaction alone, after the hold, voice still first.
        var shortLine = EmoteLinePlan.PlanTalkSequence(m, new List<string> { "talkA" }, "tease", 1.9, 0);
        Assert.True(shortLine.ReactionOnly); Assert.Equal("tease", shortLine.FirstClip);
        Assert.Equal(0, shortLine.StartDelayMs); Assert.Equal(0, shortLine.AudioLeadInMs);
        var shortHeld = EmoteLinePlan.PlanTalkSequence(m, new List<string> { "talkA" }, "tease", 2.5, 2000);
        Assert.True(shortHeld.ReactionOnly); Assert.Equal(2000, shortHeld.StartDelayMs); Assert.Equal(0, shortHeld.AudioLeadInMs);

        // A line the planned clips cannot reach repeats the last clip once (graceful tail), on fallback timing.
        var circe = Shipped("circe_emotes");
        var tail = EmoteLinePlan.PlanTalkSequence(circe, new List<string> { "talkA" }, "praise", 7.0, 0);
        Assert.Equal(new[] { new EmoteStep(2500, "talkA", false), new EmoteStep(5500, "praise", true) }, tail.Schedule);
    }

    [Fact]
    public void PlanTalkPicksASnappyFirstClipAndCoversTheLineUpToTheCap()
    {
        var m = Shipped("avatar0_emotes");
        var rng = new Random(7);
        Assert.Single(EmoteLinePlan.PlanTalk(m, 5.0, rng));     // 6750 ms of talking covers 5 s
        Assert.Equal(2, EmoteLinePlan.PlanTalk(m, 10.0, rng).Count);
        var capped = EmoteLinePlan.PlanTalk(m, 60.0, rng);
        Assert.Equal(3, capped.Count); Assert.Equal(3, capped.Distinct().Count());

        var slow = EmoteMap.Parse("{talking:{pool:['slow','quick']}}", "{slow:{durationMs:4000,speakStartMs:900,speakEndMs:3000},quick:{durationMs:4000,speakStartMs:300,speakEndMs:3000}}", _ => true);
        for (int i = 0; i < 20; i++) Assert.Equal("quick", EmoteLinePlan.PlanTalk(slow, 2.0, rng)[0]);
        var none = EmoteMap.Parse("{talking:{pool:['b','a']}}", "{a:{durationMs:4000,speakStartMs:800,speakEndMs:3000},b:{durationMs:4000,speakStartMs:1200,speakEndMs:3000}}", _ => true);
        Assert.Equal("a", EmoteLinePlan.PlanTalk(none, 2.0, rng)[0]);   // no snappy clip: the earliest opener
    }

    [Fact]
    public void GigglesAndHeldLinesPlayOneClipAndHoldTheVoiceForIt()
    {
        var m = Shipped("avatar0_emotes");
        var rng = new Random(3);
        var giggle = EmoteLinePlan.PlanLine(m, null, null, "*giggles*", null, silent: false, 0, "giggle", 1000, rng);
        Assert.True(giggle.ReactionOnly); Assert.Contains(giggle.FirstClip, m.Expressive); Assert.NotEqual("giggle", giggle.FirstClip);
        Assert.Equal(1000, giggle.StartDelayMs); Assert.Equal(1250, giggle.AudioLeadInMs);

        var held = EmoteLinePlan.PlanLine(m, "level_up_2", "lvl.mp3", "Level up!", null, silent: true, 0, "idle", 2500, rng);
        Assert.True(held.ReactionOnly); Assert.Equal("celebrate", held.FirstClip); Assert.Equal(2750, held.AudioLeadInMs);

        var spoken = EmoteLinePlan.PlanLine(m, "level_up_2", "lvl.mp3", "Level up!", null, silent: false, 4.0, "idle", 0, rng);
        Assert.False(spoken.ReactionOnly); Assert.StartsWith("talk", spoken.FirstClip);
        Assert.Equal("celebrate", spoken.Schedule[^1].Clip); Assert.Equal(2500, spoken.Schedule[^1].AtMs);   // 4000 - 500 - 1000

        // Unknown audio length falls back to the text estimate.
        var unknown = EmoteLinePlan.PlanLine(m, null, "missing.mp3", "one two three four five six seven eight nine ten", "teasing", false, 0, null, 0, rng);
        Assert.Equal(new EmoteStep(3800, "tease", true), unknown.Schedule[^1]);   // 5300 - 500 - 1000

        var greeting = EmoteLinePlan.ReactionOnly("greeting", 0, 2500, skipHold: true);
        Assert.Equal((0, 0), (greeting.StartDelayMs, greeting.AudioLeadInMs));
        Assert.Equal(3000, EmoteLinePlan.ReactionOnly("x", 250, 9000).AudioLeadInMs);   // WPF clamps the audio wait at 3 s
    }

    [Fact]
    public void IdleAndExpressivePicksAvoidTheClipOnScreenAndFollowWeights()
    {
        var m = EmoteMap.Parse("{idleRotation:[{clip:'a',weight:6},{clip:'b',weight:1}],expressive:{pool:['x','y']}}", null, _ => true);
        var rng = new Random(11);
        int a = 0;
        for (int i = 0; i < 700; i++) { var c = EmoteLinePlan.PickWeightedIdle(m, null, rng); if (c == "a") a++; }
        Assert.InRange(a, 520, 680);
        for (int i = 0; i < 50; i++) Assert.Equal("b", EmoteLinePlan.PickWeightedIdle(m, "a", rng));
        for (int i = 0; i < 50; i++) Assert.Equal("y", EmoteLinePlan.PickExpressive(m, "x", rng));
        Assert.Equal("idle", EmoteLinePlan.PickWeightedIdle(EmoteMap.Parse("{}", null, _ => true), null, rng));
        Assert.Equal((0, 1500, 0, 2500), (EmoteLinePlan.RemainingHoldMs(m, null, 0), EmoteLinePlan.RemainingHoldMs(m, "a", 1000),
            EmoteLinePlan.RemainingHoldMs(m, "a", 5000), EmoteLinePlan.RemainingHoldMs(m, "a", -5)));
    }
}
