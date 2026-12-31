using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Preview bugs 19 and 20: where settled snow lands. WPF 7.4.7 is the reference: snow sits on the launcher's game
/// cards (not their Play buttons) and on enabled feature cards as on idle ones. The Skill Tree half (bug 19) is in
/// EnhancementsNoArtTests.</summary>
public sealed class SnowOwnHandTests
{
    private static List<Control> Edges(Control content, out Grid root, out Border layer)
    {
        layer = new Border { IsHitTestVisible = false };
        root = new Grid { Width = 900, Height = 600, Children = { content, layer } };
        var window = new Window { Width = 900, Height = 600, Content = root };
        window.Show();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        var found = new List<SnowEdges.Found>();
        SnowEdges.Find(root, layer, found);
        return found.Select(f => f.Element).ToList();
    }

    [Fact]
    public void A_launcher_card_keeps_its_snow_over_its_Play_button() => AvaloniaTestDispatcher.Run(() =>
    {
        // LauncherWindow.CreateTile in small: a hand-cursor rounded card, art on top, and a Play button whose template is
        // two rounded Borders (LauncherPlay: the hover Fill at rest opacity 0 and the outline Rim).
        var play = new Button
        {
            Height = 40, Margin = new Thickness(16, 8, 16, 12),
            Template = new FuncControlTemplate<Button>((_, _) => new Panel
            {
                Children =
                {
                    new Border { CornerRadius = new CornerRadius(10), Background = Brushes.HotPink, Opacity = 0 },
                    new Border { CornerRadius = new CornerRadius(10), BorderBrush = Brushes.White, BorderThickness = new Thickness(1.5) },
                },
            }),
        };
        var tile = new Border
        {
            Width = 236, Height = 260, CornerRadius = new CornerRadius(14), Background = Brushes.SlateBlue,
            Cursor = new Cursor(StandardCursorType.Hand), HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Left,
            VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Top,
            Child = new Grid
            {
                RowDefinitions = new RowDefinitions("*,Auto"),
                Children = { new Border { Background = Brushes.DarkSlateBlue }, Row1(play) },
            },
        };
        var edges = Edges(tile, out _, out _);
        Assert.Contains(tile, edges);
        Assert.DoesNotContain(play, edges);
        Assert.Single(edges);
    });

    private static Control Row1(Control c) { Grid.SetRow(c, 1); return c; }

    [Fact]
    public void An_enabled_feature_card_keeps_its_snow() => AvaloniaTestDispatcher.Run(() =>
    {
        var card = new FeatureCard
        {
            Width = 150, Height = 150, IsActive = true, DashboardDepth = true,
            HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Left, VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Top,
        };
        var edges = Edges(card, out var root, out var layer);
        var glow = card.FindControl<Border>("GlowLayer")!;
        glow.Opacity = 0.6;                             // the on glow mid-breath, as the dashboard shows it
        Dispatcher.UIThread.RunJobs();
        var found = new List<SnowEdges.Found>();
        SnowEdges.Find(root, layer, found);
        var only = Assert.Single(found);
        Assert.Same(card, only.Element);
        Assert.False(SnowEdges.IsCovered(root, card, only.Bounds));
        Assert.False(SnowEdges.HasOwnHand(glow));      // inherits the card's hand, has none of its own
        Assert.Contains(card, edges);
    });
}
