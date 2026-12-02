using System;
using System.IO;
using System.Linq;
using ConditioningControlPanel.Services.Season;
using Xunit;

namespace ConditioningControlPanel.Tests;

/// <summary>
/// The winter sounds, second design (handoff-1201/WINTER-SFX-DESIGN.md): levels against the hover note, a mute
/// that silences what is already playing within one buffer, pan and pitch through the mix, the twelve files
/// and no beds.
/// </summary>
public class WinterSoundsTests
{
    [Fact]
    public void OnlyTheGiftSitsAboveTheHoverNote()
    {
        Assert.Equal(-3, WinterSounds.PuffDb - WinterSounds.HoverPeakDb, 6);
        Assert.Equal(-3, WinterSounds.TinkDb - WinterSounds.HoverPeakDb, 6);
        Assert.True(WinterSounds.SlumpDb <= WinterSounds.HoverPeakDb + 1);
        Assert.Equal(7, WinterSounds.GiftDb - WinterSounds.HoverPeakDb, 6);
        Assert.True(WinterSounds.MaxPan <= 0.3);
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
    public void AMuteWhileASoundPlaysSilencesTheMixWithinOneBuffer()
    {
        var mix = new WinterSoundsMixer { MasterTarget = 1 };
        Energy(mix, 2646);                         // let the master glide up (60 ms)
        mix.Play(Tone(44100), 0.5f, 0);            // a one-second sound, still ringing below
        var (l0, r0) = Energy(mix, 1323);          // 30 ms: audible
        Assert.True(l0 + r0 > 100, $"the sound should play before the mute: {l0 + r0}");

        mix.Muted = true;                          // the one mute, mid-sound
        var (l1, r1) = Energy(mix, 1323);          // the very next buffer
        Assert.Equal(0, l1 + r1, 6);
        Assert.False(mix.IsSounding);

        mix.Play(Tone(4410), 0.5f, 0);             // a click while muted starts nothing
        Assert.Equal(0, Energy(mix, 1323).l, 6);

        mix.Muted = false;                         // unmuting does not bring the old sound back
        var (l2, r2) = Energy(mix, 1323);
        Assert.Equal(0, l2 + r2, 6);
    }

    [Fact]
    public void APanMovesTheSoundAndAGroupKeepsItsCap()
    {
        var mix = new WinterSoundsMixer { MasterTarget = 1 };
        Energy(mix, 4410);
        mix.Play(Tone(44100), 0.5f, -1);
        var (l, r) = Energy(mix, 4410);
        Assert.True(l > 0.1 && r < l * 0.01, $"hard left should be left: L {l} R {r}");

        mix.Silence();
        for (int i = 0; i < 5; i++) mix.Play(Tone(44100), 0.1f, 0, 1, group: 1, groupCap: 2);
        Assert.Equal(2, mix.Voices(1));
    }

    [Fact]
    public void ARaisedRateEndsTheClipSooner()
    {
        var mix = new WinterSoundsMixer { MasterTarget = 1 };
        Energy(mix, 4410);
        mix.Play(Tone(4410), 0.5f, 0, rate: 2);   // 100 ms at twice the speed lasts 50 ms
        Energy(mix, 2300);
        Assert.False(mix.IsSounding);
    }

    [Fact]
    public void TheSetIsTwelveFilesAndNoBeds()
    {
        var dir = Path.Combine(FindRepo(), "ConditioningControlPanel", "Resources", "sounds", "winter");
        var wavs = Directory.GetFiles(dir, "*.wav").Select(Path.GetFileName).OrderBy(n => n).ToArray();
        var want = new[]
        {
            "bauble_pop_1.wav", "bauble_pop_2.wav", "bauble_pop_3.wav", "gift_open.wav",
            "snow_puff_1.wav", "snow_puff_2.wav", "snow_puff_3.wav", "snow_puff_4.wav",
            "snow_slump_1.wav", "snow_slump_2.wav", "snow_slump_3.wav", "tink.wav",
        };
        Assert.Equal(want, wavs);
        foreach (var f in wavs)
        {
            var b = File.ReadAllBytes(Path.Combine(dir, f!));
            Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(b, 0, 4));   // real audio, not an LFS pointer
            Assert.Equal(1, BitConverter.ToInt16(b, 22));                          // mono
            Assert.Equal(44100, BitConverter.ToInt32(b, 24));
            Assert.Equal(0, BitConverter.ToInt16(b, b.Length - 2));                // ends in true silence
        }
    }

    [Fact]
    public void AClipAtAnotherRateComesOutAtTheMixRate()
    {
        var data = new float[22050 * 2];
        var clip = WinterClip.FromInterleaved(data, 2, 22050);
        Assert.Equal(2, clip.Channels.Length);
        Assert.InRange(clip.Length, 44099, 44100);
    }

    private static string FindRepo()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !Directory.Exists(Path.Combine(d.FullName, "ConditioningControlPanel", "Resources"))) d = d.Parent;
        return d?.FullName ?? throw new DirectoryNotFoundException("repo root");
    }
}
