using System.IO;
using System.Runtime.CompilerServices;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Three guards the second-ring audits found missing on this head (9 Dec): source pins, because each
/// needs a live browser, a second screen route or a PulseAudio server to drive.</summary>
public sealed class AuditGuardPinsTests
{
    /// <summary>WPF ConversationPageVm.cs:226: the chat "watch" chip goes through the link launcher, which refuses
    /// while a remote controller is connected, and never straight to the system browser.</summary>
    [Fact]
    public void TheChatWatchChipGoesThroughTheLinkLauncher()
    {
        var src = Read("CCP.Avalonia/Views/Controls/Companion/V2/ConversationPageVm.cs");
        var start = src.IndexOf("public void OpenLink(ConversationLine line)", System.StringComparison.Ordinal);
        Assert.True(start >= 0, "OpenLink not found");
        var body = src.Substring(start, src.IndexOf("\n    }\n", start, System.StringComparison.Ordinal) - start);
        Assert.Contains("CompanionLinkIndex.IsSanctioned(line.LinkUrl)", body);
        Assert.Contains("CompanionLinkLauncher.OpenAsync(line.LinkUrl)", body);
        Assert.DoesNotContain("ExternalOpener", body);

        var launcher = Read("CCP.Avalonia/Views/Controls/Companion/CompanionLinkLauncher.cs");
        Assert.Contains("RemoteControlTabView.Relay.Value.ControllerConnected", launcher);
    }

    /// <summary>WPF's per-screen tint window always fades in under Gentle Visuals, so the fade here does not
    /// depend on which renderer is switched on.</summary>
    [Fact]
    public void ATintWindowFadesGentlyWhicheverRendererIsOn()
    {
        var src = Read("CCP.Avalonia/Views/Overlays/PinkFilterOverlay.cs");
        Assert.Contains("private static bool GentleWindows => GentleVisuals.On;", src);
    }

    /// <summary>A volume set before playback is lost on PulseAudio, so the playlist sets it again once playing,
    /// as the radio does.</summary>
    [Fact]
    public void ThePlaylistSetsItsVolumeAgainOncePlaying()
    {
        var src = Read("CCP.Avalonia/Platform/VlcPlaylistAudio.cs");
        var start = src.IndexOf("private void OnVlcPlaying(MediaPlayer mp)", System.StringComparison.Ordinal);
        Assert.True(start >= 0, "OnVlcPlaying not found");
        var body = src.Substring(start, src.IndexOf("\n        }\n", start, System.StringComparison.Ordinal) - start);
        Assert.Contains("mp.Volume = LibVlcAudio.VlcVolume(_volume / 100f);", body);
    }

    private static string Read(string file) =>
        File.ReadAllText(Path.Combine(RepoRoot(), file)).ReplaceLineEndings("\n");

    private static string RepoRoot([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));
}
