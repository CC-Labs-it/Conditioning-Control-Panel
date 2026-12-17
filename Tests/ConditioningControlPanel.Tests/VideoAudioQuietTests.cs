using System.Collections.Generic;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Audio;
using ConditioningControlPanel.Services.Radio;
using Newtonsoft.Json;
using Xunit;

namespace ConditioningControlPanel.Tests;

/// <summary>
/// "Quiet other audio during mandatory videos" (members' ask, 16 Dec 2026): brain drain, the radio and the layered
/// audio bed pause or drop to 20 percent while a mandatory video plays and come back exactly as they were.
/// </summary>
public class VideoAudioQuietTests
{
    private sealed class Fake : IVideoQuietTarget
    {
        public readonly List<string> Calls = new();
        public void QuietForVideo(VideoQuietMode mode) => Calls.Add("quiet:" + mode);
        public void RestoreAfterVideo(bool resume) => Calls.Add("restore:" + resume);
    }

    // ---- settings ----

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
    [InlineData(true, "something else", VideoQuietMode.Pause)]
    public void The_mode_follows_the_switch_and_the_choice(bool on, string? mode, VideoQuietMode expected)
        => Assert.Equal(expected, VideoAudioQuiet.ModeFor(on, mode));

    [Fact]
    public void Lower_means_twenty_percent()
    {
        Assert.Equal(0.2f, VideoAudioQuiet.GainFor(VideoQuietMode.Lower));
        Assert.Equal(0f, VideoAudioQuiet.GainFor(VideoQuietMode.Pause));
        Assert.Equal(1f, VideoAudioQuiet.GainFor(VideoQuietMode.None));
    }

    // ---- the hold ----

    [Fact]
    public void A_video_quiets_every_target_and_its_end_restores_each_once()
    {
        var a = new Fake(); var b = new Fake();
        var q = new VideoAudioQuiet(() => new IVideoQuietTarget[] { a, b });

        Assert.True(q.Begin(VideoQuietMode.Lower));
        Assert.True(q.IsHeld);
        q.End();
        q.End();   // a second end (CloseAll after ForceCleanup) does nothing

        Assert.Equal(new[] { "quiet:Lower", "restore:True" }, a.Calls);
        Assert.Equal(new[] { "quiet:Lower", "restore:True" }, b.Calls);
        Assert.False(q.IsHeld);
    }

    [Fact]
    public void Switch_off_changes_nothing()
    {
        var a = new Fake();
        var q = new VideoAudioQuiet(() => new IVideoQuietTarget[] { a });
        Assert.False(q.Begin(VideoQuietMode.None));
        q.End();
        Assert.Empty(a.Calls);
    }

    [Fact]
    public void A_second_video_while_held_does_not_quiet_twice()
    {
        var a = new Fake();
        var q = new VideoAudioQuiet(() => new IVideoQuietTarget[] { a });
        Assert.True(q.Begin(VideoQuietMode.Pause));
        Assert.False(q.Begin(VideoQuietMode.Lower));
        q.End();
        Assert.Equal(new[] { "quiet:Pause", "restore:True" }, a.Calls);
    }

    [Fact]
    public void A_panic_restores_levels_but_never_resumes()
    {
        var a = new Fake();
        var q = new VideoAudioQuiet(() => new IVideoQuietTarget[] { a });
        q.Begin(VideoQuietMode.Pause);
        q.End(resume: false);
        Assert.Equal(new[] { "quiet:Pause", "restore:False" }, a.Calls);
    }

    [Fact]
    public void A_target_that_throws_does_not_block_the_others()
    {
        var good = new Fake();
        var q = new VideoAudioQuiet(() => new IVideoQuietTarget[] { new Throwing(), good });
        q.Begin(VideoQuietMode.Pause);
        q.End();
        Assert.Equal(new[] { "quiet:Pause", "restore:True" }, good.Calls);
    }

    private sealed class Throwing : IVideoQuietTarget
    {
        public void QuietForVideo(VideoQuietMode mode) => throw new System.InvalidOperationException("boom");
        public void RestoreAfterVideo(bool resume) => throw new System.InvalidOperationException("boom");
    }

    [Fact]
    public void Brain_drain_the_radio_and_the_layers_take_part()
    {
        Assert.True(typeof(IVideoQuietTarget).IsAssignableFrom(typeof(BrainDrainService)));
        Assert.True(typeof(IVideoQuietTarget).IsAssignableFrom(typeof(RadioService)));
        Assert.True(typeof(IVideoQuietTarget).IsAssignableFrom(typeof(LayeredAudioService)));
    }
}
