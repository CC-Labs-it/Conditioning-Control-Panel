using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Localization;
using Xunit;
using IconKind = FluentIcons.Common.Symbol;
using LockdownService = ConditioningControlPanel.Services.LockdownService;

namespace CCP.Avalonia.Tests;

/// <summary>The mandatory-video overlay headless with a real clip on the shared LibVLC: Trigger
/// opens a topmost full-screen window after the pre-roll and frames arrive; strict vetoes a close
/// and the panic key; Esc dismisses a non-strict one and credits the watch; engine Stop (panic)
/// closes it. Skips where ffmpeg (to make the clip) or libvlc is missing.</summary>
public sealed class MandatoryVideoOverlayTests
{
    [Theory]
    [InlineData(true, 0.75)]
    [InlineData(false, 0.0)]
    public Task BrowserSurfaceControlsUseTheInjectedInvokerAndKeepMirrorsSilent(bool primary, double expected) =>
        AvaloniaTestDispatcher.RunAsync(() =>
        {
            var scripts = new System.Collections.Generic.List<string>();
            var surface = new BrowserVideoSurface(script => { scripts.Add(script); return Task.FromResult<string?>("true"); });
            surface.Start("http://localhost/clip.mp4", primary, 50);
            surface.View.OnNavigationCompleted(BrowserVideoSurface.Page);
            scripts.Clear();
            surface.Pause();
            surface.Resume();
            surface.Seek(-10);
            surface.Seek(2500);
            surface.SetVolume(75);
            Assert.Equal(expected, surface.Volume);
            Assert.Equal(new[] { "window.ccpVideo?.pause();", "window.ccpVideo?.resume();",
                "window.ccpVideo?.seek(0);", "window.ccpVideo?.seek(2500);",
                $"window.ccpVideo?.volume({System.Text.Json.JsonSerializer.Serialize(expected)});" }, scripts);
            surface.Dispose();
            var count = scripts.Count;
            surface.Resume();
            surface.Seek(1);
            surface.SetVolume(100);
            Assert.Equal(count, scripts.Count);
            return Task.CompletedTask;
        });

    [Fact]
    public Task BrowserSurfaceReportsOnlyTheFirstFailure() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var failures = new System.Collections.Generic.List<bool>();
        var messages = 0;
        var surface = new BrowserVideoSurface(_ => Task.FromResult<string?>("true"));
        surface.Start("http://localhost/clip.mp4", true, 50);
        surface.View.OnNavigationCompleted(BrowserVideoSurface.Page);
        surface.Failed += media => failures.Add(media);
        surface.Message += _ => messages++;
        var error = $"{{\"session\":\"{surface.SessionId}\",\"type\":\"error\",\"code\":4}}";
        surface.Receive(error);
        surface.Receive(error);
        Assert.Equal(new[] { true }, failures);
        Assert.Equal(1, messages);
        surface.Dispose();
        return Task.CompletedTask;
    });

    [Fact]
    public void NoVideosDialogBlamesTheLengthFilterWhenItEmptiedTheLibrary()
    {
        // WPF #1352 (854ac954a): files exist, the length filter kept none -> name the filter, not "add files".
        Assert.NotNull(MandatoryVideoOverlay.Instance.Scheduler.DurationOf);   // the real overlay filters by length
        var s = CoreSettings.Current;
        var (min, max) = (s.VideoMinDurationSeconds, s.VideoMaxDurationSeconds);
        try
        {
            (s.VideoMinDurationSeconds, s.VideoMaxDurationSeconds) = (52, 170);
            var v = new ConditioningControlPanel.Services.MandatoryVideoScheduler(MandatoryVideoOverlay.Instance,
                library: () => new[] { "/v/a.mp4", "/v/b.mp4" }) { DurationOf = _ => 20 };
            Assert.False(v.Trigger());
            Assert.Equal(Loc.GetF("video_length_filter_emptied", 2, "52s - 2m 50s"), MandatoryVideoOverlay.NoVideosMessage(v));

            var empty = new ConditioningControlPanel.Services.MandatoryVideoScheduler(MandatoryVideoOverlay.Instance,
                library: Array.Empty<string>) { DurationOf = _ => 20 };
            Assert.False(empty.Trigger());
            Assert.EndsWith(Loc.Get("video_add_files_hint"), MandatoryVideoOverlay.NoVideosMessage(empty));
        }
        finally { (s.VideoMinDurationSeconds, s.VideoMaxDurationSeconds) = (min, max); }
    }

    /// <summary>Trigger a clip and wait (real LibVLC decode, bounded) until its window shows frames.</summary>
    internal static async Task<Window> OpenClip(ConditioningControlPanel.Services.MandatoryVideoScheduler v, MandatoryVideoOverlay o, bool strict)
    {
        Assert.True(v.Trigger(strict));
        Assert.Empty(o.Windows);                          // the 1.3 s pre-roll
        // The test starts waiting before the pre-roll, while the WPF-aligned watchdog allows eight
        // seconds after Play for the first frame. Include both periods and a second for dispatch.
        var frameWait = (int)Math.Ceiling(ConditioningControlPanel.Services.MandatoryVideoScheduler.PreRoll.TotalSeconds
            + ConditioningControlPanel.Services.MandatoryVideoScheduler.NoFrameSeconds) + 1;
        await Until(() => o.Windows.Count > 0 && (o.Sink?.FrameCount ?? 0) >= 3 && o.FirstFrameMs >= 0, frameWait);
        Assert.Single(o.Windows);
        Assert.True(o.Sink!.FrameCount >= 3, $"frames decoded (count={o.Sink.FrameCount}, first={o.FirstFrameMs}ms)");
        Assert.True(o.FirstFrameMs >= 0, "first frame delivered to the window");
        var w = o.Windows[0];
        Assert.True(w.Topmost && w.WindowState == WindowState.FullScreen && w.IsVisible);
        Assert.Same(o.Sink.Bitmap, o.Surfaces[0].Video.Source);
        return w;
    }

    /// <summary>Real-time wait for LibVLC/dispatcher work, bounded (5 s by default).</summary>
    internal static async Task Until(Func<bool> done, int seconds = 5)
    {
        for (var i = 0; i < seconds * 20 && !done(); i++) await Task.Delay(50);
    }

    [Fact]
    public async Task OpensPlaysHonoursStrictAndClosesOnEscAndEngineStop()
    {
        var dir = Directory.CreateTempSubdirectory("ccp-mvideo-").FullName;
        var clip = Path.Combine(dir, "clip.mp4");
        try
        {
            try
            {
                using var ff = Process.Start(new ProcessStartInfo("ffmpeg",
                    $"-v error -f lavfi -i testsrc=d=10:s=320x180:r=25 -pix_fmt yuv420p \"{clip}\"") { UseShellExecute = false })!;
                ff.WaitForExit();
            }
            catch (Exception) { }
            if (!File.Exists(clip)) Assert.Skip("ffmpeg not available to generate a test clip");
            try { _ = new LibVlcAudio("--aout=dummy"); }
            catch (Exception e) { Assert.Skip("libvlc not available: " + e.Message); }

            double credited = 0;
            CoreProgression.TrackVideoWatchedProvider = s => credited += s;
            var s = CoreSettings.Current;
            var panic = (s.PanicKeyEnabled, s.PanicKey);
            var maxLen = s.VideoMaxDurationSeconds;
            var overrides = s.PanicOverridesAll;
            var engineVideo = CoreEngine.Video;
            (s.PanicKeyEnabled, s.PanicKey) = (true, "F12");
            var saved = (s.AudioDuckingEnabled, s.VideoBlurredBackgroundEnabled, s.AttentionChecksEnabled);
            (s.AudioDuckingEnabled, s.VideoBlurredBackgroundEnabled, s.AttentionChecksEnabled) = (true, true, false);
            int ducks = 0, unducks = 0;
            var (duck, unduck) = (CoreAudio.DuckProvider, CoreAudio.UnduckProvider);
            (CoreAudio.DuckProvider, CoreAudio.UnduckProvider) = (_ => ducks++, _ => unducks++);
            var xp = 0.0;
            CoreProgression.AddXPProvider = (x, _) => xp += x;
            var o = MandatoryVideoOverlay.Instance;
            var v = new ConditioningControlPanel.Services.MandatoryVideoScheduler(o, library: () => new[] { clip });
            CoreEngine.Video = v;
            var real = o.Scheduler;
            var listener = MandatoryVideoOverlay.PanicListenerLive;
            o.Scheduler = v;
            try
            {
                await AvaloniaTestDispatcher.RunAsync(async () =>
                {
                    if (Application.Current is null)
                        global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                            .UseSkia()
                            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                            .SetupWithoutStarting();

                    Task<Window> Open(bool strict) => OpenClip(v, o, strict);
                    Task Framed() => Until(() => o.FirstFrameMs >= 0);

                    // Strict with a live global panic listener: a close and the panic key are
                    // refused here (the global path stops it).
                    MandatoryVideoOverlay.PanicListenerLive = () => true;
                    var w = await Open(strict: true);
                    w.Close();
                    w.KeyPress(Key.F12, RawInputModifiers.None, PhysicalKey.F12, "");
                    Assert.True(v.IsPlaying && w.IsVisible, "strict window survives close + panic key");
                    v.Stop();                                           // engine stop / panic
                    Assert.Empty(o.Windows);
                    Assert.False(w.IsVisible);

                    // Strict with NO live listener (#875): the panic key must escape, not trap.
                    MandatoryVideoOverlay.PanicListenerLive = () => false;
                    w = await Open(strict: true);
                    w.KeyPress(Key.F12, RawInputModifiers.None, PhysicalKey.F12, "");
                    Assert.False(v.IsPlaying, "no listener: the panic key force-stops a strict video");
                    Assert.Empty(o.Windows);

                    // Non-strict: Esc dismisses and the watched seconds are credited.
                    credited = 0;
                    w = await Open(strict: false);
                    Assert.True((ducks, unducks) == (3, 2), $"one duck ref per open, released by each close ({ducks}/{unducks})");

                    // WPF blurred fill: the 16:9 clip leaves bars on the 4:3 headless window, so the fill shows a
                    // small, non-black copy of the frame under the scrim.
                    var sf = o.Surfaces[0];
                    Assert.True(sf.Fill.IsVisible && sf.Scrim.IsVisible, $"blur fill on a {w.Bounds} window");
                    var fill = (global::Avalonia.Media.Imaging.WriteableBitmap)sf.Fill.Source!;
                    Assert.Equal(MandatoryVideoOverlay.FillWidth, fill.PixelSize.Width);
                    using (var fb = fill.Lock())
                    {
                        var lit = 0;
                        for (var i = 0; i < fb.Size.Width * fb.Size.Height; i++)
                            if ((System.Runtime.InteropServices.Marshal.ReadInt32(fb.Address + i * 4) & 0xFFFFFF) != 0) lit++;
                        Assert.True(lit > fb.Size.Width, $"fill carries the picture ({lit} lit px)");
                    }

                    // Attention targets: a spawn puts one target per screen; clicking it scores once
                    // (+15 XP) and clears it; an unclicked one expires after AttentionLifespan.
                    o.Spawn(0);
                    Assert.Equal(1, o.LiveTargets);
                    var t = (Border)sf.Layer.Children[^1];
                    global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                    var at = new Point(Canvas.GetLeft(t) + t.Width / 2, Canvas.GetTop(t) + t.Height / 2);
                    w.MouseDown(at, MouseButton.Left);
                    w.MouseUp(at, MouseButton.Left);
                    Assert.Equal((1, 1, 0), (v.AttentionSpawned, v.AttentionHits, o.LiveTargets));
                    Assert.Equal(15, xp);
                    o.Spawn(0);
                    o.Step(s.AttentionLifespan + 0.01, 0);
                    Assert.Equal(0, o.LiveTargets);
                    Assert.Equal(1, v.AttentionHits);
                    // WPF gaze-click uses the same one-hit batch path. Blinks never click video,
                    // but still clear the dwell and start the 250 ms cooldown (GazeFocusService.cs:453,478).
                    var oldGaze = s.VideoGazeClickEnabled;
                    var gazeClock = new SteppedClock();
                    var gaze = new ConditioningControlPanel.Avalonia.Platform.GazeFocus { CanRun = () => true, DwellMs = 0, Clock = gazeClock };
                    try
                    {
                        s.VideoGazeClickEnabled = true;
                        o.Spawn(0);
                        global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                        var target = System.Linq.Enumerable.First(o.GazeTargets);
                        gaze.EvaluateDesiredState();
                        gaze.HandleGazeMove(target.GazeBounds.Center);
                        gaze.HandleBlink();
                        Assert.Equal(1, v.AttentionHits);
                        gaze.Tick();
                        Assert.Equal(1, v.AttentionHits); // blink cooldown holds the dwell click
                        gazeClock.Step(ConditioningControlPanel.Avalonia.Platform.GazeFocus.CooldownMs / 1000.0);
                        gaze.Tick();
                        Assert.Equal(2, v.AttentionHits);
                        Assert.Equal(0, o.LiveTargets);
                        target.Hit();
                        Assert.Equal(2, v.AttentionHits);
                    }
                    finally { gaze.Stop(); s.VideoGazeClickEnabled = oldGaze; }
                    await Task.Delay(1200);

                    // WPF #735 grace pause: the clip's first Esc pauses it behind the card (guards asleep);
                    // Resume plays on, and the spent pause makes the next Esc a dismiss.
                    var clock = new SteppedClock();
                    o.Time = clock;
                    w.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, "");
                    Assert.True(v.IsPlaying && o.GracePaused && sf.Grace.IsVisible && !sf.Layer.IsHitTestVisible, "first Esc = grace pause");
                    Assert.Contains("60", sf.Countdown.Text);
                    s.VideoMaxDurationSeconds = 1;
                    o.GuardTick();
                    Assert.True(v.IsPlaying, "the clip guards sleep through a grace pause");
                    s.VideoMaxDurationSeconds = 0;
                    clock.Step(1);
                    o.GraceTick();
                    Assert.Equal(Loc.GetF("video_grace_auto_resume_in", 59), sf.Countdown.Text);
                    // WPF's Resume is a Button: Tab reaches it and Enter presses it (P17).
                    var resume = System.Linq.Enumerable.Single(System.Linq.Enumerable.OfType<Button>(
                        global::Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(sf.Grace)));
                    w.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, "");
                    Assert.True(resume.IsFocused, "Tab reaches Resume");
                    w.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "");
                    Assert.True(v.IsPlaying && !o.GracePaused && !sf.Grace.IsVisible && sf.Layer.IsHitTestVisible, "Enter on Resume resumes");
                    clock.Step(0.3);   // past the 200 ms same-keystroke dedup
                    w.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, "");
                    Assert.False(v.IsPlaying);
                    Assert.Empty(o.Windows);
                    Assert.True(o.Sink == null, "frame buffer freed");
                    Assert.True(credited >= 1, $"credited {credited}s");
                    Assert.True((ducks, unducks) == (3, 3), $"every close releases its duck ({ducks}/{unducks})");

                    // The pink pill by mouse (0.85 hover, 0.7 pressed, click resumes), then the 60 s auto-resume
                    // on the next clip; neither stops the clip.
                    w = await Open(strict: false);
                    sf = o.Surfaces[0];
                    clock.Step(1);
                    w.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, "");
                    Assert.True(o.GracePaused && sf.Grace.IsVisible, "grace on the second clip");
                    resume = System.Linq.Enumerable.Single(System.Linq.Enumerable.OfType<Button>(
                        global::Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(sf.Grace)));
                    global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                    var pill = resume.TranslatePoint(new Point(resume.Bounds.Width / 2, resume.Bounds.Height / 2), w)!.Value;
                    w.MouseMove(pill);
                    Assert.Equal(0.85, resume.Opacity);
                    w.MouseDown(pill, MouseButton.Left);
                    Assert.Equal(0.7, resume.Opacity);
                    w.MouseUp(pill, MouseButton.Left);
                    Assert.True(v.IsPlaying && !o.GracePaused && !sf.Grace.IsVisible, "Resume click resumes");
                    v.End();
                    w = await Open(strict: false);
                    sf = o.Surfaces[0];
                    clock.Step(1);
                    w.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, "");
                    clock.Step(59.5);
                    o.GraceTick();
                    Assert.True(o.GracePaused && sf.Countdown.Text == Loc.GetF("video_grace_auto_resume_in", 1), "still paused at 59.5 s");
                    clock.Step(0.5);
                    o.GraceTick();
                    Assert.True(v.IsPlaying && !o.GracePaused && !sf.Grace.IsVisible, "auto-resume at 60 s");
                    v.End();
                    // The panic key bound to Enter beats a focused Resume: it stops the clip, never resumes it.
                    w = await Open(strict: false);
                    sf = o.Surfaces[0];
                    clock.Step(1);
                    w.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, "");
                    resume = System.Linq.Enumerable.Single(System.Linq.Enumerable.OfType<Button>(
                        global::Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(sf.Grace)));
                    w.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, "");
                    Assert.True(o.GracePaused && resume.IsFocused, "paused, Resume focused");
                    clock.Step(1);
                    s.PanicKey = "Enter";   // stored by its alias: Avalonia prints Key.Enter as "Return"
                    w.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "");
                    s.PanicKey = "F12";
                    Assert.False(v.IsPlaying, "panic key Enter stops the clip instead of resuming");
                    Assert.Empty(o.Windows);
                    o.Time = TimeProvider.System;

                    // WPF vout heal: output lost for 5 s replays the same clip once; lost again, it ends.
                    w = await Open(strict: false);
                    o.FrameTs -= System.Diagnostics.Stopwatch.Frequency * 6;
                    o.GuardTick();
                    await Until(() => o.Windows.Count == 1 && o.Windows[0] != w);
                    Assert.True(v.IsPlaying && o.Windows.Count == 1 && o.Windows[0] != w, "lost output replays the clip once");
                    await Framed();
                    o.FrameTs -= System.Diagnostics.Stopwatch.Frequency * 6;
                    o.GuardTick();
                    Assert.False(v.IsPlaying, "lost again after the replay: the clip ends");
                    Assert.Empty(o.Windows);

                    // BUG-7NAKK79CZ2: the heal replay continues the clip's max-length cap instead of restarting it.
                    // 14 s cap (under the 10 s clip's 15 s overrun guard); 9 s played (fake clock), output lost -> replay;
                    // 6 s more ends it at the cap. 5 s of real-time margin each side (P08).
                    s.VideoMaxDurationSeconds = 14;
                    w = await Open(strict: false);
                    o.PlayedSkew = 9;
                    o.FrameTs -= System.Diagnostics.Stopwatch.Frequency * 6;
                    o.GuardTick();
                    await Until(() => o.Windows.Count == 1 && o.Windows[0] != w);
                    Assert.True(v.IsPlaying && o.Windows.Count == 1 && o.Windows[0] != w, "lost output at 9 s replays the clip");
                    await Framed();
                    o.GuardTick();
                    Assert.True(v.IsPlaying, "the replay keeps the 5 s of cap left");
                    o.PlayedSkew = 6;
                    o.GuardTick();
                    Assert.False(v.IsPlaying, "9 s + 6 s past a 14 s cap: the replayed clip ends at the cap");
                    Assert.Empty(o.Windows);
                    s.VideoMaxDurationSeconds = 0;

                    // The global panic press (WPF HandlePanicKeyPress): with PanicOverridesAll off the first
                    // press grace-pauses the clip and the next one stops it; with it on, panic wins at once.
                    var shell = new global::ConditioningControlPanel.Avalonia.Views.Windows.MainShellWindow();
                    shell.Show();
                    var t0 = DateTime.Now;
                    s.PanicOverridesAll = false;
                    w = await Open(strict: false);
                    shell.HandlePanicKeyPress(t0);
                    Assert.True(v.IsPlaying && o.GracePaused, "override off: the global panic press grace-pauses");
                    await Task.Delay(300);
                    shell.HandlePanicKeyPress(t0.AddSeconds(10));
                    Assert.False(v.IsPlaying, "override off: the second press stops it");
                    // A game owns the screen (WPF MainWindow.xaml.cs:1710: closed before the #735 rung):
                    // the press ends the game and stops the clip, never a grace pause.
                    var surfaces = global::ConditioningControlPanel.Avalonia.Views.Windows.PanicSurfaces.All;
                    global::ConditioningControlPanel.Avalonia.Views.Windows.PanicSurfaces.All = System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Append(surfaces,
                        new global::ConditioningControlPanel.Avalonia.Views.Windows.PanicSurfaces.Surface("test-game", _ => { }, () => true)));
                    try
                    {
                        w = await Open(strict: false);
                        shell.HandlePanicKeyPress(t0.AddSeconds(15));
                        Assert.False(v.IsPlaying || o.GracePaused, "override off, game on screen: no grace pause");
                    }
                    finally { global::ConditioningControlPanel.Avalonia.Views.Windows.PanicSurfaces.All = surfaces; }
                    // Audit #1933: a grace pause that throws must not swallow the press - panic still stops.
                    w = await Open(strict: false);
                    o.Time = new ThrowingClock();
                    try { shell.HandlePanicKeyPress(t0.AddSeconds(17)); }
                    finally { o.Time = TimeProvider.System; }
                    Assert.False(v.IsPlaying || o.GracePaused, "grace pause threw: panic still stops the clip");
                    s.PanicOverridesAll = true;
                    w = await Open(strict: false);
                    shell.HandlePanicKeyPress(t0.AddSeconds(20));
                    Assert.False(v.IsPlaying || o.GracePaused, "override on: panic wins");
                    shell.Close();

                    // A strict clip stays locked on Escape while Lockdown reports the attempt.
                    var previousLockdown = LockdownService.Current;
                    var tripwires = s.LockdownTripwiresEnabled;
                    var disablePanic = s.LockdownDisablePanicKey;
                    using (var lockdown = new LockdownService())
                    {
                        try
                        {
                            LockdownService.Current = lockdown;
                            s.LockdownTripwiresEnabled = true;
                            s.LockdownDisablePanicKey = true;
                            var attempts = 0;
                            string? kind = null;
                            lockdown.EscapeAttempted += a => { attempts++; kind = a.Kind; };
                            w = await Open(strict: true);
                            lockdown.Activate(TimeSpan.FromMinutes(10));
                            w.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, "");
                            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                            Assert.True(v.IsPlaying && !o.GracePaused, "Lockdown keeps the strict clip playing");
                            Assert.Equal(1, attempts);
                            Assert.Equal(ConditioningControlPanel.Services.Possession.EscapeKinds.SystemKey, kind);
                            v.Stop();
                        }
                        finally
                        {
                            lockdown.Deactivate();
                            LockdownService.Current = previousLockdown;
                            s.LockdownTripwiresEnabled = tripwires;
                            s.LockdownDisablePanicKey = disablePanic;
                        }
                    }

                    // The max-length cap (VideoMaxDurationSeconds = 1) ends the next clip. The cap counts advancing
                    // playback (VideoPlaybackClock, #3822), so the guard samples until it trips (3 s bound).
                    s.VideoMaxDurationSeconds = 1;
                    w = await Open(strict: false);
                    await Until(() => { o.GuardTick(); return !v.IsPlaying; }, 3);
                    Assert.False(v.IsPlaying, "max-length cap ends the clip");
                    Assert.Empty(o.Windows);
                });
            }
            finally
            {
                v.Stop();
                o.Time = TimeProvider.System;
                o.Scheduler = real;
                MandatoryVideoOverlay.PanicListenerLive = listener;
                CoreProgression.TrackVideoWatchedProvider = null;
                CoreProgression.AddXPProvider = null;
                (CoreAudio.DuckProvider, CoreAudio.UnduckProvider) = (duck, unduck);
                (s.AudioDuckingEnabled, s.VideoBlurredBackgroundEnabled, s.AttentionChecksEnabled) = saved;
                (s.PanicKeyEnabled, s.PanicKey) = panic;
                s.VideoMaxDurationSeconds = maxLen;
                s.PanicOverridesAll = overrides;
                CoreEngine.Video = engineVideo;
            }
        }
        finally { Directory.Delete(dir, true); }
    }

    /// <summary>WPF 5a3e335ff/74dcf0445/51287db40/e3bba7adf: mute and close buttons in the corner of every
    /// mandatory video once it plays. Mute silences this run only (kept across the output heal and an
    /// attention-check replay, cleared when the run ends); the X is the Esc dismiss without the grace
    /// pause, hidden on a strict clip and taken down by a Lockdown that starts mid-video.</summary>
    [Fact]
    public async Task MuteAndCloseButtonsFollowTheMandatoryVideoRule()
    {
        var dir = Directory.CreateTempSubdirectory("ccp-mvbtn-").FullName;
        var clip = Path.Combine(dir, "clip.y4m");
        try
        {
            // A raw YUV4MPEG2 clip written here (CI has libvlc but no ffmpeg): 160x90, 25 fps, 60 s.
            // Restack b77 (#3327): the test closes each run itself; a short clip can reach EOF on a loaded
            // CI box before the mute/close assertions run.
            using (var f = File.Create(clip))
            {
                f.Write(System.Text.Encoding.ASCII.GetBytes("YUV4MPEG2 W160 H90 F25:1 Ip A1:1 C420jpeg\n"));
                var frame = new byte[160 * 90 * 3 / 2];
                for (var n = 0; n < 25 * 60; n++)
                {
                    Array.Fill(frame, (byte)(n % 200 + 30), 0, 160 * 90);
                    Array.Fill(frame, (byte)128, 160 * 90, frame.Length - 160 * 90);
                    f.Write(System.Text.Encoding.ASCII.GetBytes("FRAME\n"));
                    f.Write(frame);
                }
            }
            try { _ = new LibVlcAudio("--aout=dummy"); }
            catch (Exception e) { Assert.Skip("libvlc not available: " + e.Message); }

            var s = CoreSettings.Current;
            var saved = (s.AudioDuckingEnabled, s.AttentionChecksEnabled, s.MercySystemEnabled, s.MasterVolume, s.VideoVolume, s.VideoMaxDurationSeconds);
            (s.AudioDuckingEnabled, s.AttentionChecksEnabled, s.MercySystemEnabled, s.MasterVolume, s.VideoVolume, s.VideoMaxDurationSeconds) = (false, false, false, 80, 50, 0);
            var lockdown = LockdownService.Current;
            var o = MandatoryVideoOverlay.Instance;
            var v = new ConditioningControlPanel.Services.MandatoryVideoScheduler(o, library: () => new[] { clip });
            var real = o.Scheduler;
            o.Scheduler = v;
            try
            {
                await AvaloniaTestDispatcher.RunAsync(async () =>
                {
                    // Use the app's font collection when this test is run by itself.
                    if (Application.Current is null)
                        global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                            .UseSkia()
                            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                            .SetupWithoutStarting();
                    var sound = ConditioningControlPanel.Services.MandatoryVideoScheduler.EffectiveVolume(80, 50);

                    // A plain clip: both buttons, top right, 0.6 at rest; the mouse mutes it.
                    var w = await OpenClip(v, o, strict: false);
                    var b = o.Surfaces[0].Buttons;
                    Assert.True(b.Row.IsVisible && b.Mute.IsVisible && b.Close.IsVisible, "mute and close on a plain clip");
                    Assert.Equal((IconKind.Speaker2, Loc.Get("video_btn_mute")), (b.MuteGlyph.Kind, (string?)ToolTip.GetTip(b.Mute)));
                    Assert.Equal(0.6, b.Mute.Opacity);
                    Assert.Equal(sound, o.PlayerVolume);
                    global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                    Point Centre(Button x) => x.TranslatePoint(new Point(x.Bounds.Width / 2, x.Bounds.Height / 2), w)!.Value;
                    var at = Centre(b.Mute);
                    Assert.True(at.X > w.Bounds.Width - 80 && at.Y < 40, $"top-right corner ({at} in {w.Bounds})");
                    w.MouseMove(at);
                    Assert.Equal(1.0, b.Mute.Opacity);
                    w.MouseDown(at, MouseButton.Left);
                    w.MouseUp(at, MouseButton.Left);
                    Assert.True(o.UserMuted && o.PlayerVolume == 0, $"muted (volume {o.PlayerVolume})");
                    Assert.Equal((IconKind.SpeakerMute, Loc.Get("video_btn_unmute")), (b.MuteGlyph.Kind, (string?)ToolTip.GetTip(b.Mute)));
                    o.UpdateVolume();   // Settings > Audio moving does not unmute the clip
                    Assert.Equal(0, o.PlayerVolume);

                    // The output heal replays the same clip: still muted.
                    o.FrameTs -= Stopwatch.Frequency * 6;
                    o.GuardTick();
                    await Until(() => o.Windows.Count == 1 && o.FirstFrameMs >= 0);
                    Assert.True(v.IsPlaying && o.UserMuted && o.PlayerVolume == 0, "the heal replay stays muted");
                    Assert.Equal(IconKind.SpeakerMute, o.Surfaces[0].Buttons.MuteGlyph.Kind);

                    // An attention-check fail replays a fresh clip: still muted.
                    s.AttentionChecksEnabled = true;
                    o.Spawn(0);
                    v.Ended();
                    s.AttentionChecksEnabled = false;
                    Assert.False(o.UserMuted);   // between clips, nothing is muted
                    // 2 s verdict + 1.3 s pre-roll + decode: a wider bound so a loaded runner does not flake.
                    await Until(() => o.Windows.Count == 1 && o.FirstFrameMs >= 0 && o.Surfaces[0].Buttons.Row.IsVisible, 15);
                    Assert.True(v.IsPlaying && o.UserMuted && o.PlayerVolume == 0, "the attention replay stays muted");

                    // The X: the Esc dismiss without the grace pause; the next clip has its sound.
                    w = o.Windows[0];
                    global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                    at = Centre(o.Surfaces[0].Buttons.Close);
                    w.MouseDown(at, MouseButton.Left);
                    w.MouseUp(at, MouseButton.Left);
                    Assert.False(v.IsPlaying || o.GracePaused, "the X dismisses at once");
                    Assert.Empty(o.Windows);
                    Assert.False(o.UserMuted);
                    var ld = LockdownService.Current = new LockdownService();   // the app's service, up before the clip
                    w = await OpenClip(v, o, strict: false);
                    b = o.Surfaces[0].Buttons;
                    Assert.True(!o.UserMuted && o.PlayerVolume == sound && b.MuteGlyph.Kind == IconKind.Speaker2, "the next clip has its sound");

                    // A Lockdown that starts mid-video takes the X down; a press is refused. Mute stays.
                    ld.Activate(TimeSpan.FromMinutes(30));
                    global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                    Assert.True(b.Mute.IsVisible && !b.Close.IsVisible, "Lockdown hides the X");
                    o.CloseFromButton();
                    Assert.True(v.IsPlaying, "the X refuses under Lockdown");
                    ld.Deactivate();
                    v.End();

                    // A strict clip: mute only, and the X refuses.
                    w = await OpenClip(v, o, strict: true);
                    b = o.Surfaces[0].Buttons;
                    Assert.True(b.Row.IsVisible && b.Mute.IsVisible && !b.Close.IsVisible, "strict: mute only");
                    o.CloseFromButton();
                    Assert.True(v.IsPlaying, "strict: the X refuses");
                    o.ToggleUserMute();
                    Assert.True(o.UserMuted);
                    v.Stop();   // engine stop / panic ends the run: the mute goes with it
                    Assert.False(o.UserMuted);
                    Assert.Empty(o.Windows);
                });
            }
            finally
            {
                v.Stop();
                if (!ReferenceEquals(LockdownService.Current, lockdown)) LockdownService.Current?.Deactivate();
                LockdownService.Current = lockdown;
                o.Scheduler = real;
                (s.AudioDuckingEnabled, s.AttentionChecksEnabled, s.MercySystemEnabled, s.MasterVolume, s.VideoVolume, s.VideoMaxDurationSeconds) = saved;
            }
        }
        finally { Directory.Delete(dir, true); }
    }

    private sealed class ThrowingClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => throw new InvalidOperationException("grace pause failure");
    }

    private sealed class SteppedClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        public void Step(double seconds) => _now = _now.AddSeconds(seconds);
        public override DateTimeOffset GetUtcNow() => _now;
    }
}
