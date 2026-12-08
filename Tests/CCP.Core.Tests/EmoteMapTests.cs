using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ConditioningControlPanel.Services.Companion;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>The tube's emote choices (WPF AvatarTubeWindow.CirceEmotes.cs, now shared in Core EmoteMap).</summary>
public class EmoteMapTests
{
    private static readonly JObject Emotes = JObject.Parse("""
        {
          "fadeMs": 800,
          "idleRotation": [ { "clip": "idle", "weight": 6 }, { "clip": "sway", "weight": 2 } ],
          "talking": { "pool": [ "talk_a", "talk_b", "talk_c" ], "maxTalkClips": 3 },
          "expressive": { "pool": [ "giggle", "smirk", "ghost" ], "nonverbalMaxSec": 1.4 },
          "talkStartDelayMs": 1000, "talkLeadOutMs": 500, "minClipMs": 2500,
          "clickEmotes": [ "giggle", "smirk", "ghost" ],
          "stemPrefix": { "level": "smirk", "level_up": "joy", "greeting": "greeting" },
          "mood": { "playful": "giggle", "proud": "joy" }
        }
        """);
    private static readonly JObject Timing = JObject.Parse("""
        {
          "_comment": "ms",
          "talk_a": { "durationMs": 6000, "speakStartMs": 460, "speakEndMs": 3530 },
          "talk_b": { "durationMs": 6000, "speakStartMs": 410, "speakEndMs": 3860 },
          "talk_c": { "durationMs": 6000, "speakStartMs": 900, "speakEndMs": 3570 }
        }
        """);
    private static EmoteMap Map() => EmoteMap.Parse(Emotes, Timing, clip => clip != "ghost");

    [Fact]
    public void ParseReadsTheKnobsAndDropsClipsTheFolderDoesNotShip()
    {
        var map = Map();
        Assert.Equal(800, map.FadeMs);
        Assert.Equal(new[] { "giggle", "smirk" }, map.Expressive);
        Assert.Equal(new[] { "giggle", "smirk" }, map.ClickEmotes);
        Assert.DoesNotContain("ghost", map.KnownClips);
        Assert.Contains("joy", map.KnownClips);
        Assert.Equal((460, 3530, 6000), map.TalkTiming("talk_a"));
        Assert.Equal((EmoteMap.TalkFallbackStartMs, EmoteMap.TalkFallbackStartMs + EmoteMap.TalkFallbackLenMs,
            EmoteMap.TalkFallbackStartMs + EmoteMap.TalkFallbackLenMs), map.TalkTiming("untimed"));
    }

    [Fact]
    public void IdleIsWeightedAndNeverRepeatsTheClipOnScreen()
    {
        var map = Map(); var random = new Random(7);
        var picks = Enumerable.Range(0, 400).Select(_ => map.PickIdle(null, random)).ToList();
        Assert.InRange(picks.Count(p => p == "idle"), 250, 350);   // 6 : 2
        Assert.All(Enumerable.Range(0, 50), _ => Assert.Equal("sway", map.PickIdle("idle", random)));
        Assert.All(Enumerable.Range(0, 50), _ => Assert.NotEqual("giggle", map.PickClick("giggle", random)));
    }

    [Theory]
    [InlineData("level_up_3", null, "joy")]          // longest prefix wins over "level"
    [InlineData("LEVEL_5", null, "smirk")]
    [InlineData("nothing", "proud, warm", "joy")]    // mood: first token
    [InlineData(null, "playful", "giggle")]
    [InlineData("nothing", "unknown", null)]
    public void ReactionComesFromTheLineIdThenTheMood(string? lineId, string? mood, string? expected)
        => Assert.Equal(expected, Map().ResolveReaction(lineId, mood));

    [Theory]
    [InlineData("*giggles*", false, 3.0, true)]
    [InlineData("mmm... ahh", false, 3.0, true)]
    [InlineData("giggle I love being here", false, 3.0, false)]
    [InlineData(null, true, 1.0, true)]               // a tiny untexted sound
    [InlineData(null, true, 2.0, false)]
    [InlineData(null, false, 1.0, false)]
    public void NonverbalLinesAreSoundsNotWords(string? text, bool hasAudio, double seconds, bool expected)
        => Assert.Equal(expected, Map().IsNonverbal(text, hasAudio, seconds));

    [Fact]
    public void TalkStartsOnAQuickClipAndCoversTheLineUpToTheCap()
    {
        var map = Map();
        for (int seed = 0; seed < 30; seed++)
        {
            var talk = map.PlanTalk(2.0, new Random(seed));
            Assert.Single(talk);
            Assert.NotEqual("talk_c", talk[0]);   // opens at 900 ms, past the quick-start line
            var longLine = map.PlanTalk(30, new Random(seed));
            Assert.Equal(3, longLine.Count);
            Assert.Equal(3, longLine.Distinct().Count());
        }
    }

    [Fact]
    public void ALineJoinsLateChainsMouthsAndReactsBeforeTheVoiceEnds()
    {
        var plan = Map().PlanLine(new List<string> { "talk_a", "talk_b" }, "joy", 8.0, remainingHoldMs: 0);
        Assert.Equal(1000, plan.StartDelayMs);
        Assert.True(plan.Talks);
        Assert.Equal(new[] { new EmoteStep(0, "talk_a", false), new EmoteStep(3120, "talk_b", false), new EmoteStep(6500, "joy", true) }, plan.Steps);

        // The clip on screen keeps its minimum: the join waits for it.
        Assert.Equal(2200, Map().PlanLine(new List<string> { "talk_a" }, "joy", 8.0, remainingHoldMs: 2200).StartDelayMs);
    }

    [Fact]
    public void AShortLineOrAHeldSilentLineOrASoundPlaysOneReaction()
    {
        var map = Map(); var random = new Random(3);
        var shortLine = map.PlanLine(new List<string> { "talk_a" }, "joy", 1.5, remainingHoldMs: 400);
        Assert.False(shortLine.Talks);
        Assert.Equal(400, shortLine.StartDelayMs);
        Assert.Equal(new[] { new EmoteStep(0, "joy", true) }, shortLine.Steps);

        var silent = map.PlanSpokenLine("level_up", null, "A whole sentence nobody hears", hasAudio: false, 0, silent: true, "idle", 0, random);
        Assert.Equal(new[] { new EmoteStep(0, "joy", true) }, silent.Steps);

        var giggle = map.PlanSpokenLine(null, null, "*giggles*", hasAudio: true, 0.8, silent: false, "smirk", 0, random);
        Assert.Equal(new[] { new EmoteStep(0, "giggle", true) }, giggle.Steps);   // expressive, never the clip on screen

        var spoken = map.PlanSpokenLine("greeting_morning", null, "Good morning, it is lovely to see you again today", hasAudio: false, 0, silent: false, "idle", 0, random);
        Assert.True(spoken.Talks);
        Assert.Equal(new EmoteStep(spoken.Steps[^1].AtMs, "greeting", true), spoken.Steps[^1]);
    }

    [Fact]
    public void TheShippedSetsParseWithEveryTalkClipTimed()
    {
        foreach (var folder in new[] { "rain_emotes", "avatar0_emotes" })
        {
            var dir = Path.Combine(RepoRoot(), "Assets", folder);
            var timing = JObject.Parse(File.ReadAllText(Path.Combine(dir, "clip_timing.json")));
            var map = EmoteMap.Parse(JObject.Parse(File.ReadAllText(Path.Combine(dir, "emotes.json"))), timing,
                clip => File.Exists(Path.Combine(dir, clip + ".webp")) || File.Exists(Path.Combine(dir, clip + ".gif")));
            Assert.NotEmpty(map.TalkPool);
            Assert.All(map.TalkPool, clip => Assert.NotNull(timing[clip]));
            Assert.All(map.ClickEmotes.Concat(map.Expressive), clip => Assert.Contains(clip, map.KnownClips));
            var plan = map.PlanSpokenLine(null, null, "one two three four five six seven eight nine ten", false, 0, false, null, 0, new Random(1));
            Assert.True(plan.Talks);
        }
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "CCP.Core", "Services")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
    }
}
