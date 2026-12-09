using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using ConditioningControlPanel.Avalonia.Platform;
using NAudio.Wave;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Audit #1778: the real LibVLC layer player (the class LibVlcAudio.Seed hands LayeredAudio)
/// loops like WPF's LoopingSampleProvider: the next pass is armed on the clock and starts while the
/// current one still plays, not by reopening the stream at EOF. Dummy audio output (no device);
/// the overlap timer runs on a stepped clock.</summary>
public sealed class LayeredAudioLoopTests
{
    [Fact]
    public void UnavailableEngineRetriesUntilStopped()
    {
        var clock = new Clock(); var attempts = 0;
        var player = new LayeredAudio.VlcLayerPlayer(() => { attempts++; throw new InvalidOperationException(); }, "ignored", time: clock);
        try
        {
            Assert.Equal(1, attempts); clock.Advance(TimeSpan.FromMilliseconds(999)); Assert.Equal(1, attempts);
            clock.Advance(TimeSpan.FromMilliseconds(1)); Assert.Equal(2, attempts);
        }
        finally { player.Dispose(); Assert.True(player.Closing.Wait(5000)); }
        clock.Advance(TimeSpan.FromSeconds(2)); Assert.Equal(2, attempts);
    }

    [Fact]
    public void NextPassStartsBeforeTheCurrentOneEnds()
    {
        try { _ = new LibVlcAudio("--aout=dummy"); }
        catch (Exception e)
        {
            if (OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("CI") == "true") throw;
            Assert.Skip("libvlc not installed: " + e.Message);
        }
        var dir = Directory.CreateTempSubdirectory("ccp-layerloop-").FullName;
        var wav = Path.Combine(dir, "drone.wav");
        WriteSilentWav(wav, ms: 6000);
        var clock = new Clock();
        var acquired = 0;
        // Each pass reacquires the engine, so a retired shared engine is never reused.
        var player = new LayeredAudio.VlcLayerPlayer(() => { if (Interlocked.Increment(ref acquired) == 1) throw new InvalidOperationException(); return LibVlcAudio.Shared!; }, wav, time: clock) { Volume = 50 };
        try
        {
            Assert.Equal(0, player.Copies); clock.Advance(TimeSpan.FromSeconds(1));
            Assert.True(SpinWait.SpinUntil(() => player.Armed, 10_000), "next pass armed once the first plays");
            Assert.Equal(1, player.Copies);
            clock.Advance(TimeSpan.FromMilliseconds(6000 - 120));   // 120 ms before the first pass ends
            Assert.Equal(2, player.Copies);
            Assert.Equal(3, Volatile.Read(ref acquired));
            Assert.Equal(0, player.GapStarts);                       // the first pass was still live
        }
        finally
        {
            player.Dispose();
            player.Closing.Wait(5000);
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    /// <summary>Audit c18 #1, WPF LayeredAudioService.cs:252-274 (LoopingSampleProvider): a layer rewinds its decoded
    /// track at the end and keeps filling the same output, so the samples heard across a seam are pass N's last sample
    /// then pass N+1's first, nothing doubled and nothing dropped. Measured from the samples: one player's amem output
    /// (no device, silent) must equal the decoded pass repeated across three seams, from one copy, with no gap start.</summary>
    [Theory]
    [InlineData("mp3")]
    [InlineData("wav16-mono")]
    [InlineData("wavf32-stereo")]
    public void ALayerRewindsItsDecodedTrackWithNoGapAndNoOverlap(string kind)
    {
        try { _ = new LibVlcAudio("--aout=dummy"); }
        catch (Exception e)
        {
            if (OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("CI") == "true") throw;
            Assert.Skip("libvlc not installed: " + e.Message);
        }
        var dir = Directory.CreateTempSubdirectory("ccp-layerseam-").FullName;
        string path;
        int rate, channels;
        var pass = new List<float>();
        if (kind == "mp3")
        {
            path = Path.Combine(AppContext.BaseDirectory, "Assets", "quiz-drone-boundary.mp3");
            using var mp3 = new NLayer.MpegFile(path);
            (rate, channels) = (mp3.SampleRate, mp3.Channels);
            var buf = new float[1024];
            int n;
            while ((n = mp3.ReadSamples(buf, 0, buf.Length)) > 0) pass.AddRange(buf.AsSpan(0, n).ToArray());
        }
        else
        {
            (rate, channels) = kind == "wav16-mono" ? (8000, 1) : (11025, 2);
            var frames = rate * 3 / 10;   // 0.3 s: a ramp under a rising tone, so any slip at a seam shows
            for (var i = 0; i < frames; i++)
                for (var c = 0; c < channels; c++)
                {
                    var t = i / (double)rate;
                    var v = (float)(0.4 * (i / (double)frames - 0.5) + 0.3 * Math.Sin(2 * Math.PI * (200 + 900 * t) * t + c));
                    pass.Add(v);
                }
            path = Path.Combine(dir, "layer.wav");
            using var w = new NAudio.Wave.WaveFileWriter(path, kind == "wav16-mono"
                ? new NAudio.Wave.WaveFormat(rate, 16, channels) : NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(rate, channels));
            w.WriteSamples(pass.ToArray(), 0, pass.Count);
            w.Dispose();
            // The pass as WPF's AudioFileReader decodes it (16-bit quantised for the PCM file).
            using var back = new NAudio.Wave.WaveFileReader(path);
            var decoded = new float[pass.Count];
            Assert.Equal(pass.Count, back.ToSampleProvider().Read(decoded, 0, decoded.Length));
            pass = new List<float>(decoded);
        }
        Assert.Contains(pass, s => Math.Abs(s) > 0.01f);

        var target = pass.Count * 4;
        var captured = new List<short>();
        using var ready = new ManualResetEventSlim();
        var oldConfigure = LayeredAudio.VlcLayerPlayer.ConfigureCopy;
        var players = 0;
        LayeredAudio.VlcLayerPlayer.ConfigureCopy = p =>
        {
            if (Interlocked.Increment(ref players) > 1) return;   // only the first pass's player is captured
            p.SetAudioFormat("S16N", (uint)rate, (uint)channels);
            p.SetAudioCallbacks((_, samples, count, _) =>
            {
                lock (captured)
                {
                    if (captured.Count >= target) return;
                    var chunk = new short[checked((int)count * channels)];
                    System.Runtime.InteropServices.Marshal.Copy(samples, chunk, 0, chunk.Length);
                    captured.AddRange(chunk);
                    if (captured.Count >= target) ready.Set();
                }
            }, null, null, null, null);
            p.SetVolumeCallback((_, _, _) => { });   // the gain stays with the app: raw samples reach the capture
        };
        var player = new LayeredAudio.VlcLayerPlayer(() => LibVlcAudio.Shared!, path, initialVolume: 100, gapless: true);
        try
        {
            Assert.True(ready.Wait(15_000), "four decoded passes must reach the same player");
            lock (captured)
                for (var i = 0; i < target; i++)
                    Assert.True(Math.Abs(pass[i % pass.Count] * 32768 - captured[i]) <= 2,
                        $"sample {i} (pass {i / pass.Count}): expected {pass[i % pass.Count] * 32768}, actual {captured[i]}");
            Assert.Equal(1, player.Copies);     // no second copy, so no overlap at a seam
            Assert.Equal(0, player.GapStarts);
            Assert.False(player.Armed);         // nothing scheduled to start before the end
        }
        finally
        {
            player.Dispose();
            Assert.True(player.Closing.Wait(5000));
            LayeredAudio.VlcLayerPlayer.ConfigureCopy = oldConfigure;
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    /// <summary>Audit c18 #1, measurement only (run by name): where the overlapping passes still play (a layer
    /// format with no in-process decoder, on Linux), how far the next pass's first sample sits from the current
    /// pass's last one, from each player's amem timestamps (silent). Negative = both sound (overlap), positive = a
    /// gap. Writes one line per seam to %TEMP%/ccp-layer-seam.txt.</summary>
    [Fact(Explicit = true)]
    public void MeasureTheOverlapSeamOfTheFallbackPasses()
    {
        _ = new LibVlcAudio("--aout=dummy");
        var dir = Directory.CreateTempSubdirectory("ccp-layerseam-").FullName;
        var wav = Path.Combine(dir, "drone.wav");
        WriteSilentWav(wav, ms: 1500);
        var spans = new List<(int Copy, long FirstPts, long EndPts, long WallFirstMs)>();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var oldConfigure = LayeredAudio.VlcLayerPlayer.ConfigureCopy;
        var copies = 0;
        LayeredAudio.VlcLayerPlayer.ConfigureCopy = p =>
        {
            var id = Interlocked.Increment(ref copies);
            p.SetAudioFormat("S16N", 8000, 1);
            p.SetAudioCallbacks((_, _, count, pts) =>
            {
                lock (spans)
                {
                    var i = spans.FindIndex(s => s.Copy == id);
                    var end = pts + count * 1_000_000L / 8000;
                    if (i < 0) spans.Add((id, pts, end, clock.ElapsedMilliseconds));
                    else spans[i] = spans[i] with { EndPts = end };
                }
            }, null, null, null, null);
            p.SetVolumeCallback((_, _, _) => { });
        };
        var player = new LayeredAudio.VlcLayerPlayer(() => LibVlcAudio.Shared!, wav, initialVolume: 100, gapless: false);
        try
        {
            Assert.True(SpinWait.SpinUntil(() => { lock (spans) return spans.Count >= 4; }, 15_000));
            Thread.Sleep(1700);
            var lines = new List<string>();
            lock (spans)
                for (var i = 1; i < spans.Count; i++)
                    lines.Add($"seam {i}: next first pts - previous end pts = {(spans[i].FirstPts - spans[i - 1].EndPts) / 1000.0:F1} ms (wall arrival {spans[i].WallFirstMs} ms)");
            File.WriteAllLines(Path.Combine(Path.GetTempPath(), "ccp-layer-seam.txt"), lines);
        }
        finally
        {
            player.Dispose();
            player.Closing.Wait(5000);
            LayeredAudio.VlcLayerPlayer.ConfigureCopy = oldConfigure;
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    /// <summary>Audit c18 #1: the decoders WPF's AudioFileReader would use. Without one (Linux has no Media
    /// Foundation) the layer keeps LibVLC's decoder and its overlapping passes.</summary>
    [Fact]
    public void AFormatWithNoInProcessDecoderKeepsTheOverlappingPasses()
    {
        var old = DecodedLoopInput.MediaFoundationAvailable;
        var dir = Directory.CreateTempSubdirectory("ccp-layerfmt-").FullName;
        try
        {
            DecodedLoopInput.MediaFoundationAvailable = () => false;
            var ogg = Path.Combine(dir, "layer.ogg");
            File.WriteAllBytes(ogg, new byte[64]);
            Assert.Null(DecodedLoopInput.TryOpen(ogg));
            var broken = Path.Combine(dir, "broken.wav");
            File.WriteAllBytes(broken, new byte[16]);
            Assert.Null(DecodedLoopInput.TryOpen(broken));
            var wav = Path.Combine(dir, "ok.wav");
            WriteSilentWav(wav, ms: 100);
            using var input = DecodedLoopInput.TryOpen(wav);
            Assert.NotNull(input);
            Assert.Equal((8000, 1), (input!.SampleRate, input.Channels));
        }
        finally
        {
            DecodedLoopInput.MediaFoundationAvailable = old;
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    private static void WriteSilentWav(string path, int ms)
    {
        const int rate = 8000;
        var data = rate * ms / 1000 * 2;
        using var w = new BinaryWriter(File.Create(path));
        w.Write("RIFF"u8); w.Write(36 + data); w.Write("WAVE"u8);
        w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
        w.Write("data"u8); w.Write(data); w.Write(new byte[data]);
    }

    /// <summary>Stepped clock: timers fire only on <see cref="Advance"/>; thread-safe because libvlc's
    /// TimeChanged re-aims the timer from the thread pool.</summary>
    private sealed class Clock : TimeProvider
    {
        private readonly object _g = new();
        private DateTimeOffset _now = DateTimeOffset.UnixEpoch;
        private readonly List<T> _timers = new();
        public override DateTimeOffset GetUtcNow() { lock (_g) return _now; }
        public override ITimer CreateTimer(TimerCallback cb, object? state, TimeSpan due, TimeSpan period)
        {
            var t = new T(this, () => cb(state));
            lock (_g) _timers.Add(t);
            t.Change(due, period);
            return t;
        }
        public void Advance(TimeSpan by)
        {
            DateTimeOffset end;
            lock (_g) end = _now + by;
            while (true)
            {
                T? next;
                lock (_g)
                {
                    next = _timers.Find(t => t.Due <= end);
                    if (next == null) { _now = end; return; }
                    _now = next.Due!.Value;
                    next.Due = null;
                }
                next.Fire();
            }
        }
        private sealed class T(Clock clock, Action fire) : ITimer
        {
            public DateTimeOffset? Due;
            public void Fire() => fire();
            public bool Change(TimeSpan due, TimeSpan period)
            {
                lock (clock._g) Due = due == Timeout.InfiniteTimeSpan ? null : clock._now + due;
                return true;
            }
            public void Dispose() { lock (clock._g) Due = null; }
            public System.Threading.Tasks.ValueTask DisposeAsync() { Dispose(); return default; }
        }
    }
}
