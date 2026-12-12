using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Vr;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// PORTED from WPF Tests/ConditioningControlPanel.Tests/VrPageRenderTests.cs (7.4.7, lane zvr). The VR page builds and lays
/// out headless, Prime and below Prime, as the simple page (not paired, paired, playing, Lockdown, a queued send), with the
/// same named parts and the same assertions as WPF. Stills go to C:/Projects/ccp-p9-proof/zvr/ when C:/Projects exists
/// (vr-ava-*.png; the WPF stills of the same states are rendered with CCP_SHOTS_DIR into the wpf/ folder beside them).
/// </summary>
public sealed class VrPageTests
{
    private const string ProofDir = "C:/Projects/ccp-p9-proof/zvr";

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

    private static List<VrIndexEntry> Rows() => Videos.Select(v => new VrIndexEntry(v.Ht, v.Caps, v.Title, null)).ToList();

    private static VrIndexEntry? Find(string? ht) => Rows().FirstOrDefault(r => r.Ht == ht);

    [Fact]
    public Task Not_paired_shows_one_line_the_code_box_one_pair_button_and_the_warning_only() => Page(true, (page, window) =>
    {
        Status(page, paired: false, VrHeadset.Unknown);
        MainShellWindow.PaintVrPlaying(page, null, Find);
        Layout(window);
        Assert.True(page.PairBoxShown);
        Assert.False(page.PickerShown);
        Assert.False(page.PlayingShown);
        Assert.False(page.PrimeCardShown);
        Assert.False(Named<Control>(page, "StatusRow").IsVisible);
        var status = Named<Control>(page, "StatusCard");
        var text = VisibleText(status);
        Assert.Contains(Loc.Get("vr_pair_steps"), text);
        Assert.Contains(Loc.Get("vr_pair_warning"), text);
        Assert.DoesNotContain("!", text);
        var buttons = ShownButtons(status).ToList();
        Assert.Single(buttons);
        Assert.Equal(Loc.Get("vr_pair_go"), buttons[0].Content?.ToString());
        Save(window, "vr-ava-1-not-paired.png");
    });

    [Fact]
    public Task Paired_is_one_status_line_with_unpair_and_the_dropdown_with_play_and_watch() => Page(true, (page, window) =>
    {
        Status(page, paired: true, new VrHeadset(true, VrHeadsetState.Idle, null, DateTime.UtcNow));
        MainShellWindow.PaintVrPlaying(page, null, Find);
        Layout(window);
        Assert.False(page.PairBoxShown);
        Assert.True(page.PickerShown);
        Assert.False(page.PlayingShown);
        var status = Named<Control>(page, "StatusCard");
        Assert.True(status.IsVisible);
        var statusButtons = ShownButtons(status).ToList();
        Assert.Single(statusButtons);
        Assert.Equal(Loc.Get("vr_btn_unpair"), statusButtons[0].Content?.ToString());
        Assert.Equal(Loc.Get("vr_ready"), page.StatusText);
        var picker = Named<Control>(page, "PickerCard");
        Assert.Equal(2, ShownButtons(picker).Count());
        Assert.Single(picker.GetVisualDescendants().OfType<ComboBox>());
        Assert.Equal(192, Named<Control>(page, "PickThumb").Bounds.Width);
        Assert.Equal("107110", page.SelectedVideo?.Ht);
        Assert.Equal(Loc.Get("vr_btn_play"), page.PlayLabel);
        Assert.Equal(Loc.Get("vr_btn_watch"), page.WatchLabel);
        Save(window, "vr-ava-2-paired.png");

        // Unpair is one press, handed to the window.
        var unpairs = 0;
        page.UnpairRequested += () => unpairs++;
        Named<Button>(page, "BtnUnpair").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(1, unpairs);

        // Play sends the chosen video's level, Watch its session (VrService picks the intent, as WPF).
        var sent = new List<VrIntent>();
        page.SendRequested += sent.Add;
        Named<Button>(page, "BtnPlay").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Named<Button>(page, "BtnWatch").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(2, sent.Count);
        Assert.All(sent, i => Assert.Equal("107110", i.Track));
        Assert.NotEqual(sent[0].Mode, sent[1].Mode);
    });

    [Fact]
    public Task Below_prime_the_page_stays_visible_and_every_choice_is_locked() => Page(false, (page, window) =>
    {
        Status(page, paired: false, VrHeadset.Unknown);
        Layout(window);
        Assert.True(page.PrimeCardShown);
        Assert.False(Named<Button>(page, "BtnPairGo").IsEnabled);
        Save(window, "vr-ava-3-prime-locked.png");
        var primes = 0;
        page.PrimeRequested += () => primes++;
        Named<Button>(page, "BtnPrime").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(1, primes);

        Status(page, paired: true, new VrHeadset(true, VrHeadsetState.Idle, null, DateTime.UtcNow));
        Layout(window);
        Assert.False(page.PlayEnabled);
        Assert.False(page.WatchEnabled);
        Assert.True(Named<Button>(page, "BtnUnpair").IsEnabled);
        Save(window, "vr-ava-4-prime-locked-paired.png");
    });

    [Fact]
    public Task Lockdown_greys_play_and_watch_and_says_why_while_unpair_stays_open() => Page(true, (page, window) =>
    {
        page.Paint(prime: true, lockdown: true);
        var (key, problem) = VrPanelRules.StatusLine(new VrHeadset(true, VrHeadsetState.Idle, null, null), lockdown: true, prime: true, null);
        page.ShowStatus(paired: true, Loc.Get(key), false, problem);
        Layout(window);
        Assert.False(page.PlayEnabled);
        Assert.False(page.WatchEnabled);
        Assert.True(Named<Button>(page, "BtnUnpair").IsEnabled);
        Assert.True(Named<Control>(page, "StatusRow").IsVisible);
        Assert.Equal(Loc.Get("vr_err_lockdown"), page.StatusText);
    });

    [Fact]
    public Task Playing_a_level_is_one_card_with_its_thumbnail_the_muted_page_panel_and_stop() => Page(true, (page, window) =>
    {
        Status(page, paired: true, new VrHeadset(true, VrHeadsetState.Inside, VrMode.Play, DateTime.UtcNow));
        page.ShowVideoPage(StandInPage());
        MainShellWindow.PaintVrPlaying(page, new VrPlayingCard(VrMode.Play, "107110", null, VrPlayLine.Playing), Find);
        Layout(window);

        Assert.True(page.PlayingShown);
        Assert.True(page.VideoPageShown);
        Assert.Equal("Bambi Slavedoll Induction", page.PlayingTitle);
        Assert.Equal(Loc.Get("vr_line_playing"), page.PlayingLine);
        // The status card steps aside while the playing card speaks for the headset; the dropdown stays to switch.
        Assert.False(Named<Control>(page, "StatusCard").IsVisible);
        Assert.True(page.PickerShown);
        var card = Named<Control>(page, "PlayingCard");
        var buttons = ShownButtons(card).ToList();
        Assert.Single(buttons);
        Assert.Equal(Loc.Get("vr_btn_stop"), buttons[0].Content?.ToString());
        var slot = Named<Control>(page, "VideoPageHost");
        Assert.Equal(480, slot.Bounds.Width);
        Assert.Equal(270, slot.Bounds.Height);
        Assert.DoesNotContain("vr_", VisibleText(card));
        Save(window, "vr-ava-5-playing.png");

        var stops = 0;
        page.StopRequested += () => stops++;
        buttons[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(1, stops);

        // The card goes with the pick; the page closes with it.
        page.HideVideoPage();
        MainShellWindow.PaintVrPlaying(page, null, Find);
        Layout(window);
        Assert.False(page.PlayingShown);
        Assert.False(page.VideoPageShown);
        Assert.True(Named<Control>(page, "StatusCard").IsVisible);
    });

    [Fact]
    public Task Playing_drift_is_the_same_card_with_the_drift_picture_and_no_page() => Page(true, (page, window) =>
    {
        Status(page, paired: true, new VrHeadset(true, VrHeadsetState.Inside, VrMode.Drift, DateTime.UtcNow));
        MainShellWindow.PaintVrPlaying(page, new VrPlayingCard(VrMode.Drift, null, null, VrPlayLine.Playing), Find);
        Layout(window);
        Assert.True(page.PlayingShown);
        Assert.False(page.VideoPageShown);
        Assert.Equal(Loc.Get("vr_drift_title"), page.PlayingTitle);
    });

    [Fact]
    public Task A_queued_video_waiting_for_the_headset_marks_the_button_that_sent_it_and_says_so() => Page(true, (page, window) =>
    {
        Status(page, paired: true, new VrHeadset(true, VrHeadsetState.None, null, null));
        Assert.True(page.SelectVideo("9815"));
        var intent = VrService.WatchIntentFor(Find("9815"))!;
        var track = new VrSendTracker(intent, DateTime.UtcNow);
        track.OnAnswer(true, VrHeadsetState.None, null, DateTime.UtcNow);
        page.MarkPick(track.Key, track.ButtonLabelKey(DateTime.UtcNow));
        MainShellWindow.PaintVrPlaying(page, new VrPlayingCard(VrMode.Session, "9815", null, VrPlayLine.WaitingOff), Find);
        Layout(window);
        Assert.Equal(Loc.Get("vr_line_waiting_off"), page.PlayingLine);
        Assert.Equal(Loc.Get("vr_btn_sent"), page.WatchLabel);
        Assert.Equal(Loc.Get("vr_btn_play"), page.PlayLabel);
        Save(window, "vr-ava-6-queued.png");
        // Another video in the dropdown reads Play and Watch again.
        Assert.True(page.SelectVideo("107110"));
        Assert.Equal(Loc.Get("vr_btn_watch"), page.WatchLabel);
    });

    [Fact]
    public Task An_empty_index_says_so_and_offers_no_play() => Page(true, (page, window) =>
    {
        page.ShowVideos(Array.Empty<VrIndexEntry>());
        Status(page, paired: true, new VrHeadset(true, VrHeadsetState.Idle, null, DateTime.UtcNow));
        Layout(window);
        Assert.True(Named<Control>(page, "TxtNoVideos").IsVisible);
        Assert.False(page.PlayEnabled);
        Assert.False(page.WatchEnabled);
    });

    [Fact]
    public Task The_code_box_takes_the_headset_code_in_capitals_and_pair_hands_it_to_the_window() => Page(true, (page, window) =>
    {
        Status(page, paired: false, VrHeadset.Unknown);
        Layout(window);
        var typed = new List<string>();
        page.PairRequested += typed.Add;
        Named<TextBox>(page, "TxtCode").Text = "ab12cd";
        Dispatcher.UIThread.RunJobs();
        Named<Button>(page, "BtnPairGo").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Single(typed);
        Assert.Equal("AB12CD", typed[0].ToUpperInvariant());
        Assert.Equal("AB12CD", Named<TextBox>(page, "TxtCode").Text);
    });

    // ---- harness ----

    private static void Status(VrTabView page, bool paired, VrHeadset headset)
    {
        var (key, problem) = VrPanelRules.StatusLine(headset, lockdown: false, prime: true, null);
        page.ShowStatus(paired, Loc.Get(key), headset.State != VrHeadsetState.None, problem);
    }

    private static T Named<T>(Control root, string name) where T : Control =>
        root.FindControl<T>(name) ?? throw new InvalidOperationException(name + " not found");

    private static string VisibleText(Control root) => string.Join("\n", root.GetVisualDescendants().OfType<TextBlock>()
        .Where(t => t.IsEffectivelyVisible).Select(t => t.Text));

    private static IEnumerable<Button> ShownButtons(Control root) =>
        root.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible && b.Bounds.Width > 0);

    /// <summary>A stand-in for the video's HypnoTube page (a test never fetches HypnoTube).</summary>
    private static Control StandInPage()
    {
        var grid = new Grid { Background = new ImmutableSolidColorBrush(Color.FromRgb(0x14, 0x14, 0x14)) };
        grid.Children.Add(new TextBlock
        {
            Text = "  HypnoTube page (test stand-in)", Foreground = Brushes.White, FontSize = 12,
            VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 6, 0, 0),
        });
        return grid;
    }

    private static void Layout(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    private static void Save(Window window, string name)
    {
        if (!Directory.Exists("C:/Projects")) return;
        Directory.CreateDirectory(ProofDir);
        Layout(window);
        using var frame = window.CaptureRenderedFrame();
        frame?.Save(Path.Combine(ProofDir, name));
    }

    private static Task Page(bool prime, Action<VrTabView, Window> body) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
        {
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        }
        LocalizationManager.Instance.SetLanguage("en");
        var page = new VrTabView();
        page.Paint(prime, lockdown: false);
        page.ShowVideos(Rows());
        // The whole page in one still: the window grows to the page's height, so its scroll viewer never cuts it.
        var window = new Window
        {
            Width = 1100, SizeToContent = SizeToContent.Height,
            Background = new ImmutableSolidColorBrush(Color.FromRgb(0x1A, 0x12, 0x30)), Content = page,
        };
        try
        {
            window.Show();
            Layout(window);
            body(page, window);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
        return Task.CompletedTask;
    });
}
