using System;
using System.Collections.Generic;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Audio;
using Newtonsoft.Json;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>
/// Port of WPF main #6819 (VideoAudioQuietTests): "Quiet other audio during mandatory videos" (members' ask, 16 Dec
/// 2026). Brain drain, the radio and the layered audio bed pause or drop to 20 percent while a mandatory video plays
/// and come back exactly as they were.
/// </summary>
public class VideoAudioQuietTests
{
    private sealed class Fake : IVideoQuietTarget
    {
        public readonly List<string> Calls = new();
        public void QuietForVideo(VideoQuietMode mode) => Calls.Add("quiet:" + mode);
        public void RestoreAfterVideo(bool resume) => Calls.Add("restore:" + resume);
    }

    private sealed class Throws : IVideoQuietTarget
    {
        public void QuietForVideo(VideoQuietMode mode) => throw new InvalidOperationException("boom");
        public void RestoreAfterVideo(bool resume) => throw new InvalidOperationException("boom");
    }

    [Fact]
    public void Default_is_on_and_pause()
    {
        var s = new AppSettings();
        Assert.True(s.MandatoryVideoQuietInAppAudio);
        Assert.Equal("pause", s.MandatoryVideoQuietMode);
        var loaded = JsonConvert.DeserializeObject<AppSettings>("{}",
            new JsonSerializerSettings { ObjectCreationHandling = ObjectCreationHandling.Replace })!;
        Assert.True(loaded.MandatoryVideoQuietInAppAudio);
        Assert.Equal("pause", loaded.MandatoryVideoQuietMode);
    }

    [Fact]
    public void The_setting_survives_a_round_trip()
    {
        var s = new AppSettings { MandatoryVideoQuietInAppAudio = false, MandatoryVideoQuietMode = "lower" };
        var back = JsonConvert.DeserializeObject<AppSettings>(JsonConvert.SerializeObject(s))!;
        Assert.False(back.MandatoryVideoQuietInAppAudio);
        Assert.Equal("lower", back.MandatoryVideoQuietMode);
    }

    [Theory]
    [InlineData(false, "pause", VideoQuietMode.None)]
    [InlineData(false, "lower", VideoQuietMode.None)]
    [InlineData(true, "pause", VideoQuietMode.Pause)]
    [InlineData(true, "lower", VideoQuietMode.Lower)]
    [InlineData(true, "LOWER", VideoQuietMode.Lower)]
    [InlineData(true, null, VideoQuietMode.Pause)]
    [InlineData(true, "nonsense", VideoQuietMode.Pause)]
    public void Mode_follows_the_switch_and_the_choice(bool enabled, string? mode, VideoQuietMode expected)
        => Assert.Equal(expected, VideoAudioQuiet.ModeFor(enabled, mode));

    [Fact]
    public void Gains()
    {
        Assert.Equal(0f, VideoAudioQuiet.GainFor(VideoQuietMode.Pause));
        Assert.Equal(0.2f, VideoAudioQuiet.GainFor(VideoQuietMode.Lower));
        Assert.Equal(1f, VideoAudioQuiet.GainFor(VideoQuietMode.None));
    }

    [Fact]
    public void Off_touches_nothing()
    {
        var a = new Fake();
        var q = new VideoAudioQuiet(() => new IVideoQuietTarget?[] { a });
        Assert.False(q.Begin(VideoQuietMode.None));
        q.End();
        Assert.Empty(a.Calls);
    }

    [Fact]
    public void One_hold_per_video_and_end_restores_once()
    {
        var a = new Fake();
        var b = new Fake();
        var q = new VideoAudioQuiet(() => new IVideoQuietTarget?[] { a, null, b });
        Assert.True(q.Begin(VideoQuietMode.Pause));
        Assert.False(q.Begin(VideoQuietMode.Lower));   // a second video start while held is ignored
        Assert.True(q.IsHeld);
        q.End();
        q.End();                                        // nothing held: no second restore
        Assert.False(q.IsHeld);
        Assert.Equal(new[] { "quiet:Pause", "restore:True" }, a.Calls);
        Assert.Equal(new[] { "quiet:Pause", "restore:True" }, b.Calls);
    }

    [Fact]
    public void A_forced_cleanup_restores_levels_without_resuming()
    {
        var a = new Fake();
        var q = new VideoAudioQuiet(() => new IVideoQuietTarget?[] { a });
        q.Begin(VideoQuietMode.Lower);
        q.End(resume: false);
        Assert.Equal(new[] { "quiet:Lower", "restore:False" }, a.Calls);
    }

    [Fact]
    public void A_target_that_throws_never_stops_the_others_or_the_video()
    {
        var a = new Fake();
        var q = new VideoAudioQuiet(() => new IVideoQuietTarget?[] { new Throws(), a });
        Assert.True(q.Begin(VideoQuietMode.Pause));
        q.End();
        Assert.Equal(new[] { "quiet:Pause", "restore:True" }, a.Calls);

        var broken = new VideoAudioQuiet(() => throw new InvalidOperationException("no targets"));
        Assert.True(broken.Begin(VideoQuietMode.Pause));
        broken.End();
    }

    [Fact]
    public void Only_quieted_targets_are_restored()
    {
        var late = new Fake();
        var list = new List<IVideoQuietTarget?>();
        var q = new VideoAudioQuiet(() => list);
        q.Begin(VideoQuietMode.Pause);
        list.Add(late);    // opened during the video (the radio created mid-video)
        q.End();
        Assert.Empty(late.Calls);
    }
}
