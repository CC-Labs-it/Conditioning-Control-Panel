using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Input;
using ConditioningControlPanel.Controls.Dares;
using ConditioningControlPanel.Avalonia.Views.Controls.Dares;
using Xunit;
using IconKind = FluentIcons.Common.Symbol;

namespace CCP.Avalonia.Tests;

public class DareLookTests
{
    [Theory]
    [InlineData(DareTone.Cant, 0xC22B2B)]
    [InlineData(DareTone.Duel, 0x2C8A57)]
    [InlineData(DareTone.Pics, 0xE0663A)]
    [InlineData(DareTone.Minutes, 0x1F8A8A)]
    [InlineData(DareTone.Video, 0xCC3D7A)]
    [InlineData(DareTone.Session, 0x8A3F8F)]
    [InlineData(DareTone.Bubbles, 0x2F86C9)]
    [InlineData(DareTone.Dare, 0xC22B2B)]
    [InlineData(DareTone.Sp, 0xB07A00)]
    [InlineData(DareTone.Lock, 0x33618F)]
    [InlineData(DareTone.CameraOn, 0x2C8A57)]
    [InlineData(DareTone.CameraOff, 0x7A6A8F)]
    [InlineData(DareTone.Lockdown, 0x3A1D78)]
    [InlineData(DareTone.When, 0x3A1D78)]
    [InlineData(DareTone.Who, 0x3A1D78)]
    public void RedesignedTonePaletteFollowsWpf(DareTone tone, int rgb)
    {
        Assert.Equal(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb), DareLook.ToneColor(tone));
    }

    // WPF Controls/Dares/DareLook.cs:753: an option tile sits on a soft shadow under its ledge.
    [Fact]
    public void OptionTileCastsAShadowUnder() => CCP.Avalonia.Testing.AvaloniaTestDispatcher.Run(() =>
    {
        var tile = DareLook.Tile(new TextBlock(), "Pics", Colors.Red, null, null, false, () => { }, "t");
        var g = (Grid)tile.Content!;
        var shadow = Assert.IsType<Border>(g.Children[0]);
        Assert.Equal("dares-tile-shadow", shadow.Tag);
        Assert.False(shadow.IsHitTestVisible);
        Assert.Equal(1, shadow.BoxShadow.Count);
        Assert.Equal(5, shadow.BoxShadow[0].OffsetY);
    });

    // WPF Controls/Dares/DareLook.cs:1104-1120: PopIn rises with QuadraticEase out and settles with ElasticEase out.
    [Fact]
    public void PopInRisesEasedAndSettlesWithABounce()
    {
        const double split = 0.25;
        Assert.Equal(0.7, DareLook.PopScale(0, 1, split), 6);
        Assert.Equal(1.12, DareLook.PopScale(split, 1, split), 6);
        Assert.Equal(1.0, DareLook.PopScale(1, 1, split), 6);
        // Quadratic out: halfway through the rise is three quarters of the way up, not half.
        Assert.Equal(0.7 + 0.42 * 0.75, DareLook.PopScale(split / 2, 1, split), 6);
        // Elastic out with one oscillation dips below rest on the way down.
        Assert.True(System.Linq.Enumerable.Range(1, 99).Select(i => DareLook.PopScale(split + (1 - split) * i / 100.0, 1, split)).Min() < 0.99);
    }

    // WPF Dialogs/Dares/DareSlipWindow.cs:253-262: the camera tick strip fills a star column, the pass line follows.
    [Fact]
    public void CameraTickStripFillsItsRow() => CCP.Avalonia.Testing.AvaloniaTestDispatcher.Run(() =>
    {
        var how = global::ConditioningControlPanel.Avalonia.Views.Dialogs.Dares.DareSlipWindow.CameraHow();
        var ticks = global::Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(how).OfType<Control>().Single(c => c.Tag as string == "dares-camera-ticks");
        var row = Assert.IsType<Grid>(ticks.Parent);
        Assert.Equal(0, Grid.GetColumn(ticks));
        Assert.True(row.ColumnDefinitions[0].Width.IsStar);
    });

    // WPF Controls/Dares/DareLook.cs:399-425: a blank not yet in hand has a dashed print underline, not a solid one.
    [Fact]
    public void OpenBlankUnderlineIsDashed() => CCP.Avalonia.Testing.AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var blank = (Border)DareLook.Blank(new DareSeg(DareSegKind.Blank, "WHO", DareStep.Who), current: false);
        blank.Measure(new Size(200, 40));
        blank.Arrange(new Rect(0, 0, 120, 28));
        using var bmp = new global::Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(120, 28));
        bmp.Render(blank);
        var px = new byte[120 * 4];
        var buffer = System.Runtime.InteropServices.Marshal.AllocHGlobal(px.Length);
        try
        {
            bmp.CopyPixels(new PixelRect(0, 27, 120, 1), buffer, px.Length, 120 * 4);
            System.Runtime.InteropServices.Marshal.Copy(buffer, px, 0, px.Length);
        }
        finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(buffer); }
        int inked = Enumerable.Range(4, 100).Count(x => px[x * 4 + 3] > 40);
        Assert.InRange(inked, 30, 80);   // about 5 of every 9 px; a solid rule inks all 100
    });

    // Audit c36 #20, WPF Controls/Dares/DareLook.cs:235-245: plain words are one line with an ellipsis, no margin, unless wrapped.
    [Fact]
    public void WordsAreOneTrimmedLineWithNoMarginUnlessWrapped() => CCP.Avalonia.Testing.AvaloniaTestDispatcher.Run(() =>
    {
        var plain = DareLook.Words("a line", 18);
        Assert.Equal(TextWrapping.NoWrap, plain.TextWrapping);
        Assert.Equal(TextTrimming.CharacterEllipsis, plain.TextTrimming);
        Assert.Equal(default(Thickness), plain.Margin);
        Assert.Equal(global::Avalonia.Layout.VerticalAlignment.Center, plain.VerticalAlignment);
        var wrapped = DareLook.Words("a line", 18, wrap: true);
        Assert.Equal(TextWrapping.Wrap, wrapped.TextWrapping);
        Assert.Equal(TextTrimming.None, wrapped.TextTrimming);
    });

    // Audit c36 #19, WPF Controls/Dares/DareLook.cs:1273-1283 (DareCaps): the tracking closes up to fit a narrow slot,
    // never below zero, and stays the mockup's spacing when there is room.
    [Fact]
    public void CapsCloseTheirSpacingToFitANarrowSlot() => CCP.Avalonia.Testing.AvaloniaTestDispatcher.Run(() =>
    {
        Assert.Equal(3.04, DareLook.FitCaps.Fit(3.04, 100, 130, double.PositiveInfinity));
        Assert.Equal(3.04, DareLook.FitCaps.Fit(3.04, 100, 130, 140));
        Assert.Equal(1.52, DareLook.FitCaps.Fit(3.04, 100, 130, 115), 6);
        Assert.Equal(0, DareLook.FitCaps.Fit(3.04, 100, 130, 80));

        var caps = DareLook.Caps("a long slip title", 19, Brushes.Black, FontWeight.Bold, 0.16);
        var nominal = 19 * 0.16;
        caps.Measure(Size.Infinity);
        Assert.Equal(nominal, caps.LetterSpacing, 6);
        var roomy = caps.DesiredSize.Width;
        caps.Measure(new Size(roomy * 0.85, 40));
        Assert.InRange(caps.LetterSpacing, 0, nominal - 0.01);
        caps.Measure(new Size(roomy * 2, 40));
        Assert.Equal(nominal, caps.LetterSpacing, 6);
    });

    // WPF Controls/Dares/DareLook.cs:789: a compact word stamp sets tabular figures.
    [Fact]
    public void WordStampUsesTabularFigures() => CCP.Avalonia.Testing.AvaloniaTestDispatcher.Run(() =>
    {
        var b = DareLook.Choice("30", Colors.Red, null, () => { }, "t", compact: true);
        var word = Assert.Single(global::Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(b).OfType<TextBlock>());
        Assert.Contains(word.FontFeatures!, f => f.Tag == "tnum");
    });

    // WPF Controls/Dares/DareLook.cs:860-868: an unpressed tile face wears TileEdge (#DCC6DD).
    [Fact]
    public void PressTileFaceWearsTheTileEdge() => CCP.Avalonia.Testing.AvaloniaTestDispatcher.Run(() =>
    {
        var b = DareLook.PressTile(new TextBlock(), Colors.Red, false, "t", "t");
        var face = (Border)((Grid)b.Content!).Children[1];
        Assert.Equal(DareLook.TileEdge, ((ISolidColorBrush)face.BorderBrush!).Color);
    });

    // WPF Controls/Dares/DareLook.cs:248-263: line height = size (BlockLineHeight) and tabular figures.
    [Fact]
    public void HandwritingSitsAtLineHeightOneWithTabularFigures()
    {
        var t = DareLook.Hand("30", 29, Brushes.Black);
        Assert.Equal(29, t.LineHeight);
        Assert.Contains(t.FontFeatures!, f => f.Tag == "tnum");
    }

    // WPF DareLook.cs:183-198 ToneIcon, the names as Fluent kinds (follow-up 156: the one map; CB to confirm).
    [Theory]
    [InlineData(DareTone.Pics, IconKind.Image)]
    [InlineData(DareTone.Minutes, IconKind.Clock)]
    [InlineData(DareTone.When, IconKind.Clock)]
    [InlineData(DareTone.Video, IconKind.Video)]
    [InlineData(DareTone.Session, IconKind.Play)]
    [InlineData(DareTone.Bubbles, IconKind.BubbleMultiple)]
    [InlineData(DareTone.Sp, IconKind.Star)]
    [InlineData(DareTone.Lock, IconKind.LockClosed)]
    [InlineData(DareTone.Lockdown, IconKind.LockClosed)]
    [InlineData(DareTone.CameraOn, IconKind.Eye)]
    [InlineData(DareTone.CameraOff, IconKind.EyeOff)]
    [InlineData(DareTone.Cant, IconKind.Dismiss)]
    [InlineData(DareTone.Duel, IconKind.ArrowSwap)]
    [InlineData(DareTone.Dare, IconKind.Mail)]
    [InlineData(DareTone.Who, IconKind.Mail)]
    public void ToneIconsFollowWpf(DareTone tone, IconKind icon)
    {
        Assert.Equal(icon, DareLook.ToneIcon(tone));
    }

    [Fact]
    public void ChoiceIsSquareCorneredAndInvokesAction() => CCP.Avalonia.Testing.AvaloniaTestDispatcher.Run(() =>
    {
        PanicSurfacesTests.EnsureApp();
        var clicks = 0;
        var choice = DareLook.Choice("10", Colors.Red, "tip", () => clicks++, "choice");
        var grid = Assert.IsType<Grid>(choice.Content);
        var shadow = Assert.IsType<Border>(grid.Children[0]);
        var face = Assert.IsType<Border>(grid.Children[1]);
        var text = Assert.IsType<TextBlock>(face.Child);
        Assert.Equal(new CornerRadius(7), face.CornerRadius);
        Assert.Equal(new Thickness(1, 1, 1, 4), face.BorderThickness);
        Assert.Equal(new Thickness(14, 6, 14, 5), face.Padding);
        Assert.Equal(Color.Parse("#F7EEF8"), Assert.IsAssignableFrom<ISolidColorBrush>(face.Background).Color);
        Assert.Equal(Color.Parse("#DCC6DD"), Assert.IsAssignableFrom<ISolidColorBrush>(face.BorderBrush).Color);
        Assert.Equal(19, text.FontSize);
        Assert.Equal(FontWeight.Bold, text.FontWeight);
        Assert.Equal(Color.Parse("#2E183A"), Assert.IsAssignableFrom<ISolidColorBrush>(text.Foreground).Color);
        Assert.Equal(new Thickness(8, 6, 8, 1), shadow.Margin);
        Assert.False(shadow.IsHitTestVisible);
        Assert.Equal(BoxShadows.Parse("0 3 7 0 #66000000"), shadow.BoxShadow);
        void Hover(bool on) => choice.RaiseEvent(new PointerEventArgs(
            on ? InputElement.PointerEnteredEvent : InputElement.PointerExitedEvent, choice,
            new Pointer(1, PointerType.Mouse, true), choice, default, 0, new PointerPointProperties(), KeyModifiers.None));
        Hover(true);
        Assert.Equal(Colors.White, Assert.IsAssignableFrom<ISolidColorBrush>(face.Background).Color);
        Hover(false);
        Assert.Equal(Color.Parse("#F7EEF8"), Assert.IsAssignableFrom<ISolidColorBrush>(face.Background).Color);
        Assert.Equal("tip", ToolTip.GetTip(choice));
        Assert.Equal("choice", choice.Tag);
        choice.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(1, clicks);
    });

    // WPF DareLook.Bare :311-338: no chrome (the content is the look), Big/Quiet sit left, disabled fades to 0.45.
    [Fact]
    public void ActIsBareLeftAlignedAndFadesWhenDisabled() => CCP.Avalonia.Testing.AvaloniaTestDispatcher.Run(() =>
    {
        PanicSurfacesTests.EnsureApp();
        var act = DareLook.Act("Accept", null, true, () => { }, "dares-accept");
        var w = new Window { Content = act };
        w.Show();
        try
        {
            // Fluent's root is PART_ContentPresenter, painting the hover/press box; the bare one is unnamed and stays transparent.
            var root = Assert.IsType<Border>(Assert.Single(global::Avalonia.VisualTree.VisualExtensions.GetVisualChildren(act)));
            Assert.Null(root.Name);
            Assert.Equal(Brushes.Transparent, root.Background);
            var pseudo = (global::Avalonia.Controls.IPseudoClasses)typeof(StyledElement).GetProperty("PseudoClasses",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(act)!;
            pseudo.Add(":pressed");
            Assert.Null(act.RenderTransform); // Fluent shrinks a pressed button to 0.98
            pseudo.Remove(":pressed");
            Assert.Equal(global::Avalonia.Layout.HorizontalAlignment.Left, act.HorizontalAlignment);
            Assert.Equal(1, act.Opacity);
            act.IsEnabled = false;
            Assert.Equal(0.45, act.Opacity);
            act.IsEnabled = true;
            Assert.Equal(1, act.Opacity);
        }
        finally { w.Close(); }
    });

    // WPF DareLook.cs:965: the outlined face has a Transparent background, so its padding takes the click.
    [Fact]
    public void OutlinedActTakesAClickInItsPadding() => CCP.Avalonia.Testing.AvaloniaTestDispatcher.Run(() =>
    {
        PanicSurfacesTests.EnsureApp();
        var clicks = 0;
        var act = DareLook.Act("Pass", null, false, () => clicks++, "dares-pass");
        var w = new Window { Content = act, Width = 400, Height = 200 };
        w.Show();
        try
        {
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            // Left padding is 20 px inside a 1.5 px outline: its centre is clear of the words.
            var at = act.TranslatePoint(new Point(11.5, act.Bounds.Height / 2), w)!.Value;
            w.MouseDown(at, global::Avalonia.Input.MouseButton.Left);
            w.MouseUp(at, global::Avalonia.Input.MouseButton.Left);
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, clicks);
        }
        finally { w.Close(); }
    });

    // WPF DareLook.cs:940-942 (Big face presses 4 px onto its ledge), :977-978 (Quiet tints on hover).
    [Fact]
    public void BigActPressesAndOutlinedActTintsOnHover() => CCP.Avalonia.Testing.AvaloniaTestDispatcher.Run(() =>
    {
        PanicSurfacesTests.EnsureApp();
        var big = DareLook.Act("Accept", null, true, () => { }, "dares-accept");
        var quiet = DareLook.Act("Pass", null, false, () => { }, "dares-pass");
        var row = new StackPanel { Children = { big, quiet } };
        var w = new Window { Content = row, Width = 400, Height = 300 };
        w.Show();
        try
        {
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.False(big.Focusable);   // WPF DareLook.cs:321: every Bare piece is mouse-only
            Assert.False(quiet.Focusable);
            var face = ((Panel)big.Content!).Children[1];
            double Y() => face.GetBaseValue(Visual.RenderTransformProperty).GetValueOrDefault() is global::Avalonia.Media.Transformation.TransformOperations t ? t.Value.M32 : 0;
            var at = big.TranslatePoint(new Point(big.Bounds.Width / 2, 10), w)!.Value;
            w.MouseDown(at, global::Avalonia.Input.MouseButton.Left);
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal(4, Y());
            w.MouseUp(at, global::Avalonia.Input.MouseButton.Left);
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal(0, Y());

            var outline = (Border)quiet.Content!;
            w.MouseMove(quiet.TranslatePoint(new Point(11.5, quiet.Bounds.Height / 2), w)!.Value);
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal(Color.FromArgb(0x14, 255, 255, 255), Assert.IsAssignableFrom<ISolidColorBrush>(outline.Background).Color);
            w.MouseMove(new Point(390, 290));
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal(Colors.Transparent, Assert.IsAssignableFrom<ISolidColorBrush>(outline.Background).Color);
        }
        finally { w.Close(); }
    });

    // Review P1: the press offset (2.5) must not be written as "2,5" under a decimal-comma culture.
    [Fact]
    public void WordStampPressesUnderADecimalCommaCulture() => CCP.Avalonia.Testing.AvaloniaTestDispatcher.Run(() =>
    {
        PanicSurfacesTests.EnsureApp();
        var (culture, ui) = (System.Globalization.CultureInfo.CurrentCulture, System.Globalization.CultureInfo.CurrentUICulture);
        Window? w = null;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
            System.Globalization.CultureInfo.CurrentUICulture = new System.Globalization.CultureInfo("de-DE");
            var stamp = DareLook.Choice("Poke", Colors.Red, null, () => { }, "dares-poke", compact: true);
            var on = DareLook.Choice("Watch", Colors.Red, null, () => { }, "dares-watch", compact: true, on: true);
            w = new Window { Content = new StackPanel { Children = { stamp, on } }, Width = 400, Height = 300 };
            w.Show();
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            static double Y(Button b) => ((Control)b.Content!).GetBaseValue(Visual.RenderTransformProperty).GetValueOrDefault()
                is global::Avalonia.Media.Transformation.TransformOperations t ? t.Value.M32 : -1;
            Assert.Equal(0, Y(stamp));
            Assert.Equal(2.5, Y(on));
            var at = stamp.TranslatePoint(new Point(stamp.Bounds.Width / 2, stamp.Bounds.Height / 2), w)!.Value;
            w.MouseDown(at, global::Avalonia.Input.MouseButton.Left);
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal(2.5, Y(stamp));
            w.MouseUp(at, global::Avalonia.Input.MouseButton.Left);
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal(0, Y(stamp));
        }
        finally
        {
            w?.Close();
            System.Globalization.CultureInfo.CurrentCulture = culture;
            System.Globalization.CultureInfo.CurrentUICulture = ui;
        }
    });

    // WPF DareLook.cs:1154: the card comes up 12 px and in, then rests at 0.
    [Fact]
    public void CardRisesIntoPlaceOnEntry() => CCP.Avalonia.Testing.AvaloniaTestDispatcher.Run(() =>
    {
        PanicSurfacesTests.EnsureApp();
        var s = ConditioningControlPanel.CoreSettings.Current;
        var saved = (s.MotionLevel, s.GentleVisuals);
        var clock = new StepClock();
        var w = new Window();
        w.SetValue(StepClock.Property, clock.Instance);
        try
        {
            s.MotionLevel = ConditioningControlPanel.Models.MotionLevel.Full;
            s.GentleVisuals = false;
            DareLook.Shell(w, 400, "dares-probe");
            w.Show();
            var card = (Border)w.Content!;
            double Y() => card.RenderTransform?.Value.M32 ?? 0;
            clock.Step(0); clock.Step(1);
            Assert.True(Y() > 3, $"entry starts low, was {Y()}");
            Assert.True(card.Opacity < 0.2);
            clock.Step(1000);
            Assert.Equal(0, Y(), 3);
            Assert.Equal(1, card.Opacity, 3);
        }
        finally { (s.MotionLevel, s.GentleVisuals) = saved; w.Close(); }
    });

    // WPF DareLook.cs:1080: BackEase amplitude 0.45*k on the stamp's scale, a linear fade. At t=0.566 the
    // WPF curve bottoms out near 0.869; Avalonia's BackEaseOut (amplitude 1) would read about 0.59 there.
    [Fact]
    public void StampLandsWithTheWpfBounce() => CCP.Avalonia.Testing.AvaloniaTestDispatcher.Run(() =>
    {
        PanicSurfacesTests.EnsureApp();
        var s = ConditioningControlPanel.CoreSettings.Current;
        var saved = (s.MotionLevel, s.GentleVisuals);
        var clock = new StepClock();
        var w = new Window { Width = 400, Height = 300 };
        w.SetValue(StepClock.Property, clock.Instance);
        try
        {
            s.MotionLevel = ConditioningControlPanel.Models.MotionLevel.Full;
            s.GentleVisuals = false;
            w.Show();
            var stamp = DareLook.Stamp("ON", grey: false);
            var rest = stamp.Opacity;
            w.Content = stamp;
            double Scale() => ((ScaleTransform)((TransformGroup)stamp.RenderTransform!).Children[0]).ScaleX;
            clock.Step(0);
            clock.Step(DareLook.StampLandMs * 0.566);
            Assert.Equal(2.2 - 1.2 * BackOut(0.45, 0.566), Scale(), 2);
            Assert.Equal(rest * 0.566, stamp.Opacity, 2);
            clock.Step(1000);
            Assert.Equal(1, Scale(), 3);
            Assert.Equal(rest, stamp.Opacity, 3);
        }
        finally { (s.MotionLevel, s.GentleVisuals) = saved; w.Close(); }
    });

    // WPF DareLook.cs:1157: BackEase amplitude 0.35*k; Reduced (k=0.5) rises 6 px and overshoots
    // about 0.1 px at t=0.722, where amplitude 1 would overshoot about 1.1 px. The fade is linear.
    [Fact]
    public void ReducedCardEntryKeepsTheHalvedWpfBounce() => CCP.Avalonia.Testing.AvaloniaTestDispatcher.Run(() =>
    {
        PanicSurfacesTests.EnsureApp();
        var s = ConditioningControlPanel.CoreSettings.Current;
        var saved = (s.MotionLevel, s.GentleVisuals);
        var clock = new StepClock();
        var w = new Window();
        w.SetValue(StepClock.Property, clock.Instance);
        try
        {
            s.MotionLevel = ConditioningControlPanel.Models.MotionLevel.Reduced;
            s.GentleVisuals = false;
            DareLook.Shell(w, 400, "dares-probe");
            w.Show();
            var card = (Border)w.Content!;
            double Y() => card.RenderTransform?.Value.M32 ?? 0;
            clock.Step(0);
            clock.Step(220 * 0.722);
            Assert.Equal(6 * (1 - BackOut(0.35 * 0.5, 0.722)), Y(), 2);
            Assert.Equal(0.722, card.Opacity, 2);
        }
        finally { (s.MotionLevel, s.GentleVisuals) = saved; w.Close(); }
    });

    // WPF DareLook.cs:530-538,560: the scallops are holes clipped out of the paper, so the desk shows through
    // them and nothing pokes above the slip. The desk here is green so a drawn #1A1030 disc cannot pass for it.
    [Fact]
    public void SlipScallopsAreHolesShowingTheDesk() => CCP.Avalonia.Testing.AvaloniaTestDispatcher.Run(() =>
    {
        PanicSurfacesTests.EnsureApp();
        var desk = Color.FromRgb(0x00, 0xC0, 0x00);
        var slip = DareLook.Slip(new TextBlock { Text = "HEAD" }, new TextBlock { Text = "body" }, out var paper);
        var host = new Border { Width = 300, Height = 200, Background = new SolidColorBrush(desk), Padding = new Thickness(20), Child = slip };
        var w = new Window { Width = 300, Height = 200, Content = host };
        try
        {
            w.Show();
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            using var bmp = new global::Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(300, 200));
            bmp.Render(host);
            var px = new byte[300 * 200 * 4];
            var buffer = System.Runtime.InteropServices.Marshal.AllocHGlobal(px.Length);
            try
            {
                bmp.CopyBgraPixels(new PixelRect(0, 0, 300, 200), buffer, px.Length, 300 * 4);
                System.Runtime.InteropServices.Marshal.Copy(buffer, px, 0, px.Length);
            }
            finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(buffer); }
            Color At(double x, double y)
            {
                var q = paper.TranslatePoint(new Point(x, y), host)!.Value;
                var i = ((int)q.Y * 300 + (int)q.X) * 4;
                return Color.FromRgb(px[i + 2], px[i + 1], px[i]);
            }
            static bool Near(Color a, Color b) => Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B) < 24;
            foreach (var x in new[] { 9.0, 27.0, 45.0 })
            {
                Assert.True(Near(desk, At(x, -3.5)), $"desk above the slip at x={x}, was {At(x, -3.5)}");
                Assert.True(Near(desk, At(x, 1.5)), $"desk through the scallop at x={x}, was {At(x, 1.5)}");
            }
            Assert.True(Near(DareLook.SlipPaper, At(18, 6)), $"paper between scallops, was {At(18, 6)}");
        }
        finally { w.Close(); }
    });

    private static double BackOut(double a, double t) { var p = 1 - t; return 1 - (p * p * p - a * p * Math.Sin(Math.PI * p)); }

    private sealed class StepClock
    {
        private const System.Reflection.BindingFlags Any = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
        private static readonly Type Base = typeof(global::Avalonia.Animation.Animatable).Assembly.GetType("Avalonia.Animation.ClockBase", throwOnError: true)!;
        private static readonly System.Reflection.MethodInfo Pulse = Base.GetMethod("Pulse", Any | System.Reflection.BindingFlags.Instance)!;
        public static readonly AvaloniaProperty Property =
            (AvaloniaProperty)typeof(global::Avalonia.Animation.Animatable).GetField("ClockProperty", Any | System.Reflection.BindingFlags.Static)!.GetValue(null)!;
        public readonly object Instance = Activator.CreateInstance(Base, nonPublic: true)!;
        public void Step(double ms) => Pulse.Invoke(Instance, new object[] { TimeSpan.FromMilliseconds(ms) });
    }
}
