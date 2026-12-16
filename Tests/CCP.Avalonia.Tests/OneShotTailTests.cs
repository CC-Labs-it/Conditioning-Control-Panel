using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using ConditioningControlPanel.Avalonia.Platform;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Preview 1215: a whisper ("dont think silly") kept only its first word on Windows. The one-shot player hands a clip
/// read from disk to the output about 1.1 s ahead of what is heard; LibVLC 3's DirectSound output fakes its
/// end-of-file drain (it returns at once whenever its play cursor has not moved since its last read), and the decoder
/// teardown that follows flushes everything still queued. These tests run the real one-shot player on a silent amem
/// output whose drain returns at once, like that DirectSound drain, and count the clip frames whose presentation time
/// came before the flush. CCP_ONESHOT_CLIP may name another clip (an mp3) to measure;
/// CCP_ONESHOT_UNTAILED=1 measures the player without the fix (LibVLC decoding the file itself).
/// </summary>
public sealed class OneShotTailTests
{
    [Theory]
    [InlineData("file")]
    [InlineData("memory")]
    [InlineData("sound")]   // LibVlcAudio.PlaySound: the companion's Audio effect, Deeper play-audio
    [InlineData("voice")]   // LibVlcAudio.PlayVoice: mantra chants, mind wipe
    public void A_clip_is_presented_whole_before_the_output_is_flushed(string source)
    {
        var clip = Environment.GetEnvironmentVariable("CCP_ONESHOT_CLIP") is { Length: > 0 } custom && File.Exists(custom)
            ? custom
            : Path.Combine(AppContext.BaseDirectory, "Assets", "quiz-drone-boundary.mp3");
        int rate, channels;
        long clipFrames = 0;
        TimeSpan clipLength;
        using (var mp3 = new NLayer.MpegFile(clip))
        {
            rate = mp3.SampleRate;
            channels = Math.Max(1, mp3.Channels);
            clipLength = mp3.Duration;
            var buffer = new float[8192];
            int read;
            while ((read = mp3.ReadSamples(buffer, 0, buffer.Length)) > 0) clipFrames += read / channels;
        }
        Assert.True(clipFrames > 0);

        var audio = new LibVlcAudio("--aout=dummy");
        var vlc = LibVlcAudio.AcquireShared();
        var blocks = new List<(long Pts, uint Frames)>();
        long flushedAt = 0, finishedAt = 0;
        var started = TimeSpan.MinValue;
        using var finished = new ManualResetEventSlim();
        var oldConfigure = LibVlcAudio.ConfigureOneShot;
        var oldVoice = LibVlcAudio.ConfigureVoice;
        var oldTail = LibVlcAudio.TailOneShots;
        LibVlcAudio.TailOneShots = () => Environment.GetEnvironmentVariable("CCP_ONESHOT_UNTAILED") != "1";
        LibVlcAudio.ConfigureOneShot = player =>
        {
            player.SetAudioFormat("S16N", (uint)rate, (uint)channels);
            player.SetAudioCallbacks(
                (_, _, frames, pts) => { lock (blocks) blocks.Add((pts, frames)); },
                null, null,
                // Flush = discard what the output still holds: the first one after playback began is the teardown.
                (_, _) => { lock (blocks) if (blocks.Count > 0 && flushedAt == 0) flushedAt = vlc.Clock; },
                // DirectSound's drain when its position read fails: back at once, nothing waited for.
                _ => { });
        };
        LibVlcAudio.ConfigureVoice = LibVlcAudio.ConfigureOneShot;
        void Ended() { Interlocked.CompareExchange(ref finishedAt, vlc.Clock, 0); finished.Set(); }
        try
        {
            switch (source)
            {
                case "file": audio.PlayOneShot(clip, 1f, "tail-test", d => started = d, Ended); break;
                case "memory": audio.PlayOneShotBytes(File.ReadAllBytes(clip), Path.GetFileName(clip), 1f, "tail-test", d => started = d, Ended); break;
                case "sound": Assert.NotNull(audio.PlaySound(clip, 1f, d => started = d, Ended)); break;
                default: Assert.NotNull(audio.PlayVoice(clip, 1, false, Ended)); break;
            }
            Assert.True(finished.Wait(15_000), "the clip must finish on its own");
        }
        finally
        {
            LibVlcAudio.ConfigureOneShot = oldConfigure;
            LibVlcAudio.ConfigureVoice = oldVoice;
            LibVlcAudio.TailOneShots = oldTail;
        }

        var cut = flushedAt != 0 ? flushedAt : Interlocked.Read(ref finishedAt);
        long presented = 0, handed = 0;
        lock (blocks)
            foreach (var (pts, frames) in blocks)
            {
                handed += frames;
                var beforeCut = (cut - pts) * rate / 1_000_000;   // frames of this block due before the flush
                presented += Math.Clamp(beforeCut, 0, frames);
            }
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"{Path.GetFileName(clip)} source={source}: {presented} of {clipFrames} clip frames presented before the flush, {handed} handed over");
        Assert.True(presented >= clipFrames,
            $"only {presented} of the clip's {clipFrames} frames were presented before the output was flushed ({handed} handed over)");
        // The caller is told the clip's own length, not the silent tail's.
        if (source != "voice") Assert.InRange(started.TotalMilliseconds, clipLength.TotalMilliseconds - 60, clipLength.TotalMilliseconds + 60);
    }
}
