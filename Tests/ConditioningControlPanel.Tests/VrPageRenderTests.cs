using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ConditioningControlPanel.Services.Vr;
using ConditioningControlPanel.Views.Tabs;
using Xunit;

namespace ConditioningControlPanel.Tests;

/// <summary>
/// The VR page builds and lays out offscreen without a MainWindow, Prime and below Prime, as the simple page
/// (BRIEF-SIMPLE: not paired, paired with the one video dropdown closed and open, playing), and the Play wall carries
/// its VR card. Set CCP_SHOTS_DIR for vr-*.png stills; set CCP_VR_THUMBS to a folder of &lt;ht&gt;.jpg catalogue
/// thumbnails to see the dropdown and the cards with their real pictures.
/// </summary>
[Collection(CompanionWpfRenderCollection.Name)]
public class VrPageRenderTests
{
    private static readonly (string Ht, string Title, VrCaps Caps)[] Videos =
    {
        ("107110", "Bambi Slavedoll Induction", new VrCaps(true, true, true)),
        ("9815", "Sissy Virus Installation", new VrCaps(true, false, true)),
        ("128126", "Bambi Forever Enhanced", new VrCaps(true, true, false)),
        ("42488", "Bambi TikTok 7", new VrCaps(false, false, true)),
        ("46754", "Overload", new VrCaps(true, true, true)),
        ("80089", "Bambi Always Win - Enhanced", new VrCaps(true, false, true)),
        ("113466", "Bambi Tiktok 1 - CCP Enhanced", new VrCaps(true, true, true)),
        ("40306", "The Bambi Beauty Academy - Class 01 - Life Changing Nipple Play!", new VrCaps(true, true, true)),
    };

    private static List<VrIndexEntry> Rows()
    {
        var thumbs = Environment.GetEnvironmentVariable("CCP_VR_THUMBS");
        return Videos.Select(v =>
        {
            string? thumb = null;
            if (!string.IsNullOrEmpty(thumbs))
            {
                var path = Path.Combine(thumbs, v.Ht + ".jpg");
                if (File.Exists(path)) thumb = new Uri(path).AbsoluteUri;
            }
            return new VrIndexEntry(v.Ht, v.Caps, v.Title, thumb);
        }).ToList();
    }

    private static void Realize(FrameworkElement element, double width)
    {
        element.Measure(new Size(width, double.PositiveInfinity));
        element.Arrange(new Rect(new Point(0, 0), new Size(width, element.DesiredSize.Height)));
        element.UpdateLayout();
        element.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
        element.Measure(new Size(width, double.PositiveInfinity));
        element.Arrange(new Rect(new Point(0, 0), new Size(width, element.DesiredSize.Height)));
        element.UpdateLayout();
    }

    private static void Shot(FrameworkElement element, string name)
    {
        var dir = Environment.GetEnvironmentVariable("CCP_SHOTS_DIR");
        if (string.IsNullOrEmpty(dir)) return;
        Directory.CreateDirectory(dir);
        var w = (int)Math.Ceiling(element.ActualWidth);
        var h = (int)Math.Ceiling(element.ActualHeight);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x1A, 0x12, 0x30)), null, new Rect(0, 0, w, h));
            dc.DrawRectangle(new VisualBrush(element) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top },
                null, new Rect(0, 0, w, h));
        }
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(Path.Combine(dir, name));
        enc.Save(fs);
    }

    /// <summary>The page's own content, unscrolled, so a still shows all of it.</summary>
    private static Grid Content(VrTabView page)
    {
        var scroll = (ScrollViewer)page.FindName("PageScroll");
        var body = (FrameworkElement)scroll.Content;
        scroll.Content = null;
        var host = new Grid();
        host.Resources.MergedDictionaries.Add(InputStyles());
        host.Children.Add(body);
        return host;
    }

    private static void Status(VrTabView page, bool paired, VrHeadset headset)
    {
        var (key, problem) = MainWindow.VrStatusLine(headset, lockdown: false, prime: true, null);
        page.ShowStatus(paired, Localization.Loc.Get(key), headset.State != VrHeadsetState.None, problem);
    }

    private static ComboBox Pick(VrTabView page) => (ComboBox)page.FindName("VideoPick");
    private static Button Btn(VrTabView page, string name) => (Button)page.FindName(name);
    private static string Text(Button b) => b.Content as string ?? "";

    [Fact]
    public void Paired_the_page_lists_every_video_in_one_dropdown_and_play_and_watch_follow_what_the_video_has() => WpfRenderHarness.OnStaThread(() =>
    {
        var page = PrimePage();
        Status(page, paired: true, new VrHeadset(true, VrHeadsetState.Idle, null, DateTime.UtcNow));
        var host = Content(page);
        Realize(host, 1100);

        Assert.True(page.PickerShown);
        Assert.Equal(Visibility.Collapsed, ((FrameworkElement)page.FindName("PrimeCard")).Visibility);
        var pick = Pick(page);
        Assert.Equal(Videos.Length, pick.Items.Count);
        Assert.Equal("107110", page.SelectedVideo!.Ht);
        Assert.Equal(Localization.Loc.Get("vr_btn_play"), Text(Btn(page, "BtnPlay")));
        Assert.Equal(Localization.Loc.Get("vr_btn_watch"), Text(Btn(page, "BtnWatch")));
        Assert.True(Btn(page, "BtnPlay").IsEnabled);
        Assert.True(Btn(page, "BtnWatch").IsEnabled);

        // A session with no level: Watch only. A level with no session: Play only.
        Assert.True(page.SelectVideo("128126"));
        Assert.False(Btn(page, "BtnPlay").IsEnabled);
        Assert.True(Btn(page, "BtnWatch").IsEnabled);
        Assert.True(page.SelectVideo("42488"));
        Assert.True(Btn(page, "BtnPlay").IsEnabled);
        Assert.False(Btn(page, "BtnWatch").IsEnabled);

        // Play sends the level at medium; Watch the session with the Deeper show when the video has one.
        var sent = new List<VrIntent>();
        page.SendRequested += sent.Add;
        page.SelectVideo("107110");
        Btn(page, "BtnPlay").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Btn(page, "BtnWatch").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        page.SelectVideo("9815");
        Btn(page, "BtnWatch").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(3, sent.Count);
        Assert.Equal((VrMode.Play, "107110", VrWire.Medium), (sent[0].Mode, sent[0].Track, sent[0].Difficulty));
        Assert.Equal((VrMode.Session, "107110", VrWire.ShowDeeper), (sent[1].Mode, sent[1].Track, sent[1].Show));
        Assert.Equal((VrMode.Session, "9815", VrWire.ShowPlain), (sent[2].Mode, sent[2].Track, sent[2].Show));

        // A refreshed list keeps the chosen video.
        page.ShowVideos(Rows());
        Assert.Equal("9815", page.SelectedVideo!.Ht);
    });

    [Fact]
    public void Below_prime_the_page_stays_visible_and_every_choice_is_locked() => WpfRenderHarness.OnStaThread(() =>
    {
        var page = NewPage();
        page.ShowVideos(Rows());
        page.Paint(prime: false, lockdown: false);
        Status(page, paired: false, VrHeadset.Unknown);
        var host = Content(page);
        Realize(host, 1100);

        Assert.Equal(Visibility.Visible, ((FrameworkElement)page.FindName("PrimeCard")).Visibility);
        Assert.False(Btn(page, "BtnPairGo").IsEnabled);
        Status(page, paired: true, new VrHeadset(true, VrHeadsetState.Idle, null, DateTime.UtcNow));
        Realize(host, 1100);
        Assert.False(Btn(page, "BtnPlay").IsEnabled);
        Assert.False(Btn(page, "BtnWatch").IsEnabled);
        Assert.True(Btn(page, "BtnUnpair").IsEnabled);
        Shot(host, "vr-page-locked.png");
    });

    [Fact]
    public void Lockdown_greys_play_and_watch_and_says_why_while_unpair_stays_open() => WpfRenderHarness.OnStaThread(() =>
    {
        var page = NewPage();
        page.ShowVideos(Rows());
        page.Paint(prime: true, lockdown: true);
        var (key, problem) = MainWindow.VrStatusLine(new VrHeadset(true, VrHeadsetState.Idle, null, null), lockdown: true, prime: true, null);
        page.ShowStatus(paired: true, Localization.Loc.Get(key), false, problem);
        var host = Content(page);
        Realize(host, 1100);
        Assert.False(Btn(page, "BtnPlay").IsEnabled);
        Assert.False(Btn(page, "BtnWatch").IsEnabled);
        Assert.True(Btn(page, "BtnUnpair").IsEnabled);
        Assert.Equal(Visibility.Visible, ((FrameworkElement)page.FindName("StatusRow")).Visibility);
        Assert.Equal(Localization.Loc.Get("vr_err_lockdown"), ((TextBlock)page.FindName("TxtHeadset")).Text);
    });

    [Fact]
    public void The_play_wall_carries_the_vr_card() => WpfRenderHarness.OnStaThread(() =>
    {
        var wall = new PlayTabView();
        Assert.NotNull(wall.SlotVr);
        Assert.NotNull(wall.PlayLockVr);
        wall.SlotVr.Measure(new Size(520, double.PositiveInfinity));
        wall.SlotVr.Arrange(new Rect(new Point(0, 0), new Size(520, wall.SlotVr.DesiredSize.Height)));
        wall.SlotVr.UpdateLayout();
        Shot(wall.SlotVr, "vr-play-card.png");
    });

    // ---- the simple page (BRIEF-SIMPLE): not paired, paired with the dropdown closed and open, playing ----

    /// <summary>A VR page wearing the app's input styles: App.xaml merges Resources/Theme/Inputs.xaml (the dark house
    /// ComboBox the video dropdown takes implicitly), the shared render harness does not, so the page merges it here.</summary>
    private static VrTabView NewPage()
    {
        var page = new VrTabView();
        page.Resources.MergedDictionaries.Add(InputStyles());
        return page;
    }

    /// <summary>Content() lifts the page's body out of the page, so the still's host carries the same styles.</summary>
    private static ResourceDictionary InputStyles() => new()
    {
        Source = new Uri("pack://application:,,,/ConditioningControlPanel;component/Resources/Theme/Inputs.xaml"),
    };

    private static VrTabView PrimePage()
    {
        var page = NewPage();
        page.Paint(prime: true, lockdown: false);
        page.ShowVideos(Rows());
        return page;
    }

    private static VrIndexEntry? Find(string? ht) => Rows().FirstOrDefault(r => r.Ht == ht);

    private static string VisibleText(FrameworkElement root) => string.Join("\n", Descendants<TextBlock>(root)
        .Where(t => t.IsVisible || t.Visibility == Visibility.Visible).Select(t => t.Text));

    private static IEnumerable<Button> ShownButtons(FrameworkElement root) =>
        Descendants<Button>(root).Where(b => b.ActualWidth > 0);   // a collapsed button lays out at zero

    /// <summary>A stand-in for the video's HypnoTube page (a test never fetches HypnoTube): the catalogue picture when
    /// CCP_VR_THUMBS has it, under a plain page bar.</summary>
    private static FrameworkElement StandInPage(string ht)
    {
        var grid = new Grid { Background = new SolidColorBrush(Color.FromRgb(0x14, 0x14, 0x14)) };
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(26) });
        grid.RowDefinitions.Add(new RowDefinition());
        grid.Children.Add(new TextBlock { Text = "  HypnoTube page (test stand-in)", Foreground = Brushes.White, FontSize = 12,
                                          VerticalAlignment = VerticalAlignment.Center });
        var thumbs = Environment.GetEnvironmentVariable("CCP_VR_THUMBS");
        var path = string.IsNullOrEmpty(thumbs) ? null : Path.Combine(thumbs, ht + ".jpg");
        if (path != null && File.Exists(path))
        {
            var img = new Image { Source = new BitmapImage(new Uri(path)), Stretch = Stretch.Uniform, Margin = new Thickness(10) };
            Grid.SetRow(img, 1);
            grid.Children.Add(img);
        }
        return grid;
    }

    [Fact]
    public void Not_paired_shows_one_line_the_code_box_one_pair_button_and_the_warning_only() => WpfRenderHarness.OnStaThread(() =>
    {
        var page = PrimePage();
        Status(page, paired: false, VrHeadset.Unknown);
        MainWindow.PaintVrPlaying(page, null, Find);
        var host = Content(page);
        Realize(host, 1100);
        Assert.True(page.PairBoxShown);
        Assert.False(page.PickerShown);
        Assert.False(page.PlayingShown);
        Assert.Equal(Visibility.Collapsed, ((FrameworkElement)page.FindName("StatusRow")).Visibility);
        var status = (FrameworkElement)page.FindName("StatusCard");
        var text = VisibleText(status);
        Assert.Contains(Localization.Loc.Get("vr_pair_steps"), text);
        Assert.Contains(Localization.Loc.Get("vr_pair_warning"), text);
        Assert.DoesNotContain("!", text);
        var buttons = ShownButtons(status).ToList();
        Assert.Single(buttons);
        Assert.Equal(Localization.Loc.Get("vr_pair_go"), Text(buttons[0]));
        Shot(host, "vr-simple-1-not-paired.png");
    });

    [Fact]
    public void Paired_is_one_status_line_with_unpair_and_the_dropdown_with_play_and_watch() => WpfRenderHarness.OnStaThread(() =>
    {
        var page = PrimePage();
        Status(page, paired: true, new VrHeadset(true, VrHeadsetState.Idle, null, DateTime.UtcNow));
        MainWindow.PaintVrPlaying(page, null, Find);
        var host = Content(page);
        Realize(host, 1100);
        Assert.False(page.PairBoxShown);
        Assert.True(page.PickerShown);
        Assert.False(page.PlayingShown);
        var status = (FrameworkElement)page.FindName("StatusCard");
        Assert.Equal(Visibility.Visible, status.Visibility);
        var statusButtons = ShownButtons(status).ToList();
        Assert.Single(statusButtons);
        Assert.Equal(Localization.Loc.Get("vr_btn_unpair"), Text(statusButtons[0]));
        Assert.Equal(Localization.Loc.Get("vr_ready"), ((TextBlock)page.FindName("TxtHeadset")).Text);
        var picker = (FrameworkElement)page.FindName("PickerCard");
        Assert.Equal(2, ShownButtons(picker).Count());
        Assert.Single(Descendants<ComboBox>(picker));
        // The chosen video's picture shows larger beside the dropdown.
        var thumb = (Border)page.FindName("PickThumb");
        Assert.Equal(192, thumb.ActualWidth);
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CCP_VR_THUMBS"))) Assert.IsType<ImageBrush>(thumb.Background);
        // The dropdown names the chosen video in light text on the dark house ComboBox (Inputs.xaml), never the stock one.
        var pick = Pick(page);
        Assert.Same(pick.FindResource("SurfaceBgBrush"), pick.Background);
        var shown = Descendants<TextBlock>(pick).FirstOrDefault(t => t.Text == "Bambi Slavedoll Induction");
        Assert.NotNull(shown);
        Assert.Equal(((SolidColorBrush)pick.FindResource("TextLightBrush")).Color, ((SolidColorBrush)shown!.Foreground).Color);
        Shot(host, "vr-simple-2-paired.png");

        // Unpair is one press, handed to the window.
        var unpairs = 0;
        page.UnpairRequested += () => unpairs++;
        Btn(page, "BtnUnpair").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(1, unpairs);
    });

    [Fact]
    public void The_open_dropdown_shows_every_video_with_its_thumbnail_and_title() => WpfRenderHarness.OnStaThread(() =>
    {
        var page = PrimePage();
        Status(page, paired: true, new VrHeadset(true, VrHeadsetState.Idle, null, DateTime.UtcNow));
        page.SelectVideo("9815");
        var host = Content(page);
        Realize(host, 1100);

        // The list the dropdown opens, drawn in place under the dropdown (a test never opens a real popup window on the
        // owner's screen): the template's popup content, lifted out and laid over the page.
        var pick = Pick(page);
        pick.ApplyTemplate();
        var popup = (Popup)pick.Template.FindName("PART_Popup", pick);
        var list = (FrameworkElement)popup.Child;
        popup.Child = null;
        var at = pick.TranslatePoint(new Point(0, pick.ActualHeight), host);
        var overlay = new Canvas();
        Canvas.SetLeft(list, at.X);
        Canvas.SetTop(list, at.Y);
        overlay.Children.Add(list);
        host.Children.Add(overlay);
        Realize(host, 1100);
        var bottom = at.Y + list.ActualHeight + 20;
        if (bottom > host.ActualHeight) { host.MinHeight = bottom; Realize(host, 1100); }

        var titles = Descendants<TextBlock>(list).Select(t => t.Text).ToList();
        foreach (var v in Videos.Take(5)) Assert.Contains(v.Title, titles);
        Assert.True(list.ActualWidth >= pick.ActualWidth - 1);
        Shot(host, "vr-simple-3-paired-dropdown-open.png");
    });

    [Fact]
    public void Playing_a_level_is_one_card_with_its_thumbnail_the_muted_page_panel_and_stop() => WpfRenderHarness.OnStaThread(() =>
    {
        var page = PrimePage();
        Status(page, paired: true, new VrHeadset(true, VrHeadsetState.Inside, VrMode.Play, DateTime.UtcNow));
        page.ShowVideoPage(StandInPage("107110"));
        MainWindow.PaintVrPlaying(page, new VrPlayingCard(VrMode.Play, "107110", null, VrPlayLine.Playing), Find);
        var host = Content(page);
        Realize(host, 1100);

        Assert.True(page.PlayingShown);
        Assert.True(page.VideoPageShown);
        Assert.Equal("Bambi Slavedoll Induction", page.PlayingTitle);
        Assert.Equal(Localization.Loc.Get("vr_line_playing"), page.PlayingLine);
        // The status card steps aside while the playing card speaks for the headset; the dropdown stays to switch.
        Assert.Equal(Visibility.Collapsed, ((FrameworkElement)page.FindName("StatusCard")).Visibility);
        Assert.True(page.PickerShown);
        var card = (FrameworkElement)page.FindName("PlayingCard");
        var buttons = Descendants<Button>(card).Where(b => b.Visibility == Visibility.Visible).ToList();
        Assert.Single(buttons);
        Assert.Equal(Localization.Loc.Get("vr_btn_stop"), Text(buttons[0]));
        var slot = (FrameworkElement)page.FindName("VideoPageHost");
        Assert.Equal(480, slot.ActualWidth);
        Assert.Equal(270, slot.ActualHeight);
        Assert.DoesNotContain("vr_", VisibleText(card));
        Shot(host, "vr-simple-4-playing.png");

        // The card goes with the pick; the page closes with it.
        page.HideVideoPage();
        MainWindow.PaintVrPlaying(page, null, Find);
        Assert.False(page.PlayingShown);
        Assert.Equal(Visibility.Visible, ((FrameworkElement)page.FindName("StatusCard")).Visibility);
    });

    [Fact]
    public void Playing_drift_is_the_same_card_with_the_drift_picture_and_no_page() => WpfRenderHarness.OnStaThread(() =>
    {
        var page = PrimePage();
        Status(page, paired: true, new VrHeadset(true, VrHeadsetState.Inside, VrMode.Drift, DateTime.UtcNow));
        MainWindow.PaintVrPlaying(page, new VrPlayingCard(VrMode.Drift, null, null, VrPlayLine.Playing), Find);
        var host = Content(page);
        Realize(host, 1100);
        Assert.True(page.PlayingShown);
        Assert.False(page.VideoPageShown);
        Assert.Equal(Localization.Loc.Get("vr_drift_title"), page.PlayingTitle);
    });

    [Fact]
    public void A_queued_video_waiting_for_the_headset_marks_the_button_that_sent_it_and_says_so() => WpfRenderHarness.OnStaThread(() =>
    {
        var page = PrimePage();
        Status(page, paired: true, new VrHeadset(true, VrHeadsetState.None, null, null));
        page.SelectVideo("9815");
        var intent = VrService.WatchIntentFor(Find("9815"))!;
        var track = new VrSendTracker(intent, DateTime.UtcNow);
        track.OnAnswer(true, VrHeadsetState.None, null, DateTime.UtcNow);
        page.MarkPick(track.Key, track.ButtonLabelKey(DateTime.UtcNow));
        MainWindow.PaintVrPlaying(page, new VrPlayingCard(VrMode.Session, "9815", null, VrPlayLine.WaitingOff), Find);
        var host = Content(page);
        Realize(host, 1100);
        Assert.Equal(Localization.Loc.Get("vr_line_waiting_off"), page.PlayingLine);
        Assert.Equal(Localization.Loc.Get("vr_btn_sent"), Text(Btn(page, "BtnWatch")));
        Assert.Equal(Localization.Loc.Get("vr_btn_play"), Text(Btn(page, "BtnPlay")));
        // Another video in the dropdown reads Play and Watch again.
        page.SelectVideo("107110");
        Assert.Equal(Localization.Loc.Get("vr_btn_watch"), Text(Btn(page, "BtnWatch")));
    });

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T t) yield return t;
            foreach (var d in Descendants<T>(child)) yield return d;
        }
    }
}
