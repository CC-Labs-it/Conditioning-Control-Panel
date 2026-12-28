using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Audio;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>The bubble-count game headless with a real clip on the shared LibVLC: the Test trigger
/// opens the game after the lead-in and frames reach the window; the clip's end opens the answer
/// window and a correct answer completes the game with XP; strict falls open to the panic key with
/// no global listener and swallows it with one; engine Stop (panic) closes it. The clip is committed
/// (Assets/voice-video-30s.mp4); only a missing libvlc skips, and never on Linux CI.</summary>
public sealed class BubbleCountGameTests
{
    [Fact]
    public Task PlaybackWaitsForLoadedLayout() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null) global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
            .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var clip = Path.GetTempFileName();
        var w = new BubbleCountWindow(clip, BubbleCountScheduler.Difficulty.Medium, false, _ => { });
        try
        {
            w.Opened += (_, _) => { Assert.True(w.IsVisible); Assert.Null(BubbleCountWindow.Sink); };
            w.Show(); Assert.True(w.IsVisible); Assert.Null(BubbleCountWindow.Sink);
        }
        finally { BubbleCountWindow.ForceCloseAll(); File.Delete(clip); }
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(false, Key.Escape)]
    [InlineData(false, Key.F12)]
    [InlineData(true, Key.Escape)]
    [InlineData(true, Key.F12)]
    public Task StrictKeysOnlyFallOpenOutsideLockdown(bool answerScreen, Key key) =>
        AvaloniaTestDispatcher.RunAsync(() =>
        {
            if (Application.Current is null)
                global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();

            var settings = CoreSettings.Current;
            var saved = (settings.PanicKeyEnabled, settings.PanicKey, settings.LockdownDisablePanicKey);
            var (previousLockdown, previousListener) = (LockdownService.Current, BubbleCountWindow.PanicListenerLive);
            using var lockdown = new LockdownService();
            var clip = Path.GetTempFileName();
            try
            {
                (settings.PanicKeyEnabled, settings.PanicKey, settings.LockdownDisablePanicKey) = (true, "F12", false);
                BubbleCountWindow.PanicListenerLive = () => false;
                LockdownService.Current = lockdown;

                Window window = answerScreen
                    ? new BubbleCountResultWindow(42, true, _ => { })
                    : new BubbleCountWindow(clip, BubbleCountScheduler.Difficulty.Medium, true, _ => { });
                window.Show();
                Assert.True(window.IsVisible);
                var target = answerScreen ? (InputElement)window.FindControl<TextBox>("TxtAnswer")! : window;
                void Press()
                {
                    var e = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key };
                    target.RaiseEvent(e);
                    Assert.True(e.Handled);
                }

                lockdown.Activate(TimeSpan.FromMinutes(10));
                Press();
                Assert.True(window.IsVisible, "Active Lockdown keeps the strict window open");

                lockdown.Deactivate();
                Press();
                Assert.False(window.IsVisible, "Without Lockdown the key force-stops the strict game");
            }
            finally
            {
                lockdown.Deactivate();
                LockdownService.Current = previousLockdown;
                BubbleCountWindow.PanicListenerLive = previousListener;
                (settings.PanicKeyEnabled, settings.PanicKey, settings.LockdownDisablePanicKey) = saved;
                BubbleCountResultWindow.ForceCloseAll();
                BubbleCountWindow.ForceCloseAll();
                File.Delete(clip);
            }
            return Task.CompletedTask;
        });

    /// <summary>During Lockdown Escape no longer ends a round that is not strict, on the clip or on the answer card
    /// (owner, 2026-12-28). A panic key Lockdown left on still does, also when that key is Escape.</summary>
    /// <summary>A round that opens during Lockdown does not offer the Escape it would swallow.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task TheEscapeHintIsGoneDuringLockdown(bool answerScreen) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var previousLockdown = LockdownService.Current;
        using var lockdown = new LockdownService();
        var clip = Path.GetTempFileName();
        try
        {
            LockdownService.Current = lockdown;
            lockdown.Activate(TimeSpan.FromMinutes(10));
            Window window = answerScreen
                ? new BubbleCountResultWindow(42, false, _ => { })
                : new BubbleCountWindow(clip, BubbleCountScheduler.Difficulty.Medium, false, _ => { });
            window.Show();
            Assert.False(window.FindControl<Control>("TxtEscHint")!.IsVisible);
        }
        finally
        {
            lockdown.Deactivate();
            LockdownService.Current = previousLockdown;
            BubbleCountResultWindow.ForceCloseAll();
            BubbleCountWindow.ForceCloseAll();
            File.Delete(clip);
        }
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(false, "F12", true, true)]
    [InlineData(true, "F12", true, true)]
    [InlineData(false, "Escape", true, true)]
    [InlineData(true, "Escape", true, true)]
    [InlineData(false, "Escape", false, false)]
    [InlineData(true, "Escape", false, false)]
    public Task EscapeDoesNotEndARoundDuringLockdown(bool answerScreen, string panicKey, bool lockdownStopsPanic, bool staysOpen) =>
        AvaloniaTestDispatcher.RunAsync(() =>
        {
            if (Application.Current is null)
                global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            var settings = CoreSettings.Current;
            var saved = (settings.PanicKeyEnabled, settings.PanicKey, settings.LockdownDisablePanicKey);
            var previousLockdown = LockdownService.Current;
            using var lockdown = new LockdownService();
            var clip = Path.GetTempFileName();
            try
            {
                (settings.PanicKeyEnabled, settings.PanicKey, settings.LockdownDisablePanicKey) = (true, panicKey, lockdownStopsPanic);
                LockdownService.Current = lockdown;
                Window window = answerScreen
                    ? new BubbleCountResultWindow(42, false, _ => { })
                    : new BubbleCountWindow(clip, BubbleCountScheduler.Difficulty.Medium, false, _ => { });
                window.Show();
                lockdown.Activate(TimeSpan.FromMinutes(10));
                void Press()
                {
                    var e = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape };
                    (answerScreen ? (InputElement)window.FindControl<TextBox>("TxtAnswer")! : window).RaiseEvent(e);
                    Assert.True(e.Handled);
                }
                var hint = window.FindControl<Control>("TxtEscHint")!;
                Assert.False(hint.IsVisible); // the Lockdown began with the round on screen
                Press();
                Assert.Equal(staysOpen, window.IsVisible);
                if (!staysOpen) return Task.CompletedTask;
                lockdown.Deactivate();
                Assert.True(hint.IsVisible);
                Press();
                Assert.False(window.IsVisible);
            }
            finally
            {
                lockdown.Deactivate();
                LockdownService.Current = previousLockdown;
                (settings.PanicKeyEnabled, settings.PanicKey, settings.LockdownDisablePanicKey) = saved;
                BubbleCountResultWindow.ForceCloseAll();
                BubbleCountWindow.ForceCloseAll();
                File.Delete(clip);
            }
            return Task.CompletedTask;
        });

    [Fact]
    public async Task PlaysAnswersAndHonoursStrictAndPanic()
    {
        var dir = Directory.CreateTempSubdirectory("ccp-bcount-").FullName;
        var clip = Path.Combine(dir, "clip.mp4");
        try
        {
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Assets", "voice-video-30s.mp4"), clip);
            try { _ = new LibVlcAudio("--aout=dummy"); }
            catch (Exception e)
            {
                // core-linux installs libvlc (build.yml), so a missing one there is a broken job, not a skip.
                if (OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("CI") == "true") throw;
                Assert.Skip("libvlc not installed (apt install libvlc-dev vlc-plugin-base): " + e.Message);
            }

            var s = CoreSettings.Current;
            var saved = (s.PanicKeyEnabled, s.PanicKey, s.BubbleCountStrictLock, s.DualMonitorEnabled);
            (s.PanicKeyEnabled, s.PanicKey, s.DualMonitorEnabled) = (true, "F12", false);
            double xp = 0;
            var prevXp = CoreProgression.AddXPProvider;
            CoreProgression.AddXPProvider = (a, _) => xp += a;
            // Start from a stale cached duration to keep proving that the real length replaces it.
            var lengths = typeof(MandatoryVideoOverlay).GetField("_lengths", BindingFlags.Static | BindingFlags.NonPublic)!;
            var previousLengths = lengths.GetValue(null);
            var cache = new VideoMetadataCache(null!);
            cache.StoreDuration(clip, 2);
            Assert.Equal(2, cache.TryGetDuration(clip));
            (typeof(VideoMetadataCache).GetField("_saveTimer", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(cache) as Timer)?.Dispose(); // test cache must not write after profile restoration
            lengths.SetValue(null, cache);
            var host = BubbleCountHost.Instance;
            var b = new BubbleCountScheduler(host, library: () => new[] { clip });
            var real = host.Scheduler;
            var prevEngine = CoreEngine.BubbleCount;
            var listener = BubbleCountWindow.PanicListenerLive;
            var prevSession = CoreSession.IsSessionRunningProvider;
            host.Scheduler = b;
            CoreEngine.BubbleCount = b;
            try
            {
                await AvaloniaTestDispatcher.RunAsync(async () =>
                {
                    if (Application.Current is null)
                        global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                            .UseSkia()
                            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                            .SetupWithoutStarting();

                    async Task<BubbleCountWindow> Open(bool strict)
                    {
                        s.BubbleCountStrictLock = strict;
                        var ready = new TaskCompletionSource<BubbleCountWindow>();
                        using var opened = Window.WindowOpenedEvent.AddClassHandler<BubbleCountWindow>((w, _) =>
                        {
                            // WindowOpened precedes Show/Opened. The game's own Opened handler defers the
                            // decoder to Loaded (StartWhenLoaded, as WPF OnLoaded), so observe presented
                            // frames from a Loaded handler subscribed after it.
                            w.Opened += (_, _) => w.Loaded += (_, _) =>
                            {
                                var sink = BubbleCountWindow.Sink!;
                                void Presented()
                                {
                                    if (sink.FrameCount < 3) return;
                                    sink.FramePresented -= Presented;
                                    try
                                    {
                                        // Hold real playback while checking strict/panic input. The longer clip gives
                                        // busy CI runners time to present frames before the result screen.
                                        BubbleCountWindow.Player!.SetPause(true);
                                        Assert.Same(w, Assert.Single(BubbleCountWindow.OpenWindows));
                                        Assert.True(sink.FrameCount >= 3, "frames decoded");
                                        Assert.Same(sink.Bitmap, w.VideoImage.Source);
                                        Assert.True(w.Topmost && w.IsVisible);
                                        ready.TrySetResult(w);
                                    }
                                    catch (Exception error) { ready.TrySetException(error); }
                                }
                                sink.FramePresented += Presented;
                            };
                        });
                        b.Trigger(forceTest: true);
                        Assert.True(b.IsBusy);
                        Assert.Empty(BubbleCountWindow.OpenWindows); // the 800 ms lead-in
                        return await ready.Task.WaitAsync(TimeSpan.FromSeconds(20));
                    }

                    // Non-strict: seek near the end, then the real end opens the answer window.
                    // A session with the engine stopped (paused) is running, not engine-off (WPF EngineOffAudioLog.cs:29).
                    Assert.False(CoreEngine.IsRunning);
                    CoreSession.IsSessionRunningProvider = () => true;
                    await Open(strict: false);
                    var noted = RecentSounds.Shared.Snapshot().Last(e => e.Player == "bubblecount-video");
                    Assert.Equal(("clip.mp4", true), (noted.File, noted.EngineRunning));
                    CoreSession.IsSessionRunningProvider = prevSession;
                    BubbleCountWindow.Player!.Time = 29_000;
                    BubbleCountWindow.Player.SetPause(false); // the real EndReached opens the answer window
                    for (var i = 0; i < 400 && BubbleCountResultWindow.OpenWindows.Count == 0; i++) await Task.Delay(50);
                    var r = Assert.Single(BubbleCountResultWindow.OpenWindows);
                    Assert.All(BubbleCountWindow.OpenWindows, w => Assert.False(w.IsVisible));
                    Assert.Equal(30, BubbleCountWindow.LastVideoDurationSeconds, 0);  // LengthChanged replaced the stale 2 s cache
                    r.FindControl<TextBox>("TxtAnswer")!.Text = r.CorrectAnswer.ToString();
                    r.FindControl<TextBox>("TxtAnswer")!.Focus();
                    r.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "");
                    Assert.Equal(125, xp);                                // 250 scaled by a 30 s clip
                    for (var i = 0; i < 60 && b.IsBusy; i++) await Task.Delay(50);
                    Assert.False(b.IsBusy);
                    Assert.Equal(125 + 50, xp);                           // + the service's 100, scaled
                    Assert.Empty(BubbleCountWindow.OpenWindows);

                    // Strict with a live listener: the panic key and Esc are swallowed; engine stop closes it.
                    BubbleCountWindow.PanicListenerLive = () => true;
                    var w = await Open(strict: true);
                    noted = RecentSounds.Shared.Snapshot().Last(e => e.Player == "bubblecount-video");
                    Assert.Equal(("clip.mp4", false), (noted.File, noted.EngineRunning));   // no engine, no session
                    w.KeyPress(Key.F12, RawInputModifiers.None, PhysicalKey.F12, "");
                    w.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, "");
                    Assert.True(b.IsBusy && w.IsVisible, "strict game survives the panic key and Esc");
                    CoreEngine.Stop();
                    Assert.False(b.IsBusy);
                    Assert.Empty(BubbleCountWindow.OpenWindows);
                    Assert.Null(BubbleCountWindow.Sink);

                    // Strict with NO live listener (#875): the panic key must escape, not trap.
                    BubbleCountWindow.PanicListenerLive = () => false;
                    w = await Open(strict: true);
                    w.KeyPress(Key.F12, RawInputModifiers.None, PhysicalKey.F12, "");
                    Assert.False(b.IsBusy, "no listener: the panic key force-stops a strict game");
                    Assert.Empty(BubbleCountWindow.OpenWindows);
                    Assert.Empty(host.Messages);                          // a stop, not a WRONG! retry
                });
            }
            finally
            {
                b.ForceCleanup();
                lengths.SetValue(null, previousLengths);
                host.Scheduler = real;
                CoreEngine.BubbleCount = prevEngine;
                BubbleCountWindow.PanicListenerLive = listener;
                CoreSession.IsSessionRunningProvider = prevSession;
                CoreProgression.AddXPProvider = prevXp;
                (s.PanicKeyEnabled, s.PanicKey, s.BubbleCountStrictLock, s.DualMonitorEnabled) = saved;
            }
        }
        finally { Directory.Delete(dir, true); }
    }
}
