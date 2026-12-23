using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Video;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF bd659f9f3: the Video card's "Shows as" switch, and a floating mandatory video is ONE
/// small, non-activating window instead of full screen, with no attention checks; strict stays full screen.</summary>
public sealed class MandatoryVideoFloatingTests
{
    [Theory]
    [InlineData(1080, 1920)]
    [InlineData(1920, 1080)]
    [InlineData(1024, 1024)]
    public void The_floating_window_fits_the_decoded_aspect_inside_its_size_budget(int width, int height)
    {
        var fit = MandatoryVideoOverlay.FloatingFrameSize(new Size(640, 360), new PixelSize(width, height));
        Assert.InRange(fit.Width, 1, 640);
        Assert.InRange(fit.Height, 1, 360);
        Assert.Equal((double)width / height, fit.Width / fit.Height, 6);
    }

    private static void EnsureApp()
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
    }

    [Fact]
    public async Task The_card_offers_full_screen_and_floating_and_saves_the_pick()
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            EnsureApp();
            var s = CoreSettings.Current;
            var saved = s.MandatoryVideoFloating;
            s.MandatoryVideoFloating = false;
            var card = new VideoFeatureControl();
            var host = new Window { Content = card };
            host.Show();
            try
            {
                var cmb = card.FindControl<ComboBox>("CmbAppearance")!;
                var note = card.FindControl<TextBlock>("TxtAppearanceNote")!;
                var items = cmb.Items.OfType<ComboBoxItem>().ToList();
                Assert.Equal(new object?[] { Loc.Get("video_appearance_fullscreen"), Loc.Get("video_appearance_floating") }, items.Select(i => i.Content));
                Assert.Same(items[0], cmb.SelectedItem);
                Assert.False(note.IsVisible);

                cmb.SelectedItem = items[1];
                Dispatcher.UIThread.RunJobs();
                Assert.True(s.MandatoryVideoFloating);
                Assert.True(note.IsVisible, "the strict note shows while floating is picked");

                cmb.SelectedItem = cmb.Items.OfType<ComboBoxItem>().First();
                Dispatcher.UIThread.RunJobs();
                Assert.False(s.MandatoryVideoFloating);
            }
            finally
            {
                host.Close();
                s.MandatoryVideoFloating = saved;
            }
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void A_Lockdown_keeps_the_video_full_screen()
    {
        var s = CoreSettings.Current;
        var (saved, previous) = (s.MandatoryVideoFloating, ConditioningControlPanel.Services.LockdownService.Current);
        try
        {
            s.MandatoryVideoFloating = true;
            Assert.True(MandatoryVideoOverlay.Floats(strict: false));
            var ld = ConditioningControlPanel.Services.LockdownService.Current = new ConditioningControlPanel.Services.LockdownService();
            ld.Activate(TimeSpan.FromMinutes(30));
            Assert.False(MandatoryVideoOverlay.Floats(strict: false));
        }
        finally
        {
            ConditioningControlPanel.Services.LockdownService.Current?.Deactivate();
            ConditioningControlPanel.Services.LockdownService.Current = previous;
            s.MandatoryVideoFloating = saved;
        }
    }

    [Fact]
    public async Task A_floating_video_is_one_small_unfocused_window_and_strict_stays_full_screen()
    {
        try { _ = new LibVlcAudio("--aout=dummy"); }
        catch (Exception e) { Assert.Skip("libvlc not available: " + e.Message); }
        var s = CoreSettings.Current;
        var saved = (s.MandatoryVideoFloating, s.AttentionChecksEnabled, s.AudioDuckingEnabled, s.MandatoryVideoFloatingSizePercent);
        var o = MandatoryVideoOverlay.Instance;
        var clip = Path.Combine(Path.GetTempPath(), "ccp-missing-" + Guid.NewGuid().ToString("N") + ".mp4");
        await AvaloniaTestDispatcher.RunAsync(async () =>
        {
            EnsureApp();
            try
            {
                (s.MandatoryVideoFloating, s.AttentionChecksEnabled, s.AudioDuckingEnabled, s.MandatoryVideoFloatingSizePercent) = (true, true, false, 33);

                o.Show(clip, strict: false);
                await MandatoryVideoOverlayTests.Until(() => o.Windows.Count == 1);
                var w = Assert.Single(o.Windows);
                Assert.True(o.Floating);
                Assert.False(o.AttentionArmed, "a floating video has no attention checks");
                Assert.True(w.Topmost);
                Assert.False(w.IsVisible, "no black window before the first presented frame");
                Assert.NotEqual(WindowState.FullScreen, w.WindowState);
                Assert.False(w.ShowActivated, "a floating window never takes focus");
                var scr = w.Screens.Primary ?? w.Screens.All[0];
                var areaW = (int)(scr.WorkingArea.Width / scr.Scaling);
                var expected = MandatoryVideoPresentation.FloatingRect(areaW, (int)(scr.WorkingArea.Height / scr.Scaling), new Random(1), 33);
                Assert.Equal((double)expected.W, w.Width);
                Assert.Equal((double)expected.H, w.Height);
                Assert.True(w.Width < areaW, "smaller than the screen");
                o.CloseAll();
                Assert.Empty(o.Windows);

                // Strict always covers the screen, and keeps its attention checks.
                o.Show(clip, strict: true);
                await MandatoryVideoOverlayTests.Until(() => o.Windows.Count == 1);
                w = Assert.Single(o.Windows);
                Assert.False(o.Floating);
                Assert.True(o.AttentionArmed);
                Assert.Equal(WindowState.FullScreen, w.WindowState);
                o.CloseAll();

                // Floating off: full screen as always.
                s.MandatoryVideoFloating = false;
                o.Show(clip, strict: false);
                await MandatoryVideoOverlayTests.Until(() => o.Windows.Count == 1);
                Assert.False(o.Floating);
                Assert.Equal(WindowState.FullScreen, Assert.Single(o.Windows).WindowState);
            }
            finally
            {
                o.CloseAll();
                (s.MandatoryVideoFloating, s.AttentionChecksEnabled, s.AudioDuckingEnabled, s.MandatoryVideoFloatingSizePercent) = saved;
            }
        });
    }

    // VLC first reports a 720x576 .ts or .mpg as 5:4, then as its real 16:9 (VlcFrameSink.Display).
    [Fact]
    public Task A_corrected_picture_shape_uses_the_first_box_again_wherever_the_window_is_now() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        var w = new Window { Width = 640, Height = 360, Position = new PixelPoint(100, 100) };
        var surface = new MandatoryVideoOverlay.Surface(w, null!, null!, null!, null!, null!, null!, null!, null!);
        void Fit(int width, int height) => MandatoryVideoOverlay.FitFloatingFrame(surface, new PixelSize(width, height));
        try
        {
            Fit(720, 576);
            Assert.Equal((450.0, 360.0, new PixelPoint(195, 100)), (w.Width, w.Height, w.Position));
            Fit(1024, 576);
            Assert.Equal((640.0, 360.0, new PixelPoint(100, 100)), (w.Width, w.Height, w.Position));

            Fit(720, 576);
            w.Position = new PixelPoint(495, 300);   // dragged between the two: it grows around its new centre
            Fit(1024, 576);
            Assert.Equal((640.0, 360.0, new PixelPoint(400, 300)), (w.Width, w.Height, w.Position));

            (w.Width, w.Height) = (320, 180);   // resized from outside: that is the box from now on
            Fit(720, 576);
            Fit(1024, 576);
            Assert.Equal((320.0, 180.0), (w.Width, w.Height));
        }
        finally { w.Close(); }
        return Task.CompletedTask;
    });

    /// <summary>ccp-bugs #1979: the frames of a floating clip are kept at its own window's size, those of a full screen
    /// clip at the largest monitor's.</summary>
    [Fact]
    public Task The_frame_limit_is_the_floating_window_or_the_largest_monitor() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        var w = new Window { Width = 640, Height = 360 };
        var surface = new MandatoryVideoOverlay.Surface(w, null!, null!, null!, null!, null!, null!, null!, null!);
        try
        {
            var screens = w.Screens.All;
            var scale = Math.Max(w.RenderScaling, screens.Max(s => s.Scaling));
            Assert.Equal(new PixelSize((int)Math.Ceiling(640 * scale), (int)Math.Ceiling(360 * scale)),
                MandatoryVideoOverlay.LargestShown(surface, floating: true));
            Assert.Equal(new PixelSize(screens.Max(s => s.Bounds.Width), screens.Max(s => s.Bounds.Height)),
                MandatoryVideoOverlay.LargestShown(surface, floating: false));
            Assert.Equal(default(PixelSize), MandatoryVideoOverlay.LargestShown(null, floating: false));
            w.Width = double.NaN;   // sized by its content: nothing to go by
            Assert.Equal(default(PixelSize), MandatoryVideoOverlay.LargestShown(surface, floating: true));
        }
        finally { w.Close(); }
        return Task.CompletedTask;
    });

    /// <summary>WPF VideoFeatureControl.xaml:300-319 and .xaml.cs:70-78: while Floating is the pick the
    /// Mini Game reads as off, its rows grey out and a note shows; the saved setting is never written.</summary>
    [Fact]
    public async Task Floating_greys_out_the_mini_game_without_touching_the_setting()
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            EnsureApp();
            var s = CoreSettings.Current;
            var (savedFloating, savedChecks) = (s.MandatoryVideoFloating, s.AttentionChecksEnabled);
            s.MandatoryVideoFloating = true;
            s.AttentionChecksEnabled = true;
            var card = new VideoFeatureControl();
            var host = new Window { Content = card };
            host.Show();
            try
            {
                var chk = card.FindControl<CheckBox>("ChkMiniGame")!;
                var row = card.FindControl<Grid>("RowMiniGame")!;
                var section = card.FindControl<OptionSection>("SectionMiniGame")!; // WPF 7.4.5: an OptionSection
                var note = card.FindControl<TextBlock>("TxtMiniGameFloatNote")!;
                Assert.False(chk.IsChecked);
                Assert.False(row.IsEnabled);
                Assert.False(section.IsEnabled);
                Assert.True(note.IsVisible);
                Assert.Equal(Loc.Get("video_minigame_floating_note"), note.Text);
                Assert.True(s.AttentionChecksEnabled, "the view greys out, the saved setting stays");

                var cmb = card.FindControl<ComboBox>("CmbAppearance")!;
                cmb.SelectedItem = cmb.Items.OfType<ComboBoxItem>().Single(i => Equals(i.Tag, false));
                Dispatcher.UIThread.RunJobs();
                Assert.True(chk.IsChecked);
                Assert.True(row.IsEnabled);
                Assert.True(section.IsEnabled);
                Assert.False(note.IsVisible);
            }
            finally
            {
                host.Close();
                (s.MandatoryVideoFloating, s.AttentionChecksEnabled) = (savedFloating, savedChecks);
            }
            return Task.CompletedTask;
        });
    }
}
