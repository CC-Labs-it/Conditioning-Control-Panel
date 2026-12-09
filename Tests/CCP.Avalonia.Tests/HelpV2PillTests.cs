using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Controls.Super;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Super;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF 7.4.5 Controls/HelpPopover.cs:103, :143-146, :188-230: the "?" card of each of the eight base features
/// (dashboard tile and page) carries a gold "See V2" pill at the right of its title row that swaps the card to the
/// V2's help (SuperDoor.Help) and back ("Back to classic"); a free account sees "For supporters" under it.</summary>
public sealed class HelpV2PillTests
{
    private static readonly string[] BaseFeatures = { "FlashImages", "Video", "Subliminals", "BouncingText", "SpiralOverlay", "PinkFilter", "BrainDrain", "BubblePop" };

    private static IEnumerable<Control> All(Control root) => root.GetLogicalDescendants().OfType<Control>().Prepend(root);

    private static string[] Texts(Control root) => All(root).OfType<TextBlock>()
        .Select(b => b.Inlines is { Count: > 0 } i ? string.Concat(i.OfType<global::Avalonia.Controls.Documents.Run>().Select(r => r.Text)) : b.Text ?? "")
        .Where(t => t.Length > 0).ToArray();

    private static Border? Pill(Button button) =>
        HelpPopover.PopupContent(button) is { } root ? All(root).OfType<Border>().FirstOrDefault(b => b.Name == "HelpV2Pill") : null;

    private static void Click(TopLevel host, Control target)
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(16);   // lay a freshly swapped card out first
        Dispatcher.UIThread.RunJobs();
        var p = target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), host)!.Value;
        host.MouseMove(p, RawInputModifiers.None);
        host.MouseDown(p, MouseButton.Left, RawInputModifiers.None);
        host.MouseUp(p, MouseButton.Left, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
    }

    private static void WithCard(string sectionId, bool premium, Action<Window, Button> body) => AvaloniaTestDispatcher.Run(() =>
    {
        ShellTestPlatform.Ensure();
        var language = LocalizationManager.Instance.CurrentLanguage;
        LocalizationManager.Instance.SetLanguage("en");
        var provider = CoreSettings.ServiceProvider;
        var hasPremium = CoreEntitlement.HasPremiumProvider;
        var trying = SuperAccess.TryingProvider;
        var all = Environment.GetEnvironmentVariable("CCP_SUPER_ALL");
        var service = new SettingsService();
        var button = new Button { Content = "?", Width = 30, Height = 30, Margin = new Thickness(20, 60, 0, 0), VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Left };
        var window = new Window { Width = 900, Height = 760, Content = button, Background = new SolidColorBrush(Color.Parse("#1A1A32")) };
        try
        {
            Environment.SetEnvironmentVariable("CCP_SUPER_ALL", null);
            CoreSettings.ServiceProvider = () => service;
            CoreEntitlement.HasPremiumProvider = () => premium;
            SuperAccess.TryingProvider = () => null;
            HelpPopover.Attach(button, HelpContentService.GetContent(sectionId));
            window.Show();
            Dispatcher.UIThread.RunJobs();
            Click(window, button);   // pin it open
            Assert.True(HelpPopover.IsOpen(button));
            body(window, button);
        }
        finally
        {
            HelpPopover.Clear(button);
            window.Close();
            LocalizationManager.Instance.SetLanguage(language);
            SuperAccess.TryingProvider = trying;
            CoreEntitlement.HasPremiumProvider = hasPremium;
            CoreSettings.ServiceProvider = provider;
            Environment.SetEnvironmentVariable("CCP_SUPER_ALL", all);
            service.SealForReset();
        }
    });

    [Fact]
    public void Every_base_feature_card_has_the_pill_and_others_do_not()
    {
        foreach (var id in BaseFeatures)
            WithCard(id, premium: true, (_, button) => Assert.NotNull(Pill(button)));
        foreach (var id in new[] { "Scheduler", "SuperFlickerDeck" })
            WithCard(id, premium: true, (_, button) => Assert.Null(Pill(button)));
    }

    [Fact]
    public void The_pill_swaps_to_the_v2_card_and_back_and_keeps_it_pinned() => WithCard("FlashImages", premium: true, (window, button) =>
    {
        var classic = HelpContentService.GetContent("FlashImages");
        var v2 = SuperDoor.Help(SuperEffect.FlickerDeck);
        var texts = Texts(HelpPopover.PopupContent(button)!);
        Assert.Contains(classic.Title, texts);
        Assert.Contains(Loc.Get("help_see_v2"), texts);
        Assert.DoesNotContain(Loc.Get("super_for_supporters"), texts);   // a supporter needs no line
        ProofStill.Save(window, "j1/HelpCard-prime-classic.png");

        Click(window, Pill(button)!);
        Assert.True(HelpPopover.ShowsV2(button));
        Assert.True(HelpPopover.IsOpen(button));
        Assert.True(HelpPopover.IsPinned(button));
        texts = Texts(HelpPopover.PopupContent(button)!);
        Assert.Contains(v2.Title, texts);
        Assert.Contains(v2.WhatItDoes!.Replace("**", ""), texts);
        Assert.Contains(Loc.Get("help_see_classic"), texts);
        Assert.DoesNotContain(classic.Title, texts);
        ProofStill.Save(window, "j1/HelpCard-prime-v2.png");

        Click(window, Pill(button)!);
        Assert.False(HelpPopover.ShowsV2(button));
        Assert.True(HelpPopover.IsOpen(button));
        Assert.Contains(classic.Title, Texts(HelpPopover.PopupContent(button)!));
    });

    [Fact]
    public void A_free_account_sees_the_supporters_line_under_the_pill() => WithCard("PinkFilter", premium: false, (window, button) =>
    {
        var texts = Texts(HelpPopover.PopupContent(button)!);
        Assert.Contains(Loc.Get("help_see_v2"), texts);
        Assert.Contains(Loc.Get("super_for_supporters"), texts);
        ProofStill.Save(window, "j1/HelpCard-free-classic.png");

        Click(window, Pill(button)!);
        texts = Texts(HelpPopover.PopupContent(button)!);
        Assert.Contains(Loc.Get("help_see_classic"), texts);
        Assert.DoesNotContain(Loc.Get("super_for_supporters"), texts);   // WPF :204: only on the classic side
        ProofStill.Save(window, "j1/HelpCard-free-v2.png");
    });

    [Fact]
    public void The_dashboard_tile_card_carries_the_pill() => AvaloniaTestDispatcher.Run(() =>
    {
        ShellTestPlatform.Ensure();
        var card = new FeatureCard { Title = "Flash", HelpSectionId = "FlashImages", Width = 220, Height = 220 };
        var window = new Window { Width = 900, Height = 600, Content = card };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var help = card.FindControl<Button>("BtnHelp")!;
            Assert.True(HelpPopover.IsAttached(help));
            Click(window, help);
            Assert.True(HelpPopover.IsOpen(help));
            Assert.NotNull(Pill(help));
        }
        finally
        {
            HelpPopover.CloseActive();
            window.Close();
        }
    });
}
