using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Input;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Panic leftovers from WPF 7.1.5 (parity wave 2, platform lane): the #919b watchdog tears
/// down off-thread when the queued handler never runs; an Escape aimed at a marked surface is the
/// surface's once, never twice in a row; the optional Pause key never shadows the panic key.</summary>
[Collection("Win32PanicKey")]
public sealed class PanicLeftoversTests
{
    private static readonly DateTime T0 = new(2026, 10, 9, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public Task EmergencyTeardownStopsAudioPlaylist() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var slot = typeof(global::ConditioningControlPanel.Avalonia.App).GetProperty("AudioPlaylist")!;
        var previous = slot.GetValue(null);
        var playlist = new AudioPlaylistCardModelTests.FakePlaylist { IsPlaying = true };
        slot.SetValue(null, playlist);
        try
        {
            await RunRealTeardownAsync();
            await global::Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { });
            Assert.False(playlist.IsPlaying);
        }
        finally { slot.SetValue(null, previous); }
    });

    /// <summary>Row B77 (review PK1 a): the off-thread fallback stops the audio-sync drive and the funscript, both
    /// BEFORE the mixer's panic stop, as the panic pass does.</summary>
    [Fact]
    public Task TheFallbackStopsAudioSyncAndTheFunscriptBeforeTheMixer() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var steps = new System.Collections.Concurrent.ConcurrentQueue<string>();
        PanicWatchdog.StepStarting = steps.Enqueue;
        try { await RunRealTeardownAsync(); }
        finally { PanicWatchdog.StepStarting = null; }
        var order = steps.ToArray();
        int sync = Array.IndexOf(order, "audio sync"), fun = Array.IndexOf(order, "funscript"), mixer = Array.IndexOf(order, "haptics");
        Assert.True(sync >= 0, "no audio-sync step");
        Assert.True(fun >= 0, "no funscript step");
        Assert.True(sync < fun && fun < mixer, string.Join(", ", order));
    });

    /// <summary>Row B88 (review PK1 b): after every toy step the fallback silences the radio, the companion's voice,
    /// the whispers and the videos. Row C41: where a fake can see it, each step is seen to act, not only named: the
    /// companion's clip and the whisper clip are stopped, a video player goes to level 0, and the quiet is armed.</summary>
    [Fact]
    public Task TheFallbackSilencesTheSoundsAfterTheToys() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var steps = new System.Collections.Concurrent.ConcurrentQueue<string>();
        int voiceStopped = 0, whisperStopped = 0;
        var whisperSlot = typeof(global::ConditioningControlPanel.Avalonia.Views.Overlays.SubliminalWhisperShow)
            .GetField("_stopWhisper", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        global::ConditioningControlPanel.Avalonia.CompanionEffects.TakeSoundSlot(() => Interlocked.Increment(ref voiceStopped));
        whisperSlot.SetValue(null, (Action)(() => Interlocked.Increment(ref whisperStopped)));
        using var silenced = new ManualResetEventSlim();
        var pump = new global::ConditioningControlPanel.Avalonia.Views.Overlays.VlcVolumePump();
        var player = pump.Add(level => { if (level == 0) silenced.Set(); }, 60);
        var quiet = false;
        PanicWatchdog.StepStarting = steps.Enqueue;
        try { await RunRealTeardownAsync(() => quiet = global::ConditioningControlPanel.Services.Safety.PanicAftermath.TriggersSilenced()); }
        finally
        {
            PanicWatchdog.StepStarting = null;
            whisperSlot.SetValue(null, null);
        }
        var order = steps.ToArray();
        var lastToy = Array.IndexOf(order, "remote haptics");
        Assert.True(lastToy >= 0, string.Join(", ", order));
        foreach (var name in new[] { "radio", "companion voice", "whispers", "video volume" })
            Assert.True(Array.IndexOf(order, name) > lastToy, name + " missing or before the toys: " + string.Join(", ", order));
        Assert.Equal(1, Volatile.Read(ref voiceStopped));
        Assert.Equal(1, Volatile.Read(ref whisperStopped));
        Assert.True(silenced.Wait(TimeSpan.FromSeconds(5)), "the video player never went to level 0");
        Assert.True(quiet, "the panic quiet was not armed");
        await player.CloseAsync().WaitAsync(TimeSpan.FromSeconds(5));
    });

    /// <summary>Row C41: the real teardown arms the quiet-after-panic window, the engine hold and the panic count;
    /// a test that runs it puts all three back, so they never leak into the tests after it.</summary>
    private static async Task RunRealTeardownAsync(Action? whileArmed = null, Action? before = null, Action? run = null)
    {
        var saved = global::ConditioningControlPanel.Services.Safety.PanicAftermath.SnapshotForTest();
        PanicWatchdog.ResetPressStateForTest();   // row C35's press state: a fresh, unsettled press, and none after
        try
        {
            before?.Invoke();
            await Task.Run(run ?? PanicWatchdog.Teardown);
            whileArmed?.Invoke();
        }
        finally
        {
            global::ConditioningControlPanel.Services.Safety.PanicAftermath.RestoreForTest(saved);
            PanicWatchdog.ResetPressStateForTest();
        }
    }

    /// <summary>Row C41: after a real teardown the aftermath reads as it did before it.</summary>
    [Fact]
    public Task ARealTeardownLeavesTheAftermathAsItFoundIt() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        global::ConditioningControlPanel.Services.Safety.PanicAftermath.EndQuiet();
        var panics = global::ConditioningControlPanel.Services.Safety.PanicAftermath.PanicCount;
        await RunRealTeardownAsync();
        Assert.False(global::ConditioningControlPanel.Services.Safety.PanicAftermath.TriggersSilenced());
        Assert.False(global::ConditioningControlPanel.Services.Safety.PanicAftermath.HoldsEngineRestart);
        Assert.Equal(panics, global::ConditioningControlPanel.Services.Safety.PanicAftermath.PanicCount);
    });

    /// <summary>Row B88: a sound stop that hangs (here the companion's clip slot) is left behind after its bound and the
    /// next step, the whisper stop, still runs at once.</summary>
    [Fact]
    public Task AHungSoundStepIsLeftBehindAndTheWhisperStopStillRuns() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        using var hold = new ManualResetEventSlim();
        var whisperStopped = 0;
        var whisperSlot = typeof(global::ConditioningControlPanel.Avalonia.Views.Overlays.SubliminalWhisperShow)
            .GetField("_stopWhisper", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        global::ConditioningControlPanel.Avalonia.CompanionEffects.TakeSoundSlot(() => hold.Wait(TimeSpan.FromSeconds(20)));
        whisperSlot.SetValue(null, (Action)(() => Interlocked.Increment(ref whisperStopped)));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        try { await RunRealTeardownAsync(); }
        finally { hold.Set(); whisperSlot.SetValue(null, null); }
        Assert.Equal(1, Volatile.Read(ref whisperStopped));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(8), $"the fallback waited {clock.Elapsed} on a hung step");
    });

    /// <summary>Row C35: the four sound steps start together and are joined once. Here the companion's clip stop
    /// finishes only once the whisper stop has run: joined one after another it would be left behind at its bound.</summary>
    [Fact]
    public Task TheSoundStepsStartTogetherAndAreJoinedOnce() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        using var whisperRan = new ManualResetEventSlim();
        var leftBehind = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var whisperSlot = typeof(global::ConditioningControlPanel.Avalonia.Views.Overlays.SubliminalWhisperShow)
            .GetField("_stopWhisper", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        global::ConditioningControlPanel.Avalonia.CompanionEffects.TakeSoundSlot(() => whisperRan.Wait(TimeSpan.FromSeconds(5)));
        whisperSlot.SetValue(null, (Action)whisperRan.Set);
        PanicWatchdog.StepLeftBehind = leftBehind.Enqueue;
        try { await RunRealTeardownAsync(); }
        finally { PanicWatchdog.StepLeftBehind = null; whisperRan.Set(); whisperSlot.SetValue(null, null); }
        Assert.DoesNotContain("companion voice", leftBehind);   // row C52: the finally's Set made an IsSet check vacuous
    });

    /// <summary>Row C52 (the claim of row C35 that had no test): the Lockdown fail-safe's own teardown answers to no
    /// press. A watched press is queued and not settled when the fail-safe runs the real teardown; that press then
    /// settles with nothing stopped, and the fail-safe's mutes are not put back.</summary>
    [Fact]
    public Task TheLockdownFailSafesMutesAreNeverUndoneByAPress() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var restored = 0;
        var oldRestore = PanicWatchdog.RestoreSound;
        PanicWatchdog.RestoreSound = _ => Interlocked.Increment(ref restored);
        var press = 0;
        try
        {
            await RunRealTeardownAsync(
                before: () => press = PanicWatchdog.QueuePressForTest(),
                run: () => PanicWatchdog.RunFallback("row C52 test"),
                whileArmed: () => PanicWatchdog.RunAsPressForTest(press, () => PanicWatchdog.SettlePress(false)));
        }
        finally { PanicWatchdog.RestoreSound = oldRestore; }
        Assert.Equal(0, Volatile.Read(ref restored));
    });

    /// <summary>Row C35: the fallback's mutes against the press's own handler. (a) muted, then the press stops
    /// nothing: the levels are put back; (c) the press settled with nothing stopped before the fallback: the mute is
    /// skipped; (d) the press settles while the mute is landing: the levels are put back AFTER the mute. (A press
    /// that stops everything puts nothing back; a case for it would pass without the fix, so it is not here.)</summary>
    [Theory]
    [InlineData('a')]
    [InlineData('c')]
    [InlineData('d')]
    public void TheFallbacksMuteNeverOutlivesAPressThatStoppedNothing(char path)
    {
        var log = new System.Collections.Generic.List<string>();
        var (oldRestore, oldPost) = (PanicWatchdog.RestoreSound, PanicWatchdog.PostRecovery);
        PanicWatchdog.ResetPressStateForTest();
        PanicWatchdog.RestoreSound = _ => log.Add("restore");
        PanicWatchdog.PostRecovery = a => a();
        try
        {
            PanicWatchdog.QueuePressForTest();
            void Settle(bool stoppedAll) => PanicWatchdog.RunAsQueuedPressForTest(() => PanicWatchdog.SettlePress(stoppedAll));
            switch (path)
            {
                case 'a': PanicWatchdog.MuteForTest(() => log.Add("mute")); Settle(false); break;
                case 'c': Settle(false); PanicWatchdog.MuteForTest(() => log.Add("mute")); break;
                case 'd': PanicWatchdog.MuteForTest(() => { Settle(false); log.Add("mute"); }); break;
            }
            switch (path)
            {
                case 'a': Assert.Equal(new[] { "mute", "restore" }, log); break;
                case 'c': Assert.Empty(log); break;
                case 'd': Assert.Equal("restore", log[^1]); Assert.Contains("mute", log); break;
            }
        }
        finally
        {
            (PanicWatchdog.RestoreSound, PanicWatchdog.PostRecovery) = (oldRestore, oldPost);
            PanicWatchdog.ResetPressStateForTest();
        }
    }

    /// <summary>Row C49: the seams of the fallback's mutes, with every restore logged by its sound.</summary>
    private static void WithPressState(Action<System.Collections.Generic.List<string>> body)
    {
        var log = new System.Collections.Generic.List<string>();
        var (oldRestore, oldPost) = (PanicWatchdog.RestoreSound, PanicWatchdog.PostRecovery);
        PanicWatchdog.ResetPressStateForTest();
        PanicWatchdog.RestoreSound = sound => { lock (log) log.Add("restore " + sound); };
        PanicWatchdog.PostRecovery = a => a();
        try { body(log); }
        finally
        {
            (PanicWatchdog.RestoreSound, PanicWatchdog.PostRecovery) = (oldRestore, oldPost);
            PanicWatchdog.ResetPressStateForTest();
        }
    }

    /// <summary>Row C49 (1): press N settled WITH a stop, and then N's fallback mute landed. A later press that stops
    /// nothing never puts that mute back: when N's own radio stop failed, the mute is the only silence left.</summary>
    [Fact]
    public void AMuteAfterAPressThatStoppedEverything_IsNotUndoneByTheNextPress() => WithPressState(log =>
    {
        var n = PanicWatchdog.QueuePressForTest();
        PanicWatchdog.RunAsPressForTest(n, () => PanicWatchdog.SettlePress(true));
        PanicWatchdog.MuteForTest(() => log.Add("mute"), n, PanicWatchdog.PanicSound.Radio);
        var next = PanicWatchdog.QueuePressForTest();
        PanicWatchdog.RunAsPressForTest(next, () => PanicWatchdog.SettlePress(false));
        Assert.Equal(new[] { "mute" }, log);
    });

    /// <summary>Row C49 (2): N's mute landed, then N+1 was queued before N's handler ran. N settles with a stop and
    /// N+1 with nothing stopped: N+1 never undoes N's mute.</summary>
    [Fact]
    public void ANewerPressThatStopsNothing_NeverUndoesAnOlderPressesMute() => WithPressState(log =>
    {
        var n = PanicWatchdog.QueuePressForTest();
        PanicWatchdog.MuteForTest(() => log.Add("mute"), n, PanicWatchdog.PanicSound.Video);
        var next = PanicWatchdog.QueuePressForTest();
        PanicWatchdog.RunAsPressForTest(n, () => PanicWatchdog.SettlePress(true));
        PanicWatchdog.RunAsPressForTest(next, () => PanicWatchdog.SettlePress(false));
        Assert.Equal(new[] { "mute" }, log);
    });

    /// <summary>Row C49 (3), row C50: N's radio mute is still inside the player (held on a gate) when N settles with
    /// nothing stopped. The radio is put back only after the mute returned, and exactly once.</summary>
    [Fact]
    public void ARestoreWaitsForItsOwnMuteToReturn() => WithPressState(log =>
    {
        using var entered = new ManualResetEventSlim();
        using var gate = new ManualResetEventSlim();
        var n = PanicWatchdog.QueuePressForTest();
        var muter = new Thread(() => PanicWatchdog.MuteForTest(() => { entered.Set(); gate.Wait(TimeSpan.FromSeconds(20)); lock (log) log.Add("mute"); },
            n, PanicWatchdog.PanicSound.Radio)) { IsBackground = true };
        muter.Start();
        Assert.True(entered.Wait(TimeSpan.FromSeconds(10)), "the mute never started");
        PanicWatchdog.RunAsPressForTest(n, () => PanicWatchdog.SettlePress(false));
        lock (log) Assert.Empty(log);
        gate.Set();
        Assert.True(muter.Join(TimeSpan.FromSeconds(10)), "the mute never returned");
        Assert.Equal(new[] { "mute", "restore Radio" }, log);
    });

    /// <summary>Row C50: N's radio mute landed, and N+1's radio mute is still inside the player when N settles with
    /// nothing stopped: N puts nothing back, and N+1's landed mute is left to N+1.</summary>
    [Fact]
    public void ARestoreNeverRunsBesideAnotherPressesMuteOfTheSameSound() => WithPressState(log =>
    {
        using var entered = new ManualResetEventSlim();
        using var gate = new ManualResetEventSlim();
        var n = PanicWatchdog.QueuePressForTest();
        PanicWatchdog.MuteForTest(() => log.Add("mute"), n, PanicWatchdog.PanicSound.Radio);
        var next = PanicWatchdog.QueuePressForTest();
        var muter = new Thread(() => PanicWatchdog.MuteForTest(() => { entered.Set(); gate.Wait(TimeSpan.FromSeconds(20)); lock (log) log.Add("mute"); },
            next, PanicWatchdog.PanicSound.Radio)) { IsBackground = true };
        muter.Start();
        Assert.True(entered.Wait(TimeSpan.FromSeconds(10)), "the second mute never started");
        PanicWatchdog.RunAsPressForTest(n, () => PanicWatchdog.SettlePress(false));
        gate.Set();
        Assert.True(muter.Join(TimeSpan.FromSeconds(10)), "the second mute never returned");
        Assert.Equal(new[] { "mute", "mute" }, log);
        PanicWatchdog.RunAsPressForTest(next, () => PanicWatchdog.SettlePress(false));
        Assert.Equal(new[] { "mute", "mute", "restore Radio" }, log);
    });

    /// <summary>Row C49 (4): a teardown that answers to no press (here the real teardown run directly, as the Lockdown
    /// fail-safe's own run is) mutes, and no later press that stops nothing undoes it.</summary>
    [Fact]
    public Task AMuteWithNoPress_IsNeverUndone() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var restored = 0;
        var oldRestore = PanicWatchdog.RestoreSound;
        PanicWatchdog.RestoreSound = _ => Interlocked.Increment(ref restored);
        try
        {
            await RunRealTeardownAsync(() =>
            {
                var press = PanicWatchdog.QueuePressForTest();
                PanicWatchdog.RunAsPressForTest(press, () => PanicWatchdog.SettlePress(false));
            });
        }
        finally { PanicWatchdog.RestoreSound = oldRestore; }
        Assert.Equal(0, Volatile.Read(ref restored));
    });

    [Fact]
    public async Task WatchdogLeavesAThrownHandlerAlone()
    {
        // WPF's watchdog only observes a fault, and the fallback is for a UI thread that never answered.
        var old = PanicWatchdog.Teardown;
        var fired = 0;
        PanicWatchdog.Teardown = () => Interlocked.Increment(ref fired);
        try
        {
            await PanicWatchdog.Arm(Task.FromException(new InvalidOperationException("test")), TimeSpan.FromSeconds(30));
            Assert.Equal(0, fired);
        }
        finally { PanicWatchdog.Teardown = old; }
    }

    [Fact]
    public async Task WatchdogTearsDownOnlyWhenTheHandlerNeverRuns()
    {
        var old = PanicWatchdog.Teardown;
        var fired = 0;
        PanicWatchdog.Teardown = () => Interlocked.Increment(ref fired);
        try
        {
            await PanicWatchdog.Arm(Task.CompletedTask, TimeSpan.FromMilliseconds(50));
            Assert.Equal(0, fired);

            var never = new TaskCompletionSource().Task;   // a wedged UI thread
            await PanicWatchdog.Arm(never, TimeSpan.FromMilliseconds(50));
            Assert.Equal(1, fired);
        }
        finally { PanicWatchdog.Teardown = old; }
    }

    [Fact]
    public async Task AHandlerThatThrowsAfterTheFallbackIsStillLogged()
    {
        var old = PanicWatchdog.Teardown;
        PanicWatchdog.Teardown = () => { };
        var previous = Serilog.Log.Logger;
        var logged = new TaskCompletionSource();
        Serilog.Log.Logger = new Serilog.LoggerConfiguration().WriteTo.Sink(new FaultSink(logged)).CreateLogger();
        try
        {
            var handler = new TaskCompletionSource();
            await PanicWatchdog.Arm(handler.Task, TimeSpan.FromMilliseconds(50));
            handler.SetException(new InvalidOperationException("late"));
            Assert.Same(logged.Task, await Task.WhenAny(logged.Task, Task.Delay(TimeSpan.FromSeconds(5))));
        }
        finally
        {
            Serilog.Log.Logger = previous;
            PanicWatchdog.Teardown = old;
        }
    }

    private sealed class FaultSink(TaskCompletionSource logged) : Serilog.Core.ILogEventSink
    {
        public void Emit(Serilog.Events.LogEvent entry)
        {
            if (entry.Exception?.ToString().Contains("late") == true) logged.TrySetResult();
        }
    }

    [Fact]
    public async Task WatchdogStaysOutOfAShutdown()
    {
        var old = PanicWatchdog.Teardown;
        var fired = 0;
        PanicWatchdog.Teardown = () => Interlocked.Increment(ref fired);
        PanicWatchdog.ShutdownStartedForTest = true;   // WPF HasShutdownStarted (MainWindow.xaml.cs:1073)
        try
        {
            await PanicWatchdog.Arm(new TaskCompletionSource().Task, TimeSpan.FromMilliseconds(50));
            Assert.Equal(0, fired);
        }
        finally { PanicWatchdog.ShutdownStartedForTest = false; PanicWatchdog.Teardown = old; }
    }

    [Fact]
    public void EscapeInAMarkedSurfaceIsTakenOnceThenPanics()
    {
        EscapeClaim.Taken();
        EscapeClaim.SetKeyboardInSurfaceForTest(true);
        try
        {
            // Esc is the panic key, CCP in front, the drawer has the keyboard: the drawer's.
            Assert.True(EscapeClaim.TakenBySurface(true, "Escape", lockCardOpen: false, T0, ccpInFront: true));
            // A second Esc while the first is still on its way panics (never two in a row).
            Assert.False(EscapeClaim.TakenBySurface(true, "Escape", false, T0.AddMilliseconds(300), true));
            EscapeClaim.Taken();
            // Never with a lock card up, another app in front, or a panic key that is not Escape.
            Assert.False(EscapeClaim.TakenBySurface(true, "Escape", lockCardOpen: true, T0, ccpInFront: true));
            Assert.False(EscapeClaim.TakenBySurface(true, "Escape", false, T0, ccpInFront: false));
            Assert.False(EscapeClaim.TakenBySurface(true, "F24", false, T0, ccpInFront: true));
            EscapeClaim.SetKeyboardInSurfaceForTest(false);
            Assert.False(EscapeClaim.TakenBySurface(true, "Escape", false, T0, ccpInFront: true));
        }
        finally { EscapeClaim.SetKeyboardInSurfaceForTest(false); EscapeClaim.Taken(); }
    }

    [Fact]
    public Task MarkedSurfaceIsFoundFromAChildAndByType() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var box = new TextBox();
        var surface = new Border { Child = new StackPanel { Children = { box } } };
        Assert.False(EscapeClaim.InASurface(box));
        EscapeClaim.Mark(surface);
        Assert.True(EscapeClaim.InASurface(box));

        var typed = new TextBox();
        var holder = new MarkedByType { Child = typed };
        Assert.False(EscapeClaim.InASurface(typed));
        EscapeClaim.MarkType(typeof(MarkedByType));
        Assert.True(EscapeClaim.InASurface(typed));
        _ = holder;
        return Task.CompletedTask;
    });

    private sealed class MarkedByType : Decorator { }

    [Fact]
    public void PauseKeyIsOnePressAndNeverShadowsThePanicKey()
    {
        var oldProvider = CoreSettings.ServiceProvider;
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        try
        {
            var s = CoreSettings.Current;
            s.PanicKeyEnabled = true;
            s.PanicKey = "Escape";
            s.PauseKey = "F9";
            Win32Input.ResetPauseKeyForTest();
            Assert.True(Win32Input.OnPauseKeyDown(0x78));    // F9
            Assert.False(Win32Input.OnPauseKeyDown(0x78));   // held: one press
            Win32Input.ResetPauseKeyForTest();
            Assert.False(Win32Input.OnPauseKeyDown(0x41));   // another key

            s.PauseKey = "Escape";   // the panic key wins a shared binding
            Win32Input.ResetPauseKeyForTest();
            Assert.False(Win32Input.OnPauseKeyDown(VirtualKeys.Escape));

            s.PauseKey = "";   // unbound by default: nothing
            Win32Input.ResetPauseKeyForTest();
            Assert.False(Win32Input.OnPauseKeyDown(VirtualKeys.Escape));
        }
        finally { CoreSettings.ServiceProvider = oldProvider; Win32Input.ResetPauseKeyForTest(); }
    }

    [Fact]
    public void PauseKeyOnThePanicKeyIsTheLeashsWayOutWhilePanicIsOff()
    {
        // WPF MainWindow.xaml.cs:999: panic off, leashed, the press is LeashPanicKeyWhilePanicOff's and
        // the pause branch never runs. Not leashed, the same key is a plain pause key.
        var oldProvider = CoreSettings.ServiceProvider;
        var oldLeashed = X11PanicKey.Leashed;
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        try
        {
            var s = CoreSettings.Current;
            s.PanicKeyEnabled = false;
            s.PanicKey = "F9";
            s.PauseKey = "F9";
            X11PanicKey.Leashed = () => true;
            Win32Input.ResetPauseKeyForTest();
            Assert.False(Win32Input.OnPauseKeyDown(0x78));

            X11PanicKey.Leashed = () => false;
            Win32Input.ResetPauseKeyForTest();
            Assert.True(Win32Input.OnPauseKeyDown(0x78));
        }
        finally
        {
            CoreSettings.ServiceProvider = oldProvider;
            X11PanicKey.Leashed = oldLeashed;
            Win32Input.ResetPauseKeyForTest();
        }
    }
}
