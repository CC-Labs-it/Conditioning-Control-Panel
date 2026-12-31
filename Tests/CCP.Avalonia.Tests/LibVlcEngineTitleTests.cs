using System;
using System.Linq;
using ConditioningControlPanel.Avalonia.Platform;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>GAPS Z4-R. WPF opens its one LibVLC video engine with <c>--no-video-title-show</c> (VideoService.cs:940-945,
/// DualMonitorVideoService.cs:345-346), so no player writes the clip's file name over the picture. On this head every
/// player runs on the shared engine or an isolated one built from the same options, so the flag lives on the engine.</summary>
public sealed class LibVlcEngineTitleTests
{
    private const string NoTitle = "--no-video-title-show";

    [Fact]
    public void The_engine_options_turn_the_file_name_title_off_on_both_platforms()
    {
        foreach (var windows in new[] { true, false })
        {
            var options = LibVlcAudio.EngineOptions(new[] { "--aout=dummy" }, windows);
            Assert.Single(options, o => o == NoTitle);
            Assert.Equal("--aout=dummy", options[0]);   // a caller's own output still wins
            Assert.Contains("--quiet", options);
            Assert.Single(LibVlcAudio.EngineOptions(Array.Empty<string>(), windows), o => o == NoTitle);
        }
        Assert.Single(LibVlcAudio.EngineOptions(new[] { NoTitle }, true), o => o == NoTitle);
    }

    [Fact]
    public void The_shared_engine_and_every_isolated_engine_open_untitled()
    {
        _ = new LibVlcAudio("--aout=dummy");   // libvlc accepts the option, and the shared engine exists
        Assert.Contains(NoTitle, LibVlcAudio.SharedOptions);

        var factory = LibVlcAudio.VideoFactory;
        string[]? seen = null;
        try
        {
            LibVlcAudio.VideoFactory = o => { seen = o; return LibVlcAudio.Shared!; };
            _ = LibVlcAudio.CreateIsolatedVideo();   // Bubble Count's engine and a retired engine's replacement
        }
        finally { LibVlcAudio.VideoFactory = factory; }
        Assert.NotNull(seen);
        Assert.Contains(NoTitle, seen!);
    }
}
