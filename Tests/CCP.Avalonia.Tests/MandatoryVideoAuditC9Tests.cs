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
