using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Controls.Super;
using ConditioningControlPanel.Avalonia.Views.Controls.Studio;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF 7.4.5 marks the dose rows of three gold boxes <c>feat:SessionLock.Owned="True"</c>, so a running
/// session locks them with its tooltip: the Deck's Fewest / Most / Break reach (FlashFeatureControl.xaml:485-510),
/// Lights Down's Darkness / Dim speed / Return speed / Follow (VideoFeatureControl.xaml:435-471) and Undertow's
/// three sliders (BrainDrainFeatureControl.xaml). The V2 rows of Steam, Whirlpool, Afterglow and Scrawl follow. The session sweep finds the
/// marked controls under the page (SessionLock.FindOwnedControls), so these rows are what it locks.</summary>
public sealed class SuperRowsSessionLockTests
{
    /// <summary>The keys of the Super rows under <paramref name="page"/> whose input the session sweep would lock.</summary>
    private static HashSet<string> OwnedSuperKeys(UserControl page)
    {
        var superRows = page.GetLogicalDescendants().OfType<SuperOptionRows>().ToList();
        Assert.NotEmpty(superRows);
        var keys = new HashSet<string>();
        foreach (var owned in SessionLock.FindOwnedControls(page))
        {
            if (!superRows.Any(r => r.IsLogicalAncestorOf(owned))) continue;
            Assert.True(owned.Parent is Grid { Tag: string } || owned.Parent?.Parent is Grid { Tag: string }, "an owned Super input sits in its row");
            keys.Add((string)((owned.Parent as Grid)?.Tag ?? ((Grid)owned.Parent!.Parent!).Tag!));
        }
        return keys;
    }

    private static void OnPage(Func<UserControl> make, Action<UserControl> body) => AvaloniaTestDispatcher.Run(() =>
    {
        ShellTestPlatform.Ensure();
        var provider = CoreSettings.ServiceProvider;
        var service = new SettingsService();
        Window? window = null;
        try
        {
            CoreSettings.ServiceProvider = () => service;
            var page = make();
            window = new Window { Content = page, Width = 1100, Height = 1600 };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            body(page);
        }
        finally
        {
            window?.Close();
            CoreSettings.ServiceProvider = provider;
            service.SealForReset();
        }
    });

    [Fact]
    public void The_deck_dose_rows_are_session_owned() => OnPage(() => new FlashFeatureControl(), page =>
        Assert.Equal(new HashSet<string> { "super_deck_fewest", "super_deck_most", "super_deck_reach" }, OwnedSuperKeys(page)));

    [Fact]
    public void The_lights_down_rows_are_session_owned() => OnPage(() => new VideoFeatureControl(), page =>
        Assert.Equal(new HashSet<string> { "super_lights_darkness", "super_lights_dim_speed", "super_lights_return_speed", "super_lights_follow" }, OwnedSuperKeys(page)));

    [Fact]
    public void The_undertow_rows_are_session_owned() => OnPage(() => new BrainDrainFeatureControl(), page =>
        Assert.Equal(new HashSet<string> { "super_undertow_size", "super_undertow_shrink", "super_undertow_widen" }, OwnedSuperKeys(page)));

    // ccp-bugs #2025: a session could be turned down through the V2 pages of these four effects.
    [Fact]
    public void The_steam_rows_are_session_owned() => OnPage(() => new PinkFilterFeatureControl(), page =>
        Assert.Equal(new HashSet<string> { "super_steam_creep", "super_steam_reach", "super_steam_size", "super_steam_return", "super_steam_drift" }, OwnedSuperKeys(page)));

    [Fact]
    public void The_whirlpool_rows_are_session_owned() => OnPage(() => new SpiralFeatureControl(), page =>
        Assert.Equal(new HashSet<string> { "super_pool_size", "super_pool_smallest", "super_pool_restless", "super_pool_every" }, OwnedSuperKeys(page)));

    [Fact]
    public void The_afterglow_rows_are_session_owned() => OnPage(() => new SubliminalFeatureControl(), page =>
    {
        Assert.Equal(new HashSet<string> { "super_afterglow_also_base", "super_afterglow_words", "super_afterglow_hold", "super_afterglow_ghost" }, OwnedSuperKeys(page));
        var box = Assert.Single(page.GetLogicalDescendants().OfType<AfterglowOptionsBox>());
        var sliders = box.GetLogicalDescendants().OfType<Slider>().ToList();
        Assert.Equal(6, sliders.Count);
        Assert.All(sliders, s => Assert.True(SessionLock.GetOwned(s)));
    });

    [Fact]
    public void The_scrawl_rows_are_session_owned() => OnPage(() => new BouncingTextFeatureControl(), page =>
        Assert.Equal(new HashSet<string> { "super_scrawl_life", "super_scrawl_cap", "super_scrawl_size", "super_scrawl_slam" }, OwnedSuperKeys(page)));

    [Fact]
    public void Bubble_pop_has_no_session_owned_super_row() => OnPage(() => new BubblePopFeatureControl(), page => Assert.Empty(OwnedSuperKeys(page)));

    [Fact]
    public void A_session_refuses_the_corner_of_a_home_tile() => AvaloniaTestDispatcher.Run(() =>
    {
        var provider = CoreSettings.ServiceProvider;
        var premium = CoreEntitlement.HasPremiumProvider;
        var refuses = SuperCorner.SessionRefuses;
        var service = new SettingsService();
        try
        {
            CoreSettings.ServiceProvider = () => service;
            CoreEntitlement.HasPremiumProvider = () => true;
            var corner = new SuperCorner(ConditioningControlPanel.Services.Super.SuperEffect.Vortex, false);
            bool On() => ConditioningControlPanel.Services.Super.SuperAccess.IsShownOn(corner.Kind);
            bool before = On();
            SuperCorner.SessionRefuses = _ => true;
            corner.Press();
            Assert.Equal(before, On());
            SuperCorner.SessionRefuses = _ => false;
            corner.Press();
            Assert.NotEqual(before, On());
        }
        finally
        {
            SuperCorner.SessionRefuses = refuses;
            CoreEntitlement.HasPremiumProvider = premium;
            CoreSettings.ServiceProvider = provider;
            service.SealForReset();
        }
    });

    [Fact]
    public void An_effect_with_no_lane_here_is_not_lit_when_the_session_lock_lifts() => AvaloniaTestDispatcher.Run(() =>
    {
        var hosted = SuperBox.HostedOnThisHead.ToArray();
        SuperBox.HostedOnThisHead.Remove(ConditioningControlPanel.Services.Super.SuperEffect.Afterglow);
        try { OnPage(() => new SubliminalFeatureControl(), page =>
        {
            var box = Assert.Single(page.GetLogicalDescendants().OfType<SuperBox>());
            Assert.False(SessionLock.GetOwned(box.Star) || SessionLock.GetOwned(box.V2Toggle));
            Assert.False(box.Star.IsEnabled || box.V2Toggle.IsEnabled);
        }); }
        finally { SuperBox.HostedOnThisHead.UnionWith(hosted); }
    });

    [Fact]
    public void Both_v2_switches_are_session_owned_and_a_repaint_keeps_them_locked() => OnPage(() => new SubliminalFeatureControl(), page =>
    {
        var box = Assert.Single(page.GetLogicalDescendants().OfType<SuperBox>());
        foreach (Control door in new Control[] { box.V2Toggle, box.Star })
        {
            Assert.True(SessionLock.GetOwned(door));
            door.IsEnabled = false;                              // what the session sweep does
            SessionLock.ApplyLockToolTip(door, true, "locked");
        }
        box.Refresh();
        Assert.False(box.V2Toggle.IsEnabled || box.Star.IsEnabled);
        foreach (Control door in new Control[] { box.V2Toggle, box.Star }) SessionLock.ApplyLockToolTip(door, false, null);
        box.Refresh();
        Assert.True(box.V2Toggle.IsEnabled && box.Star.IsEnabled);
    });
}
