using System;
using System.IO;
using System.Linq;
using System.Text;
using ConditioningControlPanel.Services.Season;
using Xunit;

namespace CCP.Core.Tests;

public sealed class WinterSoundsMixerTests
{
    private static WinterClip Tone(int frames, float value = 0.5f) => new(new[] { Enumerable.Repeat(value, frames).ToArray() });

    private static (double l, double r) Energy(WinterSoundsMixer mix, int frames)
    {
        var buf = new float[frames * 2];
        mix.Read(buf, 0, buf.Length);
        double l = 0, r = 0;
        for (int i = 0; i < frames; i++) { l += Math.Abs(buf[2 * i]); r += Math.Abs(buf[2 * i + 1]); }
        return (l, r);
    }

    [Fact]
    public void MuteSilencesWithinOneBufferAndDropsVoices()
    {
        var mix = new WinterSoundsMixer { MasterTarget = 1 };
        Energy(mix, 2646);
        mix.Play(Tone(44100), 0.5f, 0);
        var (l0, r0) = Energy(mix, 1323);
        Assert.True(l0 + r0 > 100);
        mix.Muted = true;
        var (l1, r1) = Energy(mix, 1323);
        Assert.Equal(0, l1 + r1, 6);
        Assert.False(mix.IsSounding);
        mix.Play(Tone(4410), 0.5f, 0);
        Assert.Equal(0, Energy(mix, 1323).l, 6);
        mix.Muted = false;
        var (l2, r2) = Energy(mix, 1323);
        Assert.Equal(0, l2 + r2, 6);
    }

    [Fact]
    public void PanGroupCapSilenceAndPitchRateWork()
    {
        var mix = new WinterSoundsMixer { MasterTarget = 1 };
        Energy(mix, 4410);
        mix.Play(Tone(44100), 0.5f, -1);
        var (l, r) = Energy(mix, 4410);
        Assert.True(l > 0.1 && r < l * 0.01);
        mix.Silence();
        Assert.False(mix.IsSounding);
        for (int i = 0; i < 5; i++) mix.Play(Tone(44100), 0.1f, 0, 1, group: 1, groupCap: 2);
        Assert.Equal(2, mix.Voices(1));
        mix.Silence();
        mix.MasterTarget = 1;
        Energy(mix, 4410);
        mix.Play(Tone(4410), 0.5f, 0, rate: 2);
        Energy(mix, 2300);
        Assert.False(mix.IsSounding);
    }

    [Fact]
    public void ResampleAndTwelveAssetFilesMatchSpec()
    {
        var clip = WinterClip.FromInterleaved(new float[22050 * 2], 2, 22050);
        Assert.Equal(2, clip.Channels.Length);
        Assert.InRange(clip.Length, 44099, 44100);

        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !Directory.Exists(Path.Combine(d.FullName, "Assets", "sounds", "winter"))) d = d.Parent;
        var dir = Path.Combine(d!.FullName, "Assets", "sounds", "winter");
        var want = new[]
        {
            "bauble_pop_1.wav", "bauble_pop_2.wav", "bauble_pop_3.wav", "gift_open.wav",
            "snow_puff_1.wav", "snow_puff_2.wav", "snow_puff_3.wav", "snow_puff_4.wav",
            "snow_slump_1.wav", "snow_slump_2.wav", "snow_slump_3.wav", "tink.wav",
        };
        Assert.Equal(want, Directory.GetFiles(dir, "*.wav").Select(Path.GetFileName).OrderBy(n => n).ToArray());
        foreach (var f in want)
        {
            var b = File.ReadAllBytes(Path.Combine(dir, f));
            Assert.Equal("RIFF", Encoding.ASCII.GetString(b, 0, 4));
            Assert.Equal(1, BitConverter.ToInt16(b, 22));
            Assert.Equal(44100, BitConverter.ToInt32(b, 24));
            Assert.Equal(0, BitConverter.ToInt16(b, b.Length - 2));
        }
    }
}
