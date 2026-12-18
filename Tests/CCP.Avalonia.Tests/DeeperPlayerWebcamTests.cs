using System;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Platform.Deeper;
using ConditioningControlPanel.Avalonia.Views.Deeper;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Models.Deeper;
using ConditioningControlPanel.Services.Deeper;
using ConditioningControlPanel.Services.Webcam;
using OpenCvSharp;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class DeeperPlayerWebcamTests
{
    private sealed class Source : IFrameSource
    {
        public int Opens;
        public bool OpenResult = true;
        public Action? Opening;
        public bool Open() { Opens++; Opening?.Invoke(); return OpenResult; }
        public bool Read(Mat frame) { frame.Create(480, 640, MatType.CV_8UC3); frame.SetTo(Scalar.All(0)); System.Threading.Thread.Sleep(10); return true; }
        public void Dispose() { }
    }
    private sealed class Audio : IDeeperLocalAudio
    {
        public int Volume { get; set; }
        public double DurationSeconds => 90;
        public double? PlaybackDurationSeconds => null;
        public double PositionSeconds { get; set; }
        public void Play() { }
        public void Pause() { }
        public event Action? Ended { add { } remove { } }
        public event Action? Failed { add { } remove { } }
        public void Dispose() { }
    }
    private static void PrepareAudio(EnhancementPlayerWindow w)
    {
        typeof(EnhancementPlayerWindow).GetField("_audioPath", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(w, "test.mp3");
        typeof(EnhancementPlayerWindow).GetField("_localAudio", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(w, new Audio());
    }
    private static void Play(EnhancementPlayerWindow w) => Click(w.FindControl<Button>("BtnPlayPause")!);
    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static void Tick(EnhancementPlayerWindow w) => typeof(EnhancementPlayerWindow).GetMethod("WebcamTick", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(w, new object?[] { null, EventArgs.Empty });
    private static Enhancement WebcamEnhancement() => new() { MediaType = MediaTypes.Audio, Metadata = new EnhancementMetadata { AutoTags = { EnhancementAutoTagger.TagWebcam } } };
    private static void Setup()
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
    }
    [Fact]
    public Task ConsentAndConfirmationGateCamera() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Setup();
        var settings = CoreSettings.Current;
        var old = (settings.WebcamConsentGiven, settings.WebcamConsentVersion, WebcamTracker.SourceFactory, EnhancementHostService.WebcamProvider);
        var source = new Source();
        WebcamTracker.SourceFactory = () => source;
        var player = new EnhancementPlayerWindow(WebcamEnhancement(), null);
        try
        {
            settings.WebcamConsentGiven = false;
            settings.WebcamConsentVersion = "";
            player.Show();
            Dispatcher.UIThread.RunJobs();
            var button = player.FindControl<Button>("BtnEyeTracking")!;
            Assert.True(button.IsVisible);
            var label = Assert.IsType<IconLabel>(button.Content);
            Assert.Equal("deeper_player_btn_eye_tracking_start", label.Key);
            Assert.Equal(ConditioningControlPanel.Localization.Loc.Get(label.Key), label.Source);
            Assert.IsType<IconGlyph>(label.Children[0]);
            Click(button);
            await Task.Delay(100);
            var message = Assert.Single(player.OwnedWindows.OfType<MessageDialog>());
            Assert.Equal(IconText.BareLoc("deeper_player_btn_eye_tracking_start"), message.Title);
            Assert.Equal(0, source.Opens);
            message.Close(false);
            settings.WebcamConsentGiven = true;
            settings.WebcamConsentVersion = WebcamConsent.ConsentVersion;
            Click(button);
            await Task.Delay(100);
            message = Assert.Single(player.OwnedWindows.OfType<MessageDialog>());
            Assert.Equal(0, source.Opens);
            message.Close(false);
            await Task.Delay(100);
            Assert.Equal(0, source.Opens);
        }
        finally
        {
            player.Close();
            WebcamTracker.Instance.Stop();
            (settings.WebcamConsentGiven, settings.WebcamConsentVersion, WebcamTracker.SourceFactory, EnhancementHostService.WebcamProvider) = old;
        }
    });
    private static async Task Until(Func<bool> condition)
    {
        for (int i = 0; i < 200 && !condition(); i++) await Task.Delay(50);
        Assert.True(condition());
    }
    [Fact]
    public Task AcceptedStartUpdatesLabelAndCloseRespectsOwnership() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Setup();
        var settings = CoreSettings.Current;
        var old = (settings.WebcamConsentGiven, settings.WebcamConsentVersion, WebcamTracker.SourceFactory, EnhancementHostService.WebcamProvider);
        var source = new Source();
        WebcamTracker.SourceFactory = () => source;
        settings.WebcamConsentGiven = true;
        settings.WebcamConsentVersion = WebcamConsent.ConsentVersion;
        var player = new EnhancementPlayerWindow(WebcamEnhancement(), null);
        try
        {
            player.Show();
            Click(player.FindControl<Button>("BtnEyeTracking")!);
            await Until(() => player.OwnedWindows.OfType<MessageDialog>().Any());
            Assert.Equal(0, source.Opens);
            Assert.Single(player.OwnedWindows.OfType<MessageDialog>()).Close(true);
            await Until(() => WebcamTracker.Instance.IsRunning);
            await Until(() => (player.FindControl<Button>("BtnEyeTracking")!.Content as IconLabel)?.Key == "deeper_player_btn_eye_tracking_stop");
            var stopLabel = Assert.IsType<IconLabel>(player.FindControl<Button>("BtnEyeTracking")!.Content);
            Assert.Equal(ConditioningControlPanel.Localization.Loc.Get("deeper_player_btn_eye_tracking_stop"), stopLabel.Source);
            Assert.IsType<IconGlyph>(stopLabel.Children[0]);
            player.Close();
            await Until(() => !WebcamTracker.Instance.IsRunning && !WebcamTracker.Instance.IsStarting);
            // A new camera run started outside this player survives the next player's close.
            Assert.True(await WebcamTracker.Instance.StartAsync());
            var dare = new AvaloniaDareCameraProbe();
            Assert.False(dare.TryStart());
            dare.Stop();
            Assert.True(WebcamTracker.Instance.IsRunning);
            var second = new EnhancementPlayerWindow(WebcamEnhancement(), null);
            try
            {
                second.Show();
                PrepareAudio(second);
                Play(second);
                Assert.False(second.FindControl<Border>("WebcamBanner")!.IsVisible);
            }
            finally { second.Close(); }
            await Task.Delay(300);
            Assert.True(WebcamTracker.Instance.IsRunning);
            await WebcamTracker.Instance.StopAsync();
            var third = new EnhancementPlayerWindow(WebcamEnhancement(), null);
            try
            {
                third.Show();
                PrepareAudio(third);
                Play(third);
                Assert.True(third.FindControl<Border>("WebcamBanner")!.IsVisible);
                Click(third.FindControl<Button>("WebcamEnable")!);
                await Until(() => WebcamTracker.Instance.IsRunning);
            }
            finally { third.Close(); }
            await Until(() => !WebcamTracker.Instance.IsRunning);
        }
        finally
        {
            player.Close();
            await WebcamTracker.Instance.StopAsync();
            (settings.WebcamConsentGiven, settings.WebcamConsentVersion, WebcamTracker.SourceFactory, EnhancementHostService.WebcamProvider) = old;
        }
    });
    [Fact]
    public Task BannerOwnershipSurvivesButtonStopAndRestart() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Setup();
        var settings = CoreSettings.Current;
        var old = (settings.WebcamConsentGiven, settings.WebcamConsentVersion, WebcamTracker.SourceFactory, EnhancementHostService.WebcamProvider);
        WebcamTracker.SourceFactory = () => new Source();
        settings.WebcamConsentGiven = true;
        settings.WebcamConsentVersion = WebcamConsent.ConsentVersion;
        var player = new EnhancementPlayerWindow(WebcamEnhancement(), null);
        try
        {
            player.Show(); PrepareAudio(player); Play(player);
            Assert.True(player.FindControl<Border>("WebcamBanner")!.IsVisible);
            Click(player.FindControl<Button>("WebcamEnable")!);
            await Until(() => WebcamTracker.Instance.IsRunning && !WebcamTracker.Instance.IsStarting);
            Click(player.FindControl<Button>("BtnEyeTracking")!);
            await Until(() => !WebcamTracker.Instance.IsRunning);
            Click(player.FindControl<Button>("BtnEyeTracking")!);
            await Until(() => player.OwnedWindows.OfType<MessageDialog>().Any());
            Assert.Single(player.OwnedWindows.OfType<MessageDialog>()).Close(true);
            await Until(() => WebcamTracker.Instance.IsRunning && !WebcamTracker.Instance.IsStarting);
            player.Close();
            await Until(() => !WebcamTracker.Instance.IsRunning);
        }
        finally
        {
            player.Close(); await WebcamTracker.Instance.StopAsync();
            (settings.WebcamConsentGiven, settings.WebcamConsentVersion, WebcamTracker.SourceFactory, EnhancementHostService.WebcamProvider) = old;
        }
    });
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task CloseDuringStartReleasesEitherOwnedCamera(bool fromBanner) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Setup();
        var settings = CoreSettings.Current;
        var old = (settings.WebcamConsentGiven, settings.WebcamConsentVersion, WebcamTracker.SourceFactory, EnhancementHostService.WebcamProvider);
        using var release = new System.Threading.ManualResetEventSlim();
        var source = new Source { Opening = () => release.Wait(TimeSpan.FromSeconds(20)) };
        WebcamTracker.SourceFactory = () => source;
        settings.WebcamConsentGiven = true;
        settings.WebcamConsentVersion = WebcamConsent.ConsentVersion;
        var player = new EnhancementPlayerWindow(WebcamEnhancement(), null);
        try
        {
            player.Show();
            if (fromBanner)
            {
                PrepareAudio(player);
                Play(player);
                Assert.True(player.FindControl<Border>("WebcamBanner")!.IsVisible);
                Click(player.FindControl<Button>("WebcamEnable")!);
            }
            else
            {
                Click(player.FindControl<Button>("BtnEyeTracking")!);
                await Until(() => player.OwnedWindows.OfType<MessageDialog>().Any());
                Assert.Single(player.OwnedWindows.OfType<MessageDialog>()).Close(true);
            }
            await Until(() => source.Opens > 0);
            player.Close();
            release.Set();
            await Until(() => !WebcamTracker.Instance.IsRunning && !WebcamTracker.Instance.IsStarting);
        }
        finally
        {
            release.Set();
            player.Close();
            await WebcamTracker.Instance.StopAsync();
            (settings.WebcamConsentGiven, settings.WebcamConsentVersion, WebcamTracker.SourceFactory, EnhancementHostService.WebcamProvider) = old;
        }
    });
    [Fact]
    public Task FailedStartReportsError() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Setup();
        var settings = CoreSettings.Current;
        var old = (settings.WebcamConsentGiven, settings.WebcamConsentVersion, WebcamTracker.SourceFactory, EnhancementHostService.WebcamProvider);
        var source = new Source { OpenResult = false };
        WebcamTracker.SourceFactory = () => source;
        settings.WebcamConsentGiven = true;
        settings.WebcamConsentVersion = WebcamConsent.ConsentVersion;
        var player = new EnhancementPlayerWindow(WebcamEnhancement(), null);
        try
        {
            player.Show();
            Click(player.FindControl<Button>("BtnEyeTracking")!);
            await Until(() => player.OwnedWindows.OfType<MessageDialog>().Any());
            Assert.Single(player.OwnedWindows.OfType<MessageDialog>()).Close(true);
            await Until(() => source.Opens > 0 && player.OwnedWindows.OfType<MessageDialog>().Any());
            Assert.False(WebcamTracker.Instance.IsRunning);
            var failed = Assert.Single(player.OwnedWindows.OfType<MessageDialog>()).FindControl<TextBlock>("TxtMessage")!.Text;
            Assert.Contains("Could not start", failed);
            Assert.Contains(WebcamTracker.Instance.State.ToString(), failed);   // WPF :910 names the tracker state
        }
        finally
        {
            foreach (var dialog in player.OwnedWindows.OfType<MessageDialog>().ToArray()) dialog.Close(false);
            player.Close();
            await WebcamTracker.Instance.StopAsync();
            (settings.WebcamConsentGiven, settings.WebcamConsentVersion, WebcamTracker.SourceFactory, EnhancementHostService.WebcamProvider) = old;
        }
    });
    [Fact]
    public async Task PlayerTestsRestoreWebcamProvider()
    {
        var original = EnhancementHostService.WebcamProvider;
        try
        {
            EnhancementHostService.WebcamProvider = null;
            await ConsentAndConfirmationGateCamera();
            Assert.Null(EnhancementHostService.WebcamProvider);
            await AcceptedStartUpdatesLabelAndCloseRespectsOwnership();
            Assert.Null(EnhancementHostService.WebcamProvider);
            await BannerOwnershipSurvivesButtonStopAndRestart();
            Assert.Null(EnhancementHostService.WebcamProvider);
            await FailedStartReportsError();
            Assert.Null(EnhancementHostService.WebcamProvider);
            await CloseDuringStartReleasesEitherOwnedCamera(false);
            Assert.Null(EnhancementHostService.WebcamProvider);
            await CloseDuringStartReleasesEitherOwnedCamera(true);
            Assert.Null(EnhancementHostService.WebcamProvider);
            await BannerIsOfferedOnlyOnceAndButtonRequiresWebcam();
            Assert.Null(EnhancementHostService.WebcamProvider);
        }
        finally { EnhancementHostService.WebcamProvider = original; }
    }
    [Fact]
    public void AdapterForwardsTrackerEvents()
    {
        var tracker = new WebcamTracker();
        var adapter = new TrackerEnhancementWebcam(tracker);
        int blink = 0, mouth = 0, lost = 0, found = 0;
        double x = 0, y = 0;
        adapter.OnBlink += () => blink++;
        adapter.OnMouthOpen += () => mouth++;
        adapter.OnFaceLost += () => lost++;
        adapter.OnFaceFound += () => found++;
        adapter.OnGazeMove += (a, b) => { x = a; y = b; };
        tracker.RaiseBlinkForTest();
        tracker.RaiseMouthForTest();
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        ((Action?)typeof(WebcamTracker).GetField("OnFaceLost", flags)!.GetValue(tracker))?.Invoke();
        ((Action?)typeof(WebcamTracker).GetField("OnFaceFound", flags)!.GetValue(tracker))?.Invoke();
        ((Action<global::Avalonia.Point>?)typeof(WebcamTracker).GetField("OnGazeMove", flags)!.GetValue(tracker))?.Invoke(new global::Avalonia.Point(12, 34));
        Assert.Equal((1, 1, 1, 1, 12d, 34d), (blink, mouth, lost, found, x, y));
    }
    [Fact]
    public Task BannerDoesNotCoverMedia() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var oldProvider = EnhancementHostService.WebcamProvider;
        var player = new EnhancementPlayerWindow(WebcamEnhancement(), null);
        try
        {
            player.Show(); PrepareAudio(player); Play(player); player.UpdateLayout();
            var banner = player.FindControl<Border>("WebcamBanner")!;
            var audio = player.FindControl<Border>("AudioPane")!;
            var bannerY = banner.TranslatePoint(new global::Avalonia.Point(), player)!.Value.Y;
            var audioY = audio.TranslatePoint(new global::Avalonia.Point(), player)!.Value.Y;
            Assert.True(banner.IsVisible && banner.Bounds.Height > 0 && audioY >= bannerY + banner.Bounds.Height);
        }
        finally { player.Close(); EnhancementHostService.WebcamProvider = oldProvider; }
        return Task.CompletedTask;
    });
    [Fact]
    public Task BannerIsOfferedOnlyOnceAndButtonRequiresWebcam() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var oldProvider = EnhancementHostService.WebcamProvider;
        var player = new EnhancementPlayerWindow(WebcamEnhancement(), null);
        try
        {
            player.Show();
            PrepareAudio(player);
            var banner = player.FindControl<Border>("WebcamBanner")!;
            // Playback observed from a page is not a player Play action.
            typeof(EnhancementPlayerWindow).GetField("_isPlaying", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(player, true);
            Tick(player);
            Assert.False(banner.IsVisible);
            Play(player); // pause
            Assert.False(banner.IsVisible);
            Play(player); // resume using the button
            Assert.True(banner.IsVisible);
            player.UpdateLayout();
            var audio = player.FindControl<Border>("AudioPane")!;
            var bannerY = banner.TranslatePoint(new global::Avalonia.Point(), player)!.Value.Y;
            var audioY = audio.TranslatePoint(new global::Avalonia.Point(), player)!.Value.Y;
            Assert.True(banner.Bounds.Height > 0 && audioY >= bannerY + banner.Bounds.Height);
            banner.IsVisible = false;
            Play(player); Play(player);
            Assert.False(banner.IsVisible);
            Play(player); // pause before loading another enhancement
            typeof(EnhancementPlayerWindow).GetMethod("UpdateHostUi", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(player, new object?[] { WebcamEnhancement(), null });
            player.PlayerKey(Key.Space);
            Assert.True(banner.IsVisible);
            banner.IsVisible = false;
            player.PlayerKey(Key.Space); // pause
            typeof(EnhancementPlayerWindow).GetMethod("UpdateHostUi", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(player, new object?[] { WebcamEnhancement(), null });
            typeof(EnhancementPlayerWindow).GetMethod("OnVideoWebMessage", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(player, new object?[] { player.VideoKeyPrefix + "ccp_key:Space:0:0" });
            Assert.True(banner.IsVisible);
            typeof(EnhancementPlayerWindow).GetMethod("UpdateHostUi", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(player, new object?[] { new Enhancement(), null });
            Tick(player);
            Assert.False(player.FindControl<Button>("BtnEyeTracking")!.IsVisible);
        }
        finally { player.Close(); EnhancementHostService.WebcamProvider = oldProvider; }
        return Task.CompletedTask;
    });

    /// <summary>Preview bugs 12 and 27 (Mort's log, 11 December): the panic key closed the camera, and a reactive
    /// enhancement then played in the already-open player with a dead camera and no banner, because the banner
    /// was remembered once per loaded enhancement. A camera stopped by anything but the player's own button now
    /// earns one more offer at the next start; the offer only shows the banner and never opens the camera, and it
    /// stays away without consent, with the camera held off, and after the player's own stop button.</summary>
    [Theory]
    [InlineData("panic", true)]
    [InlineData("no-consent", false)]
    [InlineData("held-off", false)]
    [InlineData("player-button", false)]
    public Task CameraStoppedAfterTheOfferOffersTheBannerAgain(string how, bool expectBanner) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Setup();
        var settings = CoreSettings.Current;
        var old = (settings.WebcamConsentGiven, settings.WebcamConsentVersion, settings.CameraHeldOff, WebcamTracker.SourceFactory, EnhancementHostService.WebcamProvider);
        var source = new Source();
        WebcamTracker.SourceFactory = () => source;
        settings.WebcamConsentGiven = true;
        settings.WebcamConsentVersion = WebcamConsent.ConsentVersion;
        settings.CameraHeldOff = false;
        var player = new EnhancementPlayerWindow(WebcamEnhancement(), null);
        try
        {
            player.Show();
            PrepareAudio(player);
            var banner = player.FindControl<Border>("WebcamBanner")!;
            var eye = player.FindControl<Button>("BtnEyeTracking")!;
            Assert.True(await WebcamTracker.Instance.StartAsync());
            await Until(() => (eye.Content as IconLabel)?.Key == "deeper_player_btn_eye_tracking_stop");
            Play(player);                                   // first start, camera on: asked, nothing shown
            Assert.False(banner.IsVisible);
            Play(player);                                   // pause
            if (how == "no-consent") { settings.WebcamConsentGiven = false; settings.WebcamConsentVersion = ""; }
            if (how == "held-off") settings.CameraHeldOff = true;
            if (how == "player-button") Click(eye);
            else await WebcamTracker.Instance.StopAsync();  // the panic key's StopCameraForPanic does the same
            await Until(() => !WebcamTracker.Instance.IsRunning && (eye.Content as IconLabel)?.Key == "deeper_player_btn_eye_tracking_start");
            int opens = source.Opens;
            Play(player);                                   // the next start of the same enhancement
            Assert.Equal(expectBanner, banner.IsVisible);
            await Task.Delay(200);
            Assert.False(WebcamTracker.Instance.IsRunning || WebcamTracker.Instance.IsStarting);
            Assert.Equal(opens, source.Opens);              // the offer never opens the camera by itself
            banner.IsVisible = false;                       // dismissed
            Play(player); Play(player);                     // pause, play: no nag
            Assert.False(banner.IsVisible);
        }
        finally
        {
            player.Close();
            await WebcamTracker.Instance.StopAsync();
            (settings.WebcamConsentGiven, settings.WebcamConsentVersion, settings.CameraHeldOff, WebcamTracker.SourceFactory, EnhancementHostService.WebcamProvider) = old;
        }
    });

    /// <summary>Preview bug 43 (red on CI about every second run): the tracker posts its state events to the
    /// dispatcher, so an "on" event queued before the player's own stop button can run after the click. That late
    /// event used to erase the player's note that it stopped the camera itself, and the stop then read as a foreign
    /// one and offered the banner again. Here the late event is replayed right after the click, under the tracker's
    /// lock. The tracker may hold the stop there or detach the camera inside the click; neither offers the banner.</summary>
    [Fact]
    public Task PlayerStopButtonOutlivesALateCameraOnEvent() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Setup();
        var settings = CoreSettings.Current;
        var old = (settings.WebcamConsentGiven, settings.WebcamConsentVersion, settings.CameraHeldOff, WebcamTracker.SourceFactory, EnhancementHostService.WebcamProvider);
        var source = new Source();
        WebcamTracker.SourceFactory = () => source;
        settings.WebcamConsentGiven = true;
        settings.WebcamConsentVersion = WebcamConsent.ConsentVersion;
        settings.CameraHeldOff = false;
        var player = new EnhancementPlayerWindow(WebcamEnhancement(), null);
        try
        {
            player.Show();
            PrepareAudio(player);
            var banner = player.FindControl<Border>("WebcamBanner")!;
            var eye = player.FindControl<Button>("BtnEyeTracking")!;
            var tracker = WebcamTracker.Instance;
            Assert.True(await tracker.StartAsync());
            await Until(() => (eye.Content as IconLabel)?.Key == "deeper_player_btn_eye_tracking_stop");
            Play(player);                                   // first start, camera on: asked, nothing shown
            Play(player);                                   // pause
            var gate = typeof(WebcamTracker).GetField("_gate", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(tracker)!;
            var stateChanged = typeof(EnhancementPlayerWindow).GetMethod("WebcamStateChanged", BindingFlags.Instance | BindingFlags.NonPublic)!;
            System.Threading.Monitor.Enter(gate);           // the stop the button queues waits here
            try
            {
                Click(eye);                                 // the player's own stop button
                stateChanged.Invoke(player, null);          // the late "on" event, delivered after the click
            }
            finally { System.Threading.Monitor.Exit(gate); }
            await Until(() => !tracker.IsRunning && (eye.Content as IconLabel)?.Key == "deeper_player_btn_eye_tracking_start");
            Play(player);                                   // the next start: the user chose the stop, no banner
            Assert.False(banner.IsVisible);
            Play(player); Play(player);
            Assert.False(banner.IsVisible);
        }
        finally
        {
            player.Close();
            await WebcamTracker.Instance.StopAsync();
            (settings.WebcamConsentGiven, settings.WebcamConsentVersion, settings.CameraHeldOff, WebcamTracker.SourceFactory, EnhancementHostService.WebcamProvider) = old;
        }
    });

    /// <summary>WPF wires one handler (EnhancementPlayerWindow.xaml:604, Click="BtnEyeTracking_Click", :861): the button's
    /// consent, start, stop and label live in EnhancementPlayerWindow.Webcam.cs, and no second code-behind route
    /// (the old logging stub) answers the same click.</summary>
    [Fact]
    public void EyeTrackingButtonHasOneClickRoute()
    {
        var root = System.IO.Path.GetFullPath(System.IO.Path.Combine(Here(), "..", ".."));
        var dir = System.IO.Path.Combine(root, "CCP.Avalonia", "Views", "Deeper");
        var axaml = System.IO.File.ReadAllText(System.IO.Path.Combine(dir, "EnhancementPlayerWindow.axaml"));
        Assert.Contains("x:Name=\"BtnEyeTracking\" DockPanel.Dock=\"Right\" Click=\"EyeTracking_Click\"", axaml);
        foreach (var file in System.IO.Directory.GetFiles(dir, "EnhancementPlayerWindow*.cs"))
            Assert.DoesNotContain("\"BtnEyeTracking\")!.Click +=", System.IO.File.ReadAllText(file));
    }

    private static string Here([System.Runtime.CompilerServices.CallerFilePath] string here = "") => System.IO.Path.GetDirectoryName(here)!;

    private sealed class CountingActions : IActionDispatcher
    {
        public int Calls;
        public Task DispatchAsync(EnhancementAction action, EnhancementDispatchContext context, System.Threading.CancellationToken token = default)
        { Calls++; return Task.CompletedTask; }
    }

    /// <summary>Preview bug 56 (Mort, build 1214): with the player open and a blink rule bound, the player's eye
    /// button turned the camera off and on again; the title bar said "Camera on", yet no blink reached the event log
    /// or the rule until the player was closed and opened again. The stop and restart were never the fault: the
    /// player seeded the engine's webcam adapter only in OnLoaded, which Avalonia posts after Show, so the first
    /// player of a session bound its enhancement with no camera at all ("no webcam tracker is attached"), and every
    /// later player found the adapter already seeded. Both halves are pinned here: the first bind hears the camera,
    /// and it still does after the eye button turns the camera off and on.</summary>
    [Fact]
    public Task BlinkRuleStillHearsTheCameraAfterTheEyeButtonRestartsIt() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Setup();
        var settings = CoreSettings.Current;
        var old = (settings.WebcamConsentGiven, settings.WebcamConsentVersion, settings.CameraHeldOff, WebcamTracker.SourceFactory, EnhancementHostService.WebcamProvider);
        WebcamTracker.SourceFactory = () => new Source();
        settings.WebcamConsentGiven = true;
        settings.WebcamConsentVersion = WebcamConsent.ConsentVersion;
        settings.CameraHeldOff = false;
        var enhancement = WebcamEnhancement();
        enhancement.MediaType = MediaTypes.Video;   // blink rules are video-only; the player is driven in its audio mode below
        enhancement.MediaSource = "*";
        enhancement.Rules.Add(new EnhancementRule { Trigger = new BlinkDetectedTrigger(), CooldownMs = 0, Action = new PlayAudioAction { Path = "test" } });
        var actions = new CountingActions();
        var player = new EnhancementPlayerWindow(enhancement, null) { PlayerDispatcherFactory = () => actions };
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var entries = (System.Collections.ObjectModel.ObservableCollection<EventLogEntry>)typeof(EnhancementPlayerWindow).GetField("_logEntries", flags)!.GetValue(player)!;
        int BlinkLines() => entries.Count(e => e.Description.Contains("blink ("));
        var tracker = WebcamTracker.Instance;
        var eye = player.FindControl<Button>("BtnEyeTracking")!;
        async Task StartWithEyeButton()
        {
            Click(eye);
            await Until(() => player.OwnedWindows.OfType<MessageDialog>().Any());
            Assert.Single(player.OwnedWindows.OfType<MessageDialog>()).Close(true);
            await Until(() => tracker.IsRunning && !tracker.IsStarting && (eye.Content as IconLabel)?.Key == "deeper_player_btn_eye_tracking_stop");
        }
        async Task Blink()
        {
            tracker.RaiseBlinkForTest();
            for (int i = 0; i < 5; i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(20); }
        }
        try
        {
            // The first player of a session: the hub shows it and loads the file at once, and a video enhancement
            // binds its engine inside that load, before the window's posted Loaded has run.
            EnhancementHostService.WebcamProvider = null;
            player.Show();
            typeof(EnhancementPlayerWindow).GetField("_isVideoMode", flags)!.SetValue(player, false);
            PrepareAudio(player);
            Play(player);
            typeof(EnhancementPlayerWindow).GetMethod("TickDeeper", flags)!.Invoke(player, new object?[] { false });
            Assert.NotNull(typeof(EnhancementPlayerWindow).GetField("_deeperHost", flags)!.GetValue(player));
            Dispatcher.UIThread.RunJobs();
            Assert.DoesNotContain(entries, e => e.Description.Contains("no webcam tracker is attached"));
            await StartWithEyeButton();
            await Blink();
            Assert.Equal((1, 1), (BlinkLines(), actions.Calls));   // the bound rule hears the camera

            Click(eye);                                            // the player's own stop
            await Until(() => !tracker.IsRunning && (eye.Content as IconLabel)?.Key == "deeper_player_btn_eye_tracking_start");
            await StartWithEyeButton();                            // and on again, player still open
            await Blink();
            Assert.Equal((2, 2), (BlinkLines(), actions.Calls));
        }
        finally
        {
            foreach (var dialog in player.OwnedWindows.OfType<MessageDialog>().ToArray()) dialog.Close(false);
            player.Close();
            await WebcamTracker.Instance.StopAsync();
            (settings.WebcamConsentGiven, settings.WebcamConsentVersion, settings.CameraHeldOff, WebcamTracker.SourceFactory, EnhancementHostService.WebcamProvider) = old;
        }
    });
}
