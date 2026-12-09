using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models.Deeper;
using ConditioningControlPanel.Services.Deeper;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

public class MandatoryVideoEnhancementTests
{
    // WPF MainWindow.DeeperTab.cs:418-432 writes the nudge's English inline; this head's keys read the same words.
    [Fact]
    public void TheNudgeReadsWpfsEnglish()
    {
        var root = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Here())!, "..", ".."));
        var wpf = File.ReadAllText(Path.Combine(root, "ConditioningControlPanel", "MainWindow", "MainWindow.DeeperTab.cs"));
        var en = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(Path.Combine(root, "CCP.Core", "Localization", "Languages", "en.json")));
        string En(string key) => (string)en[key]!;
        Assert.Contains("sb.Append(\"Some videos in your mandatory video folder have enhancements \");\n"
            .Replace("\n", ""), wpf.Replace("\r", ""));
        Assert.Equal("Some videos in your mandatory video folder have enhancements (synced flashes, haptics, overlays and more).",
            En("deeper_nudge_intro"));
        Assert.Contains("sb.Append(\"(synced flashes, haptics, overlays and more).\\n\\n\");", wpf);
        foreach (var key in new[] { "deeper_nudge_enhance_off", "deeper_nudge_webcam_off", "deeper_nudge_yes_both",
                     "deeper_nudge_yes_enhance", "deeper_nudge_yes_webcam", "deeper_nudge_ask_enhance" })
        {
            var text = En(key).Replace("Would you like to turn ", "");
            Assert.Contains(text, wpf);
        }
    }

    private static string Here([System.Runtime.CompilerServices.CallerFilePath] string path = "") => path;

    private static TimelineItem Rule(EnhancementTrigger trigger) => new() { Kind = TimelineItemKind.Rule, Trigger = trigger, CooldownMs = 0,
        Action = new TriggerEffectAction { EffectType = EffectTypes.Flash, DurationMs = 500 } };

    // One sidecar-enhanced clip on the injected decoder; every static it sets is restored.
    private static void WithClip(Action<MandatoryVideoOverlay, string, Clock, Counter, Decoder> body, params TimelineItem[] items) => AvaloniaTestDispatcher.Run(() =>
    {
        var dir = Path.Combine(Path.GetTempPath(), "ccp-enh-" + Guid.NewGuid());
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "clip.webm");
        var e = new Enhancement { MediaType = MediaTypes.Video, Metadata = new EnhancementMetadata { Name = "test", Creator = "test" } };
        e.TimelineItems.AddRange(items);
        File.WriteAllText(Path.Combine(dir, "clip.ccpenh.json"), EnhancementSerializer.Save(e));
        var settings = CoreSettings.Current;
        var saved = (settings.VideoEnhanceIfPossible, settings.AttentionChecksEnabled, settings.VideoMaxDurationSeconds);
        var oldDispatcher = EnhancementHostService.DispatcherFactory;
        var oldWebcam = EnhancementHostService.WebcamProvider;
        var oldPost = CoreDispatch.PostProvider;
        var oldFreeze = CoreSubliminal.BambiFreezeProvider;
        var clock = new Clock();
        var recorder = new Counter();
        var decoder = new Decoder();
        var overlay = new MandatoryVideoOverlay(() => decoder);
        overlay.Scheduler = new MandatoryVideoScheduler(overlay, clock, () => new[] { path });
        try
        {
            EnhancementHostService.DispatcherFactory = () => recorder;
            EnhancementHostService.WebcamProvider = null;
            CoreDispatch.PostProvider = action => action();
            CoreSubliminal.BambiFreezeProvider = null;
            (settings.VideoEnhanceIfPossible, settings.AttentionChecksEnabled, settings.VideoMaxDurationSeconds) = (true, false, 0);
            body(overlay, path, clock, recorder, decoder);
        }
        finally
        {
            overlay.CloseAll();
            CoreDispatch.PostProvider = oldPost;
            CoreSubliminal.BambiFreezeProvider = oldFreeze;
            EnhancementHostService.DispatcherFactory = oldDispatcher;
            EnhancementHostService.WebcamProvider = oldWebcam;
            (settings.VideoEnhanceIfPossible, settings.AttentionChecksEnabled, settings.VideoMaxDurationSeconds) = saved;
            Directory.Delete(dir, true);
        }
    });

    private static void WaitForPlayback(MandatoryVideoOverlay overlay)
    {
        Assert.True(SpinWait.SpinUntil(() =>
        {
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            return overlay.PlaybackActive;
        }, TimeSpan.FromSeconds(3)), "Playback did not start");
    }

    [Fact]
    public void SidecarBindsOnlyWhenEnabledAndStopsOnEveryCleanup() => WithClip((overlay, path, clock, recorder, _) =>
    {
        CoreSettings.Current.VideoEnhanceIfPossible = false;
        overlay.Show(path, false);
        Assert.False(overlay.EnhancementRunning);
        overlay.ReportPlaybackTime(1500);
        Assert.Equal(0, recorder.Fired);
        overlay.CloseAll();

        CoreSettings.Current.VideoEnhanceIfPossible = true;
        Assert.True(overlay.Scheduler.Trigger(strictOverride: false, path: path));
        clock.Fire(); // pre-roll completes and starts the fake decoder
        WaitForPlayback(overlay);
        Assert.True(overlay.EnhancementRunning);
        overlay.ReportPlaybackTime(1500);
        Assert.Equal(1, recorder.Fired);
        overlay.OnNaturalVideoEnd();
        overlay.ReportPlaybackTime(2500);
        Assert.Equal(1, recorder.Fired);

        overlay.Show(path, false);
        WaitForPlayback(overlay);
        overlay.ReportPlaybackTime(1500);
        Assert.Equal(2, recorder.Fired);
        overlay.Scheduler.Stop(); // what CoreEngine.Stop (CoreEngine.cs:94) runs on Stop and panic
        overlay.ReportPlaybackTime(2500);
        Assert.Equal(2, recorder.Fired);

        EnhancementHostService.DispatcherFactory = null;
        overlay.Show(path, false);
        WaitForPlayback(overlay);
        Assert.False(overlay.EnhancementRunning);
        overlay.ReportPlaybackTime(1500);
        Assert.Equal(2, recorder.Fired);
    }, Rule(new TimeReachedTrigger { Time = 1 }), Rule(new TimeReachedTrigger { Time = 2 }));

    [Fact]
    public void BoundEnhancementTurnsTheLengthGuillotineIntoAStallWatch() => WithClip((overlay, path, clock, _, decoder) =>
    {
        // The safety deadline runs on the overlay's wall clock; played time follows it here.
        var wall = new WallClock();
        overlay.Time = wall;
        var start = wall.GetUtcNow();
        void Play(bool enhance)
        {
            CoreSettings.Current.VideoEnhanceIfPossible = enhance;
            start = wall.GetUtcNow();
            Assert.True(overlay.Scheduler.Trigger(strictOverride: false, path: path));
            clock.Fire();
            WaitForPlayback(overlay);
            Assert.Equal(enhance, overlay.EnhancementRunning);
        }
        bool At(double seconds, long ms)
        {
            wall.Now = start.AddSeconds(seconds);
            overlay.PlayedSkew = seconds;
            decoder.Time = ms;
            overlay.GuardTick();
            return overlay.Scheduler.IsPlaying;
        }
        var grace = MandatoryVideoOverlay.EnhancementStallGraceSeconds;

        // WPF VideoService.cs:6870: a looping enhancement outlives length + 5 s while the playhead moves.
        Play(enhance: true);
        Assert.True(At(1, 500));   // the first tick that knows the length arms the 60 + 5 s deadline
        Assert.True(At(66, 1000));
        Assert.True(At(150, 2000));
        Assert.True(At(150 + grace - 1, 2000));
        Assert.False(At(150 + grace, 2000)); // 90 s without progress

        // WPF #874: a clock that never reports is not progress, so it still reaches the end.
        Play(enhance: true);
        Assert.True(At(1, -1));
        Assert.True(At(66, -1));
        Assert.False(At(grace, -1));

        // No enhancement bound: the plain guillotine at length + 5 s (the Decoder is 60 s long).
        Play(enhance: false);
        Assert.True(At(1, 500));
        Assert.True(At(64, 1000));
        Assert.False(At(66, 2000));
    });

    [Fact]
    public void GazeRulesHitTheContainFitVideoBoxOnScreen() => WithClip((overlay, path, clock, recorder, _) =>
    {
        // The mandatory video binds the browser card's tracker adapter (BrowserEnhancementWebcam), not WebcamProvider.
        var tracker = ConditioningControlPanel.Avalonia.Platform.WebcamTracker.Instance;
        Assert.True(overlay.Scheduler.Trigger(strictOverride: false, path: path));
        clock.Fire();
        var surface = overlay.Build(null, false);
        ((System.Collections.Generic.List<MandatoryVideoOverlay.Surface>)overlay.Surfaces).Add(surface);
        surface.Window.Show();
        surface.Video.Source = new global::Avalonia.Media.Imaging.WriteableBitmap(new global::Avalonia.PixelSize(160, 90),
            new global::Avalonia.Vector(96, 96), global::Avalonia.Platform.PixelFormat.Bgra8888, global::Avalonia.Platform.AlphaFormat.Opaque);
        surface.Window.UpdateLayout();

        // A 16:9 picture in a 4:3 window: full width, letterboxed top and bottom (WPF FitContain).
        var origin = global::Avalonia.VisualExtensions.PointToScreen(surface.Window, default);
        var (w, h) = (surface.Window.ClientSize.Width, surface.Window.ClientSize.Height);
        Assert.True(w / h < 16.0 / 9);
        var bar = (h - w * 9 / 16) / 2;
        Assert.Equal(new PlaybackRect(origin.X, origin.Y + bar, w, w * 9 / 16), MandatoryVideoOverlay.ScreenRect(surface.Video));
        void Look(double x, double y) { tracker.RaiseGazeForTest(origin.X + x, origin.Y + y); tracker.RaiseGazeForTest(origin.X + x, origin.Y + y); }
        Look(w / 2, bar / 2);   // the bar above the picture
        Assert.Equal(0, recorder.Fired);
        Look(w / 2, h / 2);     // inside the picture
        Assert.Equal(1, recorder.Fired);
    }, Rule(new GazeTargetTrigger { MinDwellMs = 0 }));

    [Fact]
    public Task BrowserMetaFitsGazeToThePicture() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        using var rig = new MandatoryVideoBrowserTests.Rig();
        await rig.Open(strict: false);
        var overlay = MandatoryVideoOverlay.Instance;
        var page = overlay.Browser!.Views[0];
        page.View.OnNavigationCompleted(global::ConditioningControlPanel.Avalonia.Platform.BrowserVideoSurface.Page);
        var outer = MandatoryVideoOverlay.ScreenRect(overlay.Surfaces[0].Picture);
        Assert.Equal(outer, overlay.VideoScreenRect());
        MandatoryVideoBrowserTests.Send(page, new { type = "meta", durationMs = 0, width = 160, height = 90 });
        var actual = overlay.VideoScreenRect();
        var w = Math.Min(outer.Width, outer.Height * 16.0 / 9);
        var h = w * 9 / 16;
        Assert.Equal(new PlaybackRect(outer.X + (outer.Width - w) / 2, outer.Y + (outer.Height - h) / 2, w, h), actual);
        MandatoryVideoBrowserTests.Send(page, new { type = "meta", durationMs = 0, width = 0, height = 0 });
        Assert.Equal(actual, overlay.VideoScreenRect());
        overlay.CloseAll();
        Assert.Equal(PlaybackRect.Empty, overlay.VideoScreenRect());
    });

    [Fact]
    public Task EngineStartNudgeHonoursGatesConsentAndDontAskAgain() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var s = CoreSettings.Current;
        var saved = (s.MandatoryVideosEnabled, s.SkipMandatoryVideoEnhanceNudge, s.VideoEnhanceIfPossible);
        var (shown, scan, dialog, lockdown) = (MainShellWindow.VideoEnhanceNudgeShown, MainShellWindow.VideoEnhanceScan,
            MainShellWindow.VideoEnhanceNudgeDialog, LockdownService.Current);
        var queue = MainShellWindow.QueueVideoNudge;
        Task queued = Task.CompletedTask;
        var asked = new System.Collections.Generic.List<(string Body, string Yes)>();
        (bool, bool) answer = default;
        var running = true;
        var webcamStarts = 0;
        var result = new MandatoryVideoEnhancementScanner.ScanResult(true, false);
        async Task Nudge() { await MainShellWindow.MaybePromptMandatoryVideoEnhancement(null, () => running, () => false, () => webcamStarts++); await queued; }
        void Reset(bool webcam) { MainShellWindow.VideoEnhanceNudgeShown = false; result = new(true, webcam); asked.Clear(); }
        try
        {
            MainShellWindow.QueueVideoNudge = (_, _, show) => queued = show();
            MainShellWindow.VideoEnhanceScan = _ => result;
            MainShellWindow.VideoEnhanceNudgeDialog = (_, body, yes) => { asked.Add((body, yes)); return Task.FromResult(answer); };
            (s.MandatoryVideosEnabled, s.SkipMandatoryVideoEnhanceNudge, s.VideoEnhanceIfPossible) = (true, false, false);

            // Not now leaves enhancement off; the nudge is once per launch.
            Reset(webcam: false);
            await Nudge();
            Assert.Equal(Loc.Get("deeper_nudge_yes_enhance"), Assert.Single(asked).Yes);
            Assert.Contains(Loc.Get("deeper_nudge_enhance_off"), asked[0].Body);
            Assert.False(s.VideoEnhanceIfPossible);
            await Nudge();
            Assert.Single(asked);

            // Lockdown and an engine that stopped during the scan never ask.
            Reset(webcam: false);
            var ld = LockdownService.Current = new LockdownService();
            ld.Activate(TimeSpan.FromMinutes(5));
            try { await Nudge(); } finally { ld.Deactivate(); }
            running = false;
            await Nudge();
            Assert.Empty(asked);
            running = true;

            // Yes enables enhancement and routes the webcam through the consent flow.
            Reset(webcam: true);
            answer = (true, false);
            await Nudge();
            Assert.Equal(Loc.Get("deeper_nudge_yes_both"), Assert.Single(asked).Yes);
            Assert.True(s.VideoEnhanceIfPossible);
            Assert.Equal(1, webcamStarts);

            // Don't ask again on Not now stops the question without starting anything.
            Reset(webcam: true);
            answer = (false, true);
            await Nudge();
            Assert.Equal(Loc.Get("deeper_nudge_yes_webcam"), Assert.Single(asked).Yes);
            Assert.True(s.SkipMandatoryVideoEnhanceNudge);
            Assert.Equal(1, webcamStarts);
            Reset(webcam: true);
            await Nudge();
            Assert.Empty(asked);

            // An answer given while the dialog was open stands, as in WPF, even if a Lockdown began meanwhile.
            (s.SkipMandatoryVideoEnhanceNudge, s.VideoEnhanceIfPossible) = (false, false);
            Reset(webcam: true);
            answer = (true, true);
            MainShellWindow.VideoEnhanceNudgeDialog = (_, body, yes) =>
            {
                asked.Add((body, yes));
                (LockdownService.Current = new LockdownService()).Activate(TimeSpan.FromMinutes(5));
                return Task.FromResult(answer);
            };
            try { await Nudge(); } finally { LockdownService.Current?.Deactivate(); }
            Assert.Single(asked);
            Assert.True(s.VideoEnhanceIfPossible);
            Assert.True(s.SkipMandatoryVideoEnhanceNudge);
            Assert.Equal(2, webcamStarts);
        }
        finally
        {
            MainShellWindow.QueueVideoNudge = queue;
            (s.MandatoryVideosEnabled, s.SkipMandatoryVideoEnhanceNudge, s.VideoEnhanceIfPossible) = saved;
            (MainShellWindow.VideoEnhanceNudgeShown, MainShellWindow.VideoEnhanceScan,
                MainShellWindow.VideoEnhanceNudgeDialog, LockdownService.Current) = (shown, scan, dialog, lockdown);
        }
    });

    [Fact]
    public Task NudgeQueuesAtPriority70AndPanicInvalidatesIt() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var s = CoreSettings.Current;
        var settings = (s.MandatoryVideosEnabled, s.SkipMandatoryVideoEnhanceNudge, s.VideoEnhanceIfPossible);
        var shown = MainShellWindow.VideoEnhanceNudgeShown;
        var scan = MainShellWindow.VideoEnhanceScan;
        var dialog = MainShellWindow.VideoEnhanceNudgeDialog;
        var queue = MainShellWindow.QueueVideoNudge;
        Func<Task>? pending = null;
        var calls = 0;
        try
        {
            (s.MandatoryVideosEnabled, s.SkipMandatoryVideoEnhanceNudge, s.VideoEnhanceIfPossible) = (true, false, false);
            MainShellWindow.VideoEnhanceNudgeShown = false;
            MainShellWindow.VideoEnhanceScan = _ => new(true, false);
            MainShellWindow.VideoEnhanceNudgeDialog = (_, _, _) => { calls++; return Task.FromResult((true, false)); };
            MainShellWindow.QueueVideoNudge = (key, priority, show) => { Assert.Equal("deeper-enhance-nudge", key); Assert.Equal(70, priority); pending = show; };
            await MainShellWindow.MaybePromptMandatoryVideoEnhancement(null, () => true, () => false, () => { });
            Assert.NotNull(pending);
            Assert.Equal(0, calls);
            Assert.Contains(PanicSurfaces.All, x => x.Id == "deeper-nudge");
            PanicSurfaces.All.Single(x => x.Id == "deeper-nudge").Stop(null);
            await pending!();
            Assert.Equal(0, calls);
            Assert.False(s.VideoEnhanceIfPossible);
        }
        finally
        {
            (s.MandatoryVideosEnabled, s.SkipMandatoryVideoEnhanceNudge, s.VideoEnhanceIfPossible) = settings;
            MainShellWindow.VideoEnhanceNudgeShown = shown;
            MainShellWindow.VideoEnhanceScan = scan;
            MainShellWindow.VideoEnhanceNudgeDialog = dialog;
            MainShellWindow.QueueVideoNudge = queue;
        }
    });

    // One webcam path: App seeds only the dispatcher, so the player window's own adapter
    // (EnhancementPlayerWindow.Webcam.cs WebcamProvider ??=) is never pre-empted at startup.
    [Fact]
    public void StartupSeedsTheRealDispatcherAndLeavesTheWebcamProviderAlone()
    {
        var (dispatcher, webcam) = (EnhancementHostService.DispatcherFactory, EnhancementHostService.WebcamProvider);
        try
        {
            EnhancementHostService.DispatcherFactory = null;
            EnhancementHostService.WebcamProvider = null;
            ConditioningControlPanel.Avalonia.App.SeedDeeperEnhancements();
            Assert.IsType<ConditioningControlPanel.Avalonia.Platform.Deeper.BrowserEnhancementDispatcher>(EnhancementHostService.DispatcherFactory!());
            Assert.Null(EnhancementHostService.WebcamProvider);
        }
        finally { (EnhancementHostService.DispatcherFactory, EnhancementHostService.WebcamProvider) = (dispatcher, webcam); }
    }

    [Fact]
    public void DispatcherRetiresQueuedSubliminalOnUnbind() => AvaloniaTestDispatcher.Run(() =>
    {
        var old = (CoreSubliminal.CustomShowProvider, CoreHaptics.Service, SubliminalWhisperShow.DrawNow);
        var drawn = new System.Collections.Generic.List<string>();
        try
        {
            CoreHaptics.Service = null;
            SubliminalWhisperShow.DrawNow = drawn.Add;
            CoreSubliminal.CustomShowProvider = text => SubliminalWhisperShow.Custom(text);
            var dispatcher = new ConditioningControlPanel.Avalonia.Platform.Deeper.BrowserEnhancementDispatcher();
            dispatcher.DispatchAsync(new TriggerEffectAction { EffectType = EffectTypes.Subliminal, Text = "queued" }, null!).GetAwaiter().GetResult();
            dispatcher.StopOneShotSubliminals();
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Empty(drawn);
            SubliminalWhisperShow.Draw("ambient");
            dispatcher.StopOneShotSubliminals();
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal(new[] { "ambient" }, drawn);
        }
        finally
        {
            SubliminalWhisperShow.StopAll();
            (CoreSubliminal.CustomShowProvider, CoreHaptics.Service, SubliminalWhisperShow.DrawNow) = old;
        }
    });

    private sealed class Counter : IActionDispatcher
    {
        internal int Fired;
        public Task DispatchAsync(EnhancementAction action, EnhancementDispatchContext ctx, CancellationToken ct = default)
        { Fired++; return Task.CompletedTask; }
    }
    private sealed class Decoder : IMandatoryPlayback
    {
        public long Time { get; set; }
        public long Length => 60000;
        public bool IsPlaying => true;
        public bool IsSeekable => true;
        public bool HasVideo => true;
        public void SetPause(bool paused) { }
        public void Stop() { }
        public void Dispose() { }
    }
    private sealed class WallClock : TimeProvider
    {
        internal DateTimeOffset Now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }
    private sealed class Clock : TimeProvider
    {
        private ManualTimer? _timer;
        public void Fire() => _timer!.Fire();
        public override ITimer CreateTimer(TimerCallback cb, object? state, TimeSpan due, TimeSpan period)
            => _timer = new ManualTimer(() => cb(state));
        private sealed class ManualTimer(Action fire) : ITimer
        {
            public void Fire() => fire();
            public bool Change(TimeSpan due, TimeSpan period) => true;
            public void Dispose() { }
            public ValueTask DisposeAsync() => default;
        }
    }

}
