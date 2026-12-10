using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Presenters;
using Avalonia.Layout;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Chaster;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Models;
using Xunit;
namespace CCP.Avalonia.Tests;

/// <summary>Menu order/key sync, price-box keys, lock guard, the limits drawer and a language switch
/// (wire-views-tab-chaster; the price-box and help basics are in ChasterMenuTests).</summary>
public sealed class ChasterMenuLimitsTests
{
    private static void Click(Window window, Control control)
    {
        control.BringIntoView();
        Dispatcher.UIThread.RunJobs();
        ChasterBillTests.Click(window, control);
    }

    private sealed class FakeChaster(bool locked, bool twoLocks = false) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var end = DateTime.UtcNow.AddDays(2).ToString("o");
            var spare = twoLocks ? ",{\"_id\":\"l2\",\"title\":\"Spare Cage\",\"status\":\"locked\",\"role\":\"wearer\",\"endDate\":\"" + end + "\"}" : "";
            var body = request.RequestUri!.AbsolutePath == "/locks"
                ? !locked ? "[]" : "[{\"_id\":\"l1\",\"title\":\"Test Cage\",\"status\":\"locked\",\"role\":\"wearer\",\"endDate\":\"" + end + "\"}" + spare + "]" : "{}";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        }
    }

    private sealed class MemoryTokens : IChasterTokenStore
    {
        private ChasterStoredTokens? _tokens = new("acc", "ref", DateTime.UtcNow.AddHours(1));
        public ChasterStoredTokens? Read() => _tokens;
        public void Write(ChasterStoredTokens tokens) => _tokens = tokens;
        public void Clear() => _tokens = null;
    }

    private static async Task Run(Func<ChasterService, ChasterTabView, Window, Task> body, bool locked = true, bool twoLocks = false)
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var oldProvider = CoreSettings.ServiceProvider;
        var oldHead = ChasterHead.Service;
        var settings = new SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        var s = CoreSettings.Current;
        var old = (s.ChasterPriceOverrides, s.ChasterDayLimit, s.ChasterBacklogLimit, s.ChasterRelockPastEnd, s.ChasterFlashDodge,
            s.ChasterLockId, s.ChasterTabEnabled, s.ChasterPaused, s.ChasterPrices);
        var oldMotion = s.MotionLevel;
        s.MotionLevel = MotionLevel.Off; // These tests prove menu rules/input, not the deferred page FX.
        s.ChasterLockId = "l1"; s.ChasterTabEnabled = true; s.ChasterPaused = false;
        s.ChasterPrices = new List<string> { "attention", "typo" };
        s.ChasterPriceOverrides = new();
        s.ChasterRelockPastEnd = false;
        s.ChasterFlashDodge = false;
        var directory = Directory.CreateTempSubdirectory("ccp-chaster-menu-").FullName;
        var chaster = new ChasterService(new ChasterClient(new FakeChaster(locked, twoLocks)), new MemoryTokens(), Path.Combine(directory, "tab.json"),
            () => new ChasterOptions(s.ChasterTabEnabled, s.ChasterLockId, new HashSet<string>(s.ChasterPrices),
                TabLimits.FromMinutes(LimitChange.Effective(s.ChasterDayLimit, DateTime.UtcNow), LimitChange.Effective(s.ChasterBacklogLimit, DateTime.UtcNow)),
                Paused: s.ChasterPaused, PriceOverrides: s.ChasterPriceOverrides));
        ChasterHead.Service = chaster;
        var tab = new ChasterTabView();
        var window = new Window { Width = 1200, Height = 2600, Content = tab };
        try
        {
            window.Show(); Dispatcher.UIThread.RunJobs();
            await body(chaster, tab, window);
        }
        finally
        {
            window.Close();
            ChasterHead.Service = oldHead;
            chaster.Dispose();
            (s.ChasterPriceOverrides, s.ChasterDayLimit, s.ChasterBacklogLimit, s.ChasterRelockPastEnd, s.ChasterFlashDodge,
                s.ChasterLockId, s.ChasterTabEnabled, s.ChasterPaused, s.ChasterPrices) = old;
            s.MotionLevel = oldMotion;
            settings.SaveImmediate();
            CoreSettings.ServiceProvider = oldProvider;
            try { Directory.Delete(directory, true); } catch { }
        }
    }

    [Fact]
    public Task PaperTagSwingsOnlyWhileVisibleAndMotionAllowsIt() => AvaloniaTestDispatcher.RunAsync(() => Run(async (_, tab, window) =>
    {
        var settings = CoreSettings.Current;
        var oldTime = BeatLoop.Time;
        var time = new SteppedTime();
        BeatLoop.Time = time;
        try
        {
            settings.MotionLevel = MotionLevel.Full;
            settings.PerformanceMode = false;
            AmbientFxCanvas.Env.RaiseMotionGateChanged();
            Assert.True(tab.TagSwingRunning);
            Assert.Equal(-7, tab.TagSwingAngle, 3);
            time.Advance(TimeSpan.FromSeconds(3.6));
            BeatLoop.StepAll();
            Assert.Equal(-3, tab.TagSwingAngle, 3);
            tab.IsVisible = false;
            Assert.False(tab.TagSwingRunning);
            Assert.Equal(-5, tab.TagSwingAngle, 3);
            tab.IsVisible = true;
            Dispatcher.UIThread.RunJobs();
            Assert.True(tab.TagSwingRunning);
            settings.MotionLevel = MotionLevel.Off;
            AmbientFxCanvas.Env.RaiseMotionGateChanged();
            Assert.False(tab.TagSwingRunning);
            Assert.Equal(-5, tab.TagSwingAngle, 3);
            settings.MotionLevel = MotionLevel.Full;
            AmbientFxCanvas.Env.RaiseMotionGateChanged();
            Assert.True(tab.TagSwingRunning);
            tab.FindControl<Button>("PaperTag")!.IsVisible = false; // unlink hides the tag
            Assert.False(tab.TagSwingRunning);
            Assert.Equal(-5, tab.TagSwingAngle, 3);
        }
        finally { BeatLoop.Time = oldTime; }
        await Task.CompletedTask;
    }));

    [Fact]
    public Task TagTugAndCalendarBobFollowMotionAndVisibility() => AvaloniaTestDispatcher.RunAsync(() => Run(async (chaster, tab, window) =>
    {
        var settings = CoreSettings.Current;
        var oldTime = BeatLoop.Time;
        var time = new SteppedTime();
        BeatLoop.Time = time;
        try
        {
            await chaster.RefreshLockAsync();
            tab.Refresh();
            settings.MotionLevel = MotionLevel.Full;
            settings.PerformanceMode = false;
            AmbientFxCanvas.Env.RaiseMotionGateChanged();
            Click(window, tab.FindControl<Border>("StatRun")!);
            time.Advance(TimeSpan.FromMilliseconds(102));
            BeatLoop.StepAll();
            Assert.Equal(8, tab.TagDrop, 2);
            time.Advance(TimeSpan.FromMilliseconds(238));
            BeatLoop.StepAll();
            Assert.Equal(0, tab.TagDrop, 3);
            var calendar = tab.FindControl<Border>("CalendarTag")!;
            calendar.IsVisible = true;
            Assert.True(tab.CalendarBobRunning);
            time.Advance(TimeSpan.FromSeconds(1.1));
            BeatLoop.StepAll();
            Assert.Equal(3, tab.CalendarBob, 3);
            calendar.IsVisible = false;
            Assert.False(tab.CalendarBobRunning);
            Assert.Equal(0, tab.CalendarBob, 3);
            settings.MotionLevel = MotionLevel.Off;
            AmbientFxCanvas.Env.RaiseMotionGateChanged();
            calendar.IsVisible = true;
            Assert.False(tab.CalendarBobRunning);
            Click(window, tab.FindControl<Border>("StatRun")!);
            time.Advance(TimeSpan.FromMilliseconds(102));
            BeatLoop.StepAll();
            Assert.Equal(0, tab.TagDrop, 3);
        }
        finally { BeatLoop.Time = oldTime; }
        await Task.CompletedTask;
    }));

    // WPF ChasterTabView.xaml:444-491: the clickable tag remains cream at rest, hover and press.
    [Fact]
    public Task PaperTagKeepsItsPaperAndInkOnHoverAndPress() => AvaloniaTestDispatcher.RunAsync(() => Run(async (chaster, tab, w) =>
    {
        await chaster.RefreshLockAsync();
        tab.Refresh();
        var paper = tab.FindControl<Button>("PaperTag")!;
        w.UpdateLayout();
        var presenter = paper.GetVisualDescendants().OfType<ContentPresenter>().Single(p => p.Name == "PART_ContentPresenter");
        void AssertPaper()
        {
            // A transparent presenter lets its template Border paint the surface. Fluent paints the presenter itself.
            var fill = presenter.Background ?? (presenter.GetVisualParent() as Border)?.Background;
            Assert.Equal(Color.Parse("#F3EAD9"), Assert.IsAssignableFrom<ISolidColorBrush>(fill).Color);
            Assert.Equal(Color.Parse("#241A2E"), Assert.IsAssignableFrom<ISolidColorBrush>(tab.FindControl<TextBlock>("TxtTagLands")!.Foreground).Color);
        }
        Assert.Equal(new Cursor(StandardCursorType.Hand).ToString(), paper.Cursor?.ToString());
        w.MouseMove(default);
        Dispatcher.UIThread.RunJobs();
        AssertPaper();
        var point = paper.TranslatePoint(new Point(paper.Bounds.Width / 2, paper.Bounds.Height / 2), w)!.Value;
        w.MouseMove(point);
        Dispatcher.UIThread.RunJobs();
        Assert.True(paper.IsPointerOver);
        AssertPaper();
        w.MouseDown(point, MouseButton.Left);
        try
        {
            Dispatcher.UIThread.RunJobs();
            Assert.True(paper.IsPressed);
            AssertPaper();
        }
        finally { w.MouseUp(point, MouseButton.Left); Dispatcher.UIThread.RunJobs(); }
    }));

    // WPF ChasterTabView.xaml:456-462: the tag hangs on a 14 px string (#B0F3EAD9, 1.4) and its paper, 12 px lower,
    // throws a DropShadowEffect (blur 14, depth 4 at 315 degrees, 0.45 black), drawn here as a BoxShadow, never an Effect.
    [Fact]
    public Task PaperTagHangsOnItsStringAndThrowsWpfsShadow() => AvaloniaTestDispatcher.RunAsync(() => Run(async (chaster, tab, w) =>
    {
        await chaster.RefreshLockAsync();
        tab.Refresh();
        w.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        if (Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is { Length: > 0 } evidence)
        {
            Directory.CreateDirectory(evidence);
            using var frame = w.CaptureRenderedFrame();
            frame?.Save(Path.Combine(evidence, "Chaster-" + (Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_TAG") ?? "page") + ".png"));
        }
        var tag = tab.FindControl<Button>("PaperTag")!;
        Assert.True(tag.IsVisible);
        var line = Assert.Single(tag.GetVisualDescendants().OfType<global::Avalonia.Controls.Shapes.Line>());
        Assert.Equal(new Point(0, 0), line.StartPoint);
        Assert.Equal(new Point(0, 14), line.EndPoint);
        Assert.Equal(1.4, line.StrokeThickness);
        Assert.Equal(Color.Parse("#B0F3EAD9"), Assert.IsAssignableFrom<ISolidColorBrush>(line.Stroke).Color);
        Assert.Equal(HorizontalAlignment.Center, line.HorizontalAlignment);
        var presenter = tag.GetVisualDescendants().OfType<ContentPresenter>().Single(p => p.Name == "PART_ContentPresenter");
        var paper = Assert.IsType<Border>(presenter.GetVisualParent());
        Assert.Equal(new Thickness(0, 12, 0, 0), paper.Margin);
        Assert.Equal(1, paper.BoxShadow.Count);
        var shadow = paper.BoxShadow[0];
        Assert.Equal(14, shadow.Blur);
        Assert.Equal(4 * Math.Cos(Math.PI / 4), shadow.OffsetX, 2);
        Assert.Equal(4 * Math.Cos(Math.PI / 4), shadow.OffsetY, 2);
        Assert.Equal(Color.FromArgb(0x73, 0, 0, 0), shadow.Color);
        Assert.Null(paper.Effect);
        Assert.Null(tag.Effect);
    }));

    /// <summary>WPF ChasterTabView.xaml:591-593 paints the lock picker White with Black text over the implicit
    /// Inputs.xaml:42-154 chrome, and ChasterTabView.xaml.cs:1089-1091 gives each row a local Black Foreground,
    /// which outranks the Inputs.xaml:195-203 light text on hover and selection: black rows in the dark dropdown.</summary>
    [Fact]
    public Task LockPickerIsWpfsWhiteBoxWithBlackRows() => AvaloniaTestDispatcher.RunAsync(() => Run(async (_, tab, w) =>
    {
        await tab.LoadLocksAsync();
        w.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        var combo = tab.FindControl<ComboBox>("CmbLock")!;
        Assert.True(tab.FindControl<Control>("LockRow")!.IsVisible);
        Assert.True(combo.IsVisible);
        Assert.Equal(Colors.Black, Assert.IsAssignableFrom<ISolidColorBrush>(combo.Foreground).Color);
        Assert.Equal(Colors.White, Assert.IsAssignableFrom<ISolidColorBrush>(combo.Background).Color);
        Assert.Equal(16, combo.FontSize);
        var chrome = combo.GetVisualDescendants().OfType<Border>().First(b => b.Name == "Background");
        Assert.Equal(Colors.White, Assert.IsAssignableFrom<ISolidColorBrush>(chrome.Background).Color);
        Assert.Equal(new CornerRadius(8), chrome.CornerRadius);
        var items = combo.Items.OfType<ComboBoxItem>().ToList();
        Assert.Equal(new[] { "Test Cage", "Spare Cage" }, items.Select(i => (string)i.Content!));
        // WPF shows the chosen lock in the closed box (its row is added with IsSelected).
        Assert.Same(items[0], combo.SelectedItem);
        Assert.Equal("Test Cage", combo.SelectionBoxItem);
        var evidence = Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is { Length: > 0 } dir ? dir : null;
        var tagName = Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_TAG") ?? "page";
        if (evidence != null)
        {
            Directory.CreateDirectory(evidence);
            using var closed = w.CaptureRenderedFrame();
            closed?.Save(Path.Combine(evidence, "Picker-closed-" + tagName + ".png"));
        }
        void Mark(string step) { if (evidence != null) File.AppendAllText(Path.Combine(evidence, "picker-steps-" + tagName + ".log"), step + Environment.NewLine); }
        Mark("open");
        combo.IsDropDownOpen = true;
        Dispatcher.UIThread.RunJobs();
        Mark("opened");
        var popup = combo.GetVisualDescendants().OfType<Popup>().Single(p => p.Name == "PART_Popup");
        Assert.True(popup.IsOpen);
        foreach (var item in items)
            Assert.Equal(Colors.Black, Assert.IsAssignableFrom<ISolidColorBrush>(item.Foreground).Color);
        var selectedRow = items[0].GetVisualDescendants().OfType<Border>().Single(b => b.Name == "Bd");
        // WPF Brushes.xaml:62 / Colors.xaml:64: TransparentPink40, #40FF69B4 until a mod theme re-tints it with its own
        // accent (MainShellWindow.ModSwitch, as WPF's mod themes do). Earlier classes that open a shell leave CCP Default's
        // #E84393 applied process-wide, so read the live key: the row is still the accent at 0x40 alpha.
        Assert.True(Application.Current!.TryGetResource("TransparentPink40", null, out var pink40));
        var accent40 = Assert.IsType<Color>(pink40);
        Assert.Equal(0x40, accent40.A);
        Assert.Equal(accent40, Assert.IsAssignableFrom<ISolidColorBrush>(selectedRow.Background).Color);
        // The second row under the pointer: WPF focuses it (NotifyComboBoxItemMouseEnter) and so does the house row
        // (InputFx.FocusOnPointerEntry), which lights :focus: pink20 behind black text.
        Mark("hover");
        var pseudo = (global::Avalonia.Controls.IPseudoClasses)items[1].Classes;
        pseudo.Set(":pointerover", true);
        pseudo.Set(":focus", true);
        Dispatcher.UIThread.RunJobs();
        Mark("hovered");
        var hoverRow = items[1].GetVisualDescendants().OfType<Border>().Single(b => b.Name == "Bd");
        // TransparentPink20 (WPF Colors.xaml:45 #20FF69B4) is re-tinted by a mod theme exactly like pink40 above
        // (WPF MainWindow.xaml.cs:2617, this head MainShellWindow.ModSwitch.cs:317): CCP Default's player sees #20E84393.
        // Read the live key, which depends on which class opened a shell first, and pin its 0x20 alpha.
        Assert.True(Application.Current!.TryGetResource("TransparentPink20", null, out var pink20));
        var accent20 = Assert.IsType<Color>(pink20);
        Assert.Equal(0x20, accent20.A);
        Assert.Equal(Color.FromRgb(accent40.R, accent40.G, accent40.B), Color.FromRgb(accent20.R, accent20.G, accent20.B));
        Assert.Equal(accent20, Assert.IsAssignableFrom<ISolidColorBrush>(hoverRow.Background).Color);
        Assert.Equal(Colors.Black, Assert.IsAssignableFrom<ISolidColorBrush>(items[1].Foreground).Color);
        if (evidence != null && popup.Child is Control list)
        {
            // A popup root is its own top level; render its content directly rather than waiting on its frame.
            var size = new PixelSize(Math.Max(1, (int)Math.Ceiling(list.Bounds.Width)), Math.Max(1, (int)Math.Ceiling(list.Bounds.Height)));
            using var rtb = new global::Avalonia.Media.Imaging.RenderTargetBitmap(size);
            rtb.Render(list);
            rtb.Save(Path.Combine(evidence, "Picker-open-popup-" + tagName + ".png"));
        }
        Mark("rendered");
        pseudo.Set(":pointerover", false);
        pseudo.Set(":focus", false);
        combo.IsDropDownOpen = false;
        Dispatcher.UIThread.RunJobs();
        Mark("closed");
    }, twoLocks: true));

    // WPF ChasterTabView.xaml:465,477-487,565; CalMono supplies the Linux fallback.
    [Fact]
    public Task BalanceTagTypographyMatchesThePaperSpec() => AvaloniaTestDispatcher.RunAsync(() => Run(async (_, tab, _) =>
    {
        var paper = tab.FindControl<Button>("PaperTag")!;
        var eyebrow = paper.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == Loc.Get("chaster_tag_eyebrow"));
        var lands = tab.FindControl<TextBlock>("TxtTagLands")!;
        var stamp = tab.FindControl<Border>("TagStamp")!;
        var mono = new FontFamily("Consolas, Courier New, monospace");
        foreach (var text in new[] { eyebrow, lands, tab.FindControl<TextBlock>("TxtTagStamp")!, tab.FindControl<TextBlock>("TxtCalendarTag")! })
            Assert.Equal(mono, text.FontFamily);
        Assert.Equal(FontWeight.Bold, eyebrow.FontWeight);
        Assert.Equal(0.7, eyebrow.Opacity);
        Assert.Equal(VerticalAlignment.Center, eyebrow.VerticalAlignment);
        Assert.Equal(0.75, lands.Opacity);
        Assert.Equal(0.85, stamp.Opacity);
        Assert.Equal(VerticalAlignment.Bottom, stamp.VerticalAlignment);
        await Task.CompletedTask;
    }));

    // WPF ChasterTabView.xaml:503 spans both columns at 26,14,26,14;
    // MainWindow/MainWindow.xaml:17 defines the minimum shell size.
    [Fact]
    public Task LinkedHeroKeepsItsFullContentWidthAtMinimumShellSize() => AvaloniaTestDispatcher.RunAsync(() => Run(async (chaster, _, _) =>
    {
        await chaster.RefreshLockAsync();
        var shell = new MainShellWindow();
        try
        {
            shell.Width = shell.MinWidth;
            shell.Height = shell.MinHeight;
            shell.Show();
            shell.ShowTab("chaster");
            Dispatcher.UIThread.RunJobs();
            shell.UpdateLayout();
            Assert.Equal(shell.MinWidth, shell.Bounds.Width, 3);
            var tab = shell.Named<ChasterTabView>("ChasterTab")!;
            var card = tab.FindControl<Border>("HeroCard")!;
            var content = tab.FindControl<StackPanel>("HeroContent")!;
            var title = tab.FindControl<ConditioningControlPanel.Avalonia.Controls.LockTitle>("HeroTitle")!;
            Assert.True(tab.FindControl<Button>("PaperTag")!.IsVisible);
            Assert.Equal(new Thickness(26, 14, 26, 14), content.Margin);
            Assert.Equal(card.Bounds.Width - 52, title.FitWidth, 3);
            // Border rules account for the remaining two pixels, never an art-column reservation.
            Assert.True(content.Bounds.Width >= title.FitWidth - 2.01);
            var calendar = tab.FindControl<Panel>("CalendarRow")!;
            var clock = tab.FindControl<StackPanel>("HeroClockRow")!;
            Assert.True(calendar.IsVisible && clock.IsVisible);
            var calendarRight = calendar.TranslatePoint(new Point(calendar.Bounds.Width, 0), content)!.Value.X;
            var clockLeft = clock.TranslatePoint(default, content)!.Value.X;
            var clockRight = clock.TranslatePoint(new Point(clock.Bounds.Width, 0), content)!.Value.X;
            Assert.True(clock.Bounds.Width > 0);
            Assert.True(calendarRight <= clockLeft + 0.01);
            Assert.True(clockRight <= content.Bounds.Width + 0.01);
            Assert.Same(content.Parent, tab.FindControl<Button>("PaperTag")!.Parent);
        }
        finally { shell.Close(); }
    }));

    // WPF ChasterTabView.xaml:559-568: tonight's tag participates in pointer hit testing.
    [Fact]
    public Task TonightTagOpensItsTooltipOnPointerHover() => AvaloniaTestDispatcher.RunAsync(() => Run(async (chaster, tab, w) =>
    {
        await chaster.RefreshLockAsync();
        tab.Refresh();
        Assert.True(chaster.Note("attention").Booked);
        Dispatcher.UIThread.RunJobs();
        w.UpdateLayout();
        var tag = tab.FindControl<Border>("CalendarTag")!;
        Assert.True(tag.IsVisible);
        ToolTip.SetShowDelay(tag, 0);
        var point = tag.TranslatePoint(new Point(tag.Bounds.Width / 2, tag.Bounds.Height / 2), w)!.Value;
        w.MouseMove(point);
        for (var i = 0; i < 50 && !ToolTip.GetIsOpen(tag); i++)
        {
            await Task.Delay(10);
            Dispatcher.UIThread.RunJobs();
        }
        try
        {
            Assert.True(tag.IsPointerOver);
            Assert.True(ToolTip.GetIsOpen(tag));
            Assert.Equal(Loc.Get("chaster_chain_tonight"), ToolTip.GetTip(tag));
        }
        finally { ToolTip.SetIsOpen(tag, false); }
    }));

    // WPF ChasterTabView.xaml.cs:203,231,449-465,510-532,752-761; xaml:444-491.
    [Fact]
    public Task BalanceTagsFollowBookingsAndStates() => AvaloniaTestDispatcher.RunAsync(() => Run(async (chaster, tab, w) =>
    {
        await chaster.RefreshLockAsync();
        tab.Refresh();
        var paper = tab.FindControl<Button>("PaperTag")!;
        var tag = tab.FindControl<Border>("CalendarTag")!;
        var stamp = tab.FindControl<TextBlock>("TxtTagStamp")!;
        Assert.True(paper.IsVisible);
        Assert.Equal(Loc.Get("chaster_tag_clear"), stamp.Text);
        Assert.False(tag.IsVisible);
        Assert.True(chaster.Note("attention").Booked);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(CircesTab.Format(chaster.BalanceSeconds), tab.FindControl<TextBlock>("TxtTagAmount")!.Text);
        Assert.Equal(Loc.Get("chaster_tag_unpaid"), stamp.Text);
        Assert.True(tag.IsVisible);
        Assert.Equal(CircesTab.Format(chaster.BalanceSeconds), tab.FindControl<TextBlock>("TxtCalendarTag")!.Text);
        CoreSettings.Current.ChasterPaused = true;
        tab.RefreshHero();
        Assert.Equal(Loc.Get("chaster_tag_paused"), tab.FindControl<TextBlock>("TxtTagLands")!.Text);
        CoreSettings.Current.ChasterPaused = false;
        // Credit and clear use different ink and stamp text.
        tab.RefreshTag(-60);
        Assert.Equal(Loc.Get("chaster_tag_credit"), stamp.Text);
        Assert.Equal(Color.Parse("#1E8A6E"), ((ISolidColorBrush)stamp.Foreground!).Color);
        Assert.Equal(Loc.Get("chaster_tag_credit_lands"), tab.FindControl<TextBlock>("TxtTagLands")!.Text);
        Assert.False(tag.IsVisible);
        tab.RefreshTag(0);
        Assert.Equal(Loc.Get("chaster_tag_clear"), stamp.Text);
        Assert.Equal(CircesTab.Format(0, signed: false), tab.FindControl<TextBlock>("TxtTagAmount")!.Text);
        tab.RefreshTag(60);
        tab.BuildCalendar(null, DateTime.Today);
        Assert.False(tag.IsVisible);
        tab.BuildCalendar((DateTime.Today.AddDays(1), DateTime.Today.AddDays(4)), DateTime.Today);
        Assert.False(tag.IsVisible);
        ChasterHead.Service = null;
        try { tab.Refresh(); Assert.False(paper.IsVisible); }
        finally { ChasterHead.Service = chaster; }
    }));

    [Fact]
    public Task PaperBalanceTagOpensAndClosesTheReceipt() => AvaloniaTestDispatcher.RunAsync(() => Run(async (chaster, tab, w) =>
    {
        await chaster.RefreshLockAsync();
        tab.Refresh();
        var paper = tab.FindControl<Button>("PaperTag")!;
        Click(w, paper);
        Assert.True(tab.FindControl<Border>("ReceiptHost")!.IsVisible);
        Click(w, paper);
        Assert.False(tab.FindControl<Border>("ReceiptHost")!.IsVisible);
    }));

    [Fact]
    public Task TonightBalanceTagFollowsTheRotatedCellAfterLayout() => AvaloniaTestDispatcher.RunAsync(() => Run(async (chaster, tab, w) =>
    {
        await chaster.RefreshLockAsync();
        tab.Refresh();
        Assert.True(chaster.Note("attention").Booked);
        Dispatcher.UIThread.RunJobs();
        var today = DateTime.Today;
        tab.BuildCalendar((today.AddDays(-1), today.AddDays(20)), today);
        w.UpdateLayout();
        var calendar = tab.FindControl<UniformGrid>("Calendar")!;
        var row = tab.FindControl<Panel>("CalendarRow")!;
        var tag = tab.FindControl<Border>("CalendarTag")!;
        var tonight = calendar.Children[1];
        void AssertAnchored()
        {
            // WPF TransformBounds: centre the tag on the cell, 14 px above its lowest corner.
            var centre = tonight.TranslatePoint(new Point(tonight.Bounds.Width / 2, tonight.Bounds.Height / 2), row)!.Value;
            var lowest = tonight.TranslatePoint(new Point(0, tonight.Bounds.Height), row)!.Value; // sheet tilt is -1.5 degrees
            Assert.Equal(centre.X, tag.Margin.Left + tag.Bounds.Width / 2, 2);
            Assert.Equal(lowest.Y - 14, tag.Margin.Top, 2);
        }
        AssertAnchored();
        // A width change may rearrange the sheet without changing its calendar key.
        w.Width = 1050;
        w.UpdateLayout();
        AssertAnchored();
    }));

    [Fact]
    public Task MenuOrdersRowsAndTogglesTheSavedSetAndMatchingKey() => AvaloniaTestDispatcher.RunAsync(() => Run(async (_, tab, w) =>
    {
        var (costs, earns) = TabPageText.Split(TabPrices.All);
        var costRows = tab.FindControl<UniformGrid>("CostRows")!.Children.OfType<ToggleButton>().ToList();
        Assert.Equal(costs.Select(p => p.Id), costRows.Select(r => r.Tag));
        Assert.Equal(earns.Select(p => p.Id), tab.FindControl<UniformGrid>("EarnRows")!.Children.Select(r => r.Tag));
        var attention = costRows.Single(r => (string)r.Tag! == "attention");
        var missesTip = Assert.IsType<TextBlock>(ToolTip.GetTip(tab.FindControl<UniformGrid>("EarnRows")!.Children.OfType<ToggleButton>()
            .Concat(costRows).Single(r => (string)r.Tag! == CircesMisses.EventId)));
        Assert.Equal((Loc.Get("chaster_misses_hint"), 320d, TextWrapping.Wrap), (missesTip.Text, missesTip.MaxWidth, missesTip.TextWrapping));
        Assert.True(attention.IsChecked);
        var before = CoreSettings.Current.ChasterPrices;
        Click(w, attention);
        Assert.False(attention.IsChecked);
        Assert.DoesNotContain("attention", CoreSettings.Current.ChasterPrices);
        Assert.NotSame(before, CoreSettings.Current.ChasterPrices);
        var gentle = tab.FindControl<ToggleButton>("BtnPresetGentle")!;
        Click(w, gentle);
        Assert.All(costRows.Concat(tab.FindControl<UniformGrid>("EarnRows")!.Children.OfType<ToggleButton>()), row =>
            Assert.Equal(CoreSettings.Current.ChasterPrices.Contains((string)row.Tag!), row.IsChecked == true));
        Assert.True(gentle.IsChecked);
        Assert.Equal(Loc.Get("chaster_menu_hint_locked"), tab.FindControl<TextBlock>("TxtMenuHint")!.Text);
        Click(w, tab.FindControl<Button>("BtnHowItWorks")!);
        Assert.True(tab.FindControl<Border>("HowItWorksCard")!.IsVisible);
        Click(w, tab.FindControl<Button>("BtnHowItWorks")!);
        Assert.False(tab.FindControl<Border>("HowItWorksCard")!.IsVisible);
        await Task.CompletedTask;
    }));

    [Fact]
    public Task StampEnterCommitsEscapeCancelsAndEmptyRestoresDefault() => AvaloniaTestDispatcher.RunAsync(() => Run(async (chaster, tab, w) =>
    {
        // WPF shows the menu only while linked (LinkedPanel, ChasterTabView.xaml:642), so editing runs linked with no lock.
        ChasterHead.Service = null;
        try
        {
            tab.Refresh();
            Assert.False(tab.FindControl<StackPanel>("MenuPanel")!.IsVisible);
        }
        finally { ChasterHead.Service = chaster; }
        await chaster.RefreshLockAsync();
        Assert.Equal(LockLookup.None, chaster.LockLookup);
        {
            CoreSettings.Current.ChasterPriceOverrides = new();
            tab.Refresh();
            Assert.True(tab.FindControl<StackPanel>("MenuPanel")!.IsVisible);
            var stamp = tab.StampFor("attention")!;
            var row = stamp.GetVisualAncestors().OfType<ToggleButton>().First();
            var rowOn = row.IsChecked;
            Click(w, stamp);
            Assert.Equal("attention", tab.EditingPriceId);
            Assert.Equal(rowOn, row.IsChecked); // the stamp's tunnel handler claims the row click
            var editor = ((Grid)row.Content!).Children.OfType<TextBox>().Single();
            editor.Text = "7"; w.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, ""); Dispatcher.UIThread.RunJobs();
            Assert.Null(tab.EditingPriceId);
            Assert.Equal(420, TabPriceEdit.Effective("attention", CoreSettings.Current.ChasterPriceOverrides));
            Assert.Equal(FontStyle.Italic, stamp.FontStyle);
            Assert.True(tab.FindControl<Button>("BtnResetPrices")!.IsVisible);
            Assert.True(tab.BeginPriceEdit("attention"));
            ((Grid)row.Content!).Children.OfType<TextBox>().Single().Text = "8";
            w.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, ""); Dispatcher.UIThread.RunJobs();
            Assert.Null(tab.EditingPriceId);
            Assert.Equal(420, TabPriceEdit.Effective("attention", CoreSettings.Current.ChasterPriceOverrides));
            tab.BeginPriceEdit("attention");
            w.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
            Assert.Equal(rowOn, row.IsChecked);
            ((Grid)row.Content!).Children.OfType<TextBox>().Single().Text = "6";
            tab.FindControl<Button>("BtnHowItWorks")!.Focus();
            Dispatcher.UIThread.RunJobs();
            Assert.Null(tab.EditingPriceId);
            Assert.Equal(360, TabPriceEdit.Effective("attention", CoreSettings.Current.ChasterPriceOverrides));
            tab.BeginPriceEdit("attention");
            ((Grid)row.Content!).Children.OfType<TextBox>().Single().Text = "";
            tab.CommitPriceEdit();
            Assert.Empty(CoreSettings.Current.ChasterPriceOverrides);
            Assert.False(tab.FindControl<Button>("BtnResetPrices")!.IsVisible);
            Assert.False(tab.BeginPriceEdit(CircesMisses.EventId));
            tab.BeginPriceEdit("attention");
            ((Grid)row.Content!).Children.OfType<TextBox>().Single().Text = "9";
            tab.CommitPriceEdit();
            Click(w, tab.FindControl<Button>("BtnResetPrices")!);
            Assert.Empty(CoreSettings.Current.ChasterPriceOverrides);
        }
    }, locked: false));

    [Fact]
    public Task ARunningLockRefusesEditingAndClosesAnExistingEditor() => AvaloniaTestDispatcher.RunAsync(() => Run(async (chaster, tab, _) =>
    {
        await chaster.RefreshLockAsync();
        tab.RepaintForLock();
        Assert.False(tab.BeginPriceEdit("attention"));
        ChasterHead.Service = null;
        Assert.True(tab.BeginPriceEdit("attention"));
        ChasterHead.Service = chaster;
        tab.RepaintForLock();
        Assert.Null(tab.EditingPriceId);
        Assert.False(tab.FindControl<Button>("BtnResetPrices")!.IsVisible);
    }));

    [Fact] // P07 / WPF ChasterTabView.xaml.cs:173: the 30 s hero tick leaves the stamps alone
    public Task TheHeroTickDoesNotRepaintStampsALockChangeDoes() => AvaloniaTestDispatcher.RunAsync(() => Run((_, tab, _) =>
    {
        var stamp = tab.StampFor("attention")!;
        stamp.Text = "sentinel";
        tab.RefreshHero(); // what SlowTick runs
        Assert.Equal("sentinel", stamp.Text);
        tab.RepaintForLock();
        Assert.NotEqual("sentinel", stamp.Text);
        return Task.CompletedTask;
    }));

    [Fact]
    public Task PriceWarningTracksSavedFigureTypingAndDayLimit() => AvaloniaTestDispatcher.RunAsync(() => Run(async (chaster, tab, w) =>
    {
        var s = CoreSettings.Current;
        s.ChasterDayLimit = new LimitSetting(120, 0, null);
        s.ChasterBacklogLimit = new LimitSetting(360, 0, null);
        s.ChasterPriceOverrides = new() { ["typo"] = 5400 };
        await chaster.RefreshLockAsync();
        tab.Refresh();
        var big = Loc.Get("chaster_price_warn_big");
        Assert.Equal(big, tab.WarningFor("typo"));
        Assert.True(tab.BeginPriceEdit("typo"));
        tab.PriceEditor!.Text = "30";
        Dispatcher.UIThread.RunJobs();
        Assert.Null(tab.WarningFor("typo"));
        tab.PriceEditor.Text = "90";
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(big, tab.WarningFor("typo"));
        tab.FindControl<Slider>("SliderDayLimit")!.Value = 60;
        var both = TabPriceEdit.WarningText(TabPriceEdit.WarningFor(5400, 3600), 3600, Loc.Get);
        Assert.Equal(both, tab.WarningFor("typo"));
        tab.CancelPriceEdit();
        Assert.Equal(both, tab.WarningFor("typo"));
    }, locked: false));

    [Fact]
    public Task LimitsLowerImmediatelyRaiseAfterADayAndBacklogFollowsDay() => AvaloniaTestDispatcher.RunAsync(() => Run(async (_, tab, w) =>
    {
        var s = CoreSettings.Current;
        s.ChasterDayLimit = new LimitSetting(120, 0, null);
        s.ChasterBacklogLimit = new LimitSetting(360, 0, null);
        tab.Refresh();
        Click(w, tab.FindControl<Button>("BtnLimits")!);
        Assert.True(tab.FindControl<Border>("LimitsCard")!.IsVisible);
        var day = tab.FindControl<Slider>("SliderDayLimit")!;
        var backlog = tab.FindControl<Slider>("SliderBacklogLimit")!;
        day.Value = 60;
        Assert.Equal(60, s.ChasterDayLimit.Minutes);
        Assert.False(s.ChasterDayLimit.HasPending);
        day.Value = 600;
        Assert.Equal(60, s.ChasterDayLimit.Minutes);
        Assert.Equal(600, s.ChasterDayLimit.PendingMinutes);
        Assert.Equal(600, s.ChasterBacklogLimit.PendingMinutes);
        Assert.Equal(600, backlog.Value);
        Assert.True(s.ChasterDayLimit.PendingAtUtc > DateTime.UtcNow.AddHours(23));
        Assert.True(tab.FindControl<TextBlock>("TxtDayPending")!.IsVisible);
        tab.FindControl<CheckBox>("ChkRelock")!.IsChecked = true;
        Assert.True(s.ChasterRelockPastEnd);
        tab.FindControl<CheckBox>("ChkFlashDodge")!.IsChecked = true;
        Assert.True(s.ChasterFlashDodge);
        await Task.CompletedTask;
    }));
    [Fact]
    public Task LanguageSwitchRepaintsTheMenuNamesStampsAndHelp() => AvaloniaTestDispatcher.RunAsync(() => Run(async (_, tab, _) =>
    {
        try
        {
            LocalizationManager.Instance.SetLanguage("de");
            Dispatcher.UIThread.RunJobs();
            var row = tab.FindControl<UniformGrid>("CostRows")!.Children.OfType<ToggleButton>().Single(r => (string)r.Tag! == "attention");
            var words = ((Grid)row.Content!).Children.OfType<StackPanel>().Single();
            Assert.Equal(TabMenuCopy.ShortName("attention", Loc.Get), words.Children.OfType<TextBlock>().First().Text);
            Assert.Equal(TabPageText.Price(TabPriceEdit.Shown(TabPrices.Find("attention")!, CoreSettings.Current.ChasterPriceOverrides), Loc.Get("chaster_each")), tab.StampFor("attention")!.Text);
            Assert.Equal(Loc.Get("chaster_menu_hint_locked"), tab.FindControl<TextBlock>("TxtMenuHint")!.Text);
        }
        finally { LocalizationManager.Instance.SetLanguage("en"); }
        await Task.CompletedTask;
    }));

}
