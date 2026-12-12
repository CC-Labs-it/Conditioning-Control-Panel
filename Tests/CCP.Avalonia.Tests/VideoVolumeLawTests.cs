using System.IO;
using System.Runtime.CompilerServices;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Preview bug 3 (mandatory videos barely audible): on Windows LibVLC plays through DirectSound, where a
/// player's 0-100 volume is cubic (millibels = 6000 x log10(volume/100)). Every other sound on this head hands
/// LibVLC <c>LibVlcAudio.VlcVolume(gain)</c>, which lands WPF's linear levels; the fullscreen, floating and Bubble
/// Count video players must hand it the same mapping, never the raw 0-100 product. Source pins, because each
/// player needs a live LibVLC output to drive.</summary>
public sealed class VideoVolumeLawTests
{
    [Theory]
    [InlineData(0, 0)]
    [InlineData(25, 63)]    // master 50 x video 50: -12 dB, as the linear product says (raw 25 would be -36 dB)
    [InlineData(50, 79)]    // -6 dB (raw 50 would be -18 dB)
    [InlineData(100, 100)]
    public void APercentLevelBecomesTheLinearGainOnLibVlcsCubicScale(int percent, int expected) =>
        Assert.Equal(expected, ConditioningControlPanel.Avalonia.Platform.LibVlcAudio.VlcVolumeFromPercent(percent));

    [Theory]
    [InlineData("CCP.Avalonia/Views/Overlays/MandatoryVideoOverlay.Controls.cs", "value => p.Volume = LibVlcAudio.VlcVolumeFromPercent(value)")]
    [InlineData("CCP.Avalonia/Views/Overlays/MandatoryVideoOverlay.FloatingInstances.cs", "value => p.Volume = LibVlcAudio.VlcVolumeFromPercent(value)")]
    [InlineData("CCP.Avalonia/Views/Windows/BubbleCountWindow.axaml.cs", "player.Volume = LibVlcAudio.VlcVolumeFromPercent(")]
    [InlineData("CCP.Avalonia/Views/Windows/BubbleCountWindow.axaml.cs", "RouteAudio(player, LibVlcAudio.VlcVolumeFromPercent(")]
    public void EveryVideoPlayerHandsLibVlcTheMappedLevel(string file, string expected)
    {
        var src = Read(file);
        Assert.Contains(expected, src);
        Assert.DoesNotContain("value => p.Volume = value", src);
        Assert.DoesNotContain("player.Volume = Math.Clamp(CoreSettings.Current.MasterVolume", src);
    }

    private static string Read(string file) =>
        File.ReadAllText(Path.Combine(RepoRoot(), file)).ReplaceLineEndings("\n");

    private static string RepoRoot([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));
}
