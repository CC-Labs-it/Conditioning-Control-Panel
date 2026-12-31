using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Platform;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Audit c9 (mandatory video) against WPF VideoService: the session log, the attention clock, targets on
/// screens without a video window, and the target's shadow.</summary>
public sealed class MandatoryVideoAuditC9Tests
{
    /// <summary>Scheduler time the test steps by hand; its timers never fire.</summary>
    private sealed class Ticks : TimeProvider, ITimer
    {
        public long Now = 1;
        public override long GetTimestamp() => Now;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan due, TimeSpan period) => this;
        public bool Change(TimeSpan due, TimeSpan period) => true;
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class Decoder : IMandatoryPlayback
    {
        public long Time { get; set; }
        public long Length => 120000;
        public bool IsPlaying => true;
        public bool IsSeekable => true;
        public bool HasVideo => true;
        public void SetPause(bool paused) { }
        public void Stop() { }
        public void Dispose() { }
        public void SetAudioOff(bool off) { }
    }

    private static void EnsureApp()
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
    }

    [Theory]
    [InlineData(-1680, 235, 1344, 840, 1680, 1050)]
    [InlineData(0, 0, 3200, 1800, 2560, 1440)]
    public void FullscreenFitsThePhysicalMonitorOnceWithoutFocusOrStackingChanges(
        int x, int y, int width, int height, int targetWidth, int targetHeight)
    {
        var before = global::ConditioningControlPanel.Avalonia.Platform.Win32Overlay.PositionWindow;
        var target = new PixelRect(x, y, targetWidth, targetHeight);
        var calls = 0;
        try
        {
            global::ConditioningControlPanel.Avalonia.Platform.Win32Overlay.PositionWindow = (hwnd, after, left, top, w, h, flags) =>
            {
                calls++;
                Assert.Equal(new IntPtr(5), hwnd);
                Assert.Equal(IntPtr.Zero, after);
                Assert.Equal(target, new PixelRect(left, top, w, h));
                Assert.Equal(0x14u, flags); // SWP_NOZORDER | SWP_NOACTIVATE
                return true;
            };
            var handle = new IntPtr(5);
            Assert.True(global::ConditioningControlPanel.Avalonia.Platform.Win32Overlay.ResizeVideoScreen(
                handle, new PixelRect(x, y, width, height), target));
            Assert.False(global::ConditioningControlPanel.Avalonia.Platform.Win32Overlay.ResizeVideoScreen(handle, target, target));
            Assert.False(global::ConditioningControlPanel.Avalonia.Platform.Win32Overlay.ResizeVideoScreen(handle, target, default));
            Assert.Equal(1, calls);
        }
        finally { global::ConditioningControlPanel.Avalonia.Platform.Win32Overlay.PositionWindow = before; }
    }

    private static Screen MakeScreen(PixelRect bounds)
    {
        var screen = (Screen)Activator.CreateInstance(typeof(PlatformScreen), new object[] { new PlatformHandle(new IntPtr(bounds.X + 7), "headless-test") })!;
        foreach (var (prop, val) in new (string, object)[] { (nameof(Screen.Scaling), 1.0), (nameof(Screen.Bounds), bounds), (nameof(Screen.WorkingArea), bounds), (nameof(Screen.IsPrimary), false) })
            typeof(Screen).GetProperty(prop)!.SetValue(screen, val);
        return screen;
    }

    /// <summary>A full-screen clip on the injected decoder, after a scheduler accept and <paramref name="preRoll"/> seconds.</summary>
    private static Task Run(Action<MandatoryVideoOverlay, Ticks> body, double preRoll = 1.3) =>
        AvaloniaTestDispatcher.RunAsync(() =>
        {
            EnsureApp();
            var s = CoreSettings.Current;
            var saved = (s.MandatoryVideoFloating, s.AudioDuckingEnabled, s.GentleVisuals, s.StrictLockEnabled, s.AttentionChecksEnabled,
                s.VideoMaxDurationSeconds, s.FlashEnabled, s.AttentionFloatingText);
            (s.MandatoryVideoFloating, s.AudioDuckingEnabled, s.GentleVisuals, s.StrictLockEnabled, s.AttentionChecksEnabled,
                s.VideoMaxDurationSeconds, s.FlashEnabled, s.AttentionFloatingText) = (false, false, false, false, false, 0, false, false);
            var (freeze, pop) = (CoreSubliminal.BambiFreezeProvider, CoreAudio.PlayOneShotProvider);
            CoreSubliminal.BambiFreezeProvider = null;
            CoreAudio.PlayOneShotProvider = (_, _, _, _, _) => { };   // silent: the target pop never reaches a device
            var clock = new Ticks();
            var o = new MandatoryVideoOverlay(() => new Decoder());
            o.Scheduler = new MandatoryVideoScheduler(o, clock, () => new[] { "/v/a.mp4" });
            try
            {
                Assert.True(o.Scheduler.Trigger(userInitiated: false));
                clock.Now += TimeSpan.FromSeconds(preRoll).Ticks;
                o.Show("/v/a.mp4", strict: false);
                body(o, clock);
            }
            finally
            {
                o.Scheduler.ForceCleanup();
                o.CloseAll();
                (CoreSubliminal.BambiFreezeProvider, CoreAudio.PlayOneShotProvider) = (freeze, pop);
                (s.MandatoryVideoFloating, s.AudioDuckingEnabled, s.GentleVisuals, s.StrictLockEnabled, s.AttentionChecksEnabled,
                    s.VideoMaxDurationSeconds, s.FlashEnabled, s.AttentionFloatingText) = saved;
            }
            return Task.CompletedTask;
        });

    /// <summary>c9 #1, WPF StartVideoPlayback (VideoService.cs:3491-3492) and the browser start (Browser.cs:630): every
    /// started clip lands in the running session's log as well as the media history.</summary>
    [Fact]
    public void A_started_clip_is_written_to_the_session_log()
    {
        var log = new SessionLogService();
        try
        {
            log.BeginSession(new Session { Id = "c9", Name = "c9" });
            global::ConditioningControlPanel.Avalonia.App.RecordStartedVideo("https://scrolller.com/clip.mp4", null, log);
            global::ConditioningControlPanel.Avalonia.App.RecordStartedVideo(null, null, log);
            var active = (SessionLog)typeof(SessionLogService).GetField("_activeLog", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(log)!;
            var entry = Assert.Single(active.Media);
            Assert.Equal((MediaType.Video, "https://scrolller.com/clip.mp4"), (entry.Type, entry.FilePath));
            // The wiring passes the URL identity (LastVideoPath), never the device-cache copy.
            var app = System.IO.File.ReadAllText(System.IO.Path.Combine(RepoRoot(), "CCP.Avalonia", "App.axaml.cs"));
            Assert.Contains("RecordStartedVideo(recapVideo.LastVideoPath, MediaHistory, Sessions?.SessionLog)", app);
        }
        finally { log.Dispose(); }
    }

    private static string RepoRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir, "CCP.Avalonia", "App.axaml.cs")))
            dir = System.IO.Path.GetDirectoryName(dir);
        return dir ?? throw new InvalidOperationException("repo root not found");
    }

    /// <summary>c9 #4, WPF PlayVideo prologue (VideoService.cs:3167) and ShouldSpawnTick (:5646): the attention clock
    /// counts from the start of the pre-roll, so the first target comes 1.3 s sooner into the clip than a clock
    /// started at the first frame. The clip guards keep their own clock.</summary>
    [Fact]
    public Task The_attention_clock_includes_the_preroll() => Run((o, clock) =>
    {
        Assert.InRange(o.AttentionElapsed - o.Elapsed, 1.299, 1.301);
        Assert.InRange(o.Elapsed, 0, 1);
    });

    /// <summary>c9 #6, WPF SpawnTarget (VideoService.cs:5772-5798) and FloatingText (:8940-9245): a targeted screen
    /// with no video window gets the batch's target in its own small topmost window inside its work area; it
    /// moves, scores like the rest, and closes with the clip.</summary>
    [Fact]
    public Task A_screen_without_a_video_window_gets_its_target_in_a_window() => Run((o, _) =>
    {
        var other = new PixelRect(1920, 0, 1920, 1080);
        // The injected decoder builds no full-screen window: give the clip its one screen window, as the real path does.
        var surfaces = (List<MandatoryVideoOverlay.Surface>)typeof(MandatoryVideoOverlay)
            .GetField("_surfaces", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(o)!;
        surfaces.Add(o.Build(null, strict: false));
        o.AttentionScreens = () => new Screen?[] { MakeScreen(other) };
        o.Spawn(0);
        Assert.Equal(2, o.LiveTargets);
        var own = o.GazeTargets.Single(t => t.Own != null);
        var w = own.Own!;
        Assert.True(w.IsVisible && w.Topmost && !w.ShowActivated && !w.ShowInTaskbar);
        Assert.True(other.Contains(w.Position), $"inside the other screen's work area: {w.Position}");
        var before = w.Position;
        o.Step(0.1, 0.1);
        Assert.NotEqual(before, w.Position);   // 187.5 DIP/s, the same bounce as the in-window target
        var hits = o.Scheduler.AttentionHits;
        own.Hit();
        Assert.Equal(hits + 1, o.Scheduler.AttentionHits);
        Assert.Equal(0, o.LiveTargets);   // one catch clears the batch on every screen
        o.Spawn(0);
        var next = o.GazeTargets.Single(t => t.Own != null).Own!;
        Assert.True(next.IsVisible);
        o.CloseAll();
        Assert.False(next.IsVisible);
        Assert.Equal(0, o.LiveTargets);
    });

    /// <summary>y31, WPF FloatingText (VideoService.cs:9034, 9078-9116): the target window on a screen without video is
    /// topmost and never takes activation. It goes through the head's passive overlay recipe BEFORE it is shown
    /// (Windows: WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE at HWND_TOPMOST; X11: override-redirect), at its own spot inside
    /// the work area, and is put back on top without activation about every 32 ms while it bounces. A headless window has
    /// no HWND or XID, so the recipe answers false here and the window keeps Topmost and ShowActivated = false; what a
    /// real window manager does with it is not something this test can see.</summary>
    [Fact]
    public Task The_target_window_without_video_is_topmost_and_never_activates() => Run((o, _) =>
    {
        var other = new PixelRect(1920, 0, 1920, 1080);
        var surfaces = (List<MandatoryVideoOverlay.Surface>)typeof(MandatoryVideoOverlay)
            .GetField("_surfaces", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(o)!;
        surfaces.Add(o.Build(null, strict: false));
        o.AttentionScreens = () => new Screen?[] { MakeScreen(other) };
        var present = MandatoryVideoOverlay.Target.PresentOwnWindow;
        var presented = new List<(Window Window, PixelRect Rect, bool VisibleThen, bool Answer)>();
        MandatoryVideoOverlay.Target.PresentOwnWindow = (w, rect) =>
        {
            var answer = present(w, rect);   // the real recipe: false on the headless platform, geometry still applied
            presented.Add((w, rect, w.IsVisible, answer));
            return answer;
        };
        var raised = new List<TopLevel>();
        var prevRaise = global::ConditioningControlPanel.Avalonia.Platform.X11Overlay.RaiseRequestedForTests;
        global::ConditioningControlPanel.Avalonia.Platform.X11Overlay.RaiseRequestedForTests = raised.Add;
        try
        {
            o.Spawn(0);
            var w = o.GazeTargets.Single(t => t.Own != null).Own!;
            var call = Assert.Single(presented);
            Assert.Same(w, call.Window);
            Assert.False(call.VisibleThen);                    // set up before the map, never shown as a normal frame
            Assert.False(call.Answer);                         // headless: no native window to restyle
            Assert.True(other.Contains(call.Rect.Position) && other.Contains(new PixelPoint(call.Rect.Right - 1, call.Rect.Bottom - 1)),
                $"inside the other screen's work area: {call.Rect}");
            Assert.True(w.IsVisible && w.Topmost && !w.ShowActivated && !w.ShowInTaskbar);
            Assert.Equal(call.Rect.Position, w.Position);
            Assert.Equal(call.Rect.Width, (int)Math.Ceiling(w.Width));   // sized to the pill, not the screen
            if (Environment.GetEnvironmentVariable("CCP_Y31_PROOF") is { Length: > 0 } dir)
            {
                System.IO.Directory.CreateDirectory(dir);
                global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                using var shot = w.CaptureRenderedFrame();
                shot!.Save(System.IO.Path.Combine(dir, "target-window-no-video-screen.png"));
            }

            // The Windows form of the recipe: a clickable tool window that never activates.
            var style = global::ConditioningControlPanel.Avalonia.Platform.Win32Overlay.Style(0, clickThrough: false, passive: true);
            Assert.NotEqual(0u, style & global::ConditioningControlPanel.Avalonia.Platform.Win32Overlay.WsExNoActivate);
            Assert.NotEqual(0u, style & global::ConditioningControlPanel.Avalonia.Platform.Win32Overlay.WsExToolWindow);
            Assert.Equal(0u, style & global::ConditioningControlPanel.Avalonia.Platform.Win32Overlay.WsExTransparent);

            // The re-assert: about every 32 ms of bounce (WPF every second 16 ms tick), through the non-activating raise.
            o.Step(0.02, 0.02);
            Assert.DoesNotContain(raised, r => ReferenceEquals(r, w));
            o.Step(0.04, 0.02);
            Assert.Single(raised, r => ReferenceEquals(r, w));
            for (var i = 3; i <= 10; i++) o.Step(i * 0.02, 0.02);
            Assert.InRange(raised.Count(r => ReferenceEquals(r, w)), 4, 6);

            o.CloseAll();
            var after = raised.Count(r => ReferenceEquals(r, w));
            o.Step(0.5, 0.1);
            Assert.Equal(after, raised.Count(r => ReferenceEquals(r, w)));   // a closed window is never raised again
            Assert.False(w.IsVisible);
        }
        finally
        {
            MandatoryVideoOverlay.Target.PresentOwnWindow = present;
            global::ConditioningControlPanel.Avalonia.Platform.X11Overlay.RaiseRequestedForTests = prevRaise;
            o.CloseAll();
        }
    });

    /// <summary>Proof stills for the lane log (only with CCP_Y14_PROOF set to a folder): the pill on a dark frame,
    /// without the shadow (the head before c9 #13) and with it.</summary>
    [Fact]
    public Task Proof_stills_of_the_target_pill() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var dir = Environment.GetEnvironmentVariable("CCP_Y14_PROOF");
        if (string.IsNullOrEmpty(dir)) return Task.CompletedTask;
        EnsureApp();
        System.IO.Directory.CreateDirectory(dir);
        var s = CoreSettings.Current;
        var savedFloating = s.AttentionFloatingText;
        s.AttentionFloatingText = false;   // the pill: floating text has no shadow on either head
        try
        {
        foreach (var (name, shadow) in new[] { ("target-before-no-shadow.png", false), ("target-after-wpf-shadow.png", true) })
        {
            var pill = MandatoryVideoOverlay.Target.Build("CLICK ME", 40, out _, out _);
            if (!shadow) pill.BoxShadow = default;
            // As the overlay draws it: a Canvas layer in a window, the pill placed by Canvas.Left/Top.
            var layer = new Canvas { Background = new SolidColorBrush(Color.FromRgb(0x2A, 0x24, 0x30)), Children = { pill } };
            Canvas.SetLeft(pill, (420 - pill.Width) / 2);
            Canvas.SetTop(pill, (220 - pill.Height) / 2);
            var w = new Window { Width = 420, Height = 220, Content = layer };
            w.Show();
            try
            {
                global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                using var shot = w.CaptureRenderedFrame();
                shot!.Save(System.IO.Path.Combine(dir, name));
            }
            finally { w.Close(); }
        }
        }
        finally { s.AttentionFloatingText = savedFloating; }
        return Task.CompletedTask;
    });

    /// <summary>c9 #13, WPF AttentionTargets.cs:160-166: the pill carries DropShadowEffect depth 5 at 315 degrees,
    /// blur 15, opacity 0.6; bare floating text carries none.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task The_target_pill_carries_the_wpf_drop_shadow(bool floatingText) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        var s = CoreSettings.Current;
        var saved = s.AttentionFloatingText;
        s.AttentionFloatingText = floatingText;
        try
        {
            var root = MandatoryVideoOverlay.Target.Build("CLICK ME", 40, out _, out _);
            var expected = floatingText ? default : BoxShadows.Parse("3.54 3.54 15 0 #99000000");
            Assert.Equal(expected, root.BoxShadow);
        }
        finally { s.AttentionFloatingText = saved; }
        return Task.CompletedTask;
    });
}
