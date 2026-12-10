using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Platform;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Audit d4 part B (mandatory video, lane z4) against WPF VideoService.</summary>
public sealed class MandatoryVideoAuditD4Tests
{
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

    private static Task Run(Action<MandatoryVideoOverlay> body) =>
        AvaloniaTestDispatcher.RunAsync(() =>
        {
            EnsureApp();
            var s = CoreSettings.Current;
            var saved = (s.MandatoryVideoFloating, s.AudioDuckingEnabled, s.GentleVisuals, s.StrictLockEnabled, s.AttentionChecksEnabled,
                s.VideoMaxDurationSeconds, s.FlashEnabled, s.AttentionLifespan);
            (s.MandatoryVideoFloating, s.AudioDuckingEnabled, s.GentleVisuals, s.StrictLockEnabled, s.AttentionChecksEnabled,
                s.VideoMaxDurationSeconds, s.FlashEnabled, s.AttentionLifespan) = (false, false, false, false, false, 0, false, 5);
            var (freeze, pop) = (CoreSubliminal.BambiFreezeProvider, CoreAudio.PlayOneShotProvider);
            CoreSubliminal.BambiFreezeProvider = null;
            CoreAudio.PlayOneShotProvider = (_, _, _, _, _) => { };   // silent: the target pop never reaches a device
            var clock = new Ticks();
            var o = new MandatoryVideoOverlay(() => new Decoder());
            o.Scheduler = new MandatoryVideoScheduler(o, clock, () => new[] { "/v/a.mp4" });
            try
            {
                Assert.True(o.Scheduler.Trigger(userInitiated: false));
                clock.Now += TimeSpan.FromSeconds(1.3).Ticks;
                o.Show("/v/a.mp4", strict: false);
                var surfaces = (List<MandatoryVideoOverlay.Surface>)typeof(MandatoryVideoOverlay)
                    .GetField("_surfaces", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(o)!;
                if (surfaces.Count == 0) surfaces.Add(o.Build(null, strict: false));
                o.AttentionScreens = () => Array.Empty<Screen?>();
                body(o);
            }
            finally
            {
                o.Scheduler.ForceCleanup();
                o.CloseAll();
                (CoreSubliminal.BambiFreezeProvider, CoreAudio.PlayOneShotProvider) = (freeze, pop);
                (s.MandatoryVideoFloating, s.AudioDuckingEnabled, s.GentleVisuals, s.StrictLockEnabled, s.AttentionChecksEnabled,
                    s.VideoMaxDurationSeconds, s.FlashEnabled, s.AttentionLifespan) = saved;
            }
            return Task.CompletedTask;
        });

    /// <summary>d4 B1, WPF CheckSpawnTargets (VideoService.cs:5643-5653) gated by ShouldSpawnTick(_videoPlaying, _gracePaused)
    /// and PausePrimary (:647-657), which touches neither <c>_startTime</c> nor the targets: through a voice or Deeper hold
    /// the attention clock runs, a live target keeps moving and can be caught, and a target whose lifespan runs out is
    /// gone (counted as missed). Only the grace pause holds the clock and the targets (:6410-6472).</summary>
    [Fact]
    public Task A_voice_hold_keeps_the_attention_clock_and_targets_running_and_only_grace_holds_them() => Run(o =>
    {
        o.PausePrimary();
        Assert.True(o.PrimaryPaused);
        var before = o.AttentionElapsed;
        Thread.Sleep(80);
        Assert.True(o.AttentionElapsed - before >= 0.06, "the attention clock runs through a voice hold");

        // A spawn whose lifespan has already run out expires on the next frame, hold or not.
        o.Spawn(o.AttentionElapsed - CoreSettings.Current.AttentionLifespan - 0.5);
        Assert.Equal(1, o.LiveTargets);
        o.AttentionFrame(TimeSpan.FromSeconds(10));
        Assert.Equal(0, o.LiveTargets);

        // A live one keeps bouncing and can still be caught.
        o.Spawn(o.AttentionElapsed);
        var t = o.GazeTargets.Single();
        var x = t.X;
        o.AttentionFrame(TimeSpan.FromSeconds(10.1));
        Assert.NotEqual(x, t.X);
        var hits = o.Scheduler.AttentionHits;
        t.Hit();
        Assert.Equal(hits + 1, o.Scheduler.AttentionHits);

        // The grace pause holds the clock, the motion and the expiry.
        o.Spawn(o.AttentionElapsed - CoreSettings.Current.AttentionLifespan - 0.5);
        typeof(MandatoryVideoOverlay).GetField("_gracePaused", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(o, true);
        o.PausePlaybackClocks();
        var held = o.AttentionElapsed;
        Thread.Sleep(40);
        Assert.Equal(held, o.AttentionElapsed);
        o.AttentionFrame(TimeSpan.FromSeconds(11));
        Assert.Equal(1, o.LiveTargets);
        Assert.Empty(o.GazeTargets);   // nothing scores behind the Resume card
    });

    /// <summary>d4 B1: the browser page's attention click is refused only during a grace pause, as WPF
    /// BrowserAttentionTarget.Hit (AttentionTargets.cs:589-591); the voice hold is the page's own business.</summary>
    [Fact]
    public void The_browser_click_gate_is_the_grace_pause_alone()
    {
        var src = System.IO.File.ReadAllText(System.IO.Path.Combine(RepoRoot(), "CCP.Avalonia", "Views", "Overlays", "MandatoryVideoOverlay.Browser.cs"));
        Assert.Contains("else if (!_gracePaused) target?.Hit();", src);
        Assert.DoesNotContain("!_gracePaused && !PrimaryPaused) target?.Hit()", src);
    }

    /// <summary>d4 B2: WPF FloatingFirstFrame.Decide (Floating/FloatingSpawn.cs:35-44) runs on the page's HTML "playing"
    /// event, which a slow remote clip does not raise while it buffers, so the window is skipped 4 s after the page took
    /// the load and never shown black. LibVLC says Playing while it still buffers with a still clock: that is not
    /// "playing" yet, so the clip is skipped at the budget; once the clock moves it counts from when it began to.</summary>
    [Fact]
    public void A_buffering_clip_with_a_still_clock_is_skipped_at_the_budget()
    {
        long? at = null; long advanced = 0, last = -1;
        foreach (var ms in new long[] { 0, 250, 500, 1000, 2000, 3000, 3999, 4000 })
        {
            MandatoryVideoOverlay.NoteRevealProgress(true, ms, 0, ref at, ref advanced, ref last);   // Playing, clock at 0
            var verdict = ConditioningControlPanel.Services.Video.MandatoryVideoPresentation.DecideFirstFrame(false,
                at is { } a ? ms - a : null, advanced, ms);
            Assert.Equal(ms < 4000 ? ConditioningControlPanel.Services.Video.MandatoryVideoPresentation.FirstFrameVerdict.Wait
                : ConditioningControlPanel.Services.Video.MandatoryVideoPresentation.FirstFrameVerdict.Skip, verdict);
        }
        Assert.Null(at);

        // The clock starts moving at 3.5 s: playing from then (back-dated by the step), shown at the budget.
        (at, advanced, last) = (null, 0, -1);
        MandatoryVideoOverlay.NoteRevealProgress(true, 3250, 0, ref at, ref advanced, ref last);
        MandatoryVideoOverlay.NoteRevealProgress(true, 3500, 0, ref at, ref advanced, ref last);
        MandatoryVideoOverlay.NoteRevealProgress(true, 3750, 250, ref at, ref advanced, ref last);
        Assert.Equal(3500, at);
        Assert.Equal(250, advanced);
        MandatoryVideoOverlay.NoteRevealProgress(true, 4000, 300, ref at, ref advanced, ref last);
        Assert.Equal(ConditioningControlPanel.Services.Video.MandatoryVideoPresentation.FirstFrameVerdict.Reveal,
            ConditioningControlPanel.Services.Video.MandatoryVideoPresentation.DecideFirstFrame(false, 4000 - at, advanced, 4000));
    }

    /// <summary>d4 NOT READ, VideoControlsOverlay.cs:34-37 and :238-253: the mute and close rounds carry WPF's own 12 DIP
    /// drawings (a filled speaker with waves or a cross, a stroked X), not font icons. Still: C:/Projects/ccp-p9-proof/z4/.</summary>
    [Fact]
    public Task The_video_buttons_draw_the_wpf_glyphs() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        var wpf = System.IO.File.ReadAllText(System.IO.Path.Combine(RepoRoot(), "ConditioningControlPanel", "Windows", "VideoControlsOverlay.cs"));
        foreach (var (name, data) in new[] { ("SpeakerData", MandatoryVideoOverlay.VideoButtons.SpeakerData), ("WavesData", MandatoryVideoOverlay.VideoButtons.WavesData),
                     ("MutedData", MandatoryVideoOverlay.VideoButtons.MutedData), ("CloseData", MandatoryVideoOverlay.VideoButtons.CloseData) })
            Assert.Contains($"private const string {name} = \"{data}\";", wpf);

        var plain = new MandatoryVideoOverlay.VideoButtons(() => { }, () => { });
        var muted = new MandatoryVideoOverlay.VideoButtons(() => { }, () => { });
        muted.SetMuted(true);
        Assert.False(plain.ShowsMuted);
        Assert.True(muted.ShowsMuted);
        Assert.Equal((1.6, global::Avalonia.Media.PenLineCap.Round, global::Avalonia.Media.Stretch.None, 12.0),
            (plain.MuteMark.StrokeThickness, plain.MuteMark.StrokeLineCap, plain.MuteMark.Stretch, plain.MuteMark.Width));
        muted.SetMuted(false);
        Assert.False(muted.ShowsMuted);
        muted.SetMuted(true);

        plain.Row.IsVisible = muted.Row.IsVisible = true;
        plain.Row.HorizontalAlignment = muted.Row.HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Left;
        var window = new global::Avalonia.Controls.Window
        {
            Width = 90, Height = 80,
            Content = new global::Avalonia.Controls.StackPanel
            {
                Background = new global::Avalonia.Media.SolidColorBrush(global::Avalonia.Media.Color.FromRgb(0x5A, 0x6E, 0x88)),
                Children = { plain.Row, muted.Row },
            },
        };
        window.Show();
        try
        {
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            if (System.IO.Directory.Exists("C:/Projects"))
            {
                System.IO.Directory.CreateDirectory("C:/Projects/ccp-p9-proof/z4");
                using var rtb = new global::Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(360, 320), new Vector(384, 384));
                rtb.Render(window);
                rtb.Save("C:/Projects/ccp-p9-proof/z4/video-buttons-unmuted-muted.png");
            }
        }
        finally { window.Close(); }
        return Task.CompletedTask;
    });

    /// <summary>d4 NOT READ, VideoService.cs:937-945: WPF's engine runs with --no-video-title-show; the two mandatory players
    /// here (primary and floating) turn the title off themselves, as the shared engine's options are pinned elsewhere.</summary>
    [Fact]
    public void Every_mandatory_player_opens_without_the_file_name_title()
    {
        var root = System.IO.Path.Combine(RepoRoot(), "CCP.Avalonia", "Views", "Overlays");
        var primary = System.IO.File.ReadAllText(System.IO.Path.Combine(root, "MandatoryVideoOverlay.cs"));
        var floating = System.IO.File.ReadAllText(System.IO.Path.Combine(root, "MandatoryVideoOverlay.FloatingInstances.cs"));
        Assert.Contains("player.SetVideoTitleDisplay(LibVLCSharp.Shared.Position.Disable, 0);", primary);
        foreach (var source in new[] { primary, floating })
        {
            var opened = System.Text.RegularExpressions.Regex.Matches(source, @"new MediaPlayer\(vlc!?\)").Count;
            var untitled = System.Text.RegularExpressions.Regex.Matches(source, @"Untitled\(new MediaPlayer\(vlc!?\)").Count;
            Assert.True(opened > 0 && opened == untitled, "every mandatory player is opened through Untitled");
        }
    }

    internal static string RepoRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir, "CCP.Avalonia", "App.axaml.cs")))
            dir = System.IO.Path.GetDirectoryName(dir);
        return dir ?? throw new InvalidOperationException("repo root not found");
    }
}
