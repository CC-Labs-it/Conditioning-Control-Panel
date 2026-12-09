using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Browser;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class VideoFeatureCompletionTests
{
    private static void Setup()
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
    }

    private sealed class FloatingTestHost : IMandatoryVideoHost
    {
        public int FloatingLimit => 1; public int FloatingUp => 0;
        public MandatoryVideoScheduler Video = null!;
        public int Replacements, CloseCalls;
        public bool Floating = true;
        public bool IsFloating(bool strict) => Floating && !strict;
        public bool TryFloatingTrigger(bool userInitiated)
        {
            if (!userInitiated) return false;
            Replacements++;
            Video.ForceCleanup();
            return Video.Trigger(userInitiated: true);
        }
        public void Show(string path, bool strict) { }
        public double CloseAll() { CloseCalls++; return 0; }
        public void ShowMessage(AttentionVerdict verdict, int ms, Action then) { }
    }

    [Fact]
    public async Task Test_during_floating_playback_replaces_without_a_dialog()
    {
        await AvaloniaTestDispatcher.RunAsync(async () =>
        {
            Setup();
            var previous = CoreEngine.Video;
            var strict = CoreSettings.Current.StrictLockEnabled;
            CoreSettings.Current.StrictLockEnabled = false;
            var floating = new FloatingTestHost();
            var video = new MandatoryVideoScheduler(floating, library: () => new[] { "/test/video.mp4" });
            floating.Video = video;
            CoreEngine.Video = video;
            var card = new VideoFeatureControl();
            var window = new Window { Content = card };
            window.Show();
            try
            {
                Assert.True(video.Trigger(strictOverride: false));
                card.FindControl<Button>("BtnTestVideo")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(1, floating.Replacements);
                Assert.True(video.IsPlaying);
                Assert.Empty(window.OwnedWindows.OfType<MessageDialog>());
                await card.TestVideoRun;
            }
            finally
            {
                video.ForceCleanup();
                foreach (var w in window.OwnedWindows.ToArray()) w.Close();
                window.Close();
                CoreEngine.Video = previous;
                CoreSettings.Current.StrictLockEnabled = strict;
            }
        });
    }

    [Fact]
    public async Task Art_loads_both_plates_repaints_on_mod_switch_and_unhooks()
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            Setup();
            var card = new VideoFeatureControl();
            var hero = card.FindControl<Border>("VideoHeroArt")!;
            var side = card.FindControl<Border>("VideoSideArtPlate")!;
            Assert.NotNull(hero);
            Assert.NotNull(side);
            var heroWash = hero.Background;
            var sideWash = side.Background;
            Assert.IsNotType<ImageBrush>(heroWash); // painted on attach, not in the constructor
            Assert.NotNull(heroWash);
            var host = new Window { Content = card };
            host.Show();
            try
            {
                var first = Assert.IsType<ImageBrush>(hero.Background);
                Assert.Equal(480, Assert.IsType<global::Avalonia.Media.Imaging.Bitmap>(first.Source).PixelSize.Width);
                Assert.Equal(AlignmentX.Right, first.AlignmentX);
                Assert.Equal(0.9, first.Opacity);
                Assert.Equal(Stretch.UniformToFill, first.Stretch);
                Assert.Equal(800, Assert.IsType<global::Avalonia.Media.Imaging.Bitmap>(Assert.IsType<ImageBrush>(side.Background).Source).PixelSize.Width);
                var previousResolver = CoreModArt.OverridePathProvider;
                var requested = new System.Collections.Generic.List<string>();
                try
                {
                    CoreModArt.OverridePathProvider = path => { requested.Add(path); return null; };
                    CoreMods.RaiseModChanged(null, new ModPackage(new ModManifest(), null, false));
                    Dispatcher.UIThread.RunJobs();
                    Assert.Equal(new[] { "features/mandatory_videos.png", "features/mandatory_videos.png" }, requested);
                    Assert.NotSame(first, hero.Background);
                }
                finally { CoreModArt.OverridePathProvider = previousResolver; }
                // A queued mod notification must not repaint a detached card.
                CoreMods.RaiseModChanged(null, new ModPackage(new ModManifest(), null, false));
                host.Close();
                Dispatcher.UIThread.RunJobs();
                Assert.Same(heroWash, hero.Background); // detach puts the authored wash back
                Assert.Same(sideWash, side.Background);
                var afterDetach = 0;
                try
                {
                    CoreModArt.OverridePathProvider = _ => { afterDetach++; return null; };
                    CoreMods.RaiseModChanged(null, new ModPackage(new ModManifest(), null, false));
                    Dispatcher.UIThread.RunJobs();
                }
                finally { CoreModArt.OverridePathProvider = previousResolver; }
                Assert.Equal(0, afterDetach); // unhooked: a mod switch no longer resolves art
                Assert.Same(heroWash, hero.Background);
            }
            finally { host.Close(); }
            return Task.CompletedTask;
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Test_failure_shows_Wpf_error_copy_and_closes_on_OK_or_panic(bool panic)
    {
        await AvaloniaTestDispatcher.RunAsync(async () =>
        {
            Setup();
            var previous = CoreEngine.Video;
            var card = new VideoFeatureControl();
            var host = new Window { Content = card };
            host.Show();
            CoreEngine.Video = new MandatoryVideoScheduler(MandatoryVideoOverlay.Instance,
                library: () => throw new InvalidOperationException("test library failure"));
            try
            {
                card.FindControl<Button>("BtnTestVideo")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                var dialog = Assert.Single(host.OwnedWindows.OfType<MessageDialog>());
                Assert.Equal("Error", dialog.Title);
                Assert.Equal("Error triggering video: test library failure", dialog.FindControl<TextBlock>("TxtMessage")!.Text);
                Assert.False(dialog.FindControl<Button>("BtnCancel")!.IsVisible);
                if (panic)
                    ConditioningControlPanel.Avalonia.Views.Windows.PanicSurfaces.All.Single(s => s.Id == "video-test-error").Stop(null);
                else dialog.FindControl<Button>("BtnOk")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.False(dialog.IsVisible);
                await card.TestVideoRun;
            }
            finally
            {
                foreach (var w in host.OwnedWindows.ToArray()) w.Close();
                host.Close();
                CoreEngine.Video = previous;
            }
        });
    }

    [Fact]
    public Task Test_button_prompts_and_force_resets_stuck_interactions_and_video() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Setup(); var (prevVideo, prevTearDown, prevLang) = (CoreEngine.Video, BrowserMediaSession.Shared.TearDownTakeover, LocalizationManager.Instance.CurrentLanguage);
        LocalizationManager.Instance.SetLanguage("en");
        var host = new FloatingTestHost { Floating = false }; var teardowns = 0;
        var video = new MandatoryVideoScheduler(host, library: () => new[] { "/test/clip.mp4" }) { DeferTrigger = LockCardWindow.DeferVideo };
        CoreEngine.Video = video; BrowserMediaSession.Shared.TearDownTakeover = () => teardowns++;
        var card = new VideoFeatureControl(); var window = new Window { Content = card }; window.Show();
        static void Press(Control r, string n) => r.FindControl<Button>(n)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        MessageDialog ClickTest() { Press(card, "BtnTestVideo"); Dispatcher.UIThread.RunJobs(); return Assert.Single(window.OwnedWindows.OfType<MessageDialog>()); }
        try
        {
            BrowserMediaSession.Shared.ReplaceSession(BrowserMediaSession.MediaOwner.Remote, takeover: true); LockCardWindow.BeginWebVideoTakeover(); Assert.True(LockCardWindow.DeferVideo(() => { }));
            var noDlg = ClickTest(); Assert.Equal("Please Wait", noDlg.Title); Assert.Contains("Another interaction is in progress (WebVideo).", noDlg.FindControl<TextBlock>("TxtMessage")!.Text);
            Press(noDlg, "BtnCancel"); await card.TestVideoRun;
            Assert.True(teardowns == 0 && BrowserMediaSession.Shared.HoldsScreen && LockCardWindow.WebVideoClaimed && !video.IsPlaying);
            var panicDlg = ClickTest(); PanicSurfaces.All.Single(s => s.Id == "video-test-error").Stop(null);
            Assert.False(panicDlg.IsVisible); await card.TestVideoRun; Assert.False(video.IsPlaying);
            Press(ClickTest(), "BtnOk"); await card.TestVideoRun;
            Assert.True(teardowns == 1 && !BrowserMediaSession.Shared.HoldsScreen && !LockCardWindow.WebVideoClaimed && video.IsPlaying);
            BrowserMediaSession.Shared.ReplaceSession(BrowserMediaSession.MediaOwner.Autonomy, takeover: true); MandatoryVideoOverlay.Instance.ShowMessage(AttentionVerdict.Fail, 60_000, () => { }); Assert.True(LockCardWindow.DeferVideo(() => { }));
            var stuckDlg = ClickTest(); Assert.Equal("Video Playing", stuckDlg.Title); Press(stuckDlg, "BtnOk"); await card.TestVideoRun;
            Assert.True(teardowns == 2 && host.CloseCalls >= 1 && MandatoryVideoOverlay.Instance.Messages.Count == 0 && video.IsPlaying);
            foreach (var (code, _, _) in LocalizationManager.AvailableLanguages)
            { LocalizationManager.Instance.SetLanguage(code); Assert.NotEqual("title_please_wait", Loc.Get("title_please_wait")); Assert.Contains("WebVideo", Loc.GetF("msg_another_interaction_in_progress_0", "WebVideo")); }
        }
        finally
        {
            video.ForceCleanup(); LockCardWindow.ForceCloseAll(); LockCardWindow.EndWebVideo(); BrowserMediaSession.Shared.OnMediaStopped("test-cleanup");
            BrowserMediaSession.Shared.TearDownTakeover = prevTearDown; LocalizationManager.Instance.SetLanguage(prevLang); CoreEngine.Video = prevVideo;
            foreach (var w in window.OwnedWindows.ToArray()) w.Close(); window.Close();
        }
    });

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public Task Test_reset_keeps_a_strict_or_Lockdown_lock_card_open(bool strict, bool lockdown) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup(); var prev = LockdownService.Current; var ld = LockdownService.Current = new LockdownService();
        try
        {
            if (lockdown) ld.Activate(TimeSpan.FromMinutes(30));
            LockCardWindow.ShowOnAllMonitors("obey", 1, strictMode: strict, isTest: true);
            LockCardWindow.ForceResetInteractionQueue(); Dispatcher.UIThread.RunJobs();
            Assert.True(LockCardWindow.IsAnyOpen());
        }
        finally { ld.Deactivate(); LockdownService.Current = prev; LockCardWindow.ForceCloseAll(); }
        return Task.CompletedTask;
    });
}
