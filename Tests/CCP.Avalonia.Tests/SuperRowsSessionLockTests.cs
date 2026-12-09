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
/// three sliders (BrainDrainFeatureControl.xaml). No other Super row carries it. The session sweep finds the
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

    [Fact]
    public void No_other_super_row_is_session_owned()
    {
        foreach (var make in new Func<UserControl>[]
                 {
                     () => new PinkFilterFeatureControl(), () => new SpiralFeatureControl(), () => new SubliminalFeatureControl(),
                     () => new BouncingTextFeatureControl(), () => new BubblePopFeatureControl(),
                 })
            OnPage(make, page => Assert.Empty(OwnedSuperKeys(page)));
    }
}
