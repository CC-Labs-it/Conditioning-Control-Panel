using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using ConditioningControlPanel;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.Controls.Documents;
using ConditioningControlPanel.Avalonia.Views.Controls.Leash;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Media;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Controls.Leash;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.LogicalTree;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Fyp.Online;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// The "Online media today" surfaces on this head (WPF MainWindow.OnlineMeter.cs + AssetsTabView.xaml:273-465), driven
/// by the Core OnlineMeterRules both heads share: the title-bar pill, the Assets card with its percent-only bar and
/// line, the one-time official note, the stamped line, and the "Media from Scrolller" credit that stays up.
/// </summary>
public sealed class OnlineMeterSurfaceTests
{
    private static OnlineMeterState State(int pct, bool spent = false, bool official = false, bool seen = false,
        ScrolllerPlan plan = ScrolllerPlan.Free, string source = "mixed", bool consent = true, bool on = true)
        => OnlineMeterRules.For(source, consent, on, pct, spent, plan, official, seen);

    [Fact]
    public Task Stamped_line_opens_once_and_refuses_locks() => Run(() =>
    {
        var tab = new AssetsTabView();
        tab.PaintOnlineMeter(State(10, official: true), DateTime.Now, DateTime.Now.AddHours(1));
        Assert.True(tab.OnlineMeterStamped.IsVisible);
        var link = tab.FindControl<ConditioningControlPanel.Avalonia.Controls.SafeHyperlinkButton>("OnlineStampedLink");
        Assert.NotNull(link);
        Assert.Equal(Loc.Get("online_official_stamped_line"), Assert.IsType<TextBlock>(link.Content).Text);
        var oldShell = ExternalOpener.Shell;
        var oldStrict = CoreSettings.Current.StrictLockEnabled;
        var oldLockdown = ConditioningControlPanel.Services.LockdownService.Current;
        var chaos = typeof(ConditioningControlPanel.Avalonia.Views.Chaos.ChaosRunHost).GetField("_active", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        var active = typeof(ConditioningControlPanel.Services.LockdownService).GetField("_isActive", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var sandbox = typeof(ConditioningControlPanel.Services.SandboxNet).GetProperty("Active")!;
        var oldSandbox = (bool)sandbox.GetValue(null)!;
        var oldChaos = (bool)chaos.GetValue(null)!;
        var lockdown = new ConditioningControlPanel.Services.LockdownService();
        var opened = new System.Collections.Generic.List<string>();
        try
        {
            sandbox.SetValue(null, false);
            ExternalOpener.Shell = target => { opened.Add(target); return true; };
            ConditioningControlPanel.Services.LockdownService.Current = lockdown;
            CoreSettings.Current.StrictLockEnabled = false;
            chaos.SetValue(null, false);
            link.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(new[] { ScrolllerCreditRules.HomeLink }, opened);
            CoreSettings.Current.StrictLockEnabled = true;
            link.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            CoreSettings.Current.StrictLockEnabled = false;
            active.SetValue(lockdown, true);
            link.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            active.SetValue(lockdown, false);
            chaos.SetValue(null, true);
            link.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Single(opened);
        }
        finally
        {
            ExternalOpener.Shell = oldShell;
            CoreSettings.Current.StrictLockEnabled = oldStrict;
            ConditioningControlPanel.Services.LockdownService.Current = oldLockdown;
            chaos.SetValue(null, oldChaos);
            sandbox.SetValue(null, oldSandbox);
        }
        return Task.CompletedTask;
    });

    /// <summary>audit-c23 item 5: WPF tilts the OFFICIAL stamp -3 degrees with a LayoutTransform (AssetsTabView.xaml:294-296).</summary>
    [Fact]
    public Task The_official_stamp_is_tilted_as_wpf() => Run(() =>
    {
        var tab = new AssetsTabView();
        var stamp = tab.FindControl<LayoutTransformControl>("OnlineOfficialStamp");
        Assert.NotNull(stamp);
        Assert.Equal(-3, Assert.IsType<RotateTransform>(stamp.LayoutTransform).Angle);
        Assert.Equal(new Thickness(0, 0, 14, 0), stamp.Margin);
        Assert.Equal(Loc.Get("online_official_stamp"), stamp.GetLogicalDescendants().OfType<TextBlock>().Single().Text);
        return Task.CompletedTask;
    });

    /// <summary>audit-c23 item 11: WPF keeps the meter card as the first row of RemoteMediaDetails (AssetsTabView.xaml:350),
    /// so it folds away with the rest of the remote block.</summary>
    [Fact]
    public Task The_meter_card_sits_inside_the_remote_details_as_wpf() => Run(() =>
    {
        var tab = new AssetsTabView();
        var details = tab.FindControl<Grid>("RemoteMediaDetails")!;
        Assert.Same(details, tab.OnlineMeterCard.Parent);
        Assert.Equal(0, Grid.GetRow(tab.OnlineMeterCard));
        Assert.Equal(1, Grid.GetRow(tab.FindControl<Control>("RemoteFlavourTiles")!));
        Assert.Equal(2, Grid.GetRow(tab.FindControl<Control>("BtnRemoteFineTune")!));
        Assert.Equal(3, Grid.GetRow(tab.FindControl<Control>("RemoteFineTuneScroll")!));
        return Task.CompletedTask;
    });

    [Fact]
    public Task The_assets_card_paints_percent_only_and_the_note_follows_the_rules() => Run(() =>
    {
        var tab = new AssetsTabView();
        var noon = new DateTime(2026, 10, 23, 12, 0, 0);
        var midnight = noon.Date.AddDays(1);

        tab.PaintOnlineMeter(State(42), noon, midnight);
        Assert.True(tab.OnlineMeterCard.IsVisible);
        Assert.Equal("42%", tab.TxtOnlineMeterPct.Text);
        Assert.DoesNotContain("MB", tab.TxtOnlineMeterSummary.Text);
        Assert.Equal(42, tab.OnlineMeterBar.ColumnDefinitions[0].Width.Value);
        Assert.False(tab.OnlineOfficialNote.IsVisible);
        Assert.False(tab.OnlineMeterStamped.IsVisible);

        tab.PaintOnlineMeter(State(10, official: true), noon, midnight);
        Assert.True(tab.OnlineOfficialNote.IsVisible);
        Assert.True(tab.OnlineMeterStamped.IsVisible);
        tab.PaintOnlineMeter(State(10, official: true, seen: true), noon, midnight);
        Assert.False(tab.OnlineOfficialNote.IsVisible);   // gone for good after "Nice"
        Assert.True(tab.OnlineMeterStamped.IsVisible);

        tab.PaintOnlineMeter(State(100, spent: true), noon, midnight);
        Assert.Equal("100%", tab.TxtOnlineMeterPct.Text);
        Assert.Contains(string.Format(Loc.Get("online_meter_hours"), 12), tab.TxtOnlineMeterSummary.Text);

        foreach (var hidden in new[] { State(5, source: "local"), State(5, consent: false), State(5, on: false) })
        {
            tab.PaintOnlineMeter(hidden, noon, midnight);
            Assert.False(tab.OnlineMeterCard.IsVisible);
        }
        // Licence 3.2: the linked credit and the day-limit line stay in the fold, official or not.
        Assert.Equal("Media from Scrolller", ((global::Avalonia.Controls.TextBlock)tab.TxtScrolllerCredit.Link.Content!).Text);
        Assert.Contains(Loc.Get("label_online_media_credit"), tab.TxtScrolllerCredit.Inlines!.OfType<global::Avalonia.Controls.Documents.Run>().Select(r => r.Text));
        Assert.Equal(Loc.Get("online_cache_day_line"), tab.TxtOnlineCacheDay.Text);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Assets_card_styles_spent_and_upsell_lines_and_resets_them() => Run(() =>
    {
        var tab = new AssetsTabView();
        var now = new DateTime(2026, 10, 23, 12, 0, 0);
        var reset = now.Date.AddDays(1);
        var spent = State(100, spent: true);
        tab.PaintOnlineMeter(spent, now, reset);
        Assert.Equal(Color.Parse("#CCCCE0"), Assert.IsAssignableFrom<ISolidColorBrush>(tab.TxtOnlineMeterPct.Foreground).Color);
        Assert.Equal(Color.Parse("#F0F0F5"), Assert.IsAssignableFrom<ISolidColorBrush>(tab.TxtOnlineMeterSummary.Foreground).Color);
        Assert.Equal(12.5, tab.TxtOnlineMeterSummary.FontSize);
        Assert.Contains(string.Format(Loc.Get("online_meter_hours"), 12), tab.TxtOnlineMeterSummary.Text);
        Assert.Equal("   " + Loc.Get(spent.UpsellKey!), tab.TxtOnlineMeterUpsell.Text);
        Assert.Equal(Color.Parse("#E0B0FF"), Assert.IsAssignableFrom<ISolidColorBrush>(tab.TxtOnlineMeterUpsell.Foreground).Color);

        var available = State(42, plan: ScrolllerPlan.Prime);
        tab.PaintOnlineMeter(available, now, reset);
        Assert.Equal(AssetsTabView.ToneColor(available.Tone), Assert.IsAssignableFrom<ISolidColorBrush>(tab.TxtOnlineMeterPct.Foreground).Color);
        Assert.Equal(Color.Parse("#A7A7C1"), Assert.IsAssignableFrom<ISolidColorBrush>(tab.TxtOnlineMeterSummary.Foreground).Color);
        Assert.Equal(11.5, tab.TxtOnlineMeterSummary.FontSize);
        Assert.Equal(Loc.Get(available.UnderKey), tab.TxtOnlineMeterSummary.Text);
        Assert.Equal("", tab.TxtOnlineMeterUpsell.Text);
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(ConditioningControlPanel.Models.MotionLevel.Full, -6)]
    [InlineData(ConditioningControlPanel.Models.MotionLevel.Reduced, 0)]
    public void Official_landing_frames_match_Wpf(ConditioningControlPanel.Models.MotionLevel level, int y)
    {
        // WPF MainWindow.OnlineMeter.cs:440-454: 420 ms, cubic out, opacity .2 -> 1, Full also slides -6 -> 0.
        Assert.Equal(420, AssetsTabView.OfficialNoteRiseMs);
        Assert.Equal(y, AssetsTabView.OfficialNoteLift(level));
        Assert.Equal((0.2, (double)y), AssetsTabView.OfficialNoteFrame(0, 420, y));
        var (opacity, offset) = AssetsTabView.OfficialNoteFrame(210, 420, y);
        Assert.Equal(0.2 + 0.8 * 0.875, opacity, 6);          // cubic out at half time: 1 - 0.5^3
        Assert.Equal(y * 0.125, offset, 6);
        Assert.Equal((1.0, 0.0), AssetsTabView.OfficialNoteFrame(420, 420, y));
        Assert.Equal((1.0, 0.0), AssetsTabView.OfficialNoteFrame(900, 420, y));
    }

    /// <summary>Preview bug 49: the landing ran Animation.RunAsync with keyframes on RenderTransform, which Avalonia has
    /// no animator for, so the task faulted and the note never faded or slid. The note now lands on the panel beat: these
    /// steps read the opacity and offset the player sees, frame by frame, and the end state it leaves behind.</summary>
    [Theory]
    [InlineData(ConditioningControlPanel.Models.MotionLevel.Full, false, true, -6, "hide")]
    [InlineData(ConditioningControlPanel.Models.MotionLevel.Full, false, true, -6, "detach")]
    [InlineData(ConditioningControlPanel.Models.MotionLevel.Full, false, true, -6, "finish")]
    [InlineData(ConditioningControlPanel.Models.MotionLevel.Reduced, false, true, 0, "finish")]
    [InlineData(ConditioningControlPanel.Models.MotionLevel.Off, false, false, 0, "hide")]
    [InlineData(ConditioningControlPanel.Models.MotionLevel.Full, true, true, 0, "finish")]
    public Task Official_note_lands_only_on_first_effective_show(
        ConditioningControlPanel.Models.MotionLevel level, bool gentle, bool animates, int y, string end) => Run(() =>
    {
        CoreSettings.Current.MotionLevel = level;
        CoreSettings.Current.GentleVisuals = gentle;
        var probe = UiMotionPreference.OsProbe;
        UiMotionPreference.OsProbe = () => true;
        UiMotionPreference.CacheStamp = long.MinValue;
        var time = new SteppedTime();
        ConditioningControlPanel.Avalonia.Helpers.BeatLoop.Time = time;
        void Step(double seconds)
        {
            time.Advance(TimeSpan.FromSeconds(seconds));
            ConditioningControlPanel.Avalonia.Helpers.BeatLoop.StepAll();
        }
        var tab = new AssetsTabView();
        // Keep the real note and its view wiring, without measuring unrelated font-heavy assets UI.
        ((global::Avalonia.Controls.Panel)tab.OnlineOfficialNote.Parent!).Children.Remove(tab.OnlineOfficialNote);
        tab.OnlineOfficialNote.Child = null;
        tab.Content = tab.OnlineOfficialNote;
        var parent = new global::Avalonia.Controls.Border { Child = tab, IsVisible = false };
        var window = new global::Avalonia.Controls.Window { Content = parent };
        var note = tab.OnlineOfficialNote;
        double Y() => note.RenderTransform is global::Avalonia.Media.TranslateTransform t ? t.Y : 0;
        void AssertSettled()
        {
            Assert.False(tab.OfficialNoteLanding);
            Assert.Equal(1.0, note.Opacity);
            Assert.Null(note.RenderTransform);
        }
        try
        {
            window.Show();
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            tab.PaintOnlineMeter(State(10, official: true), DateTime.Now, DateTime.Now.AddDays(1));
            Assert.False(tab.OfficialNoteLanding); // a visible note under a hidden tab must wait
            parent.IsVisible = true;
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal(animates, tab.OfficialNoteLanding);
            if (!animates) { AssertSettled(); return Task.CompletedTask; }

            var ms = (double)ConditioningControlPanel.Services.Safety.GentleVisuals.RiseMs(AssetsTabView.OfficialNoteRiseMs);
            Assert.Equal(0.2, note.Opacity, 6);
            Assert.Equal(y, Y(), 6);
            Step(0.21);
            var mid = AssetsTabView.OfficialNoteFrame(210, ms, y);
            Assert.Equal(mid.Opacity, note.Opacity, 6);
            Assert.Equal(mid.Y, Y(), 6);
            Assert.InRange(note.Opacity, 0.21, 0.99); // it moves: the faulted keyframes left it at 1 from the start
            tab.PaintOnlineMeter(State(20, official: true), DateTime.Now, DateTime.Now.AddDays(1));
            Assert.Equal(mid.Opacity, note.Opacity, 6); // a repaint cannot restart it

            if (end == "finish") Step(ms / 1000);
            else if (end == "detach") parent.Child = null;
            else parent.IsVisible = false;
            AssertSettled();

            parent.IsVisible = true;
            parent.Child = null;
            parent.Child = tab;
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            AssertSettled(); // no replay on reattach
        }
        finally
        {
            window.Close();
            ConditioningControlPanel.Avalonia.Helpers.BeatLoop.Time = TimeProvider.System;
            UiMotionPreference.OsProbe = probe;
            UiMotionPreference.CacheStamp = long.MinValue;
        }
        return Task.CompletedTask;
    });

    /// <summary>The owner's PREVIEW marker: the shell's title bar text and window title carry it only on the preview
    /// profile (ccp-preview.ini beside the exe).</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task The_title_bar_says_PREVIEW_only_on_the_preview_profile(bool preview) => Run(() =>
    {
        var probe = MainShellWindow.PreviewTitle;
        MainShellWindow.PreviewTitle = () => preview;
        MainShellWindow? shell = null;
        try
        {
            shell = new MainShellWindow();
            var text = shell.FindControl<TextBlock>("TxtTitleBarVersion")!.Text!;
            Assert.Equal(preview, text.EndsWith(" PREVIEW", StringComparison.Ordinal));
            Assert.Equal(preview, shell.Title!.Contains("PREVIEW", StringComparison.Ordinal));
            Assert.StartsWith("Conditioning Control Panel v", text);
        }
        finally
        {
            MainShellWindow.PreviewTitle = probe;
            shell?.Close();
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task The_title_bar_pill_shows_the_day_and_hides_off_the_rules() => Run(() =>
    {
        var shell = new MainShellWindow();
        try
        {
            // WPF MainWindow.xaml:228-240: only the ring (OnlineMeterPillRing holds an OnlineMeterRing) and the text
            // belong in the pill.
            var pillContent = Assert.IsType<StackPanel>(shell.OnlinePill!.Child);
            Assert.Collection(pillContent.Children,
                c => Assert.Same(shell.OnlinePillRing, Assert.IsType<ConditioningControlPanel.Avalonia.Controls.OnlineMeterRing>(c)),
                c => Assert.Same(shell.OnlinePillText, c));
            shell.PaintOnlineMeterPill(State(42));
            Assert.True(shell.OnlinePill!.IsVisible);
            Assert.Equal(new CornerRadius(12), shell.OnlinePill.CornerRadius);
            Assert.Equal(new Thickness(6, 3, 10, 3), shell.OnlinePill.Padding);
            Assert.Equal(string.Format(Loc.Get("online_pill"), 42), shell.OnlinePillText!.Text);
            Assert.Equal(42, shell.OnlinePillRing!.Percent);
            Assert.Equal(OnlineMeterTone.Pink, shell.OnlinePillRing.Tone);
            Assert.Equal(Colors.White, Assert.IsAssignableFrom<ISolidColorBrush>(shell.OnlinePillText.Foreground).Color);
            Assert.Equal(Color.Parse("#251A38"), Assert.IsAssignableFrom<ISolidColorBrush>(shell.OnlinePill.Background).Color);
            shell.PaintOnlineMeterPill(State(100, spent: true));
            shell.OpenOnlineHover(State(100, spent: true));
            Assert.NotNull(shell.OnlineHoverBody);
            Assert.Contains(shell.OnlineHoverBody!.Children.OfType<global::Avalonia.Controls.Button>(), b => Equals(b.Content, Loc.Get("online_see_plans")));
            shell.PaintOnlineMeterPill(State(100, spent: true, plan: ScrolllerPlan.Prime));
            Assert.DoesNotContain(shell.OnlineHoverBody.Children.OfType<Button>(), b => Equals(b.Content, Loc.Get("online_see_plans")));
            Assert.Single(shell.OnlineHoverBody.GetLogicalDescendants().OfType<Button>(), b => Equals(b.Tag, "online-help-open"));
            Assert.Contains(shell.OnlineHoverBody.Children.OfType<global::Avalonia.Controls.TextBlock>(), t => t.Text == Loc.Get("online_hover_body"));
            Assert.Equal(Loc.Get("online_pill_done"), shell.OnlinePillText!.Text);
            Assert.Equal(OnlineMeterTone.Spent, shell.OnlinePillRing!.Tone);
            // WPF MainWindow.OnlineMeter.cs:188: spent text is OnlineText2 (#CCCCE0), white before.
            Assert.Equal(Color.Parse("#CCCCE0"), Assert.IsAssignableFrom<ISolidColorBrush>(shell.OnlinePillText.Foreground).Color);
            Assert.Equal(Color.Parse("#2E2E4A"), Assert.IsAssignableFrom<ISolidColorBrush>(shell.OnlinePill!.Background).Color);
            shell.PaintOnlineMeterPill(State(42, source: "local"));
            Assert.False(shell.OnlinePill!.IsVisible);
        }
        finally { shell.Close(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task HelpUsesTheWpfPaperCardLayout() => Run(() =>
    {
        var slip = new OnlineMediaHelpSlip();
        Assert.Equal("online-help-slip", slip.Tag);
        Assert.Equal(320, slip.Width);
        Assert.Same(LeashHelpSlip.Paper, slip.Background);
        Assert.Equal(new CornerRadius(6), slip.CornerRadius);
        Assert.Equal(new Thickness(0, 0, 0, 1), slip.BorderThickness);
        Assert.Equal(Color.Parse("#D8CFBF"), Assert.IsAssignableFrom<ISolidColorBrush>(slip.BorderBrush).Color);
        Assert.Equal(18, slip.BoxShadow[0].Blur);
        Assert.Equal(6, slip.BoxShadow[0].OffsetY);
        var root = Assert.IsType<StackPanel>(slip.Child);
        Assert.Equal(2, root.Children.Count);
        var band = Assert.IsType<Border>(root.Children[0]);
        Assert.Equal(6, band.Height);
        Assert.Equal(new CornerRadius(6, 6, 0, 0), band.CornerRadius);
        Assert.Equal(LeashHelpSlip.Lilac, Assert.IsAssignableFrom<ISolidColorBrush>(band.Background).Color);
        var body = Assert.IsType<StackPanel>(root.Children[1]);
        Assert.Equal(new Thickness(16, 12, 16, 16), body.Margin);
        Assert.Equal(1 + OnlineMeterRules.HelpParagraphKeys.Length, body.Children.Count);
        var title = Assert.IsType<TextBlock>(body.Children[0]);
        Assert.Equal(Loc.Get(OnlineMeterRules.HelpTitleKey), title.Text);
        Assert.Equal(17, title.FontSize);
        Assert.Equal(FontWeight.ExtraBold, title.FontWeight);
        Assert.Same(LeashHelpSlip.Ink, title.Foreground);
        for (int i = 0; i < OnlineMeterRules.HelpParagraphKeys.Length; i++)
        {
            var text = Assert.IsType<TextBlock>(body.Children[i + 1]);
            bool last = i == OnlineMeterRules.HelpParagraphKeys.Length - 1;
            Assert.Equal(Loc.Get(OnlineMeterRules.HelpParagraphKeys[i]), text.Text);
            Assert.Equal(TextWrapping.Wrap, text.TextWrapping);
            Assert.Equal(new Thickness(0, i == 0 ? 10 : 8, 0, 0), text.Margin);
            Assert.Equal(last ? 11.5 : 13, text.FontSize);
            Assert.Same(last ? LeashHelpSlip.Muted : LeashHelpSlip.Ink, text.Foreground);
            if (last) Assert.Equal(ConditioningControlPanel.Avalonia.Views.Controls.FriendsDrawer.Mono, text.FontFamily);
            else { Assert.Equal(title.FontFamily, text.FontFamily); Assert.Equal(18, text.LineHeight); }
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task RepeatedAssetsHelpRequestsDoNotToggleThePinOff() => Run(() =>
    {
        var tab = new AssetsTabView();
        tab.PinOnlineHelp();
        Assert.True(LeashHelpButton.IsPinned(tab.OnlineHelp!));
        tab.PinOnlineHelp();
        Assert.True(LeashHelpButton.IsPinned(tab.OnlineHelp!));
        return Task.CompletedTask;
    });

    [Fact]
    public Task HelpEntryPointPinsTheAssetsSlipAndRepeatedRequestsLeaveItOpen() => Run(() =>
    {
        var shell = new MainShellWindow();
        try
        {
            shell.Show();
            var tab = shell.FindControl<AssetsTabView>("AssetsTab")!;
            // The meter only shows with online media in play (OnlineMeterRules: IncludesOnline), and its card sits inside
            // RemoteMediaDetails (WPF AssetsTabView.xaml:350), which ShowTab("assets") re-syncs from the media source.
            CoreSettings.Current.RemoteMediaConsented = true;
            CoreSettings.Current.MediaSource = "mixed";
            tab.PaintOnlineMeter(State(42), DateTime.Now, DateTime.Now.AddHours(1));
            shell.OpenOnlineHelp();
            Dispatcher.UIThread.RunJobs();
            var help = tab.OnlineHelp!;
            Assert.True(LeashHelpButton.IsPinned(help));
            Assert.True(LeashHelpButton.IsOpen(help));
            shell.OpenOnlineHelp();
            Dispatcher.UIThread.RunJobs();
            Assert.True(LeashHelpButton.IsPinned(help));
            Assert.True(LeashHelpButton.IsOpen(help));
            Assert.Contains(Assert.IsType<OnlineMediaHelpSlip>(LeashHelpButton.Slip(help)).GetLogicalDescendants().OfType<TextBlock>(),
                t => t.Text == Loc.Get("online_help_cache"));
        }
        finally { shell.Close(); }
        return Task.CompletedTask;
    });

    /// <summary>WPF MainWindow.OnlineMeter.cs:353: with the media source local the remote block is folded away, so the
    /// help entry point switches to Assets and pins nothing (no stale pin waiting on a hidden "?").</summary>
    [Fact]
    public Task HelpEntryPointPinsNothingWhileTheSourceIsLocal() => Run(() =>
    {
        var shell = new MainShellWindow();
        try
        {
            CoreSettings.Current.MediaSource = "local";
            shell.Show();
            var tab = shell.FindControl<AssetsTabView>("AssetsTab")!;
            tab.PaintOnlineMeter(State(42), DateTime.Now, DateTime.Now.AddHours(1));
            shell.OpenOnlineHelp();
            Dispatcher.UIThread.RunJobs();
            Assert.False(tab.RemoteMediaDetails.IsVisible);
            Assert.False(LeashHelpButton.IsPinned(tab.OnlineHelp!));
            Assert.False(LeashHelpButton.IsOpen(tab.OnlineHelp!));
        }
        finally { shell.Close(); }
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(false, false, false, true)]
    [InlineData(true, false, false, false)]
    [InlineData(false, true, false, false)]
    [InlineData(false, false, true, false)]
    public void The_scrolller_link_never_opens_under_a_lock(bool strict, bool lockdown, bool chaos, bool opens)
        => Assert.Equal(opens, ScrolllerCreditRules.CanOpenLink(strict, lockdown, chaos));

    [Fact]
    public void The_help_names_every_paragraph_and_no_figure()
    {
        var help = AssetsTabView.HelpText();
        foreach (var key in OnlineMeterRules.HelpParagraphKeys) Assert.Contains(Loc.Get(key), help);
        Assert.DoesNotContain(" MB", help);
    }

    [Fact]
    public void The_shell_wires_the_pill_and_the_picker_pokes_the_meter()
    {
        var root = RepoRoot();
        Assert.Contains("WireOnlineMeterPill()", File.ReadAllText(Path.Combine(root, "CCP.Avalonia", "Views", "Windows", "MainShellWindow.axaml.cs")));
        var picker = File.ReadAllText(Path.Combine(root, "CCP.Avalonia", "Views", "Tabs", "AssetsTabView.MediaPicker.cs"));
        Assert.Contains("WireOnlineMeter()", picker);
        Assert.Contains("OnlineMeterHead.Poke()", picker);
    }

    [Fact]
    public Task Language_changes_repaint_the_live_meter() => Run(() =>
    {
        OnlineMeterHead.Start();
        var count = 0;
        void Refreshed() => count++;
        OnlineMeterHead.Refresh += Refreshed;
        try
        {
            LocalizationManager.Instance.SetLanguage("de");
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.True(count > 0);
        }
        finally
        {
            OnlineMeterHead.Refresh -= Refreshed;
            LocalizationManager.Instance.SetLanguage("en");
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task Plans_link_follows_the_plan_and_repairs_a_dead_grant() => Run(() =>
    {
        var tab = new AssetsTabView();
        var button = tab.FindControl<global::Avalonia.Controls.Button>("BtnOnlineSeePlans")!;
        tab.PaintOnlineMeter(State(42), DateTime.Now, DateTime.Now.AddHours(1));
        Assert.True(button.IsVisible);
        tab.PaintOnlineMeter(State(42, plan: ScrolllerPlan.Prime), DateTime.Now, DateTime.Now.AddHours(1));
        Assert.False(button.IsVisible);
        tab.PaintOnlineMeter(State(42, consent: false), DateTime.Now, DateTime.Now.AddHours(1));
        Assert.False(button.IsVisible);
        var shell = new MainShellWindow();
        shell.Content = tab;
        var provider = ConditioningControlPanel.Services.TierGate.ReconnectIsTheAnswerProvider;
        var repaired = false;
        try
        {
            ConditioningControlPanel.Services.TierGate.ReconnectIsTheAnswerProvider = () => true;
            shell.ReconnectFromGateOverride = () => { repaired = true; return Task.CompletedTask; };
            CoreSettings.Current.MediaSource = "mixed";
            CoreSettings.Current.RemoteMediaConsented = true;
            ScrolllerPolicy.Apply(true, null);
            shell.Show();
            Assert.Same(shell, TopLevel.GetTopLevel(tab));
            Assert.NotNull(OnlineMeterHead.Now().SeePlansTier);
            button.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(global::Avalonia.Controls.Button.ClickEvent));
            Assert.True(repaired);
        }
        finally
        {
            ConditioningControlPanel.Services.TierGate.ReconnectIsTheAnswerProvider = provider;
            shell.Close();
        }
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public Task Spent_help_opens_assets_scrolls_to_media_and_pins_the_slip(int plan) => Run(() =>
    {
        CoreSettings.Current.RemoteMediaConsented = true;
        CoreSettings.Current.MediaSource = "mixed";
        ScrolllerPolicy.Apply(true, null);
        var shell = new MainShellWindow();
        try
        {
            shell.Show();
            shell.ShowTab("settings");
            var tab = shell.FindControl<AssetsTabView>("AssetsTab")!;
            var scrolled = false;
            tab.RemoteMediaBlock.AddHandler(Control.RequestBringIntoViewEvent, (_, _) => scrolled = true);
            shell.PaintOnlineMeterPill(State(100, spent: true, plan: (ScrolllerPlan)plan));
            shell.OpenOnlineHover(State(100, spent: true, plan: (ScrolllerPlan)plan));
            var help = Assert.Single(shell.OnlineHoverBody!.GetLogicalDescendants().OfType<Button>(), b => Equals(b.Tag, "online-help-open"));
            help.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal("assets", shell.CurrentTab);
            Assert.True(scrolled);
            Assert.True(LeashHelpButton.IsPinned(tab.OnlineHelpButton));
            Assert.True(LeashHelpButton.IsOpen(tab.OnlineHelpButton));
            Assert.Contains(Assert.IsType<OnlineMediaHelpSlip>(LeashHelpButton.Slip(tab.OnlineHelpButton)).GetLogicalDescendants().OfType<TextBlock>(),
                t => t.Text == Loc.Get("online_help_title"));
        }
        finally { shell.Close(); }
        return Task.CompletedTask;
    });

    /// <summary>WPF MainWindow.OnlineMeter.cs:199-212: the pill opens Assets AND brings the Remote media block into view.</summary>
    [Fact]
    public Task Pill_click_opens_assets_and_scrolls_to_media() => Run(() =>
    {
        CoreSettings.Current.RemoteMediaConsented = true;
        CoreSettings.Current.MediaSource = "mixed";
        ScrolllerPolicy.Apply(true, null);
        var shell = new MainShellWindow();
        try
        {
            shell.Show();
            shell.ShowTab("settings");
            var tab = shell.FindControl<AssetsTabView>("AssetsTab")!;
            var scrolled = false;
            tab.RemoteMediaBlock.AddHandler(Control.RequestBringIntoViewEvent, (_, _) => scrolled = true);
            shell.PaintOnlineMeterPill(State(42));
            var pill = shell.OnlinePill!;
            var pointer = new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, true);
            var press = new PointerPressedEventArgs(pill, pointer, shell, new Point(5, 5), 0,
                new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None, 1);
            pill.RaiseEvent(press);
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.True(press.Handled);
            Assert.Equal("assets", shell.CurrentTab);
            Assert.True(scrolled, $"vis={tab.IsEffectivelyVisible} block={tab.RemoteMediaBlock.IsEffectivelyVisible} b={tab.RemoteMediaBlock.Bounds}");
        }
        finally { shell.Close(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task Plans_link_is_inline_and_does_not_add_a_card_row() => Run(() =>
    {
        var tab = new AssetsTabView();
        var now = DateTime.Now;
        tab.PaintOnlineMeter(State(42), now, now.AddHours(1));
        var inline = Assert.Single(tab.TxtOnlineMeterLine.Inlines!.OfType<InlineUIContainer>());
        Assert.Same(tab.FindControl<Button>("BtnOnlineSeePlans"), inline.Child);
        tab.OnlineMeterCard.Measure(new Size(1200, double.PositiveInfinity));
        var withPlans = tab.OnlineMeterCard.DesiredSize.Height;
        tab.PaintOnlineMeter(State(42, plan: ScrolllerPlan.Prime), now, now.AddHours(1));
        tab.OnlineMeterCard.Measure(new Size(1200, double.PositiveInfinity));
        Assert.Equal(tab.OnlineMeterCard.DesiredSize.Height, withPlans, precision: 2);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Spent_hover_handles_presses_before_the_title_bar() => Run(() =>
    {
        var shell = new MainShellWindow();
        try
        {
            shell.Show();
            shell.PaintOnlineMeterPill(State(100, spent: true));
            shell.OpenOnlineHover(State(100, spent: true));
            var holder = Assert.IsType<Border>(shell.OnlineHoverBody!.Parent);
            var title = shell.FindControl<Border>("TitleBarBorder")!;
            var reachedTitle = 0;
            title.AddHandler(InputElement.PointerPressedEvent, (_, _) => reachedTitle++, RoutingStrategies.Bubble);
            var initial = shell.WindowState;
            var pointer = new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, true);
            foreach (var clicks in new[] { 1, 2 })
            {
                var press = new PointerPressedEventArgs(holder, pointer, shell, new Point(300, 100), 0,
                    new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None, clicks);
                holder.RaiseEvent(press);
                Assert.True(press.Handled);
                Assert.Equal(0, reachedTitle);
                Assert.Equal(initial, shell.WindowState);
            }
            Assert.Equal(Color.Parse("#3A3A5C"), Assert.IsType<SolidColorBrush>(holder.BorderBrush).Color);
            var body = shell.OnlineHoverBody;
            var head = Assert.IsType<DockPanel>(body.Children[0]);
            var heading = Assert.Single(head.Children.OfType<TextBlock>());
            Assert.Equal(13, heading.FontSize);
            Assert.Equal(FontWeight.SemiBold, heading.FontWeight);
            Assert.Equal(Color.Parse("#CCCCE0"), Assert.IsType<SolidColorBrush>(Assert.IsType<TextBlock>(body.Children[1]).Foreground).Color);
            Assert.Equal(Color.Parse("#E0B0FF"), Assert.IsType<SolidColorBrush>(Assert.IsType<TextBlock>(body.Children[2]).Foreground).Color);
            Assert.NotNull(Assert.Single(body.Children.OfType<Button>()).Theme);
            // audit-c23 item 6 (WPF MainWindow.OnlineMeter.cs:222, 281-302): a transparent 6 px pad above the card,
            // each body line 6 px down, "See plans" 10 px down; no StackPanel spacing on top of that.
            var outer = Assert.IsType<Border>(holder.Parent);
            Assert.Equal(new Thickness(0, 6, 0, 0), outer.Padding);
            Assert.Equal(Colors.Transparent, Assert.IsAssignableFrom<ISolidColorBrush>(outer.Background).Color);
            Assert.Equal(0, body.Spacing);
            Assert.Equal(new Thickness(0, 6, 0, 0), body.Children[1].Margin);
            Assert.Equal(new Thickness(0, 6, 0, 0), body.Children[2].Margin);
            Assert.Equal(new Thickness(0, 10, 0, 0), Assert.Single(body.Children.OfType<Button>()).Margin);
            // audit-c23 item 8: WPF never closes the hover on deactivation, only on pointer leave or its timer.
            Y20ProofStillsTests.Save(outer, "OnlineHoverCard-spent.png");
            var popup = Assert.IsType<global::Avalonia.Controls.Primitives.Popup>(outer.Parent);
            Assert.True(popup.IsOpen);
            var deactivated = typeof(WindowBase).GetField("Deactivated", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            (deactivated?.GetValue(shell) as EventHandler)?.Invoke(shell, EventArgs.Empty);
            Assert.True(popup.IsOpen);
        }
        finally { shell.Close(); }
        return Task.CompletedTask;
    });

    private static Task Run(Func<Task> body) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        OnlineMeterTestPlatform.EnsureApplication();
        LocalizationManager.Instance.SetLanguage("en");
        var settings = CoreSettings.Current;
        var (source, consent) = (settings.MediaSource, settings.RemoteMediaConsented);
        var (enabled, cap) = (ScrolllerPolicy.Enabled, ScrolllerPolicy.MaxClipShortSide);
        try { await body(); }
        finally
        {
            settings.MediaSource = source;
            settings.RemoteMediaConsented = consent;
            ScrolllerPolicy.Apply(enabled, cap);
        }
    });

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "CCP.Avalonia", "Platform"))) dir = dir.Parent;
        return dir?.FullName ?? throw new DirectoryNotFoundException("repo root");
    }
}
