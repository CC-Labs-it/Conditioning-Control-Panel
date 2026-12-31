using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Windows;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class TabNavigationTests
{
    private static Task Run(Action<MainShellWindow> check) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        ShellTestPlatform.Ensure();
        var settings = CoreSettings.Current;
        var offline = settings.OfflineMode;
        var seen = settings.SeenFeatureIntros.ToArray();
        var lastTabs = settings.NavLastTabBySection;
        var oldBark = CoreBark.TabNavigated;
        settings.OfflineMode = true;
        foreach (var key in FeatureIntros.All.Keys)
            if (!settings.SeenFeatureIntros.Contains(key)) settings.SeenFeatureIntros.Add(key);
        MainShellWindow? shell = null;
        try
        {
            shell = new MainShellWindow();
            shell.Show();
            Dispatcher.UIThread.RunJobs();
            check(shell);
        }
        finally
        {
            shell?.Close();
            CoreBark.TabNavigated = oldBark;
            settings.OfflineMode = offline;
            settings.SeenFeatureIntros.Clear();
            settings.SeenFeatureIntros.AddRange(seen);
            settings.NavLastTabBySection = lastTabs;
        }
        return Task.CompletedTask;
    });

    // WPF ConditioningControlPanel/MainWindow/MainWindow.TabNavigation.cs:83-97,280,342.
    [Fact]
    public Task PlayEyesAndLabAnnounceLabBarkKeyWhileOtherTabsKeepTheirKeys() => Run(shell =>
    {
        shell.ShowTab("settings");
        var keys = new List<string?>();
        CoreBark.TabNavigated = key => keys.Add(key);

        shell.ShowTab("playeyes");
        Assert.Equal("playeyes", shell.CurrentTab);

        shell.ShowTab("PLAYEYES");
        Assert.Equal("playeyes", shell.CurrentTab);

        shell.ShowTab("lab");
        Assert.Equal("playeyes", shell.CurrentTab);

        shell.ShowTab("playsessions");
        Assert.Equal("playsessions", shell.CurrentTab);

        shell.ShowTab("premium");
        Assert.Equal("premium", shell.CurrentTab);

        Assert.Equal(new[] { "lab", "lab", "lab", "playsessions", "exclusives" }, keys);
    });
}
