using System;
using System.Collections.Generic;
using ConditioningControlPanel;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Video.Browser;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>The browser video gate's rules, moved to Core from the WPF head: the container list,
/// the engine switch and the #938 device pin, with the head's engine half behind
/// <see cref="BrowserVideoGate.EngineAccepts"/>.</summary>
[Collection(SessionStatics.Name)]
public sealed class BrowserVideoGateTests : IDisposable
{
    private readonly Func<SettingsService?>? _provider = CoreSettings.ServiceProvider;
    private readonly Func<string, string?, bool>? _engine = BrowserVideoGate.EngineAccepts;
    private readonly SettingsService _service = new();
    private readonly List<(string Path, string? Key)> _asked = new();

    public BrowserVideoGateTests()
    {
        CoreSettings.ServiceProvider = () => _service;
        _service.Current.BrowserVideoEngineEnabled = true;
        _service.Current.AudioOutputDeviceId = "";
        BrowserVideoGate.EngineAccepts = (path, key) => { _asked.Add((path, key)); return true; };
    }

    public void Dispose()
    {
        CoreSettings.ServiceProvider = _provider;
        BrowserVideoGate.EngineAccepts = _engine;
    }

    [Theory]
    [InlineData("clip.mp4", true)]
    [InlineData("CLIP.M4V", true)]
    [InlineData(@"C:\v\clip.WebM", true)]
    [InlineData("clip.mkv", false)]
    [InlineData("clip.avi", false)]
    [InlineData("clip.mov", false)]
    [InlineData("clip", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void OnlyChromiumContainers_AreBrowserExtensions(string? path, bool expected)
        => Assert.Equal(expected, BrowserVideoGate.IsBrowserExtension(path));

    [Fact]
    public void EnabledMp4_WithAnAcceptingEngine_UsesTheBrowser_AndPassesTheKeyThrough()
    {
        Assert.True(BrowserVideoGate.ShouldUseBrowser("clip.mp4", "pack:abc"));
        Assert.Equal(new[] { ("clip.mp4", (string?)"pack:abc") }, _asked);
    }

    [Fact]
    public void SettingsNotLoaded_RoutesToLibVlc_WithoutAskingTheEngine()
    {
        CoreSettings.ServiceProvider = () => null;
        Assert.False(BrowserVideoGate.ShouldUseBrowser("clip.mp4"));
        Assert.Empty(_asked);
    }

    [Fact]
    public void NoEngineSeeded_RoutesToLibVlc()
    {
        BrowserVideoGate.EngineAccepts = null;
        Assert.False(BrowserVideoGate.ShouldUseBrowser("clip.mp4"));
    }

    [Fact]
    public void EngineDeclines_RoutesToLibVlc()
    {
        BrowserVideoGate.EngineAccepts = (_, _) => false;
        Assert.False(BrowserVideoGate.ShouldUseBrowser("clip.mp4"));
    }

    [Fact]
    public void EngineSwitchedOff_RoutesToLibVlc_WithoutAskingTheEngine()
    {
        _service.Current.BrowserVideoEngineEnabled = false;
        Assert.False(BrowserVideoGate.ShouldUseBrowser("clip.mp4"));
        Assert.Empty(_asked);
    }

    [Fact]
    public void APinnedAudioDevice_RoutesToLibVlc_938()
    {
        _service.Current.AudioOutputDeviceId = "{0.0.0.00000000}.{headphones}";
        Assert.False(BrowserVideoGate.ShouldUseBrowser("clip.mp4"));
        Assert.Empty(_asked);
    }

    [Theory]
    [InlineData("clip.mkv")]
    [InlineData("")]
    [InlineData(null)]
    public void NonBrowserPaths_NeverReachTheEngine(string? path)
    {
        Assert.False(BrowserVideoGate.ShouldUseBrowser(path));
        Assert.Empty(_asked);
    }

    [Fact]
    public void AThrowingEngine_RoutesToLibVlc_InsteadOfThrowing()
    {
        BrowserVideoGate.EngineAccepts = (_, _) => throw new InvalidOperationException("webview2 gone");
        Assert.False(BrowserVideoGate.ShouldUseBrowser("clip.mp4"));
    }

    [Fact]
    public void GentleVisualsOn_StillUsesTheBrowser()
    {
        _service.Current.GentleVisuals = true;
        _service.Current.GentleFadeSeconds = 0.75;
        _service.Current.GentleSpeed = 0.5;
        Assert.True(BrowserVideoGate.ShouldUseBrowser("clip.mp4"));
    }

    [Theory, InlineData(true, false), InlineData(false, true)]
    public void StopDuringShortClipLoop_WinsOverLoopAndRejectsLateEnd(bool loop, bool fill)
    {
        var s = _service.Current;
        (s.VideoMinDurationSeconds, s.MandatoryVideoLoopShortClips, s.MandatoryVideoFillShortWithOthers) = (60, loop, fill);
        var (host, clock) = (new LoopHost(), new PopQuizSchedulerTests.FakeClock());
        var video = new MandatoryVideoScheduler(host, clock, () => new[] { "a.mp4", "b.mp4" }) { DurationOf = _ => 20 };
        Assert.True(video.Trigger(false)); clock.Advance(MandatoryVideoScheduler.PreRoll);
        var shown = Assert.Single(host.Shown);
        Assert.True(video.IsPlaying && BrowserVideoGate.ShouldUseBrowser(shown));
        Assert.Equal(60_000, ConditioningControlPanel.Services.Video.VideoMinLoop.PageLoopUntilMs(true, s.VideoMinDurationSeconds));
        video.Stop();
        Assert.True(!video.IsPlaying && host.Closes == 1);
        video.Ended(renderedFrame: true); clock.Advance(MandatoryVideoScheduler.PreRoll);
        Assert.False(video.IsPlaying); Assert.Single(host.Shown);
    }

    // WPF VideoService.cs:8980: LibVLC loops too, so the engine does not matter; only a floating window drops the short clip.
    [Theory, InlineData(false, "a.mp4", false, false), InlineData(true, "a.mkv", false, true), InlineData(true, "a.mp4", true, false), InlineData(true, "a.mp4", false, true)]
    public void ShortClipsAreKeptWhenTheLoopIsOnAndFullScreen(bool loop, string clip, bool floating, bool kept)
    {
        var s = _service.Current;
        (s.VideoMinDurationSeconds, s.MandatoryVideoLoopShortClips) = (60, loop);
        var v = new MandatoryVideoScheduler(new LoopHost { Floating = floating }, new PopQuizSchedulerTests.FakeClock(), () => new[] { clip }) { DurationOf = _ => 20 };
        Assert.Equal(kept ? clip : null, v.PickNext());
    }

    private sealed class LoopHost : IMandatoryVideoHost
    {
        public int FloatingLimit => 1; public int FloatingUp => 0; public int Closes; public bool Floating;
        public readonly List<string> Shown = new();
        public bool IsFloating(bool strict) => Floating && !strict;
        public void Show(string path, bool strict) => Shown.Add(path);
        public double CloseAll() { Closes++; return 0; }
        public void ShowMessage(AttentionVerdict verdict, int ms, Action then) => then();
    }
}
