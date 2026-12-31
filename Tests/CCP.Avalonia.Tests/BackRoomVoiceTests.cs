using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using NAudio.Wave;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>The Back Room's spoken word on this head, against WPF 7.4.5 <c>Services/BackRoom/BackRoomVoice.cs</c> and its
/// suite (<c>Tests/ConditioningControlPanel.Tests/BackRoomVoiceTests.cs</c>). Recorded clips only: a phrase with no
/// clip is acked <c>none</c> and plays nothing.</summary>
public sealed class BackRoomVoiceTests
{
    private static Func<string, string?> Has(string? value) => _ => value;

    private static BackRoomVoice Rig(string? clip, string? preset, List<string> played,
        Func<string, string?>? reverse = null, int durationMs = 500, bool play = true)
        => new(Has(clip), Has(preset), reverse ?? (p => p + ".rev"), _ => durationMs,
               p => { played.Add(p); return play; }, () => played.Add("<stop>"));

    // ============================ the chain (WPF BackRoomVoice.cs:95-149) ============================

    [Fact]
    public void Resolve_ThePlayersClipThenTheBundledPresetElseNone()
    {
        Assert.Equal(("clip", "own.mp3"), BackRoomVoice.Resolve("Drop", Has("own.mp3"), Has("drop.mp3")));
        Assert.Equal(("preset", "drop.mp3"), BackRoomVoice.Resolve("Drop", Has(null), Has("drop.mp3")));
        Assert.Equal(("none", (string?)null), BackRoomVoice.Resolve("Drop", Has(null), Has(null)));
        // The preset is looked up by the normalised phrase; a throwing or blank source falls through.
        string? asked = null;
        BackRoomVoice.Resolve("  Let   GO! ", _ => throw new IOException(), k => { asked = k; return "  "; });
        Assert.Equal("let go", asked);
        Assert.Equal("let-go", BackRoomVoice.Slug("Let Go!"));
    }

    [Fact]
    public void Speak_PlaysTheClipAndAcksSourceAndDuration_ReversedPlaysTheRender()
    {
        var played = new List<string>();
        var ack = Rig("clip.mp3", null, played).Speak("Let Go", reversed: false, seed: 7);
        Assert.Equal(("clip", 500), (ack.Source, ack.DurationMs));
        Assert.Equal(new[] { "clip.mp3" }, played);

        played.Clear();
        Assert.Equal("preset", Rig(null, "let-go.mp3", played).Speak("Let Go", true, 7).Source);
        Assert.Equal(new[] { "let-go.mp3.rev" }, played);

        // A reversal that cannot be rendered still plays forwards.
        played.Clear();
        Rig(null, "drop.mp3", played, reverse: _ => null).Speak("Drop", true, 1);
        Assert.Equal(new[] { "drop.mp3" }, played);
    }

    [Fact]
    public void Speak_AMuteKeepsTheSourceWithNoDuration_NothingToSayPlaysNothing()
    {
        var played = new List<string>();
        var ack = Rig("clip.mp3", null, played, play: false).Speak("Drop", false, 1);
        Assert.Equal(("clip", 0), (ack.Source, ack.DurationMs));

        played.Clear();
        var rig = Rig(null, null, played);
        Assert.Equal("none", rig.Speak("Drop", false, 1).Source);
        Assert.Equal("none", rig.Speak("   ", false, 1).Source);
        Assert.Equal("none", rig.Speak(new string('x', BackRoomVoice.MaxTextLength + 1), false, 1).Source);
        Assert.Empty(played);
        rig.Stop();
        Assert.Equal(new[] { "<stop>" }, played);
    }

    // ============================ the player's own clip (WPF :151-197) ============================

    [Fact]
    public void PlayerClip_AnEnabledTriggerForThePhraseWinsThenTheLinkedAudio()
    {
        var dir = Directory.CreateTempSubdirectory("ccp-brvoice-").FullName;
        var oldSettings = BackRoomVoice.Settings;
        var oldLinked = BackRoomVoice.LinkedAudio;
        try
        {
            string File(string name) { var p = Path.Combine(dir, name); System.IO.File.WriteAllBytes(p, new byte[] { 1 }); return p; }
            var action = File("action.mp3");
            var flat = File("flat.mp3");
            var linked = File("linked.mp3");
            var s = new AppSettings();
            BackRoomVoice.Settings = () => s;
            BackRoomVoice.LinkedAudio = _ => linked;

            // A disabled trigger and a disabled action are skipped.
            var off = new KeywordTrigger { Keyword = "Let Go", Enabled = false };
            off.Actions.Add(new PlayAudioAction { FilePath = flat });
            var on = new KeywordTrigger { Keyword = "let go!", Enabled = true };
            on.Actions.Add(new PlayAudioAction { FilePath = flat, Enabled = false });
            on.Actions.Add(new PlayAudioAction { FilePath = action });
            s.KeywordTriggers = new List<KeywordTrigger> { off, on };
            Assert.Equal(action, BackRoomVoice.FindPlayerClip("Let Go"));

            // The legacy flat field, then the linked-audio search.
            on.Actions.Clear();
            on.AudioFilePath = flat;
            Assert.Equal(flat, BackRoomVoice.FindPlayerClip("Let Go"));
            on.AudioFilePath = null;
            Assert.Equal(linked, BackRoomVoice.FindPlayerClip("Let Go"));
            BackRoomVoice.LinkedAudio = _ => Path.Combine(dir, "missing.mp3");
            Assert.Null(BackRoomVoice.FindPlayerClip("Let Go"));
        }
        finally
        {
            BackRoomVoice.Settings = oldSettings;
            BackRoomVoice.LinkedAudio = oldLinked;
            Directory.Delete(dir, true);
        }
    }

    /// <summary>The mod gate (WPF Services/ModAudioPolicy.cs via SpokenClipRule): CCP Default and Locked never borrow
    /// the Bambi <c>Resources/sub_audio</c> clips and speak the neutral recording; Bambi Sleep does borrow them.</summary>
    [Theory]
    [InlineData(BuiltInMods.CCPDefaultId, "neutral")]
    [InlineData(BuiltInMods.LockedId, "neutral")]
    [InlineData(BuiltInMods.BambiSleepId, "shared")]
    public void LinkedAudio_CcpDefaultAndLockedNeverBorrowTheBambiClips(string modId, string expected)
    {
        var dir = Directory.CreateTempSubdirectory("ccp-brvoice-mod-").FullName;
        try
        {
            // A bundled Bambi clip by name (#1902: a clip the player added there plays under every mod).
            File.WriteAllBytes(Path.Combine(dir, "GOOD GIRL.mp3"), new byte[] { 1 });
            var found = SubliminalWhisper.FindLinkedAudio("GOOD GIRL", null, dir, modId);
            if (expected == "shared") Assert.Equal(Path.Combine(dir, "GOOD GIRL.mp3"), found);
            else Assert.NotEqual(Path.Combine(dir, "GOOD GIRL.mp3"), found);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Preset_TheShippedManifestNamesTheNeutralClipsByPhrase()
    {
        var manifest = SubliminalWhisper.Manifest();
        Assert.Equal("drop.mp3", manifest["drop"]);
        Assert.Equal("let-go.mp3", manifest["let go"]);
        var path = SubliminalWhisper.FindPresetClip("let go");
        Assert.NotNull(path);
        Assert.EndsWith(Path.Combine("Resources", "Audio", "backroom", "words", "let-go.mp3"), path);
    }

    // ============================ the app's one-shot player (WPF :282-309) ============================

    private sealed class Player : IDisposable
    {
        private readonly Func<string, float, string, Action<TimeSpan>?, Action?, Action>? _old = CoreAudio.PlayStoppableProvider;
        private readonly Func<AppSettings?> _oldSettings = BackRoomVoice.Settings;
        public readonly List<(string Path, float Gain, string Tag)> Played = new();
        public int Stops;
        public bool Refuse;
        public readonly AppSettings Settings = new() { MasterVolume = 30 };
        public Player()
        {
            BackRoomVoice.StopApp();
            BackRoomVoice.Settings = () => Settings;
            CoreAudio.PlayStoppableProvider = (path, gain, tag, _, done) =>
            {
                if (Refuse) { done?.Invoke(); return () => { }; }
                Played.Add((path, gain, tag));
                return () => Stops++;
            };
        }
        public void Dispose()
        {
            BackRoomVoice.StopApp();
            CoreAudio.PlayStoppableProvider = _old;
            BackRoomVoice.Settings = _oldSettings;
        }
    }

    [Fact]
    public void Play_GoesThroughTheOneShotPlayerAtTheRoomsOwnSubliminalLevel()
    {
        using var p = new Player();
        p.Settings.BackRoomSubVolume = 64;
        p.Settings.BreakoutSubVolume = 25;
        Assert.True(BackRoomVoice.PlayThroughApp("a.mp3", breakout: false));
        Assert.True(BackRoomVoice.PlayThroughApp("b.mp3", breakout: true));
        // (sub / 100)^1.5, never the master volume (30 here), tag br-word.
        Assert.Equal(("a.mp3", "br-word"), (p.Played[0].Path, p.Played[0].Tag));
        Assert.Equal(Math.Pow(0.64, 1.5), p.Played[0].Gain, 5);
        Assert.Equal(("b.mp3", "br-word"), (p.Played[1].Path, p.Played[1].Tag));
        Assert.Equal(Math.Pow(0.25, 1.5), p.Played[1].Gain, 5);
        // A new word cut the one before it; Stop cuts the live one once.
        Assert.Equal(1, p.Stops);
        BackRoomVoice.StopApp();
        BackRoomVoice.StopApp();
        Assert.Equal(2, p.Stops);
    }

    [Fact]
    public void Play_ALevelOfZeroOrARefusedClipIsNotPlayed()
    {
        using var p = new Player();
        p.Settings.BackRoomSubVolume = 0;
        Assert.False(BackRoomVoice.PlayThroughApp("a.mp3", false));
        Assert.Empty(p.Played);
        p.Settings.BackRoomSubVolume = 100;
        p.Refuse = true;
        Assert.False(BackRoomVoice.PlayThroughApp("a.mp3", false));
        // The live voice: a muted room still acks its source with no duration.
        var voice = new BackRoomVoice(Has(null), Has("drop.mp3"), _ => null, _ => 700, path => BackRoomVoice.PlayThroughApp(path, false), BackRoomVoice.StopApp);
        var ack = voice.Speak("Drop", false, 1);
        Assert.Equal(("preset", 0), (ack.Source, ack.DurationMs));
    }

    // ============================ the reversal and the duration (WPF :226-277) ============================

    [Fact]
    public void Reverse_WritesTheFramesBackToFrontAndKeepsStereo_DurationIsRead()
    {
        var dir = Directory.CreateTempSubdirectory("ccp-brvoice-rev-").FullName;
        try
        {
            var src = Path.Combine(dir, "word.wav");
            var format = WaveFormat.CreateIeeeFloatWaveFormat(8000, 2);
            using (var w = new WaveFileWriter(src, format))
                for (int i = 0; i < 4000; i++) w.WriteSamples(new[] { i / 4000f, -i / 4000f }, 0, 2);
            Assert.Equal(500, BackRoomVoice.ProbeDurationMs(src));

            var rev = BackRoomVoice.ReverseToCache(src);
            Assert.NotNull(rev);
            var back = BackRoomVoice.Decode(rev!)!.Value;
            Assert.Equal(2, back.Channels);
            Assert.Equal(8000, back.Rate);
            Assert.Equal(3999 / 4000f, back.Samples[0], 4);
            Assert.Equal(-3999 / 4000f, back.Samples[1], 4);
            Assert.Equal(0f, back.Samples[^2], 4);
            // Cached by content: the second ask is the same file.
            Assert.Equal(rev, BackRoomVoice.ReverseToCache(src));
            // A format neither decoder reads is not reversed (the word then plays forwards).
            var other = Path.Combine(dir, "word.ogg");
            File.WriteAllBytes(other, new byte[] { 1, 2, 3 });
            Assert.Null(BackRoomVoice.ReverseToCache(other));
        }
        finally { Directory.Delete(dir, true); }
    }

    /// <summary>Hard rule 5 (NO SYNTHETIC SPEECH): the WPF suite's scan (NoSyntheticSpeechTests) over this head's voice
    /// files, comments included.</summary>
    [Fact]
    public void TheVoiceFilesCarryNoSynthesiser()
    {
        var root = RepoRoot();
        var banned = new[] { new Regex(@"speech\s*synthes", RegexOptions.IgnoreCase), new Regex(@"System\.Speech", RegexOptions.IgnoreCase), new Regex(@"\bI?SpVoice\b", RegexOptions.IgnoreCase) };
        foreach (var rel in new[] { "CCP.Avalonia/Platform/BackRoomVoice.cs", "CCP.Avalonia/Views/Games/GameWindow.BreakoutVoice.cs", "CCP.Avalonia/Platform/WinterSounds.cs" })
        {
            var file = Path.Combine(root, rel);
            Assert.True(File.Exists(file), file);
            foreach (var line in File.ReadAllLines(file))
                Assert.DoesNotContain(banned, r => r.IsMatch(line));
        }
    }

    private static string RepoRoot([System.Runtime.CompilerServices.CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));
}
