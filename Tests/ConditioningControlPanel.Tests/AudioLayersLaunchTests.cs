using System;
using System.Collections.Generic;
using System.IO;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Audio;
using Xunit;

namespace ConditioningControlPanel.Tests;

/// <summary>
/// ccp-bugs #1798: "Play layered audio" showed on after a restart but nothing played until it
/// was flipped off and on, because nothing started the player at launch.
/// </summary>
public class AudioLayersLaunchTests
{
    private static AppSettings With(bool enabled, params AudioLayerTrack[] tracks) =>
        new() { AudioLayersEnabled = enabled, AudioLayers = new List<AudioLayerTrack>(tracks) };

    [Fact]
    public void A_saved_toggle_with_a_track_plays_at_launch()
    {
        Assert.True(LayeredAudioService.ShouldPlayOnLaunch(With(true, new AudioLayerTrack { Path = "a.wav" })));
    }

    [Fact]
    public void Off_or_empty_stays_silent()
    {
        Assert.False(LayeredAudioService.ShouldPlayOnLaunch(null));
        Assert.False(LayeredAudioService.ShouldPlayOnLaunch(With(false, new AudioLayerTrack { Path = "a.wav" })));
        Assert.False(LayeredAudioService.ShouldPlayOnLaunch(With(true)));
        Assert.False(LayeredAudioService.ShouldPlayOnLaunch(With(true, new AudioLayerTrack { Path = "a.wav", Enabled = false })));
    }

    [Fact]
    public void Startup_restores_the_layers()
    {
        string? path = null;
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null && path == null; d = d.Parent)
        {
            var p = Path.Combine(d.FullName, "ConditioningControlPanel", "App.xaml.cs");
            if (File.Exists(p)) path = p;
        }
        Assert.NotNull(path);
        var src = File.ReadAllText(path!);
        var created = src.IndexOf("LayeredAudio = new Services.Audio.LayeredAudioService()", StringComparison.Ordinal);
        var restored = src.IndexOf("LayeredAudio?.RestoreOnStartup()", StringComparison.Ordinal);
        Assert.True(created >= 0, "LayeredAudio construction not found");
        Assert.True(restored > created, "App startup must call LayeredAudio.RestoreOnStartup after creating it");
    }
}
