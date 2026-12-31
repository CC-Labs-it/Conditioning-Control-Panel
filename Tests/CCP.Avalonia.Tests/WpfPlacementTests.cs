using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Headless;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Controls;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Lane zdesk2: every popup, context menu, flyout and tooltip that ports a WPF Placement Bottom / Top / Left /
/// Right hangs from the same corner as WPF (dotnet/wpf Popup.GetPointCombination) instead of Avalonia's centred modes,
/// with WPF's screen-edge rule (slide both ways, flip on the main axis, never shrink).</summary>
public sealed class WpfPlacementTests
{
    private static readonly IBrush Ink = new ImmutableSolidColorBrush(Color.FromRgb(20, 18, 28));

    private static void Setup()
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
    }

    [Theory]
    [InlineData(WpfPlacementMode.Bottom, PlacementMode.BottomEdgeAlignedLeft, PopupPositionerConstraintAdjustment.FlipY)]
    [InlineData(WpfPlacementMode.Top, PlacementMode.TopEdgeAlignedLeft, PopupPositionerConstraintAdjustment.FlipY)]
    [InlineData(WpfPlacementMode.Right, PlacementMode.RightEdgeAlignedTop, PopupPositionerConstraintAdjustment.FlipX)]
    [InlineData(WpfPlacementMode.Left, PlacementMode.LeftEdgeAlignedTop, PopupPositionerConstraintAdjustment.FlipX)]
    public void Each_WPF_mode_maps_to_the_same_corner_and_edge_rule(WpfPlacementMode wpf, PlacementMode avalonia, PopupPositionerConstraintAdjustment flip)
    {
        Assert.Equal(avalonia, WpfPlacement.ModeFor(wpf));
        Assert.Equal(PopupPositionerConstraintAdjustment.SlideX | PopupPositionerConstraintAdjustment.SlideY | flip, WpfPlacement.Adjust(wpf));
    }

    /// <summary>WPF: Bottom = popup top-left on the target's bottom-left; Top = popup bottom-left on the target's
    /// top-left; Right = popup top-left on the target's top-right; Left = popup top-right on the target's top-left; the
    /// offsets then move it right and down.</summary>
    [Theory]
    [InlineData(WpfPlacementMode.Bottom)]
    [InlineData(WpfPlacementMode.Top)]
    [InlineData(WpfPlacementMode.Right)]
    [InlineData(WpfPlacementMode.Left)]
    public void The_popup_lands_on_WPFs_corner_plus_the_offsets(WpfPlacementMode mode) => AvaloniaTestDispatcher.Run(() =>
    {
        Setup();
        var target = new Border { Width = 80, Height = 30, Background = Brushes.Gray, Margin = new Thickness(400, 300, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        var card = new Border { Width = 200, Height = 100, Background = Brushes.HotPink };
        var popup = WpfPlacement.Apply(new Popup { Child = card, PlacementTarget = target, HorizontalOffset = 5, VerticalOffset = 7 }, mode);
        var host = new Window { Width = 1000, Height = 800, Position = new PixelPoint(100, 100), Background = Ink,
            Content = new Panel { Children = { target, popup } } };
        try
        {
            host.Show(); Dispatcher.UIThread.RunJobs();
            popup.IsOpen = true;
            for (int i = 0; i < 3; i++) { (TopLevel.GetTopLevel(card) ?? host).UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
            var t = target.PointToScreen(default);
            var c = card.PointToScreen(default);
            var (x, y) = mode switch
            {
                WpfPlacementMode.Bottom => (t.X + 5, t.Y + 30 + 7),
                WpfPlacementMode.Top => (t.X + 5, t.Y - 100 + 7),
                WpfPlacementMode.Right => (t.X + 80 + 5, t.Y + 7),
                _ => (t.X - 200 + 5, t.Y + 7),
            };
            Assert.Equal(x, c.X);
            Assert.Equal(y, c.Y);
        }
        finally { popup.IsOpen = false; host.Close(); }
    });

    /// <summary>A real surface: the Sparkle wallet's help card (WPF SparkleWallet.xaml:98, Placement Bottom,
    /// VerticalOffset 7) hangs from the wallet's bottom-left corner, where Avalonia's Bottom centred the 360 DIP card
    /// under the pill. Stills before and after under C:/Projects/ccp-p9-proof/zdesk2/.</summary>
    [Fact]
    public void The_wallet_help_card_hangs_from_the_pills_left_edge() => AvaloniaTestDispatcher.Run(() =>
    {
        Setup();
        var wallet = new global::ConditioningControlPanel.Avalonia.Views.Controls.SparkleWallet
            { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(420, 40, 0, 0) };
        var w = new Window { Width = 1000, Height = 820, Position = new PixelPoint(100, 100), Background = Ink, Content = wallet };
        try
        {
            w.Show(); Dispatcher.UIThread.RunJobs();
            var button = wallet.FindControl<Button>("WalletButton")!;
            var popup = wallet.FindControl<Popup>("HelpPopup")!;
            Assert.Equal(PlacementMode.BottomEdgeAlignedLeft, popup.Placement);
            Assert.Equal(WpfPlacement.Adjust(WpfPlacementMode.Bottom), popup.PlacementConstraintAdjustment);
            wallet.FindControl<Button>("HelpButton")!.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            var card = (Control)popup.Child!;
            for (int i = 0; i < 3; i++) { (TopLevel.GetTopLevel(card) ?? w).UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
            Assert.True(popup.IsOpen);
            var b = button.PointToScreen(default);
            var c = card.PointToScreen(default);
            var info = $"button {b} {button.Bounds} card {c} {card.Bounds} wallet {wallet.PointToScreen(default)} {wallet.Bounds} win {w.PointToScreen(default)} popupTop {TopLevel.GetTopLevel(card)?.GetType().Name} {TopLevel.GetTopLevel(card)?.Bounds}";
            Assert.True(b.X == c.X, info);                                             // left edges level, as WPF
            Assert.True(button.PointToScreen(new Point(0, button.Bounds.Height)).Y + 7 == c.Y, info);
            Still(w, TopLevel.GetTopLevel(card), "C:/Projects/ccp-p9-proof/zdesk2/01-wallet-help-wpf-bottom-after.png");
            popup.IsOpen = false; Dispatcher.UIThread.RunJobs();
            popup.Placement = PlacementMode.Bottom;   // the old centred placement, for the before still only
            popup.IsOpen = true;
            for (int i = 0; i < 3; i++) { (TopLevel.GetTopLevel(card) ?? w).UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
            Assert.NotEqual(b.X, card.PointToScreen(default).X);
            Still(w, TopLevel.GetTopLevel(card), "C:/Projects/ccp-p9-proof/zdesk2/01-wallet-help-centred-before.png");
        }
        finally { w.Close(); }
    });

    /// <summary>The four modes side by side around one target each, a still for the eye.</summary>
    [Fact]
    public void The_four_corners_still() => AvaloniaTestDispatcher.Run(() =>
    {
        Setup();
        var canvas = new Canvas { Width = 1100, Height = 700 };
        var popups = new System.Collections.Generic.List<Popup>();
        var modes = new[] { WpfPlacementMode.Bottom, WpfPlacementMode.Top, WpfPlacementMode.Right, WpfPlacementMode.Left };
        var spots = new[] { new Point(80, 80), new Point(80, 560), new Point(560, 120), new Point(900, 420) };
        for (int i = 0; i < 4; i++)
        {
            var target = new Border { Width = 110, Height = 34, Background = Brushes.SlateBlue,
                Child = new TextBlock { Text = modes[i].ToString(), Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
            Canvas.SetLeft(target, spots[i].X); Canvas.SetTop(target, spots[i].Y);
            var p = WpfPlacement.Apply(new Popup { PlacementTarget = target, Child = new Border { Width = 220, Height = 90, Background = Brushes.HotPink, Opacity = 0.9,
                Child = new TextBlock { Text = "WPF " + modes[i], Margin = new Thickness(8) } } }, modes[i]);
            canvas.Children.Add(target); canvas.Children.Add(p); popups.Add(p);
        }
        var w = new Window { Width = 1100, Height = 700, Position = new PixelPoint(50, 50), Background = Ink, Content = canvas };
        try
        {
            w.Show(); Dispatcher.UIThread.RunJobs();
            foreach (var p in popups) p.IsOpen = true;
            for (int i = 0; i < 3; i++) { w.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
            Still(w, popups.Select(p => TopLevel.GetTopLevel((Visual)p.Child!)).ToArray(), "C:/Projects/ccp-p9-proof/zdesk2/02-four-wpf-corners.png");
        }
        finally { foreach (var p in popups) p.IsOpen = false; w.Close(); }
    });

    private static void Still(TopLevel main, TopLevel? popup, string path) => Still(main, new[] { popup }, path);

    private static void Still(TopLevel main, TopLevel?[] popups, string path)
    {
        if (!Directory.Exists("C:/Projects")) return;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var parts = new System.Collections.Generic.List<(SkiaSharp.SKBitmap Bmp, PixelPoint At)>();
        try
        {
            void Add(TopLevel t)
            {
                if (t.Bounds.Width < 1) return;
                using var rtb = new global::Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize((int)Math.Ceiling(t.Bounds.Width), (int)Math.Ceiling(t.Bounds.Height)), new Vector(96, 96));
                rtb.Render(t);
                using var ms = new MemoryStream();
                rtb.Save(ms);
                parts.Add((SkiaSharp.SKBitmap.Decode(ms.ToArray()), t.PointToScreen(default)));
            }
            Add(main);
            foreach (var p in popups.Distinct()) if (p != null && !ReferenceEquals(p, main)) Add(p);
            int x0 = parts.Min(p => p.At.X), y0 = parts.Min(p => p.At.Y);
            int x1 = parts.Max(p => p.At.X + p.Bmp.Width), y1 = parts.Max(p => p.At.Y + p.Bmp.Height);
            using var bg = new SkiaSharp.SKBitmap(x1 - x0, y1 - y0, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Premul);
            using (var canvas = new SkiaSharp.SKCanvas(bg))
            {
                canvas.Clear(new SkiaSharp.SKColor(20, 18, 28));
                foreach (var (bmp, at) in parts) canvas.DrawBitmap(bmp, at.X - x0, at.Y - y0);
            }
            using var png = bg.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(path, png.ToArray());
        }
        finally { foreach (var (bmp, _) in parts) bmp.Dispose(); }
    }

    /// <summary>WPF AvatarTubeWindow.xaml:383-384: the tube menu's submenus fly out Right with HorizontalOffset -2 and no
    /// vertical offset, where the app-wide rows use Inputs.xaml's +4 / -6.</summary>
    [Fact]
    public void The_tube_menus_submenus_use_the_tubes_own_offsets() => AvaloniaTestDispatcher.Run(() =>
    {
        Setup();
        var tube = new global::ConditioningControlPanel.Avalonia.Views.AvatarTube.AvatarTubeWindow(null);
        var menu = tube.FindControl<ContextMenu>("AvatarContextMenu")!;
        try
        {
            tube.Show();
            menu.Open(tube.FindControl<Border>("AvatarBorder") ?? (Control)tube);
            Dispatcher.UIThread.RunJobs();
            var item = tube.FindControl<MenuItem>("MenuItemPersonality")!;
            var sub = global::Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(item).OfType<Popup>().First(p => p.Name == "PART_Popup");
            Assert.Equal(PlacementMode.RightEdgeAlignedTop, sub.Placement);
            Assert.Equal(-2, sub.HorizontalOffset);
            Assert.Equal(0, sub.VerticalOffset);
        }
        finally { menu.Close(); tube.Close(); Dispatcher.UIThread.RunJobs(); }
    });

    [Fact]
    public void The_XAML_property_sets_popups_menus_and_flyouts()
    {
        Setup();
        var popup = new Popup();
        WpfPlacement.SetMode(popup, WpfPlacementMode.Left);
        Assert.Equal(PlacementMode.LeftEdgeAlignedTop, popup.Placement);
        Assert.Equal(WpfPlacement.Adjust(WpfPlacementMode.Left), popup.PlacementConstraintAdjustment);
        var menu = new ContextMenu();
        WpfPlacement.SetMode(menu, WpfPlacementMode.Top);
        Assert.Equal(PlacementMode.TopEdgeAlignedLeft, menu.Placement);
        Assert.Equal(WpfPlacement.Adjust(WpfPlacementMode.Top), menu.PlacementConstraintAdjustment);
        var flyout = new MenuFlyout();
        WpfPlacement.SetMode(flyout, WpfPlacementMode.Bottom);
        Assert.Equal(PlacementMode.BottomEdgeAlignedLeft, flyout.Placement);
        Assert.Equal(WpfPlacement.Adjust(WpfPlacementMode.Bottom), flyout.PlacementConstraintAdjustment);
    }

    private static string Head()
    {
        var dir = AppContext.BaseDirectory;
        while (dir != null && !Directory.Exists(Path.Combine(dir, "CCP.Avalonia"))) dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);
        return Path.Combine(dir!, "CCP.Avalonia");
    }

    /// <summary>The surfaces this lane moved, each with the WPF placement its original names (WPF file:line).</summary>
    [Theory]
    [InlineData("Controls/ChasterRailChip.cs", "WpfPlacementMode.Right")]                         // ChasterRailChip.cs:311
    [InlineData("Views/Controls/Dares/DareLook.cs", "WpfPlacementMode.Bottom")]                   // DareLook.cs:1000 (pinned help)
    [InlineData("Views/Controls/FriendsDrawer.cs", "WpfPlacementMode.Bottom")]                    // FriendsDrawer.cs:816
    [InlineData("Views/Controls/FriendsDrawer.Pickers.cs", "WpfPlacementMode.Bottom")]            // FriendsDrawer.cs:739
    [InlineData("Views/Controls/FriendsRailChip.cs", "WpfPlacementMode.Top")]                     // FriendsRailChip.cs:167
    [InlineData("Views/Controls/Leash/LeashHelpSlip.cs", "WpfPlacementMode.Bottom")]              // LeashHelpSlip.cs:633
    [InlineData("Views/Controls/Leash/LeashHolderCard.cs", "WpfPlacementMode.Bottom")]            // LeashHolderCard.cs:277
    [InlineData("Views/Controls/Leash/LeashHolderCard.cs", "WpfPlacementMode.Right")]             // LeashHelpSlip.cs:570 (Let go tip)
    [InlineData("Views/Controls/SectionTabStrip.Help.cs", "ApplyToolTip(button, WpfPlacementMode.Bottom)")]   // SectionTabStrip.Help.cs:55
    [InlineData("Views/Controls/SectionTabStrip.Help.cs", "ModeFor(WpfPlacementMode.Bottom), VerticalOffset = 8")] // :170
    [InlineData("Views/Controls/SparkleWallet.axaml", "x:Name=\"InvitePopup\" PlacementTarget=\"{Binding #WalletButton}\" fx:WpfPlacement.Mode=\"Bottom\"")]
    [InlineData("Views/Controls/SparkleWallet.axaml", "x:Name=\"HelpPopup\" PlacementTarget=\"{Binding #WalletButton}\" fx:WpfPlacement.Mode=\"Bottom\"")]
    [InlineData("Views/Controls/AppSettings/PerformanceSettingsSection.axaml.cs", "WpfPlacementMode.Bottom")]  // :208
    [InlineData("Views/Windows/LauncherWindow.axaml.cs", "WpfPlacementMode.Bottom")]              // LauncherWindow.xaml.cs:345
    [InlineData("Views/Windows/LauncherWindow.axaml", "x:Name=\"TierBadgePopup\" PlacementTarget=\"TierBadge\" fx:WpfPlacement.Mode=\"Bottom\"")]
    [InlineData("Views/Windows/LauncherWindow.axaml", "x:Name=\"LobbyDrop\" PlacementTarget=\"LobbyChip\" fx:WpfPlacement.Mode=\"Top\"")]
    [InlineData("Views/Windows/MainShellWindow.Inbox.cs", "WpfPlacementMode.Bottom")]             // MainWindow.Inbox.cs:94
    [InlineData("Views/Windows/MainShellWindow.NotificationHistory.cs", "WpfPlacementMode.Bottom")]
    [InlineData("Views/Windows/MainShellWindow.OnlineMeter.cs", "WpfPlacementMode.Bottom")]       // MainWindow.OnlineMeter.cs:232
    [InlineData("Views/Windows/MainShellWindow.QuestStamps.cs", "WpfPlacementMode.Bottom")]       // MainWindow.QuestStamps.cs:809
    [InlineData("Views/Windows/MainShellWindow.StartStop.cs", "WpfPlacementMode.Bottom")]         // MainWindow.StartStop.cs:154
    [InlineData("Views/Windows/MainShellWindow.axaml", "fx:WpfPlacement.Mode=\"Left\" IsLightDismissEnabled=\"False\" IsHitTestVisible=\"False\"")] // ProfileTierBadgePopup, MainWindow.xaml:1643
    [InlineData("Views/Dialogs/ModManagerDialog.axaml.cs", "WpfPlacementMode.Top")]               // ModManagerDialog.xaml.cs:735
    [InlineData("Views/Dialogs/CompanionPhraseEditorDialog.axaml", "x:Name=\"CmbWhen\" Theme=\"{StaticResource RowComboBoxStyle}\"")]   // the shared combo, whose popup hangs below it
    [InlineData("Views/Deeper/DeeperEditorWindow.axaml", "fx:WpfPlacement.Mode=\"Top\" IsLightDismissEnabled=\"True\"")]  // ValidationDetailsPopup, :1800
    [InlineData("Views/Deeper/DeeperEditorWindow.axaml", "x:Name=\"EditorHelpPopup\" fx:WpfPlacement.Mode=\"Bottom\"")]   // :1778
    [InlineData("Views/Deeper/DeeperEditorWindow.axaml", "FlyoutPresenterClasses=\"heroEffect\"")]   // HeroAddEffectMenu, Unified.cs:223
    [InlineData("Views/Deeper/EnhancementPlayerWindow.axaml", "fx:WpfPlacement.Mode=\"Bottom\" IsLightDismissEnabled=\"True\"")] // :305
    [InlineData("Views/Tabs/ChasterTabView.axaml", "fx:WpfPlacement.Mode=\"Bottom\" VerticalOffset=\"8\"")]   // LadderPopup :1145
    [InlineData("Views/Tabs/ChasterTabView.axaml", "x:Name=\"Trailer\" fx:WpfPlacement.Mode=\"Bottom\" VerticalOffset=\"6\"")] // :1096
    [InlineData("Views/Tabs/RemoteControlTabView.axaml", "x:Name=\"EmoteEditPopup\" fx:WpfPlacement.Mode=\"Bottom\"")]    // :516
    [InlineData("Views/Tabs/SettingsTabView.axaml", "fx:WpfPlacement.Mode=\"Left\" HorizontalOffset=\"-6\"")]                // :483
    public void A_ported_surface_carries_its_WPF_placement(string file, string needle)
    {
        var text = File.ReadAllText(Path.Combine(Head(), file));
        Assert.Contains(needle, text);
    }

    /// <summary>The guard: no Avalonia popup, menu, flyout or tooltip is left on a centred Bottom / Top / Left / Right,
    /// which no WPF surface has (comments aside).</summary>
    [Fact]
    public void No_surface_is_left_on_a_centred_mode()
    {
        var head = Head();
        var hits = Directory.EnumerateFiles(head, "*.*", SearchOption.AllDirectories)
            .Where(f => (f.EndsWith(".cs") || f.EndsWith(".axaml")) && !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar)
                && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar))
            .SelectMany(f =>
            {
                var text = File.ReadAllText(f);
                if (f.EndsWith(".axaml")) text = Regex.Replace(text, "<!--.*?-->", "", RegexOptions.Singleline);
                return text.Split('\n').Select(l => f.EndsWith(".cs") ? Regex.Replace(l, "//.*$", "") : l)
                    .Where(l => Regex.IsMatch(l, @"(?<!Wpf)PlacementMode\.(Bottom|Top|Left|Right)\b|\bPlacement=""(Bottom|Top|Left|Right)""|ToolTip\.Placement=""(Bottom|Top|Left|Right)"""))
                    .Select(l => Path.GetFileName(f) + ": " + l.Trim());
            })
            .ToList();
        Assert.True(hits.Count == 0, string.Join("\n", hits));
    }
}
