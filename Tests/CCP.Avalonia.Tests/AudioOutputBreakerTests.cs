using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Avalonia.Platform;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF AudioService.Playback.cs:103-159,357-394: five failed one-shots in a row
/// silence new ones for 30 s; a success or the cooldown re-arms playback.</summary>
public sealed class AudioOutputBreakerTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
        public readonly List<(TimerCallback Fire, FakeTimer Timer)> Timers = new();
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var t = new FakeTimer { Due = dueTime };
            lock (Timers) Timers.Add((_ => callback(state), t));
            return t;
        }
    }

    private sealed class FakeTimer : ITimer
    {
        public TimeSpan Due;
        public int Changes;
        public bool Change(TimeSpan dueTime, TimeSpan period) { Due = dueTime; Changes++; return true; }
        public void Dispose() { }
        public ValueTask DisposeAsync() => default;
    }

    private static string SilentWav(string dir, int i, int seconds = 3)
    {
        var path = Path.Combine(dir, $"clip{i}.wav");
        using var w = new NAudio.Wave.WaveFileWriter(path, new NAudio.Wave.WaveFormat(8000, 16, 1));
        w.Write(new byte[8000 * 2 * seconds], 0, 8000 * 2 * seconds);
        return path;
    }

    // flash-voice at 0 plays on LibVLC's dummy output: silent whichever engine is shared.
    private static (LibVlcAudio Audio, Clock Clock, string Dir) RealPlayer()
    {
        _ = new LibVlcAudio("--aout=dummy");   // makes sure the shared engine exists
        var clock = new Clock();
        var dir = Path.Combine(Path.GetTempPath(), "breaker-" + Guid.NewGuid());
        Directory.CreateDirectory(dir);
        return (new LibVlcAudio(_ => "[]", clock), clock, dir);
    }

    [Fact]
    public void TheEleventhConcurrentOneShotIsRefused()
    {
        var (audio, _, dir) = RealPlayer();
        var done = new CountdownEvent(10);
        try
        {
            for (var i = 0; i < 10; i++) audio.PlayOneShot(SilentWav(dir, i), 0f, "flash-voice", null, () => done.Signal());
            Assert.Equal(10, audio.OneShotsInFlight);
            var refused = 0;
            audio.PlayOneShot(SilentWav(dir, 10), 0f, "flash-voice", null, () => refused++);
            Assert.Equal(1, refused);   // synchronously, before any LibVLC object exists
            Assert.Equal(10, audio.OneShotsInFlight);
            Assert.True(done.Wait(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken), "the ten clips never finished");
            SpinWait.SpinUntil(() => audio.OneShotsInFlight == 0, 2000);
            Assert.Equal(0, audio.OneShotsInFlight);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void TheSafetyTimerFreesAClipThatNeverReportsItsEnd()
    {
        var (audio, clock, dir) = RealPlayer();
        try
        {
            using var started = new ManualResetEventSlim();
            using var finished = new ManualResetEventSlim();
            var stop = audio.PlayOneShot(SilentWav(dir, 0, seconds: 60), 0f, "flash-voice", _ => started.Set(), () => finished.Set());
            var (fire, timer) = Assert.Single(clock.Timers);
            // Armed with the 10 s floor before Play, then length + 5 s once playing.
            Assert.Contains(timer.Due, new[] { TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(65) });

            // Playing resets the failure streak. Observe it before firing the synthetic timeout.
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(10));
            started.Wait(deadline.Token);

            // A paused clip is not a stuck device: the timer only re-arms.
            LibVlcAudio.SetPaused(stop, true);
            var changes = timer.Changes;
            fire(null);
            Assert.Equal(1, audio.OneShotsInFlight);
            Assert.True(timer.Changes > changes);

            LibVlcAudio.SetPaused(stop, false);
            fire(null);
            Assert.Equal(0, audio.OneShotsInFlight);
            Assert.True(finished.Wait(TimeSpan.FromSeconds(10), deadline.Token), "onFinished never fired");
            for (var i = 0; i < 4; i++) audio.NoteOutputFailure("test");
            Assert.True(audio.IsOutputSuppressed);   // the timeout counted as the first failure
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void AnEndpointChangeReArmsATrippedBreaker()
    {
        var audio = new LibVlcAudio(_ => "[]", new Clock());
        for (var i = 0; i < 5; i++) audio.NoteOutputFailure("test");
        Assert.True(audio.IsOutputSuppressed);
        audio.OnEndpointChanged("device added");
        Assert.False(audio.IsOutputSuppressed);
        for (var i = 0; i < 4; i++) audio.NoteOutputFailure("test");
        Assert.False(audio.IsOutputSuppressed);   // the streak restarted too

        Assert.True(LibVlcAudio.IsEndpointEvent("Event 'new' on sink #57"));
        Assert.True(LibVlcAudio.IsEndpointEvent("Event 'remove' on sink #57"));
        Assert.True(LibVlcAudio.IsEndpointEvent("Event 'change' on server #-1"));
        Assert.False(LibVlcAudio.IsEndpointEvent("Event 'change' on sink #57"));   // volume moves, every few ms
        Assert.False(LibVlcAudio.IsEndpointEvent("Event 'new' on sink-input #812"));
        Assert.Equal("C", LibVlcAudio.PulseSubscribeStartInfo().Environment["LC_ALL"]);   // pactl translates its event lines
    }

    private sealed class Watch : IDisposable { public bool Disposed; public void Dispose() => Disposed = true; }

    [Fact]
    public async Task TheWindowsEndpointWatchRegistersOffTheStartupPathAndALateOneIsReleased()
    {
        // WPF registers on its playback worker (AudioService.Playback.cs:449-454): a hung audio service must not stall launch.
        var audio = new LibVlcAudio(_ => "[]", new Clock());
        using var gate = new ManualResetEventSlim();
        var late = new Watch();
        var start = audio.StartWindowsWatch(() => { gate.Wait(TimeSpan.FromSeconds(5)); return late; });
        Assert.False(start.IsCompleted);   // the caller did not wait for the registration
        audio.Shutdown();
        gate.Set();
        await start;
        Assert.True(late.Disposed);        // registered after shutdown: released, not leaked

        var audio2 = new LibVlcAudio(_ => "[]", new Clock());
        var live = new Watch();
        await audio2.StartWindowsWatch(() => live);
        Assert.False(live.Disposed);
        audio2.Shutdown();
        Assert.True(live.Disposed);
    }

    [Fact]
    public void FiveFailuresRefuseOneShotsUntilTheCooldownEnds()
    {
        var clock = new Clock();
        var audio = new LibVlcAudio(_ => "[]", clock);
        var clip = Path.GetTempFileName();
        try
        {
            for (var i = 0; i < 4; i++) audio.NoteOutputFailure("test");
            Assert.False(audio.IsOutputSuppressed);
            audio.NoteOutputFailure("test");
            Assert.True(audio.IsOutputSuppressed);

            // Refused before any LibVLC object exists: onFinished fires at once, on this thread.
            var finished = 0;
            audio.PlayOneShot(clip, 0.5f, "test", null, () => finished++);
            Assert.Equal(1, finished);

            clock.Now += TimeSpan.FromSeconds(29);
            Assert.True(audio.IsOutputSuppressed);
            clock.Now += TimeSpan.FromSeconds(2);
            Assert.False(audio.IsOutputSuppressed);

            // The streak restarts after the cooldown, and a success clears it.
            for (var i = 0; i < 4; i++) audio.NoteOutputFailure("test");
            audio.NoteOutputSuccess();
            audio.NoteOutputFailure("test");
            Assert.False(audio.IsOutputSuppressed);
        }
        finally { File.Delete(clip); audio.Shutdown(); }
    }

    [Fact]
    public void ClipsLibVlcCannotOpenTripTheBreaker()
    {
        if (!OperatingSystem.IsLinux()) return;   // chmod 000 is the unopenable clip
        var audio = new LibVlcAudio("--aout=dummy");
        var clip = Path.GetTempFileName();
        File.WriteAllBytes(clip, new byte[4096]);
        File.SetUnixFileMode(clip, UnixFileMode.None);
        try
        {
            for (var i = 0; i < 5; i++)
            {
                using var done = new System.Threading.ManualResetEventSlim();
                audio.PlayOneShot(clip, 0.5f, "test", null, () => done.Set());
                Assert.True(done.Wait(TimeSpan.FromSeconds(10)), $"clip {i} never finished");
            }
            Assert.True(audio.IsOutputSuppressed);
        }
        finally { File.SetUnixFileMode(clip, UnixFileMode.UserRead | UnixFileMode.UserWrite); File.Delete(clip); }
    }
}
