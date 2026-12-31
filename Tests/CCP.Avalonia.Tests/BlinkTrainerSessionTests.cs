using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Skia;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Webcam;
using OpenCvSharp;
using Xunit;
using AvApp = ConditioningControlPanel.Avalonia.App;
using Window = Avalonia.Controls.Window;

namespace CCP.Avalonia.Tests;

/// <summary>A Blink Trainer session (WPF BlinkTrainerService) over a fake frame source - never a real
/// camera - and headless overlay windows: WPF's refusal order, the tile grid, the swap on a blink,
/// Stop, the page's Start/Stop + countdown + live preview, and revoke ending it all.</summary>
public sealed class BlinkTrainerSessionTests
{
    internal sealed class BlackFrames : IFrameSource
    {
        public bool Open() => true;
        public bool Read(Mat bgr) { bgr.Create(480, 640, MatType.CV_8UC3); bgr.SetTo(Scalar.All(0)); Thread.Sleep(10); return true; }
        public void Dispose() { }
    }

    [Fact]
    public void Session_RefusesInWpfOrder_TilesSwapsAndStops_AndThePageFollows()
    {
        AvaloniaTestDispatcher.Run(() =>
        {
            if (Application.Current is null)
                LabWebcamStatusTests.Setup();

            var s = CoreSettings.Current;
            var old = (s.WebcamConsentGiven, s.WebcamConsentVersion, s.BlinkTrainerFolders.ToArray(), s.BlinkTrainerMixImages, s.DualMonitorEnabled);
            var oldRevoked = (s.WebcamConsentDate, s.WebcamCalibrated, s.WebcamCalibrationMode, s.WebcamTriggersEnabled, s.FocusGameEnabled);
            var oldFactory = (WebcamTracker.SourceFactory, BlinkTrainerSession.CreateOverlays);
            var oldPremium = CoreEntitlement.HasPremiumProvider;
            var dir = Directory.CreateTempSubdirectory("ccp-blink-session-").FullName;
            Window? host = null;
            try
            {
                // A 9:16 portrait image: on a 16:9 overlay WPF tiles it ceil(3.16) = 4 across.
                using (var wb = new WriteableBitmap(new PixelSize(90, 160), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul))
                    wb.Save(Path.Combine(dir, "portrait.png"));
                using (var wb = new WriteableBitmap(new PixelSize(160, 90), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul))
                    wb.Save(Path.Combine(dir, "wide.png"));

                s.BlinkTrainerMixImages = false;
                s.BlinkTrainerFolders.Clear();
                s.WebcamConsentGiven = false;
                s.WebcamConsentVersion = "";
                CoreEntitlement.HasPremiumProvider = () => true;
                WebcamTracker.SourceFactory = () => new BlackFrames();
                var made = new List<BlinkTrainerSession.OverlayWindow>();
                BlinkTrainerSession.CreateOverlays = _ =>
                {
                    var w = new BlinkTrainerSession.OverlayWindow { Width = 1600, Height = 900 };
                    made.Add(w);
                    return new() { w };
                };

                var tab = new BlinkTrainerTabView { IsVisible = false };
                host = new Window { Width = 1400, Height = 1000, Content = tab };
                host.Show();
                tab.IsVisible = true;
                Dispatcher.UIThread.RunJobs();

                // WPF Start's order: folders, then consent, then a running tracker. Nothing is created.
                Assert.False(BlinkTrainerSession.Start(tab));
                Assert.Equal(Loc.Get("blink_trainer_error_no_folders"), BlinkTrainerSession.LastError);
                s.BlinkTrainerFolders.Add(dir);
                Assert.False(BlinkTrainerSession.Start(tab));
                Assert.Equal(Loc.Get("blink_trainer_error_no_consent"), BlinkTrainerSession.LastError);
                s.WebcamConsentGiven = true;
                s.WebcamConsentVersion = WebcamConsent.ConsentVersion;
                Assert.False(BlinkTrainerSession.Start(tab));
                Assert.Equal(Loc.Get("blink_trainer_error_webcam_not_running"), BlinkTrainerSession.LastError);
                Assert.Empty(made);
                tab.Refresh();
                Assert.Equal(BlinkTrainerStatusState.Error, tab.StatusState);
                Assert.True(tab.FindControl<Button>("BtnBlinkTrainerStartSession")!.IsEnabled);   // WPF: Error lets you retry

                // Tracker up over the fake source, then a session: one overlay, first asset shown.
                Assert.True(WebcamTracker.Instance.Start());
                Assert.True(BlinkTrainerSession.Start(tab));
                Dispatcher.UIThread.RunJobs();
                Assert.True(BlinkTrainerSession.IsRunning);
                Assert.Equal("", BlinkTrainerSession.LastError);
                var ov = Assert.Single(made);
                Assert.Equal(s.BlinkTrainerOpacity / 100.0, ov.Host.Opacity, 3);
                Assert.Single(ov.Host.Children);

                // Each blink swaps; the portrait image tiles 4 across (Core TileGrid), the wide one shows once.
                bool sawGrid = false, sawSingle = false;
                for (int i = 0; i < 20 && !(sawGrid && sawSingle); i++)
                {
                    BlinkTrainerSession.HandleBlink();
                    var child = Assert.Single(ov.Host.Children);
                    if (child is UniformGrid g) { Assert.Equal(4, g.Columns); Assert.Equal(4, g.Children.Count); sawGrid = true; }
                    else { Assert.IsType<Image>(child); sawSingle = true; }
                }
                Assert.True(sawGrid && sawSingle);

                // The page: Running, Stop label, a countdown, and the stage swapping on a blink.
                Assert.Equal(BlinkTrainerStatusState.Running, tab.StatusState);
                var start = tab.FindControl<Button>("BtnBlinkTrainerStartSession")!;
                Assert.True(start.IsEnabled);
                Assert.Equal(Loc.Get("blink_trainer_stop_session"), ((TextBlock)start.Content!).Text);
                Assert.Matches(@"\d\d:\d\d", tab.FindControl<TextBlock>("BlinkTrainerStatusText")!.Text);
                Assert.True(tab.LivePreview);
                Assert.False(tab.DemoRunning);
                Blink(tab);
                var a = tab.FindControl<Image>("BlinkTrainerStageImageA")!;
                var b = tab.FindControl<Image>("BlinkTrainerStageImageB")!;
                Assert.Equal(1, Math.Max(a.Opacity, b.Opacity));
                Assert.NotNull((a.Opacity == 1 ? a : b).Source);

                // A tier loss must still allow Stop through the real handler (WPF BlinkTrainer.cs:183).
                CoreEntitlement.HasPremiumProvider = () => false;
                tab.BtnBlinkTrainerStartSession_Click(null, new global::Avalonia.Interactivity.RoutedEventArgs());
                Assert.False(BlinkTrainerSession.IsRunning);
                Assert.Empty(BlinkTrainerSession.Windows);
                Assert.Equal(BlinkTrainerStatusState.IdleReady, tab.StatusState);
                CoreEntitlement.HasPremiumProvider = () => true;
                Assert.True(BlinkTrainerSession.Start(tab));
                tab.RevokeConsent();
                Assert.False(BlinkTrainerSession.IsRunning);
                Assert.False(WebcamTracker.Instance.IsRunning);
                Assert.False(WebcamConsent.IsCurrent(s));
            }
            finally
            {
                BlinkTrainerSession.Stop();
                WebcamTracker.Instance.Stop();
                host?.Close();
                (WebcamTracker.SourceFactory, BlinkTrainerSession.CreateOverlays) = oldFactory;
                CoreEntitlement.HasPremiumProvider = oldPremium;
                (s.WebcamConsentGiven, s.WebcamConsentVersion, _, s.BlinkTrainerMixImages, s.DualMonitorEnabled) = old;
                (s.WebcamConsentDate, s.WebcamCalibrated, s.WebcamCalibrationMode, s.WebcamTriggersEnabled, s.FocusGameEnabled) = oldRevoked;
                s.BlinkTrainerFolders.Clear();
                s.BlinkTrainerFolders.AddRange(old.Item3);
                Directory.Delete(dir, true);
            }
        });
    }

    /// <summary>A source whose Open waits on a gate: a camera still negotiating when panic lands.</summary>
    private sealed class SlowOpen : IFrameSource
    {
        public readonly ManualResetEventSlim Entered = new(false);
        public readonly ManualResetEventSlim Gate = new(false);
        public volatile bool Disposed;
        public bool Open() { Entered.Set(); Gate.Wait(TimeSpan.FromSeconds(10)); return true; }
        public bool Read(Mat bgr) { bgr.Create(480, 640, MatType.CV_8UC3); bgr.SetTo(Scalar.All(0)); Thread.Sleep(10); return true; }
        public void Dispose() => Disposed = true;
    }

    /// <summary>A stage blink, then the dispatcher pumped until its off-thread still decode has landed.</summary>
    private static void Blink(BlinkTrainerTabView tab)
    {
        tab.OnStagePreviewBlink();
        SpinWait.SpinUntil(() => { Dispatcher.UIThread.RunJobs(); return tab.LiveDecode is not { IsCompleted: false }; }, 10_000);
    }


    /// <summary>WPF cdda883ac (ccp-bugs #1512, MainWindow.BlinkTrainer.cs:529-598): the stage's still decodes
    /// off the UI thread, so the blink returns before it lands, and a decode overtaken by a newer pick
    /// (here a video) is dropped instead of covering it.</summary>
    [Fact]
    public void Stage_DecodesAStillOffTheUiThread_AndDropsAStaleOne()
    {
        WithSession((dir, _) =>
        {
            var oldPremium = CoreEntitlement.HasPremiumProvider;
            var oldVideos = CoreSettings.Current.BlinkTrainerIncludeVideos;
            CoreSettings.Current.BlinkTrainerIncludeVideos = true;
            File.WriteAllBytes(Path.Combine(dir, "clip.mp4"), new byte[] { 0 });   // never decoded: LibVLC is not set up here
            CoreEntitlement.HasPremiumProvider = () => true;
            var tab = new BlinkTrainerTabView { IsVisible = false };
            var host = new Window { Width = 1400, Height = 1000, Content = tab };
            host.Show();
            try
            {
                tab.IsVisible = true;
                Dispatcher.UIThread.RunJobs();
                var a = tab.FindControl<Image>("BlinkTrainerStageImageA")!;
                var b = tab.FindControl<Image>("BlinkTrainerStageImageB")!;
                Blink(tab);
                if (tab.StageVideoPath == null) Blink(tab);   // two assets alternate: now on the video
                Assert.NotNull(tab.StageVideoPath);

                tab.OnStagePreviewBlink();   // the still: the handler returns before it is decoded
                Assert.NotNull(tab.StageVideoPath);   // WPF stops the video only once the still has landed
                Assert.NotNull(tab.LiveDecode);
                Assert.False(tab.LiveDecode!.IsCompleted);
                Assert.Equal(0, Math.Max(a.Opacity, b.Opacity));

                Blink(tab);   // the video pick comes first; the still's late landing is dropped
                Assert.True(tab.LiveDecode!.IsCompleted);
                Assert.NotNull(tab.StageVideoPath);
                Assert.Equal(0, Math.Max(a.Opacity, b.Opacity));
            }
            finally
            {
                host.Close();
                CoreEntitlement.HasPremiumProvider = oldPremium;
                CoreSettings.Current.BlinkTrainerIncludeVideos = oldVideos;
            }
        });
    }

    /// <summary>One sandboxed run with consent, a folder, a fake camera and headless overlays; restores everything.</summary>
    private static void WithSession(Action<string, List<BlinkTrainerSession.OverlayWindow>> body)
        => WithSessionAsync((d, m) => { body(d, m); return System.Threading.Tasks.Task.CompletedTask; }).GetAwaiter().GetResult();

    private static System.Threading.Tasks.Task WithSessionAsync(Func<string, List<BlinkTrainerSession.OverlayWindow>, System.Threading.Tasks.Task> body) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null)
            LabWebcamStatusTests.Setup();
        var s = CoreSettings.Current;
        var old = (s.WebcamConsentGiven, s.WebcamConsentVersion, s.WebcamConsentDate, s.WebcamCalibrated, s.WebcamCalibrationMode,
            s.WebcamTriggersEnabled, s.FocusGameEnabled, s.BlinkTrainerFolders.ToArray(), s.BlinkTrainerDurationMinutes);
        var oldFactory = (WebcamTracker.SourceFactory, BlinkTrainerSession.CreateOverlays);
        var dir = Directory.CreateTempSubdirectory("ccp-blink-extra-").FullName;
        try
        {
            using (var wb = new WriteableBitmap(new PixelSize(16, 9), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul))
                wb.Save(Path.Combine(dir, "a.png"));
            s.BlinkTrainerFolders.Clear();
            s.BlinkTrainerFolders.Add(dir);
            s.WebcamConsentGiven = true;
            s.WebcamConsentVersion = WebcamConsent.ConsentVersion;
            WebcamTracker.SourceFactory = () => new BlackFrames();
            var made = new List<BlinkTrainerSession.OverlayWindow>();
            BlinkTrainerSession.CreateOverlays = _ => { var w = new BlinkTrainerSession.OverlayWindow(); made.Add(w); return new() { w }; };
            await body(dir, made);
        }
        finally
        {
            BlinkTrainerSession.Stop();
            WebcamTracker.Instance.Stop();
            (WebcamTracker.SourceFactory, BlinkTrainerSession.CreateOverlays) = oldFactory;
            (s.WebcamConsentGiven, s.WebcamConsentVersion, s.WebcamConsentDate, s.WebcamCalibrated, s.WebcamCalibrationMode,
                s.WebcamTriggersEnabled, s.FocusGameEnabled, _, s.BlinkTrainerDurationMinutes) = old;
            s.BlinkTrainerFolders.Clear();
            s.BlinkTrainerFolders.AddRange(old.Item8);
            Directory.Delete(dir, true);
        }
    });

    private static bool WaitUntil(Func<bool> done, int ms = 8000)
    {
        for (var sw = System.Diagnostics.Stopwatch.StartNew(); sw.ElapsedMilliseconds < ms; Thread.Sleep(20))
        {
            Dispatcher.UIThread.RunJobs();
            if (done()) return true;
        }
        return done();
    }

    // 1x1, two frames (red, then blue), 100 ms each; the MiniPlayerPreviewTests fixture.
    private static readonly byte[] TwoFrameGif =
    {
        0x47, 0x49, 0x46, 0x38, 0x39, 0x61, 0x01, 0x00, 0x01, 0x00, 0x80, 0x00, 0x00,
        0xFF, 0x00, 0x00, 0x00, 0x00, 0xFF,
        0x21, 0xFF, 0x0B, 0x4E, 0x45, 0x54, 0x53, 0x43, 0x41, 0x50, 0x45, 0x32, 0x2E, 0x30, 0x03, 0x01, 0x00, 0x00, 0x00,
        0x21, 0xF9, 0x04, 0x00, 0x0A, 0x00, 0x00, 0x00,
        0x2C, 0x00, 0x00, 0x00, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00, 0x02, 0x02, 0x44, 0x01, 0x00,
        0x21, 0xF9, 0x04, 0x00, 0x0A, 0x00, 0x00, 0x00,
        0x2C, 0x00, 0x00, 0x00, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00, 0x02, 0x02, 0x4C, 0x01, 0x00,
        0x3B,
    };

    /// <summary>WPF BuildTile -> AnimatedWebp.AttachAnimation: a GIF tile loops on the overlay; Stop drops the loop.</summary>
    [Theory]
    [InlineData(".gif")]
    [InlineData(".webp")]
    public async System.Threading.Tasks.Task AnimatedAsset_LoopsOnTheOverlay_AndStopDropsTheLoop(string extension)
    {
        await WithSessionAsync(async (dir, made) =>
        {
            File.Delete(Path.Combine(dir, "a.png"));
            // Two lossless WebP frames, red then blue, 100 ms each.
            var webp = Convert.FromBase64String("UklGRoQAAABXRUJQVlA4WAoAAAACAAAAAAAAAAAAQU5JTQYAAAAAAAAAAABBTk1GKAAAAAAAAAAAAAAAAAAAAGQAAAJWUDhMDwAAAC8AAAAABxD9j/4HIqL/AQBBTk1GKAAAAAAAAAAAAAAAAAAAAGQAAABWUDhMDwAAAC8AAAAABxDR//4HIqL/AQA=");
            File.WriteAllBytes(Path.Combine(dir, "loop" + extension), extension == ".gif" ? TwoFrameGif : webp);
            Assert.True(WebcamTracker.Instance.Start());
            Assert.True(BlinkTrainerSession.Start(new Window()));
            await BlinkTrainerSession.AnimationDecode;
            Dispatcher.UIThread.RunJobs();
            Assert.True(BlinkTrainerSession.AnimatedTiles > 0);
            var child = Assert.Single(Assert.Single(made).Host.Children);
            var tile = child as Image ?? ((UniformGrid)child).Children.OfType<Image>().First();
            var shown = tile.Source;
            BlinkTrainerSession.StepAnimations();
            Assert.NotNull(tile.Source);
            Assert.NotSame(shown, tile.Source);
            BlinkTrainerSession.Stop();
            Assert.Equal(0, BlinkTrainerSession.AnimatedTiles);
        });
    }

    [Fact]
    public async System.Threading.Tasks.Task StopDuringDecode_DropsLateFrames_AndDoesNotRestartTheLoop()
    {
        await WithSessionAsync(async (dir, made) =>
        {
            File.Delete(Path.Combine(dir, "a.png"));
            File.WriteAllBytes(Path.Combine(dir, "loop.gif"), TwoFrameGif);
            using var entered = new System.Threading.ManualResetEventSlim();
            using var release = new System.Threading.ManualResetEventSlim();
            var old = BlinkTrainerSession.AnimationDecodeEntered;
            try
            {
                BlinkTrainerSession.AnimationDecodeEntered = () =>
                {
                    entered.Set();
                    Assert.True(release.Wait(TimeSpan.FromSeconds(10)));
                };
                Assert.True(WebcamTracker.Instance.Start());
                Assert.True(BlinkTrainerSession.Start(new Window()));
                Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));
                var child = Assert.Single(Assert.Single(made).Host.Children);
                var tile = child as Image ?? ((UniformGrid)child).Children.OfType<Image>().First();
                BlinkTrainerSession.Stop();
                Assert.False(BlinkTrainerSession.IsRunning);
                release.Set();
                await BlinkTrainerSession.AnimationDecode.WaitAsync(TimeSpan.FromSeconds(10));
                Assert.Null(tile.Source);
                Assert.Empty(BlinkTrainerSession.Windows);
                Assert.Equal(0, BlinkTrainerSession.AnimatedTiles);
            }
            finally
            {
                release.Set();
                try { await BlinkTrainerSession.AnimationDecode.WaitAsync(TimeSpan.FromSeconds(10)); }
                finally { BlinkTrainerSession.AnimationDecodeEntered = old; }
            }
        });
    }

    /// <summary>WPF BlinkTrainerService.Start -> SeasonRecapService.TrackFeature(BlinkTrainer): the e_bl day-log event.</summary>
    [Fact]
    public void SessionStart_CreditsTheBlinkDayLogEvent()
    {
        WithSession((dir, _) =>
        {
            var prop = typeof(AvApp).GetProperty("FeatureDayLog", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
            var oldLog = prop.GetValue(null);
            using var log = new FeatureDayLogService(() => null, Path.Combine(dir, "feature_day_log.json"));
            prop.SetValue(null, log);
            try
            {
                Assert.True(WebcamTracker.Instance.Start());
                Assert.True(BlinkTrainerSession.Start(new Window()));
                var today = DateTime.Today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
                Assert.Equal(1, log.Log.GetOrAddDay(today).Get("e_bl"));
            }
            finally
            {
                BlinkTrainerSession.Stop();
                prop.SetValue(null, oldLog);
            }
        });
    }

    [Fact]
    public void SessionScreens_ExplicitPickWinsOverDual_AndUnpluggedPickUsesPrimary() => AvaloniaTestDispatcher.Run(() =>
    {
        LabWebcamStatusTests.Setup();
        var template = new Window().Screens.All.First();
        Screen Display(int x, bool primary)
        {
            var screen = (Screen)typeof(object).GetMethod("MemberwiseClone", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(template, null)!;
            typeof(Screen).GetProperty(nameof(Screen.IsPrimary))!.SetValue(screen, primary);
            typeof(Screen).GetProperty(nameof(Screen.DisplayName))!.SetValue(screen, $"display-{x}");
            return screen;
        }
        var primary = Display(0, true);
        var second = Display(1920, false);
        var screens = new[] { second, primary };
        Assert.Equal(new[] { second }, BlinkTrainerSession.ResolveScreens(screens, WebcamScreens.Name(second), true));
        Assert.Equal(new[] { primary }, BlinkTrainerSession.ResolveScreens(screens, "unplugged", true));
        Assert.Equal(screens, BlinkTrainerSession.ResolveScreens(screens, "Primary", true));
        Assert.Equal(new[] { primary }, BlinkTrainerSession.ResolveScreens(screens, "Primary", false));
        Assert.Empty(BlinkTrainerSession.ResolveScreens(Array.Empty<Screen>(), "unplugged", true));
    });

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void RefusedOverlayClosesEarlierScreens(bool passive, bool throws) => AvaloniaTestDispatcher.Run(() =>
    {
        LabWebcamStatusTests.Setup();
        var bounds = new PixelRect(0, 0, 640, 480);
        var second = new PixelRect(640, 0, 640, 480);
        var screens = new[] { MultiMonitorResultTests.MakeScreen(1, bounds, bounds, true),
            MultiMonitorResultTests.MakeScreen(1, second, second, false) };
        var attempted = new List<Window>();
        var events = new List<string>();
        var shown = BlinkTrainerSession.ShowOverlays(screens, w =>
        {
            attempted.Add(w);
            events.Add(w.IsVisible ? "late" : "input");
            w.Opened += (_, _) => events.Add("open");
            if (attempted.Count == 1) return true;
            if (throws) throw new PlatformNotSupportedException();
            return passive;
        }, w =>
        {
            events.Add(w.IsVisible ? "transparency" : "early");
            return attempted.Count == 1;
        });
        Assert.Empty(shown);
        Assert.All(attempted, w => Assert.False(w.IsVisible));
        Assert.Equal(passive ? new[] { "input", "open", "transparency", "input", "open", "transparency" }
                             : new[] { "input", "open", "transparency", "input" }, events);
    });

    [Fact]
    public void Revoke_DeletesTheCalibrationFile()
    {
        WithSession((_, _) =>
        {
            File.WriteAllText(WebcamCalibrationData.FilePath, "{}");   // CorePaths.UserData is the test sandbox
            WebcamTracker.RevokeConsent();
            Assert.False(File.Exists(WebcamCalibrationData.FilePath));
            Assert.False(WebcamConsent.IsCurrent(CoreSettings.Current));
        });
    }

    /// <summary>WPF BlinkTrainerService Start :152-165, BuildAspectCache :636-652 and ApplyAssetMixed :472-486:
    /// every image's aspect is measured in the background from the start, and mix mode fills the extra cells from
    /// the lead's aspect bucket without replacement, repeating only once the bucket runs out.</summary>
    [Fact]
    public async System.Threading.Tasks.Task MixMode_WarmsEveryAspect_AndSamplesTheBucketWithoutReplacement()
    {
        await WithSessionAsync(async (dir, _) =>
        {
            void Png(string name, int w, int h)
            {
                using var wb = new WriteableBitmap(new PixelSize(w, h), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
                wb.Save(Path.Combine(dir, name));
            }
            File.Delete(Path.Combine(dir, "a.png"));
            foreach (var n in new[] { "p0.png", "p1.png", "p2.png", "p3.png" }) Png(n, 90, 160);
            Png("w1.png", 160, 90);
            Png("w2.png", 160, 90);
            Assert.True(WebcamTracker.Instance.Start());
            Assert.True(BlinkTrainerSession.Start(new Window()));
            await BlinkTrainerSession.AspectWarmup.WaitAsync(TimeSpan.FromSeconds(10));
            var lead = Path.Combine(dir, "p0.png");
            var portraits = new[] { "p1.png", "p2.png", "p3.png" }.Select(n => Path.Combine(dir, n)).OrderBy(p => p).ToArray();
            Assert.Equal(90.0 / 160, BlinkTrainerSession.MeasureAspect(lead), 3);
            for (int run = 0; run < 12; run++)
            {
                var four = BlinkTrainerSession.MixPaths(lead, 90.0 / 160, 4);
                Assert.Equal(lead, four[0]);
                Assert.Equal(portraits, four.Skip(1).OrderBy(p => p).ToArray());   // the bucket, each once, never a landscape

                var seven = BlinkTrainerSession.MixPaths(lead, 90.0 / 160, 7);
                Assert.Equal(portraits, seven.Skip(1).Take(3).OrderBy(p => p).ToArray());   // no repeat before the bucket is spent
                Assert.All(seven.Skip(4), p => Assert.Contains(p, portraits));
            }
        });
    }

    /// <summary>WPF BlinkTrainerService.cs:769-784 (#630): every 500 ms the overlay goes back to the top of the
    /// topmost band without activation, so a mandatory video opened later cannot keep it covered. Stricter here:
    /// a topmost lock card (or another protected surface) is raised back over it on the same pass, and a protected
    /// window that is not topmost is never pinned into the band. Stop ends the timer.</summary>
    [Fact]
    public void Overlay_ReassertsTopmostEvery500ms_NeverOverAProtectedSurface()
    {
        WithSession((_, made) =>
        {
            var oldRaise = BlinkTrainerSession.RaiseOverlay;
            var oldProtected = BlinkTrainerSession.ProtectedWindows;
            var raised = new List<Window>();
            var card = new Window { Topmost = true, ShowActivated = false };
            var plain = new Window { Topmost = false, ShowActivated = false };
            try
            {
                BlinkTrainerSession.RaiseOverlay = raised.Add;
                BlinkTrainerSession.ProtectedWindows = () => new[] { card, plain };
                Assert.Null(BlinkTrainerSession.ZOrderTimer);
                Assert.True(WebcamTracker.Instance.Start());
                Assert.True(BlinkTrainerSession.Start(new Window()));
                Assert.NotNull(BlinkTrainerSession.ZOrderTimer);
                Assert.Equal(TimeSpan.FromMilliseconds(500), BlinkTrainerSession.ZOrderTimer!.Interval);
                Assert.True(BlinkTrainerSession.ZOrderTimer.IsEnabled);
                var overlay = Assert.Single(made);
                overlay.Show();
                card.Show();
                plain.Show();

                BlinkTrainerSession.ReassertZOrder();
                Assert.Equal(new Window[] { overlay, card }, raised);   // the overlay, then the card over it; never `plain`

                raised.Clear();
                card.Hide();
                BlinkTrainerSession.ReassertZOrder();
                Assert.Equal(new Window[] { overlay }, raised);

                BlinkTrainerSession.Stop();
                Assert.Null(BlinkTrainerSession.ZOrderTimer);
                raised.Clear();
                BlinkTrainerSession.ReassertZOrder();
                Assert.Empty(raised);
            }
            finally
            {
                BlinkTrainerSession.RaiseOverlay = oldRaise;
                BlinkTrainerSession.ProtectedWindows = oldProtected;
                card.Close();
                plain.Close();
            }
        });
    }

    [Fact]
    public void OwnerCloseCancelledToTheTray_StillStopsTheSession()
    {
        WithSession((_, made) =>
        {
            var owner = new Window();
            owner.Closing += (_, e) => e.Cancel = true;   // what MainShellWindow does with a tray host
            owner.Show();
            try
            {
                Assert.True(WebcamTracker.Instance.Start());
                Assert.True(BlinkTrainerSession.Start(owner));
                owner.Close();
                Assert.True(owner.IsVisible);   // still open, only hidden-to-tray in the app
                Assert.False(BlinkTrainerSession.IsRunning);
                Assert.Empty(BlinkTrainerSession.Windows);
            }
            finally { BlinkTrainerSession.Stop(); }
        });
    }

    [Fact]
    public async System.Threading.Tasks.Task Duration_AutoStops()
    {
        await WithSessionAsync(async (_, _) =>
        {
            CoreSettings.Current.BlinkTrainerDurationMinutes = 0;   // clamped to WPF's 1-minute floor
            Assert.True(WebcamTracker.Instance.Start());
            var host = new Window();
            Assert.True(BlinkTrainerSession.Start(host));
            Assert.Equal(TimeSpan.FromMinutes(1), BlinkTrainerSession.DurationTimer!.Interval);
            BlinkTrainerSession.DurationTimer.Interval = TimeSpan.FromMilliseconds(50);
            // Timers fire only while the test yields to the dispatcher loop.
            for (int i = 0; i < 60 && BlinkTrainerSession.IsRunning; i++) await System.Threading.Tasks.Task.Delay(50);
            Assert.False(BlinkTrainerSession.IsRunning);
            Assert.Empty(BlinkTrainerSession.Windows);
        });
    }

    [Fact]
    public void Panic_StopsTheCamera_KeepsConsent_AndAnInFlightStartCannotReopenIt()
    {
        WithSession((_, _) =>
        {
            var s = CoreSettings.Current;
            var oldPanic = (s.PanicKeyEnabled, s.PanicKey);
            var shell = new ConditioningControlPanel.Avalonia.Views.Windows.MainShellWindow();
            shell.Show();
            try
            {
                s.PanicKeyEnabled = true;
                s.PanicKey = "F8";
                s.WebcamCalibrated = true;
                Assert.True(WebcamTracker.Instance.Start());
                Assert.True(BlinkTrainerSession.Start(shell));

                shell.HandlePanicKeyPress(new DateTime(2026, 1, 1, 12, 0, 0));
                Assert.False(BlinkTrainerSession.IsRunning);   // synchronous
                Assert.True(WaitUntil(() => !WebcamTracker.Instance.IsRunning));
                Assert.True(WebcamConsent.IsCurrent(s));        // consent and calibration survive
                Assert.True(s.WebcamCalibrated);

                // A start already negotiating the camera when panic lands never publishes it.
                var slow = new SlowOpen();
                WebcamTracker.SourceFactory = () => slow;
                var start = WebcamTracker.Instance.StartAsync();
                Assert.True(slow.Entered.Wait(3000));
                ConditioningControlPanel.Avalonia.Views.Windows.MainShellWindow.StopCameraForPanic();
                slow.Gate.Set();
                Assert.False(start.GetAwaiter().GetResult());
                Assert.False(WebcamTracker.Instance.IsRunning);
                Assert.True(slow.Disposed);
            }
            finally
            {
                (s.PanicKeyEnabled, s.PanicKey) = oldPanic;
                shell.Close();
            }
        });
    }

    [Fact]
    public void FypPanicLadder_StopsTrainerAndCamera()
    {
        WithSession((_, _) =>
        {
            var s = CoreSettings.Current;
            var old = (s.PanicKeyEnabled, s.PanicKey, s.PanicOverridesAll);
            var shell = new ConditioningControlPanel.Avalonia.Views.Windows.MainShellWindow();
            var feed = new ConditioningControlPanel.Avalonia.Views.Games.GameWindow(
                ConditioningControlPanel.Avalonia.Views.Games.GameWindow.Games["fyp"]);
            try
            {
                s.PanicKeyEnabled = true;
                s.PanicKey = "F8";
                s.PanicOverridesAll = false;
                feed.Show();
                Assert.True(WebcamTracker.Instance.Start());
                Assert.True(BlinkTrainerSession.Start(shell));
                shell.HandlePanicKeyPress(new DateTime(2026, 1, 1, 12, 0, 0));
                Assert.False(feed.IsVisible);
                Assert.False(BlinkTrainerSession.IsRunning);
                Assert.Empty(BlinkTrainerSession.Windows);
                Assert.True(WaitUntil(() => !WebcamTracker.Instance.IsRunning));
            }
            finally
            {
                feed.Close();
                shell.Close();
                (s.PanicKeyEnabled, s.PanicKey, s.PanicOverridesAll) = old;
            }
        });
    }

    /// <summary>WPF ApplyBlinkTrainerLiveVideo: a video pick hides both images and plays on the stage;
    /// an image pick stops it; hiding the page parks everything (no subscription, video or tick);
    /// the help button carries the BlinkTrainer card (WPF MainWindow.Presets.cs:118).</summary>
    [Fact]
    public void Stage_PlaysAVideoPick_ParksWhenHidden()
    {
        WithSession((dir, _) =>
        {
            var oldPremium = CoreEntitlement.HasPremiumProvider;
            var oldVideos = CoreSettings.Current.BlinkTrainerIncludeVideos;
            CoreSettings.Current.BlinkTrainerIncludeVideos = true;
            File.WriteAllBytes(Path.Combine(dir, "clip.mp4"), new byte[] { 0 });   // never decoded: LibVLC is not set up here
            CoreEntitlement.HasPremiumProvider = () => true;
            var tab = new BlinkTrainerTabView { IsVisible = false };
            var host = new Window { Width = 1400, Height = 1000, Content = tab };
            host.Show();
            try
            {
                tab.IsVisible = true;
                Dispatcher.UIThread.RunJobs();
                Assert.True(tab.LivePreview);
                // Its "?" is attached by the shell (MainShellWindow.HelpButtons.cs; HelpButtonsTests).

                var a = tab.FindControl<Image>("BlinkTrainerStageImageA")!;
                var b = tab.FindControl<Image>("BlinkTrainerStageImageB")!;
                var video = tab.FindControl<Image>("BlinkTrainerStageVideo")!;
                bool sawVideo = false, sawImage = false;
                for (int i = 0; i < 4; i++)   // two assets, never the same twice: they alternate
                {
                    Blink(tab);
                    if (tab.StageVideoPath != null)
                    {
                        Assert.EndsWith("clip.mp4", tab.StageVideoPath);
                        Assert.Equal(1, video.Opacity);
                        Assert.Equal(0, Math.Max(a.Opacity, b.Opacity));
                        sawVideo = true;
                    }
                    else
                    {
                        Assert.Equal(0, video.Opacity);
                        Assert.Equal(1, Math.Max(a.Opacity, b.Opacity));
                        sawImage = true;
                    }
                }
                Assert.True(sawVideo && sawImage);
                if (tab.StageVideoPath == null) tab.OnStagePreviewBlink();
                Assert.NotNull(tab.StageVideoPath);

                tab.IsVisible = false;   // what ShowTab does on leaving
                Assert.Null(tab.StageVideoPath);
                Assert.False(tab.LivePreview);
                Assert.False(tab.DemoRunning);
                tab.IsVisible = true;
                Assert.True(tab.LivePreview);
            }
            finally
            {
                host.Close();
                CoreEntitlement.HasPremiumProvider = oldPremium;
                CoreSettings.Current.BlinkTrainerIncludeVideos = oldVideos;
            }
        });
    }

    /// <summary>The countdown ticks only while the page shows (P01), and the shell's status dot
    /// breathes only while a session runs (WPF SetBlinkTrainerStatusPulse).</summary>
    [Fact]
    public void RunningSession_DotBreathes_AndTheCountdownFollowsVisibility()
    {
        WithSession((_, _) =>
        {
            var shell = new ConditioningControlPanel.Avalonia.Views.Windows.MainShellWindow();
            shell.Show();
            shell.Activate();
            try
            {
                var tab = shell.FindControl<BlinkTrainerTabView>("BlinkTrainerTab")!;
                shell.ShowTab("blinktrainer");
                Dispatcher.UIThread.RunJobs();
                Assert.True(tab.IsVisible);
                var dot = tab.FindControl<Control>("BlinkTrainerStatusDot")!;
                Assert.Null(dot.Effect);
                Assert.False(tab.FindControl<Border>("BlinkTrainerStatusGlow")!.IsVisible);

                Assert.True(WebcamTracker.Instance.Start());
                Assert.True(BlinkTrainerSession.Start(shell));
                Dispatcher.UIThread.RunJobs();
                Assert.Null(dot.Effect);
                Assert.True(tab.FindControl<Border>("BlinkTrainerStatusGlow")!.IsVisible);
                Assert.True(tab.CountdownTicking);

                shell.ShowTab("settings");
                Dispatcher.UIThread.RunJobs();
                Assert.False(tab.CountdownTicking);
                Assert.False(tab.FindControl<Border>("BlinkTrainerStatusGlow")!.IsVisible);
                Assert.Null(dot.Effect);   // a hidden tab's dot does not breathe (IsEffectivelyVisible)
                shell.ShowTab("blinktrainer");
                Dispatcher.UIThread.RunJobs();
                Assert.True(tab.CountdownTicking);
                Assert.Null(dot.Effect);
                Assert.True(tab.FindControl<Border>("BlinkTrainerStatusGlow")!.IsVisible);

                BlinkTrainerSession.Stop();
                Dispatcher.UIThread.RunJobs();
                Assert.Null(dot.Effect);
                Assert.False(tab.FindControl<Border>("BlinkTrainerStatusGlow")!.IsVisible);
                Assert.False(tab.CountdownTicking);
            }
            finally { shell.Close(); }
        });
    }

    [Fact]
    public void TrayStopEverything_StopsTheCameraAndTheSession()
    {
        WithSession((_, _) =>
        {
            var host = new Window();
            Assert.True(WebcamTracker.Instance.Start());
            Assert.True(BlinkTrainerSession.Start(host));
            ConditioningControlPanel.Avalonia.Views.Windows.MainShellWindow.StopEverything();
            Assert.False(BlinkTrainerSession.IsRunning);
            Assert.True(WaitUntil(() => !WebcamTracker.Instance.IsRunning));
            Assert.True(WebcamConsent.IsCurrent(CoreSettings.Current));
        });
    }

    /// <summary>Decisions 2026-10-08 (panic-surfaces): the safe word closes the camera too.</summary>
    [Fact]
    public void SafeWord_StopsTheCamera()
    {
        WithSession((_, _) =>
        {
            var shell = new ConditioningControlPanel.Avalonia.Views.Windows.MainShellWindow();
            try
            {
                Assert.True(WebcamTracker.Instance.Start());
                shell.VoicePanic();
                Assert.True(WaitUntil(() => !WebcamTracker.Instance.IsRunning));
            }
            finally { shell.Close(); }
        });
    }

    [Fact]
    public void AQueuedStart_CountsAsStarting_BeforeThePoolRunsIt()
    {
        WithSession((_, _) =>
        {
            var slow = new SlowOpen();
            WebcamTracker.SourceFactory = () => slow;
            var start = WebcamTracker.Instance.StartAsync();
            Assert.True(WebcamTracker.Instance.IsStarting);   // at once: the panic notice reads this
            WebcamTracker.Instance.Stop();
            slow.Gate.Set();
            Assert.False(start.GetAwaiter().GetResult());
            Assert.False(WebcamTracker.Instance.IsStarting);
        });
    }

    [Fact]
    public async System.Threading.Tasks.Task StartSession_AStopDuringTheTrackerStart_CancelsTheSession()
    {
        await WithSessionAsync(async (_, made) =>
        {
            var slow = new SlowOpen();
            WebcamTracker.SourceFactory = () => slow;
            var oldPremium = CoreEntitlement.HasPremiumProvider;
            CoreEntitlement.HasPremiumProvider = () => true;   // WPF f3f7288bf: the Start handler demands premium
            var tab = new BlinkTrainerTabView();
            var host = new Window { Content = tab };
            host.Show();
            try
            {
                tab.FindControl<Button>("BtnBlinkTrainerStartSession")!.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                for (int i = 0; i < 60 && !WebcamTracker.Instance.IsStarting; i++) await System.Threading.Tasks.Task.Delay(50);
                Assert.True(WebcamTracker.Instance.IsStarting);
                BlinkTrainerSession.Stop();   // e.g. the shell closing to the tray while the camera negotiates
                slow.Gate.Set();
                for (int i = 0; i < 60 && !WebcamTracker.Instance.IsRunning; i++) await System.Threading.Tasks.Task.Delay(50);
                await System.Threading.Tasks.Task.Delay(200);
                Assert.True(WebcamTracker.Instance.IsRunning);   // the tracker itself was not stopped
                Assert.False(BlinkTrainerSession.IsRunning);
                Assert.Empty(made);
            }
            finally { host.Close(); CoreEntitlement.HasPremiumProvider = oldPremium; }
        });
    }
}
