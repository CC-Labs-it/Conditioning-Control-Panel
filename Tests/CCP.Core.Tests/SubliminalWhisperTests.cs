using System;
using System.IO;
using System.Linq;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Core.Tests;

// SubliminalWhisper against WPF SubliminalService: the 90% Reset roll, the 4-8 s / 1-2 s gaps, the
// (sub x master)^1.5 volume curve and FindLinkedAudio's order (mod folder, then shared Bambi clips
// only for mods that may borrow them, else the neutral voice).
public sealed class SubliminalWhisperTests
{
    [Fact]
    public void Rules_match_wpf()
    {
        Assert.True(SubliminalWhisper.ResetFollows(0.90));
        Assert.False(SubliminalWhisper.ResetFollows(0.9001));
        var r = new Random(1);
        for (int i = 0; i < 200; i++)
        {
            Assert.InRange(SubliminalWhisper.ResetDelayMs(r), 4000, 7999);
            Assert.InRange(SubliminalWhisper.DeferredResetDelayMs(r), 1000, 1999);
        }
        Assert.Equal(Math.Pow(0.25, 1.5), SubliminalWhisper.Volume(50, 50), 5);
        Assert.Equal(300, SubliminalWhisper.HapticLeadMs + SubliminalWhisper.VisualAfterHapticMs);
        Assert.True(SubliminalWhisper.IsFreezePhrase("bambi FREEZE"));
    }

    // NTFS (Windows CI) is case-insensitive, so the first name variant already hits and comes back in
    // the variant's spelling; on Linux the file's own spelling is exact.
    private static bool PathEq(string expected, string? actual) =>
        string.Equals(expected, actual, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    private static void Same(string expected, string? actual) =>
        Assert.True(PathEq(expected, actual), $"expected {expected}, got {actual ?? "null"}");

    [Fact]
    public void FindLinkedAudio_mod_then_shared_else_neutral()
    {
        var root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var mod = Directory.CreateDirectory(Path.Combine(root, "mod", "resources", "sounds", "flashes_audio")).FullName;
            var shared = Directory.CreateDirectory(Path.Combine(root, "sub")).FullName;
            File.WriteAllText(Path.Combine(shared, "BAMBI FREEZE.mp3"), "");
            File.WriteAllText(Path.Combine(shared, "Good Girl.WAV"), "");

            Assert.Equal(mod, SubliminalWhisper.ModAudioDir(Path.Combine(root, "mod")));
            Assert.Null(SubliminalWhisper.ModAudioDir(shared));

            // Shared Bambi clips: case variants, then the case-insensitive pass.
            Same(Path.Combine(shared, "BAMBI FREEZE.mp3"),
                SubliminalWhisper.FindLinkedAudio("Bambi Freeze", null, shared, BuiltInMods.BambiSleepId));
            Same(Path.Combine(shared, "Good Girl.WAV"),
                SubliminalWhisper.FindLinkedAudio("GOOD girl", null, shared, BuiltInMods.BambiSleepId));

            // The mod's own clip wins.
            File.WriteAllText(Path.Combine(mod, "bambi freeze.ogg"), "");
            Same(Path.Combine(mod, "bambi freeze.ogg"),
                SubliminalWhisper.FindLinkedAudio("Bambi Freeze", mod, shared, BuiltInMods.BambiSleepId));

            // CCP Default never borrows the Bambi voice.
            Assert.False(PathEq(Path.Combine(shared, "BAMBI FREEZE.mp3"),
                SubliminalWhisper.FindLinkedAudio("Bambi Freeze", null, shared, BuiltInMods.CCPDefaultId)));
        }
        finally { Directory.Delete(root, true); }
    }

    // ccp-bugs #1902: a clip the player drops into the shared folder plays under EVERY mod (it was silent in
    // CCP Default and Locked); those two still never borrow the 21 bundled Bambi-voiced clips.
    [Theory]
    [InlineData(BuiltInMods.CCPDefaultId)]
    [InlineData(BuiltInMods.LockedId)]
    [InlineData(BuiltInMods.BambiSleepId)]
    [InlineData(BuiltInMods.SissyHypnoId)]
    [InlineData(null)]
    public void FindLinkedAudio_every_mod_plays_a_custom_clip_from_the_shared_folder(string? modId)
    {
        var root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var shared = Directory.CreateDirectory(Path.Combine(root, "sub")).FullName;
            File.WriteAllText(Path.Combine(shared, "MY OWN PHRASE.mp3"), "");
            Same(Path.Combine(shared, "MY OWN PHRASE.mp3"),
                SubliminalWhisper.FindLinkedAudio("my own phrase", null, shared, modId));

            // The mod's own clip still comes first.
            var mod = Directory.CreateDirectory(Path.Combine(root, "mod")).FullName;
            File.WriteAllText(Path.Combine(mod, "MY OWN PHRASE.ogg"), "");
            Same(Path.Combine(mod, "MY OWN PHRASE.ogg"),
                SubliminalWhisper.FindLinkedAudio("my own phrase", mod, shared, modId));
        }
        finally { Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData(BuiltInMods.CCPDefaultId)]
    [InlineData(BuiltInMods.LockedId)]
    [InlineData(null)]
    public void FindLinkedAudio_default_and_locked_still_skip_every_bundled_clip(string? modId)
    {
        var root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            foreach (var name in ModAudioPolicy.BundledSubAudioClipNames)
            {
                var clip = Path.Combine(root, name + ".mp3");
                File.WriteAllText(clip, "");
                Assert.False(PathEq(clip, SubliminalWhisper.FindLinkedAudio(name.ToLowerInvariant(), null, root, modId)),
                    $"{modId ?? "(none)"} borrowed the bundled clip {name}");
            }
        }
        finally { Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData("GOOD GIRL.mp3", true)]
    [InlineData("/x/Resources/sub_audio/good girl.WAV", true)]   // '/' separates on Windows and Linux
    [InlineData("BAMBI DOES AS SHE\u2019S TOLD.MP3", true)]
    [InlineData("GOOD GIRL 2.mp3", false)]
    [InlineData("MY OWN PHRASE.mp3", false)]
    [InlineData(null, false)]
    [InlineData("", false)]
    public void IsBundledSubAudio_matches_by_name(string? path, bool expected)
        => Assert.Equal(expected, ModAudioPolicy.IsBundledSubAudio(path));

    // The bundled list must name exactly the clips the app ships, or a new Bambi clip would play in CCP Default.
    [Fact]
    public void Bundled_list_matches_the_shipped_sub_audio_folder()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "CCP.Core", "Services")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        var shipped = Directory.GetFiles(Path.Combine(dir!.FullName, "Assets", "sub_audio"))
            .Where(f => Extensions.Contains(Path.GetExtension(f).ToLowerInvariant()))
            .Select(f => Path.GetFileNameWithoutExtension(f).ToUpperInvariant().Replace("\u2019", "'"))
            .OrderBy(n => n, StringComparer.Ordinal).ToArray();
        Assert.NotEmpty(shipped);
        Assert.Equal(shipped, ModAudioPolicy.BundledSubAudioClipNames.OrderBy(n => n, StringComparer.Ordinal).ToArray());
    }

    private static readonly string[] Extensions = { ".mp3", ".wav", ".ogg" };

    [Fact]
    public void Manifest_keeps_safe_names_only()
    {
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, "{\"words\":{\"Let Go!\":\"let-go.mp3\",\"bad\":\"../x.mp3\",\"FREEZE\":\"freeze.mp3\"}}");
            var map = SubliminalWhisper.ReadManifest(file);
            Assert.Equal("let-go.mp3", map["let go"]);
            Assert.Equal("freeze.mp3", map["freeze"]);
            Assert.False(map.ContainsKey("bad"));
        }
        finally { File.Delete(file); }
    }
}
