using System;
using System.IO;
using System.Linq;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Services.Audio;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>The bug report's recent-sounds section names each player as WPF's EngineOffAudioLog.Note
/// does: flash-voice (FlashService.cs:5087), keyword-trigger (KeywordTriggerService.cs:1952, the
/// Test button asked), mantra-chant (MantraChantService.cs:312) and layers (LayeredAudioService.cs:126).</summary>
public sealed class BugReportRecentSoundsTests
{
    [Theory]
    [InlineData("flash-voice", "flash-voice", false)]
    [InlineData("keyword-trigger", "keyword-trigger", false)]
    [InlineData("keyword-preview", "keyword-trigger", true)]
    [InlineData("ui-click", "oneshot:ui-click", false)]
    public void OneShotTagsCarryWpfsPlayerName(string tag, string player, bool asked)
    {
        Assert.Equal((player, asked), LibVlcAudio.RecentSoundName(tag));
    }

    [Fact]
    public void AMantraChantClipIsNotedByName()
    {
        var file = "y26-chant-" + Guid.NewGuid().ToString("N")[..8] + ".mp3";
        MantraChantHost.NoteStarted(Path.Combine(Path.GetTempPath(), file));
        var entry = RecentSounds.Shared.Snapshot().LastOrDefault(e => e.File == file);
        Assert.NotNull(entry);
        Assert.Equal("mantra-chant", entry!.Player);
        Assert.False(entry.Asked);
    }

    [Fact]
    public void TheNotesSitWhereTheClipsReallyStart()
    {
        var root = RepoRoot();
        string Src(params string[] parts) => File.ReadAllText(Path.Combine(new[] { root, "CCP.Avalonia" }.Concat(parts).ToArray()));

        var layered = Src("Platform", "LayeredAudio.cs");
        Assert.Contains("RecentSounds.Shared.Note(\"layers\"", layered);
        Assert.DoesNotContain("\"layered-audio\"", layered);

        // The one-shot note goes through the WPF name map, never a bare "oneshot:" + tag.
        var vlc = Src("Platform", "LibVlcAudio.cs");
        Assert.Contains("RecentSoundName(tag)", vlc);
        Assert.DoesNotContain("Note(\"oneshot:\" + tag", vlc);

        // The chant notes only a clip the voice player accepted.
        Assert.Contains("if (_voice != null) NoteStarted(path);", Src("Platform", "MantraChantHost.cs"));
        Assert.Contains("\"flash-voice\"", Src("Views", "Overlays", "FlashOverlay.cs"));
        Assert.Contains("\"keyword-trigger\"", Src("Platform", "KeywordTriggerHead.cs"));
    }

    private static string RepoRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "CCP.Avalonia", "CCP.Avalonia.csproj"))) d = d.Parent;
        return d?.FullName ?? throw new InvalidOperationException("repo root not found");
    }
}
