using System;
using System.IO;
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
