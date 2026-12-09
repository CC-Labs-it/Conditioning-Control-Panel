using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Controls.Super;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Super;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>The gold box's V2 switch as WPF 7.4.5 draws it (Controls/SuperBox.cs, Services/Super/SuperDoor.cs):
/// the switch reads what runs (a blocked Deck reads off), the star changes shape, and the labelled row.</summary>
public sealed class SuperV2SwitchTests
{
    private static void WithBox(SuperEffect effect, bool premium, Action<SuperBox, AppSettings, Func<int>> body) => AvaloniaTestDispatcher.Run(() =>
    {
        ShellTestPlatform.Ensure();
        var language = LocalizationManager.Instance.CurrentLanguage;
        LocalizationManager.Instance.SetLanguage("en");
        var provider = CoreSettings.ServiceProvider;
        var hasPremium = CoreEntitlement.HasPremiumProvider;
        var denied = CoreEntitlement.ShowDeniedHandler;
        var trying = SuperAccess.TryingProvider;
        var all = Environment.GetEnvironmentVariable("CCP_SUPER_ALL");
        var hostedBefore = SuperBox.HostedOnThisHead.ToArray();
        var service = new SettingsService();
        int refusals = 0;
        Window? window = null;
        try
        {
            Environment.SetEnvironmentVariable("CCP_SUPER_ALL", null);
            CoreSettings.ServiceProvider = () => service;
            CoreEntitlement.HasPremiumProvider = () => premium;
            CoreEntitlement.ShowDeniedHandler = _ => refusals++;
            SuperAccess.TryingProvider = () => null;
            SuperBox.HostedOnThisHead.Add(effect);
            typeof(AppSettings).GetProperty(SuperBase.SettingFor(effect))!.SetValue(service.Current, true);
            var box = new SuperBox { Kind = effect };
            window = new Window { Content = box, Width = 600, Height = 300 };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            body(box, service.Current, () => refusals);
        }
        finally
        {
            window?.Close();
            LocalizationManager.Instance.SetLanguage(language);
            SuperBox.HostedOnThisHead.Clear();
            SuperBox.HostedOnThisHead.UnionWith(hostedBefore);
            SuperAccess.TryingProvider = trying;
            CoreEntitlement.HasPremiumProvider = hasPremium;
            CoreEntitlement.ShowDeniedHandler = denied;
            CoreSettings.ServiceProvider = provider;
            Environment.SetEnvironmentVariable("CCP_SUPER_ALL", all);
            service.SealForReset();
        }
    });

    private static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    // ---- item 3: the Deck with Click off ----

    [Fact]
    public void A_blocked_deck_reads_off_and_a_press_switches_it_on_with_click_back() => WithBox(SuperEffect.FlickerDeck, premium: true, (box, s, refusals) =>
    {
        SuperAccess.Set(SuperEffect.FlickerDeck, true);
        s.FlashClickable = false;
        box.Refresh();
        Assert.True(SuperAccess.IsSwitchedOn(SuperEffect.FlickerDeck));
        Assert.False(box.StarLit);   // WPF :457 IsShownOn: the Deck cannot run, so the star reads off

        Click(box.Star);
        Dispatcher.UIThread.RunJobs();
        Assert.True(s.FlashClickable);   // switching the V2 on clears its blocker
        Assert.True(SuperAccess.IsSwitchedOn(SuperEffect.FlickerDeck));
        Assert.True(box.StarLit);
        Assert.Equal(0, refusals());
    });

    [Fact]
    public void The_door_flips_what_the_switch_shows() => WithBox(SuperEffect.FlickerDeck, premium: true, (_, s, _) =>
    {
        SuperAccess.Set(SuperEffect.FlickerDeck, true);
        s.FlashClickable = false;
        Assert.True(SuperDoor.Press(SuperEffect.FlickerDeck));   // the dashboard corner's press (WPF SuperDoor.cs:54)
        Assert.True(s.FlashClickable);
        Assert.True(SuperAccess.IsShownOn(SuperEffect.FlickerDeck));

        Assert.True(SuperDoor.Press(SuperEffect.FlickerDeck));
        Assert.False(SuperAccess.IsSwitchedOn(SuperEffect.FlickerDeck));
    });

    // ---- item 1: the labelled switch row ----

    [Fact]
    public void The_switch_row_says_what_runs_and_flips_the_v2() => WithBox(SuperEffect.Creep, premium: true, (box, _, refusals) =>
    {
        SuperAccess.Set(SuperEffect.Creep, true);
        box.Refresh();
        Assert.True(box.V2Toggle.IsChecked);
        Assert.Equal(Loc.Get("super_v2_toggle_on"), box.V2ToggleLine);
        Assert.Equal(1.0, box.V2ToggleLabelOpacity);
        Assert.Equal("Use new version (V2)", global::Avalonia.Automation.AutomationProperties.GetName(box.V2Toggle));

        box.V2Toggle.IsChecked = false;   // what a click does to a ToggleButton first
        box.V2Toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.False(SuperAccess.IsSwitchedOn(SuperEffect.Creep));
        Assert.False(box.V2Toggle.IsChecked);
        Assert.False(box.StarLit);
        Assert.Equal(Loc.Get("super_v2_toggle_off"), box.V2ToggleLine);
        Assert.Equal(0, refusals());

        // The star flips the toggle with it: one state.
        Click(box.Star);
        Dispatcher.UIThread.RunJobs();
        Assert.True(box.V2Toggle.IsChecked);
    });

    [Fact]
    public void A_free_account_sees_the_row_dimmed_and_gets_the_refusal() => WithBox(SuperEffect.Creep, premium: false, (box, _, refusals) =>
    {
        Assert.False(box.V2Toggle.IsChecked);
        Assert.Equal(0.5, box.V2ToggleLabelOpacity);
        Assert.Equal(Loc.Get("super_v2_toggle_off"), box.V2ToggleLine);

        box.V2Toggle.IsChecked = true;
        box.V2Toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, refusals());
        Assert.False(box.V2Toggle.IsChecked);   // springs back
        Assert.False(SuperAccess.IsOn(SuperEffect.Creep));
    });

    /// <summary>Proof stills for the box (items 1 and 2): free and Prime, on and off, 1100 px wide, into
    /// C:/Projects/ccp-p9-proof/j1/ when C:/Projects exists.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public void Proof_still_of_the_box(bool premium, bool on) => WithBox(SuperEffect.Creep, premium, (box, _, _) =>
    {
        SuperAccess.Set(SuperEffect.Creep, on);
        box.Refresh();
        Assert.Equal(premium && on, box.StarLit);
        Assert.Equal(premium && on, box.V2Toggle.IsChecked);
        if (!System.IO.Directory.Exists("C:/Projects")) return;
        var window = (Window)TopLevel.GetTopLevel(box)!;
        window.Content = null;
        window.Content = new Border { Background = new global::Avalonia.Media.SolidColorBrush(global::Avalonia.Media.Color.Parse("#1A1A32")), Padding = new global::Avalonia.Thickness(24), Child = box };
        window.Width = 1100;
        Dispatcher.UIThread.RunJobs();
        window.Height = box.Bounds.Height + 60;
        Dispatcher.UIThread.RunJobs();
        ProofStill.Save(window, $"j1/SuperBox-{(premium ? "prime" : "free")}-{(on ? "on" : "off")}.png");
    });

    // ---- item 2: the star's shape and tip ----

    [Fact]
    public void The_star_is_filled_when_on_and_an_outline_when_off_with_the_line_as_its_tip() => WithBox(SuperEffect.Creep, premium: true, (box, _, _) =>
    {
        SuperAccess.Set(SuperEffect.Creep, true);
        box.Refresh();
        Assert.Equal(FluentIcons.Common.IconVariant.Filled, box.StarVariant);
        Assert.Equal(Loc.Get("super_v2_toggle_on"), ToolTip.GetTip(box.Star));

        Click(box.Star);
        Dispatcher.UIThread.RunJobs();
        Assert.False(box.StarLit);
        Assert.Equal(FluentIcons.Common.IconVariant.Regular, box.StarVariant);
        Assert.Equal(Loc.Get("super_v2_toggle_off"), ToolTip.GetTip(box.Star));
    });

    [Fact]
    public void A_free_account_sees_the_outline_star() => WithBox(SuperEffect.Creep, premium: false, (box, _, refusals) =>
    {
        SuperAccess.Set(SuperEffect.Creep, true);
        box.Refresh();
        Assert.False(box.StarLit);
        Assert.Equal(FluentIcons.Common.IconVariant.Regular, box.StarVariant);
        Assert.Equal(Loc.Get("super_v2_toggle_off"), ToolTip.GetTip(box.Star));
        Click(box.Star);
        Assert.Equal(1, refusals());
    });
}
