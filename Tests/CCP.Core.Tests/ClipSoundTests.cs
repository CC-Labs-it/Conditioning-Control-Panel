using System;
using System.Collections.Generic;
using System.Linq;
using ConditioningControlPanel.Services.Companion;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>
/// Her giggle aloud (owner pick 2026-12-10): the 3D companion's giggle clip names a pool of recorded laughs in its
/// clip_timing.json entry and when the laugh starts in the clip; the tube plays one at random, never the same one twice
/// in a row, and only where the giggle rule and the line around it allow.
/// </summary>
public class ClipSoundTests
{
    private static readonly string[] Nine =
    {
        "laugh_mmhehe.mp3", "laugh_hehe.mp3", "laugh_chuckle.mp3", "giggle1_matched.mp3", "giggle3_matched.mp3",
        "laugh2_mmhehe.mp3", "laugh2_mhm.mp3", "laugh2_quiet_cutA.mp3", "laugh2_stifled_cutA.mp3",
    };

    // The giggle entry as her clip_timing.json carries it.
    private static readonly string Timing = """
        { "_comment": "x",
          "idle": { "durationMs": 9800 },
          "talk_a": { "durationMs": 9800, "speakStartMs": 662, "speakEndMs": 3743, "confirmed": false },
          "giggle": { "durationMs": 5600, "sound": "laugh_mmhehe.mp3", "soundStartMs": 1100, "soundLengthMs": 1350,
                      "soundPool": ["laugh_mmhehe.mp3", "laugh_hehe.mp3", "laugh_chuckle.mp3", "giggle1_matched.mp3", "giggle3_matched.mp3",
                                    "laugh2_mmhehe.mp3", "laugh2_mhm.mp3", "laugh2_quiet_cutA.mp3", "laugh2_stifled_cutA.mp3"] } }
        """;

    [Fact]
    public void TheGiggleEntryNamesItsNineLaughsAndTheirStart()
    {
        var map = EmoteMap.Parse("""{ "idleRotation": [ { "clip": "idle" } ], "clickEmotes": [ "giggle" ] }""", Timing, _ => true);
        Assert.Equal(5600, map.Timing["giggle"].DurMs);   // the clip length the tube and the look bake read
        var sound = Assert.Single(map.ClipSounds);
        Assert.Equal("giggle", sound.Key);
        Assert.Equal(1100, sound.Value.StartMs);
        Assert.Equal(Nine, sound.Value.Pool);
        Assert.False(map.ClipSounds.ContainsKey("talk_a"));
    }

    [Fact]
    public void ASingleSoundServesWhenThereIsNoPool()
    {
        var s = ClipSound.Read(JObject.Parse("""{ "durationMs": 4267, "sound": "hehehe.mp3", "soundStartMs": 500 }"""));
        Assert.Equal(500, s!.Value.StartMs);
        Assert.Equal(new[] { "hehehe.mp3" }, s.Value.Pool);
    }

    [Theory]
    [InlineData("""{ "durationMs": 5600 }""")]                                                     // no sound
    [InlineData("""{ "sound": "a.mp3" }""")]                                                       // no start
    [InlineData("""{ "soundStartMs": "soon", "sound": "a.mp3" }""")]                               // start of another type
    [InlineData("""{ "soundStartMs": -5, "sound": "a.mp3" }""")]
    [InlineData("""{ "soundStartMs": 100, "soundPool": ["../a.mp3", "sub/b.mp3", "c.wav", ".mp3", 7] }""")]
    [InlineData("""{ "soundStartMs": 100, "sound": "..\\a.mp3" }""")]
    public void AnEntryWithoutAPlainSoundHasNone(string json) => Assert.Null(ClipSound.Read(JObject.Parse(json)));

    [Fact]
    public void UnsafeAndRepeatedNamesLeaveThePool()
    {
        var s = ClipSound.Read(JObject.Parse("""{ "soundStartMs": 1100, "soundPool": ["a.mp3", "../b.mp3", "A.mp3", "c-1_x.MP3", "d e.mp3"] }"""));
        Assert.Equal(new[] { "a.mp3", "c-1_x.MP3" }, s!.Value.Pool);
    }

    [Theory]
    [InlineData("laugh2_quiet_cutA.mp3", true)]
    [InlineData("giggle1_matched.mp3", true)]
    [InlineData("a/b.mp3", false)]
    [InlineData("..mp3", false)]
    [InlineData("x.ogg", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void ASoundNameIsAPlainMp3(string? name, bool ok) => Assert.Equal(ok, ClipSound.IsSoundName(name));

    [Fact]
    public void EveryLaughComesUpAndNoneTwiceInARow()
    {
        var random = new Random(7);
        string? last = null;
        var seen = new HashSet<string>();
        for (int i = 0; i < 400; i++)
        {
            var next = ClipSound.Pick(Nine, last, random)!;
            Assert.NotEqual(last, next);
            seen.Add(next); last = next;
        }
        Assert.Equal(Nine.OrderBy(n => n), seen.OrderBy(n => n));
        Assert.Equal("only.mp3", ClipSound.Pick(new[] { "only.mp3" }, "only.mp3", random));   // a pool of one repeats
        Assert.Null(ClipSound.Pick(Array.Empty<string>(), null, random));
    }

    [Fact]
    public void TheLaughPlaysOnlyWhereTheGiggleRuleAndTheLineAllow()
    {
        static bool May(bool suppressed = false, float gain = 0.6f, bool down = false, bool shown = true, bool muted = false,
            bool lineAudio = false, bool held = false, long sinceCanned = long.MaxValue)
            => ClipSound.MayPlay(suppressed, gain, down, shown, muted, lineAudio, held, sinceCanned);
        Assert.True(May());
        Assert.False(May(suppressed: true));       // CCP Default and every Bambi mod
        Assert.False(May(gain: 0f));               // master volume or her voice level at 0
        Assert.False(May(down: true));             // the output is down
        Assert.False(May(shown: false));           // the tube is hidden
        Assert.False(May(muted: true));            // the tube is muted
        Assert.False(May(lineAudio: true));        // her line's own voice is playing or about to
        Assert.False(May(held: true));             // a line held silent while the show runs
        Assert.False(May(sinceCanned: 2999));      // a canned giggle the line played just now
        Assert.True(May(sinceCanned: ClipSound.CannedGiggleQuietMs));
        Assert.True(ConditioningControlPanel.Services.ModAudioPolicy.SuppressesGiggleSfx("builtin-ccp-default"));
        Assert.True(ConditioningControlPanel.Services.ModAudioPolicy.SuppressesGiggleSfx("builtin-bambisleep"));
        Assert.False(ConditioningControlPanel.Services.ModAudioPolicy.SuppressesGiggleSfx("builtin-sissyhypno"));
    }
}
