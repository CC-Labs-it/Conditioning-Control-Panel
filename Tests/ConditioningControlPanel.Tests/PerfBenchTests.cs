using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using ConditioningControlPanel.Models;
using Xunit;

namespace ConditioningControlPanel.Tests;

public class PerfBenchTests
{
    [Fact]
    public void StatisticsMatchAvaloniaMedianAndNearestRankP95()
    {
        var samples = Enumerable.Range(1, 20).Select(i => (double)i).Reverse().ToList();
        Assert.Equal(10.5, PerfBench.Percentile(samples, 50));
        Assert.Equal(19, PerfBench.Percentile(samples, 95));
        Assert.Equal(3, PerfBench.Percentile(new List<double> { 5, 1, 3 }, 50));
    }

    [Fact]
    public void WpfMeasuresEverySharedAvaloniaTabInTheSameOrder()
    {
        var source = File.ReadAllText(Path.Combine(SourceRoots.RepoRoot, "CCP.Avalonia", "NavCheck.cs"));
        var list = Regex.Match(source, @"TabPanels = \{([^}]+)\}").Groups[1].Value;
        var tabs = Regex.Matches(list, "\"([^\"]+)\"").Select(m => m.Groups[1].Value).ToArray();
        Assert.NotEmpty(tabs);
        Assert.Contains("CatalogueTab", tabs);   // the in-app catalogue is a page of the new app only
        Assert.Equal(tabs.Where(t => t != "CatalogueTab"), PerfBench.TabPanels);
    }

    [Fact]
    public void EveryBenchKeyShowsAPanelPageNotALauncherDoor()
    {
        // A key that opens a launcher door leaves its tab hidden and fails every WPF bench run.
        Assert.Equal("playeyes", PerfBench.TabKey("PlayTab"));
        foreach (var panel in PerfBench.TabPanels)
        {
            var key = PerfBench.TabKey(panel);
            Assert.Null(Services.UI.NavSections.LauncherDoorFor(key));
            Assert.DoesNotContain(key, MainWindow.MovedRedirectKeys);
            // "exclusives" is the one silent redirect, checked against the Premium page in ShowPerfBenchTab.
            Assert.True(key == "exclusives" || MainWindow.BuiltInTabKeys.Contains(key), panel);
        }
    }

    [Fact]
    public void SandboxPreparationSuppressesModalOnboarding()
    {
        var settings = new AppSettings();
        PerfBench.PrepareSettings(settings);
        Assert.True(settings.Welcomed && settings.HasAcceptedAgeVerification);
        Assert.True(settings.HasSeenProgramsIntro && settings.OfflineMode);
        Assert.Equal(Services.UpdateService.AppVersion, settings.LastSeenVersion);
    }
}
