using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Headless;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// WPF MindWipeService.cs:54-66, 284-345: the Mind Wipe loop is two players with a 120 ms crossfade, the next copy
/// starting 120 ms before the current one ends and both sounding at the loop's gain through the overlap. Nothing
/// here can be heard, so the proof is each player's volume curve, sampled every millisecond on a stepped clock.
/// Each copy's level is its own player's gain (never LibVLC's process-wide volume).
/// </summary>
public sealed class MindWipeCrossfadeTests
{
    private const long ClipMs = 1000;

    [Fact]
    public void Windows_default_mind_wipe_schedules_the_overlap_from_the_mp3_without_its_tail()
    {
        var path = Path.Combine(ConditioningControlPanel.Tests.SourceRoots.RepoRoot, "Assets", "sounds", "mindwipe", "mindwipe.mp3");
        Assert.Null(LibVlcAudio.OpenWindowsVoiceClip(path, loop: true, mindWipe: false));
        using var input = Assert.IsType<TailedClipInput>(LibVlcAudio.OpenWindowsVoiceClip(path, loop: true, mindWipe: true));
        long length = (long)input.ClipLength.TotalMilliseconds;
        // The shipping MP3 has 97 frames of 1152 samples at 44.1 kHz.
        Assert.InRange(length, 2500L, 2550L);
        Assert.Equal(length, LibVlcAudio.VoiceLengthMs(input.ClipLength, 0));
        var padded = length + TailedClipInput.TailMs;
        var scheduled = LibVlcAudio.VoiceLengthMs(input.ClipLength, padded);
        Assert.Equal(length, scheduled);
        Assert.Equal(length, LibVlcAudio.VoiceLengthMs(TimeSpan.Zero, length));

        var clock = new StepClock();
        var copies = new List<Copy>();
        using var loop = new OverlapLoop(end =>
        {
            var c = new Copy(clock, end, copies.Count, scheduled);
            copies.Add(c);
            return c;
        }, () => { }, clock);
        Assert.True(loop.Start());
        clock.Advance(length - OverlapLoop.OverlapMs - 1);
        Assert.Single(copies);
        clock.Advance(1);
        Assert.Equal(2, loop.LiveCopies);
        Assert.Equal(length - OverlapLoop.OverlapMs, copies[1].StartedAt);
        clock.Advance(padded - clock.Now);
        copies[0].EndIfDone(padded);
        Assert.Equal(1, loop.LiveCopies);
        clock.Advance(2 * (length - OverlapLoop.OverlapMs) - clock.Now);
        Assert.Equal(3, copies.Count);
        Assert.Equal(2, loop.LiveCopies);
    }

    [Fact]
    public void A_short_custom_mind_wipe_uses_the_file_decoder_and_releases_the_probe()
    {
        var dir = Directory.CreateTempSubdirectory();
        var path = Path.Combine(dir.FullName, "short.wav");
        try
        {
            using (var w = new BinaryWriter(File.Create(path)))
            {
                const int data = 8000;   // 500 ms
                w.Write("RIFF"u8); w.Write(36 + data); w.Write("WAVE"u8);
                w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1);
                w.Write(8000); w.Write(16000); w.Write((short)2); w.Write((short)16);
                w.Write("data"u8); w.Write(data); w.Write(new byte[data]);
            }
            using (var shot = LibVlcAudio.OpenWindowsVoiceClip(path, loop: false, mindWipe: true))
                Assert.NotNull(shot);
            Assert.Null(LibVlcAudio.OpenWindowsVoiceClip(path, loop: true, mindWipe: true));
            using var exclusive = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void The_loop_overlaps_two_players_for_120_ms_at_every_seam_and_both_follow_the_dial() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var s = CoreSettings.Current;
        var saved = (s.MindWipeAudioPath, s.MasterVolume);
        var dir = Directory.CreateTempSubdirectory();
        var clip = Path.Combine(dir.FullName, "wipe.mp3");
        File.WriteAllText(clip, "x");
        var clock = new StepClock();
        var copies = new List<Copy>();
        (s.MindWipeAudioPath, s.MasterVolume) = (clip, 100);
        // The real play seam's shape: a loop is an OverlapLoop over one player per copy.
        var player = new MindWipePlayer((path, vol, loop, ended) =>
        {
            Assert.True(loop);
            var l = new OverlapLoop(end => { var c = new Copy(clock, end, copies.Count); copies.Add(c); return c; }, ended, clock) { Volume = vol };
            return l.Start() ? l : null;
        }, (_, _) => null, clock);
        player.WatchMaster();
        try
        {
            player.StartLoop(0.5);
            var gain = player.CurrentGain;
            Assert.True(gain > 0);
            var curve = new List<(long T, double[] Playing)>();
            for (long t = 0; t < 3500; t++)
            {
                if (t == 1800) s.MasterVolume = 50;   // mid-overlap: both players move together
                curve.Add((clock.Now, copies.Where(c => c.Sounding).Select(c => c.Level).ToArray()));
                clock.Advance(1);
                foreach (var c in copies.ToArray()) c.EndIfDone(ClipMs);   // LibVLC EndReached
            }
            var lower = player.CurrentGain;
            Assert.True(lower < gain);

            // Never silent, never more than two players.
            Assert.All(curve, p => Assert.InRange(p.Playing.Length, 1, 2));
            // Each copy starts 120 ms before the one before it ends: 880, 1760, 2640 ms.
            Assert.Equal(new long[] { 0, 880, 1760, 2640 }, copies.Select(c => c.StartedAt));
            Assert.Equal(new long[] { 1000, 1880, 2760 }, copies.Take(3).Select(c => c.EndedAt!.Value));
            // The overlaps: exactly 120 ms with two players at each seam, and both at the loop's gain.
            var two = curve.Where(p => p.Playing.Length == 2).Select(p => p.T).ToList();
            Assert.Equal(3 * OverlapLoop.OverlapMs, two.Count);
            foreach (var seam in new long[] { 880, 1760, 2640 })
                Assert.Equal(Enumerable.Range(0, 120).Select(i => seam + i), two.Where(t => t >= seam && t < seam + 120));
            Assert.All(curve.Where(p => p.T < 1800), p => Assert.All(p.Playing, v => Assert.Equal(gain, v, 9)));
            Assert.All(curve.Where(p => p.T > 1800), p => Assert.All(p.Playing, v => Assert.Equal(lower, v, 9)));
            // The dial moved inside the second overlap (1760-1880): both live players took the new level.
            Assert.Equal(new[] { lower, lower }, curve.Single(p => p.T == 1801).Playing);

            // Stop (panic): every player goes at once and no copy follows.
            player.StopLoop();
            Assert.All(copies, c => Assert.False(c.Sounding));
            var count = copies.Count;
            clock.Advance(5000);
            Assert.Equal(count, copies.Count);
            Assert.False(player.IsLooping);
        }
        finally
        {
            player.StopLoop();
            player.UnwatchMaster();
            (s.MindWipeAudioPath, s.MasterVolume) = saved;
            dir.Delete(true);
        }
        return Task.CompletedTask;
    }).GetAwaiter().GetResult();

    // WPF MindWipeService.CrossfadeTimer_Tick (:350-362): Clean Slate is checked as each next copy starts, so a loop of
    // 1 s clips (a copy every 880 ms) pays it once, at the first seam 60 s or more in: 69 x 880 ms = 60.72 s.
    [Fact]
    public void Clean_slate_is_paid_once_at_the_first_seam_past_sixty_seconds() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var s = CoreSettings.Current;
        var saved = (s.MindWipeAudioPath, s.MasterVolume);
        var dir = Directory.CreateTempSubdirectory();
        var clip = Path.Combine(dir.FullName, "wipe.mp3");
        File.WriteAllText(clip, "x");
        var clock = new StepClock();
        var copies = new List<Copy>();
        var paid = new List<double>();
        (s.MindWipeAudioPath, s.MasterVolume) = (clip, 100);
        var player = new MindWipePlayer((path, vol, loop, ended) =>
        {
            var l = new OverlapLoop(end => { var c = new Copy(clock, end, copies.Count); copies.Add(c); return c; }, ended, clock) { Volume = vol };
            return l.Start() ? l : null;
        }, (_, _) => null, clock, roll: () => 1) { CleanSlate = paid.Add };
        try
        {
            player.Start(6, 0.5);                                   // WPF ticks the seam only on a running service
            player.StartLoop(0.5);
            for (long t = 0; t < 62_000; t += 10)
            {
                clock.Advance(10);
                foreach (var c in copies.ToArray()) c.EndIfDone(ClipMs);
                if (clock.Now == 60_710) Assert.Empty(paid);
            }
            Assert.Equal(new[] { 60.72 }, paid.Select(p => Math.Round(p, 2)));
        }
        finally
        {
            player.Stop();
            player.UnwatchMaster();
            (s.MindWipeAudioPath, s.MasterVolume) = saved;
            dir.Delete(true);
        }
        return Task.CompletedTask;
    }).GetAwaiter().GetResult();

    [Fact]
    public void A_copy_that_fails_with_nothing_else_playing_ends_the_loop()
    {
        var clock = new StepClock();
        var copies = new List<Copy>();
        int ended = 0;
        var loop = new OverlapLoop(end => { var c = new Copy(clock, end, copies.Count); copies.Add(c); return c; }, () => ended++, clock) { Volume = 0.3 };
        Assert.True(loop.Start());
        copies[0].Fail();
        Assert.Equal(1, ended);
        Assert.Single(copies);
        Assert.Equal(0, loop.LiveCopies);
    }

    private sealed class Copy(StepClock clock, Action onEnded, int index, long lengthMs = ClipMs) : ILoopCopy
    {
        public readonly int Index = index;
        public long StartedAt = -1;
        public long? EndedAt;
        public double Level;
        private bool _failed;
        public bool Sounding => StartedAt >= 0 && EndedAt == null;
        public double Volume { set => Level = value; }
        public Action<long>? Started { get; set; }
        public bool Failed => _failed;
        public bool Play() { StartedAt = clock.Now; Started?.Invoke(lengthMs); return true; }
        public void SetPaused(bool paused) { }
        public void EndIfDone(long length) { if (Sounding && clock.Now >= StartedAt + length) Dispose(); }
        public void Fail() { _failed = true; Dispose(); }
        public void Dispose()
        {
            if (EndedAt != null) return;
            EndedAt = clock.Now;
            onEnded();
        }
    }

    private sealed class StepClock : TimeProvider
    {
        public long Now;
        private readonly List<Timer> _timers = new();
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Now;
        public override DateTimeOffset GetUtcNow() => new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).AddMilliseconds(Now);
        public override ITimer CreateTimer(TimerCallback cb, object? state, TimeSpan due, TimeSpan period)
        {
            var t = new Timer(this, cb, due == Timeout.InfiniteTimeSpan ? long.MaxValue : Now + (long)due.TotalMilliseconds,
                period == Timeout.InfiniteTimeSpan ? 0 : (long)period.TotalMilliseconds);
            _timers.Add(t);
            return t;
        }
        public void Advance(long ms)
        {
            var end = Now + ms;
            while (_timers.Where(t => t.Due <= end).OrderBy(t => t.Due).FirstOrDefault() is { } t)
            {
                Now = t.Due;
                if (t.Period > 0) t.Due += t.Period; else _timers.Remove(t);
                t.Cb(null);
            }
            Now = end;
        }
        private sealed class Timer(StepClock c, TimerCallback cb, long due, long period) : ITimer
        {
            public TimerCallback Cb = cb; public long Due = due, Period = period;
            public bool Change(TimeSpan d, TimeSpan p) => false;
            public void Dispose() => c._timers.Remove(this);
            public ValueTask DisposeAsync() { Dispose(); return default; }
        }
    }
}
