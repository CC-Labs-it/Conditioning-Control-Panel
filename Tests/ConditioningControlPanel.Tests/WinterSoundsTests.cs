using System;
using System.Linq;
using ConditioningControlPanel.Services.Season;
using Xunit;

namespace ConditioningControlPanel.Tests;

/// <summary>
/// The winter sounds sit under the launcher's hover note, and their mix obeys its gains: a muted mix is
/// silent, a pan moves the sound, a panic clears it, a bed loops without running dry.
/// </summary>
public class WinterSoundsTests
{
    [Fact]
    public void EveryWinterSoundSitsUnderTheHoverNote()
    {
        var levels = new[]
        {
            WinterSounds.BrushLoudDb, WinterSounds.BrushQuietDb, WinterSounds.BaubleChimeDb,
            WinterSounds.TrackChimeDb, WinterSounds.JingleDb, WinterSounds.WindGustDb,
            WinterSounds.WindBaseDb, WinterSounds.FireDb, WinterSounds.BrushDb(1), WinterSounds.BrushDb(0.1),
        };
        Assert.All(levels, db => Assert.True(db < WinterSounds.HoverPeakDb, $"{db} dB is not under the hover note"));
        Assert.True(WinterSounds.BrushDb(0.2) < WinterSounds.BrushDb(0.8));
    }

    private static WinterClip Tone(int frames, float value = 0.5f) =>
        new(new[] { Enumerable.Repeat(value, frames).ToArray() });

    private static (double l, double r) Energy(WinterSoundsMixer mix, int frames)
    {
        var buf = new float[frames * 2];
        mix.Read(buf, 0, buf.Length);
        double l = 0, r = 0;
        for (int i = 0; i < frames; i++) { l += Math.Abs(buf[2 * i]); r += Math.Abs(buf[2 * i + 1]); }
        return (l, r);
    }

    [Fact]
    public void AMutedMixIsSilentAndAPanMovesTheSound()
    {
        var mix = new WinterSoundsMixer { MasterTarget = 0 };
        mix.Play(Tone(4410), 0.5f, -1);
        var (l0, r0) = Energy(mix, 4410);
        Assert.Equal(0, l0 + r0, 6);

        mix = new WinterSoundsMixer { MasterTarget = 1 };
        Energy(mix, 4410);                       // let the master glide up
        mix.Play(Tone(44100), 0.5f, -1);
        var (l, r) = Energy(mix, 4410);
        Assert.True(l > 0.1 && r < l * 0.01, $"hard left should be left: L {l} R {r}");
    }

    [Fact]
    public void SilenceClearsEveryVoiceAndBed()
    {
        var mix = new WinterSoundsMixer { MasterTarget = 1, FireTarget = 0.5f };
        mix.SetBeds(null, Tone(1000));
        mix.Play(Tone(44100), 0.5f, 0);
        Energy(mix, 4410);
        mix.Silence();
        var (l, r) = Energy(mix, 4410);
        Assert.Equal(0, l + r, 6);
        Assert.False(mix.IsSounding);
    }

    [Fact]
    public void ABedLoopsPastTheEndOfItsFile()
    {
        var mix = new WinterSoundsMixer { MasterTarget = 1, FireTarget = 1 };
        mix.SetBeds(null, Tone(1000));
        for (int i = 0; i < 20; i++) Energy(mix, 4410);   // two seconds on a 23 ms file
        var (l, r) = Energy(mix, 4410);
        Assert.True(l > 4410 * 0.25 && r > 4410 * 0.25, $"bed ran dry: L {l} R {r}");
    }

    [Fact]
    public void AClipAtAnotherRateComesOutAtTheMixRate()
    {
        var data = new float[22050 * 2];
        var clip = WinterClip.FromInterleaved(data, 2, 22050);
        Assert.Equal(2, clip.Channels.Length);
        Assert.InRange(clip.Length, 44099, 44100);
    }
}
