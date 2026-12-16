using System;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Avalonia.Platform;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>ccp-bugs #1932/#1933: the first start after the update froze for about 9 s while LibVLC loaded its 321
/// plugin DLLs on the UI thread. App start-up now builds the native engine on a background task and the audio step
/// awaits it; the cheap half (shared engine, options, user agent) stays on the UI thread in today's order.</summary>
public sealed class LibVlcStartupOffUiThreadTests
{
    [Fact]
    public async Task The_native_engine_is_built_off_the_calling_thread_and_the_caller_is_not_held()
    {
        var caller = Environment.CurrentManagedThreadId;
        var builtOn = 0;
        string[]? seen = null;
        using var gate = new ManualResetEventSlim(false);
        var task = LibVlcAudio.StartNative(Array.Empty<string>(), options =>
        {
            builtOn = Environment.CurrentManagedThreadId;
            seen = options;
            gate.Wait(TimeSpan.FromSeconds(10));
            throw new DllNotFoundException("libvlc");
        });
        // The plugin load is still running, and StartNative has already handed control back.
        Assert.False(task.IsCompleted);
        gate.Set();
        var native = await task;
        Assert.NotEqual(caller, builtOn);
        Assert.Contains("--no-video-title-show", seen!);   // the same options today's constructor opens with
        Assert.Contains("--quiet", seen!);
        Assert.Null(native.Engine);
        // The failure path stays as today: the UI-thread half throws what libvlc threw, and the caller's catch
        // leaves audio unseeded.
        var thrown = Assert.Throws<DllNotFoundException>(() => new LibVlcAudio(native));
        Assert.Equal("libvlc", thrown.Message);
    }

    [Fact]
    public async Task A_factory_failure_never_faults_the_task()
    {
        // A start-up that fails before the audio step never awaits this task; a faulted one would surface later as
        // an unobserved task exception in the crash log.
        var task = LibVlcAudio.StartNative(Array.Empty<string>(), _ => throw new InvalidOperationException("boom"));
        var native = await task;
        Assert.True(task.IsCompletedSuccessfully);
        Assert.NotNull(native.Error);
    }

    [Fact]
    public async Task The_real_engine_built_in_the_background_seeds_the_shared_engine()
    {
        var native = await LibVlcAudio.StartNative(new[] { "--aout=dummy" });
        Assert.Null(native.Error);
        Assert.NotNull(native.Engine);
        Assert.Equal("--aout=dummy", native.Options[0]);
        _ = new LibVlcAudio(native);
        Assert.NotNull(LibVlcAudio.Shared);   // this engine, or the one an earlier test in the process already set
        Assert.Contains("--no-video-title-show", LibVlcAudio.SharedOptions);
    }
}
