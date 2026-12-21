using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF 7.4.5 Features/DashCardTip.cs (FeatureCard.xaml.cs:352, SplitFeatureCard.xaml.cs:247): a dashboard tile
/// says on hover which click opens the settings and which switches it ("Invert clicks" swaps the line), and stays quiet
/// over its "?" buttons and the V2 corner, and on a tile with no on/off of its own.</summary>
public sealed class DashCardTipTests
{
    /// <summary>Raises the tile's tooltip opening as the tooltip service does; true when the tip may show.</summary>
    private static bool Opens(Control card)
    {
        var e = new CancelRoutedEventArgs(ToolTip.ToolTipOpeningEvent, card);
        card.RaiseEvent(e);
        return !e.Cancel;
    }

    private static void Hover(TopLevel host, Control target, double at = 0.5)
    {
        HeadlessInput.RenderLiveTree(host);
        var p = target.TranslatePoint(new Point(target.Bounds.Width * at, target.Bounds.Height * at), host)!.Value;
        host.MouseMove(p, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
    }

    private static void WithSettings(Action<SettingsService> body) => AvaloniaTestDispatcher.Run(() =>
    {
        ShellTestPlatform.Ensure();
        var language = LocalizationManager.Instance.CurrentLanguage;
        LocalizationManager.Instance.SetLanguage("en");
        var provider = CoreSettings.ServiceProvider;
        var service = new SettingsService();
        try
        {
            CoreSettings.ServiceProvider = () => service;
            body(service);
        }
        finally
        {
            LocalizationManager.Instance.SetLanguage(language);
            CoreSettings.ServiceProvider = provider;
            service.SealForReset();
        }
    });

    [Fact]
    public void A_single_tile_says_which_click_does_what() => WithSettings(service =>
    {
        var card = new FeatureCard { Title = "Flash", HelpSectionId = "FlashImages", Super = "FlickerDeck", DashboardDepth = true, DimWhenInactive = true, Width = 220, Height = 220 };
        var window = new Window { Width = 400, Height = 300, Content = card };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(900, ToolTip.GetShowDelay(card));
            Assert.Equal(PlacementMode.Pointer, ToolTip.GetPlacement(card));

            Hover(window, card.FindControl<TextBlock>("TxtTitle")!);
            Assert.True(Opens(card));
            Assert.Equal(Loc.Get("dash_card_tip"), ToolTip.GetTip(card));

            service.Current.DashboardInvertClicks = true;   // read when it opens
            Assert.True(Opens(card));
            Assert.Equal(Loc.Get("dash_card_tip_inverted"), ToolTip.GetTip(card));
            service.Current.DashboardInvertClicks = false;

            // Quiet over the "?" (its own card) and the V2 corner (its own tip).
            Hover(window, card.FindControl<Button>("BtnHelp")!);
            Assert.False(Opens(card));
            Hover(window, card.SuperCornerControl!, at: 0.25);   // inside the cut triangle, not on its edge
            Assert.True(card.SuperCornerControl!.IsPointerOver);
            Assert.False(Opens(card));

            Hover(window, card.FindControl<TextBlock>("TxtTitle")!);
            Assert.True(Opens(card));
            card.IsLocked = true;   // a locked tile switches nothing
            Assert.False(Opens(card));
            card.IsLocked = false;
            card.DimWhenInactive = false;   // a tile with no on/off of its own
            Assert.False(Opens(card));
            card.DimWhenInactive = true;
            card.DashboardDepth = false;    // off the dashboard
            Assert.False(Opens(card));
        }
        finally { window.Close(); }
    });

    // Hover expands one half across the other button. Approach each help button from its own title.
    [Theory]
    [InlineData("A")]
    [InlineData("B")]
    public void A_split_tile_is_quiet_over_its_help_button(string side) => WithSettings(service =>
    {
        var card = new SplitFeatureCard
        {
            DashboardDepth = true, Width = 220, Height = 220, TitleA = "Flash", TitleB = "Mind Wipe",
            HelpSectionIdA = "FlashImages", HelpSectionIdB = "MindWipe"
        };
        var window = new Window { Width = 400, Height = 300, Content = card };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            Hover(window, card.FindControl<TextBlock>("TxtTitle" + side)!);
            Assert.True(Opens(card));
            Assert.Equal(Loc.Get("dash_card_tip"), ToolTip.GetTip(card));
            service.Current.DashboardInvertClicks = true;
            Assert.True(Opens(card));
            Assert.Equal(Loc.Get("dash_card_tip_inverted"), ToolTip.GetTip(card));

            var help = card.FindControl<Button>("BtnHelp" + side)!;
            Assert.True(help.IsEffectivelyVisible);
            Hover(window, help);
            Assert.True(help.IsPointerOver);
            Assert.False(Opens(card));
            card.DashboardDepth = false;
            Hover(window, card.FindControl<TextBlock>("TxtTitle" + side)!);
            Assert.False(Opens(card));
        }
        finally { window.Close(); }
    });

    [Fact]
    public void A_tip_someone_else_set_is_left_alone() => WithSettings(_ =>
    {
        var card = new FeatureCard { Title = "Teased", DashboardDepth = true, DimWhenInactive = true, Width = 220, Height = 220 };
        ToolTip.SetTip(card, "Something is coming");
        Assert.True(Opens(card));
        Assert.Equal("Something is coming", ToolTip.GetTip(card));
    });

    /// <summary>Proof stills (item 5): a tile on a dashboard-like row with its hover tip open, normal and inverted,
    /// into C:/Projects/ccp-p9-proof/j1/.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Proof_still_of_the_tip(bool inverted) => WithSettings(service =>
    {
        service.Current.DashboardInvertClicks = inverted;
        var card = new FeatureCard { Title = "Flash Images", HelpSectionId = "FlashImages", Super = "FlickerDeck", DashboardDepth = true, DimWhenInactive = true, Width = 200, Height = 200, Margin = new Thickness(40) };
        var window = new Window { Width = 520, Height = 360, Content = card, Background = new SolidColorBrush(Color.Parse("#1A1A32")) };
        try
        {
            window.Show();
            Hover(window, card.FindControl<TextBlock>("TxtTitle")!);
            ToolTip.SetIsOpen(card, true);
            Dispatcher.UIThread.RunJobs();
            Assert.True(ToolTip.GetIsOpen(card));
            Assert.Equal(Loc.Get(inverted ? "dash_card_tip_inverted" : "dash_card_tip"), ToolTip.GetTip(card));
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(16);
            Dispatcher.UIThread.RunJobs();
            if (!System.IO.Directory.Exists("C:/Projects")) return;
            // The tip lives in its own popup root: draw the tile window, then the tip where its popup sits.
            var tipRoot = TopLevel.GetTopLevel(ToolTipOf(card));
            var size = new PixelSize((int)window.Bounds.Width, (int)window.Bounds.Height);
            using var still = new RenderTargetBitmap(size, new Vector(96, 96));
            using (var dc = still.CreateDrawingContext())
            {
                using var back = new RenderTargetBitmap(size, new Vector(96, 96));
                back.Render(window);
                dc.DrawImage(back, new Rect(0, 0, size.Width, size.Height));
                if (tipRoot is not null && !ReferenceEquals(tipRoot, window) && tipRoot.Bounds.Width > 0)
                {
                    var tipSize = new PixelSize((int)Math.Ceiling(tipRoot.Bounds.Width), (int)Math.Ceiling(tipRoot.Bounds.Height));
                    using var tip = new RenderTargetBitmap(tipSize, new Vector(96, 96));
                    tip.Render(tipRoot);
                    var at = window.PointToClient(tipRoot.PointToScreen(new Point(0, 0)));
                    dc.DrawImage(tip, new Rect(at.X, at.Y, tipSize.Width, tipSize.Height));
                }
            }
            System.IO.Directory.CreateDirectory("C:/Projects/ccp-p9-proof/j1");
            still.Save($"C:/Projects/ccp-p9-proof/j1/DashTile-tip-{(inverted ? "inverted" : "normal")}.png");
        }
        finally
        {
            ToolTip.SetIsOpen(card, false);
            window.Close();
        }
    });

    private static Control ToolTipOf(Control card)
    {
        var field = typeof(ToolTip).GetField("ToolTipProperty", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        return (Control)card.GetValue((AvaloniaProperty)field.GetValue(null)!)!;
    }
}
