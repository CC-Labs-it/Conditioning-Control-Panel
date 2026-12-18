using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Webcam;
using Xunit;
using AvApp = ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;

/// <summary>WPF MainWindow.LabTab.cs:156-283 + Services/Safety/BlinkStopGate: six blinks inside 3.5 s
/// stop every panic surface except the camera (and the hosts WPF's recal stop never closed), only when
/// opted in and never where the panic key could not stop either. And :477: the camera pill stops it.</summary>
public sealed class BlinkStopTests
{
    [Theory]
    [InlineData(false, false, false, true)]
    [InlineData(true, false, false, false)]
    [InlineData(false, true, false, false)]
    [InlineData(false, false, true, false)]
    public async Task Recalibration_only_returns_a_camera_it_started(bool running, bool focus, bool yes, bool expectStop)
    {
        bool stopped = false, calibrated = false;
        await MainShellWindow.OfferBlinkCalibration(() => running, () => Task.FromResult(running = true),
            () => { stopped = true; return Task.CompletedTask; }, () => focus, () => Task.FromResult(yes),
            () => { calibrated = true; return Task.CompletedTask; });
        Assert.Equal(yes, calibrated);
        Assert.Equal(expectStop, stopped);
    }

    [Fact]
    public async Task Recalibration_question_failure_releases_the_camera()
    {
        bool running = false, stopped = false;
        await Assert.ThrowsAsync<InvalidOperationException>(() => MainShellWindow.OfferBlinkCalibration(
            () => running, () => Task.FromResult(running = true), () => { stopped = true; return Task.CompletedTask; },
            () => false, () => throw new InvalidOperationException(), () => Task.CompletedTask));
        Assert.True(stopped);
    }

    private static void Setup()
    {
        if (Application.Current is null)
            AppBuilder.Configure<AvApp>()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
    }

    private static Task WithShell(Func<MainShellWindow, List<string>, Task> body) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Setup();
        var s = CoreSettings.Current;
        var old = (s.BlinkRecalibrateShortcutEnabled, s.PanicKeyEnabled, s.StrictLockEnabled);
        var prev = PanicSurfaces.All;
        var stopped = new List<string>();
        PanicSurfaces.All = prev.Select(x => new PanicSurfaces.Surface(x.Id, _ => stopped.Add(x.Id))).ToArray();
        (s.BlinkRecalibrateShortcutEnabled, s.PanicKeyEnabled, s.StrictLockEnabled) = (true, true, false);
        var shell = new MainShellWindow();
        var offered = 0;
        shell.BlinkRecalOfferForTests = () => { offered++; return Task.CompletedTask; };
        try
        {
            shell.Show();
            Dispatcher.UIThread.RunJobs();
            await body(shell, stopped);
        }
        finally
        {
            shell.Close();
            PanicSurfaces.All = prev;
            (s.BlinkRecalibrateShortcutEnabled, s.PanicKeyEnabled, s.StrictLockEnabled) = old;
        }
    });

    [Fact]
    public Task SixTrackerBlinksStopEverythingButTheCamera() => WithShell((shell, stopped) =>
    {
        for (var i = 0; i < 5; i++) WebcamTracker.Instance.RaiseBlinkForTest();
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(stopped);
        WebcamTracker.Instance.RaiseBlinkForTest();
        Dispatcher.UIThread.RunJobs();
        // Exactly WPF StopAllForRecalibration's set, leash first then registry order: the engine stop PAUSES the session
        // (StopEngine -> Sessions.Pause), lock cards close (App.xaml.cs:1778), the tube is silenced.
        // Plus keyword-triggers (hard rule 6, restack fixkwstop): the panic pass switches them off, so this stop does too.
        // dares-cards: the Dares cards close on the 6-blink stop, stricter than WPF StopAllForRecalibration (decisions 2026-11-28).
        // sparkle-flight: WPF LabTab.cs:230, the flight and its bells stop. goon-toys: WPF KillAllAudio (App.xaml.cs:1310) ends a Goon toy cue.
        Assert.Equal(new[] { "leash-task", "dares-cards", "dares", "lights-down", "winter", "sparkle-flight", "goon-toys", "blink-trainer", "mantra-chant", "audio-playlist", "radio", "companion-audio", "mantra", "keyword-triggers", "audio-sync", "haptics", "remote-haptics", "takeover", "wallpaper", "engine", "pink-rush", "tube-speech", "lock-cards", "audio-duck", "gaze-refine" }, stopped);
        // lights-down, wallpaper, audio-duck: WPF KillAllAudio (App.xaml.cs:1960, :2023-2024, :2032), which StopAllForRecalibration calls.
        // audio-sync, haptics, remote-haptics: the toys stop too (hard rule 6, row B23).
        // A recalibration stop, not a panic: today's program run is paused by the engine stop, never ended,
        // and the camera, mic and AI are left alone.
        foreach (var kept in new[] { "program-session", "camera", "voice-capture", "ai-followups", "intake", "chaos" })
            Assert.DoesNotContain(kept, stopped);
        return Task.CompletedTask;
    });

    /// <summary>Review Y5 (row B23, hard rule 6): every registry row whose only job is to stop a toy is in the
    /// six-blink list, so six blinks never leave a toy running that the panic key would stop. Row C6: the test
    /// walks the real panic registry, so a NEW row whose id names haptics, a toy or audio sync fails here until it
    /// is added to PanicSurfaces.ToyStopIds and the blink list; a stale entry in the list fails too.</summary>
    [Fact]
    public void Every_toy_row_of_the_panic_pass_is_in_the_blink_stop()
    {
        static bool NamesAToy(string id) =>
            id.Contains("haptic", StringComparison.OrdinalIgnoreCase) || id.Contains("toy", StringComparison.OrdinalIgnoreCase)
            || id.Contains("audio-sync", StringComparison.OrdinalIgnoreCase);
        var registry = PanicSurfaces.All.Select(x => x.Id).ToList();
        var toyRows = registry.Where(NamesAToy).ToList();
        // The walk itself still finds the four rows known today (a rename must not empty it unnoticed).
        Assert.Subset(toyRows.ToHashSet(), new HashSet<string> { "goon-toys", "audio-sync", "haptics", "remote-haptics" });
        foreach (var id in toyRows)
        {
            Assert.Contains(id, PanicSurfaces.ToyStopIds);
            Assert.Contains(id, MainShellWindow.BlinkStopIds);
        }
        foreach (var id in PanicSurfaces.ToyStopIds) Assert.Contains(id, registry);   // no stale entry
        // Row C16: the walk matches rows by name, so the exact list stands beside it (a toy row added to the list under
        // a name the walk does not match is still checked), and every id of the list is in the blink stop with no
        // condition attached.
        Assert.Equal(new[] { "goon-toys", "audio-sync", "haptics", "remote-haptics" }, PanicSurfaces.ToyStopIds);
        foreach (var id in PanicSurfaces.ToyStopIds) Assert.Contains(id, MainShellWindow.BlinkStopIds);
    }

    /// <summary>WPF LabTab.cs:287 InteractionQueue.ForceReset: the stop frees the interaction slot.</summary>
    [Fact]
    public Task BlinkStopResetsTheInteractionQueue() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var previous = PanicSurfaces.All;
        try
        {
            LockCardWindow.BeginWebVideoTakeover();
            Assert.True(LockCardWindow.WebVideoClaimed);
            PanicSurfaces.All = Array.Empty<PanicSurfaces.Surface>();
            MainShellWindow.StopAllForRecalibration(null);
            Assert.False(LockCardWindow.WebVideoClaimed);
        }
        finally
        {
            LockCardWindow.EndWebVideo();
            PanicSurfaces.All = previous;
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task BlinkStopStopsFocusGazeThroughThePanicSurface() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var gaze = GazeFocus.Instance;
        var previous = PanicSurfaces.All;
        var oldCanRun = gaze.CanRun;
        var oldMaster = gaze.MasterEnabled;
        try
        {
            gaze.Stop();
            gaze.CanRun = () => true;
            gaze.MasterEnabled = true;
            gaze.EvaluateDesiredState();
            Assert.True(gaze.IsActive);
            PanicSurfaces.All = previous.Where(x => x.Id == "gaze-refine").ToArray();
            MainShellWindow.StopAllForRecalibration(null);
            Assert.False(gaze.IsActive);
        }
        finally
        {
            gaze.Stop();
            gaze.CanRun = oldCanRun;
            gaze.MasterEnabled = oldMaster;
            PanicSurfaces.All = previous;
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task TheRunMustFitTheWindowAndTheToggle() => WithShell((shell, stopped) =>
    {
        var t0 = DateTime.UtcNow;
        // Six blinks spread over > 3.5 s: never six inside the window.
        for (var i = 0; i < 6; i++) Assert.False(shell.OnRapidBlink(t0.AddMilliseconds(i * 800)));
        Assert.Empty(stopped);
        // Toggle off: a fast run is just blinking.
        CoreSettings.Current.BlinkRecalibrateShortcutEnabled = false;
        var t1 = t0.AddSeconds(30);
        for (var i = 0; i < 6; i++) Assert.False(shell.OnRapidBlink(t1.AddMilliseconds(i * 500)));
        Assert.Empty(stopped);
        CoreSettings.Current.BlinkRecalibrateShortcutEnabled = true;
        var t2 = t0.AddSeconds(60);
        for (var i = 0; i < 5; i++) Assert.False(shell.OnRapidBlink(t2.AddMilliseconds(i * 500)));
        Assert.True(shell.OnRapidBlink(t2.AddMilliseconds(2500)));
        Assert.NotEmpty(stopped);
        return Task.CompletedTask;
    });

    /// <summary>Never more permissive than the panic key (WPF LabTab.cs:186): panic off, Strict Lock, Lockdown.</summary>
    [Fact]
    public Task TheGateRefusesWhereThePanicKeyCouldNot() => WithShell((shell, stopped) =>
    {
        var s = CoreSettings.Current;
        var t = DateTime.UtcNow;
        bool Run() { var fired = false; for (var i = 0; i < 6; i++) fired |= shell.OnRapidBlink(t = t.AddMilliseconds(500)); return fired; }

        s.PanicKeyEnabled = false;
        Assert.False(Run());
        s.PanicKeyEnabled = true;
        s.StrictLockEnabled = true;
        Assert.False(Run());
        s.StrictLockEnabled = false;
        var oldLd = LockdownService.Current;
        var oldArm = (s.LockdownForceStrictLock, s.LockdownDisablePanicKey);
        (s.LockdownForceStrictLock, s.LockdownDisablePanicKey) = (false, false);   // Lockdown alone, panic still on
        var ld = LockdownService.Current = new LockdownService();
        try
        {
            ld.Activate(TimeSpan.FromMinutes(30));
            Assert.True(s.PanicKeyEnabled && !s.StrictLockEnabled);
            Assert.False(Run());
        }
        finally
        {
            ld.Deactivate();
            ld.Dispose();
            LockdownService.Current = oldLd;
            (s.LockdownForceStrictLock, s.LockdownDisablePanicKey) = oldArm;
        }
        Assert.Empty(stopped);
        Assert.True(Run());
        return Task.CompletedTask;
    });

    [Fact]
    public Task CameraPillRemembersManualStop() => WithShell(async (shell, _) =>
    {
        var settings = CoreSettings.Current;
        var oldHeld = settings.CameraHeldOff;
        try
        {
            settings.CameraHeldOff = false;
            await shell.StopWebcamFromPillAsync();
            Assert.True(settings.CameraHeldOff);
        }
        finally
        {
            settings.CameraHeldOff = oldHeld;
            CoreSettings.Save();
        }
    });

    /// <summary>WPF MainWindow.LabTab.cs:483: the pill stops Focus Gaze at once, before the camera's
    /// teardown (up to 5 s on a wedged driver) can let a queued dwell or blink still pop.</summary>
    [Fact]
    public Task TheCameraPillStopsFocusGazeBeforeTheCamera() => WithShell(async (shell, _) =>
    {
        var gaze = GazeFocus.Instance;
        var oldCanRun = gaze.CanRun;
        var oldMaster = gaze.MasterEnabled;
        try
        {
            gaze.Stop();
            gaze.CanRun = () => true;
            gaze.MasterEnabled = true;
            Assert.True(gaze.IsActive);
            var stop = shell.StopWebcamFromPillAsync();
            Assert.False(gaze.IsActive);   // synchronous, before the awaited camera stop or any posted state
            await stop;
        }
        finally
        {
            gaze.CanRun = oldCanRun;
            gaze.MasterEnabled = oldMaster;
            gaze.Stop();
        }
    });

    /// <summary>WPF :134/:477: the pill lights while the camera runs; Enter on it (P17) stops the camera.</summary>
    [Fact]
    public Task TheCameraPillShowsAndStopsTheCamera() => WithShell(async (shell, _) =>
    {
        var s = CoreSettings.Current;
        var old = (s.WebcamConsentGiven, s.WebcamConsentVersion);
        var factory = WebcamTracker.SourceFactory;
        var tracker = WebcamTracker.Instance;
        try
        {
            (s.WebcamConsentGiven, s.WebcamConsentVersion) = (true, WebcamConsent.ConsentVersion);
            WebcamTracker.SourceFactory = () => new BlinkTrainerSessionTests.BlackFrames();
            var pill = shell.Named<Border>("WebcamActivePill")!;
            Assert.False(pill.IsVisible);
            Assert.True(await tracker.StartAsync(), tracker.LastError);
            Dispatcher.UIThread.RunJobs();
            Assert.True(pill.IsVisible);

            pill.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            Assert.True(SpinWait.SpinUntil(() => !tracker.IsRunning, 8000));
            for (var sw = System.Diagnostics.Stopwatch.StartNew(); pill.IsVisible && sw.ElapsedMilliseconds < 8000;)
                Dispatcher.UIThread.RunJobs();
            Assert.False(pill.IsVisible);
        }
        finally
        {
            tracker.Stop();
            WebcamTracker.SourceFactory = factory;
            (s.WebcamConsentGiven, s.WebcamConsentVersion) = old;
        }
    });
}
