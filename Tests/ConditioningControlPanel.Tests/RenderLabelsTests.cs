using System;
using System.IO;
using ConditioningControlPanel.Services;
using Xunit;

namespace ConditioningControlPanel.Tests;

/// <summary>
/// ccp-bugs #1808: the hang report said "compositor=on" while the player ran the legacy per-window
/// renderer. Hang reports and bug reports now name the render path and Auto performance.
/// </summary>
public class RenderLabelsTests
{
    [Fact]
    public void The_renderer_is_named_by_the_routing_gate()
    {
        Assert.Equal("unified", RenderLabels.Renderer(true));
        Assert.Equal("legacy", RenderLabels.Renderer(false));
    }

    [Fact]
    public void The_bug_report_mod_line_carries_renderer_and_auto_performance()
        => Assert.Equal("builtin-bambisleep | renderer=legacy | autoPerformance=off",
            RenderLabels.ModHeader("builtin-bambisleep", compositorEnabled: false, autoPerformance: false));

    [Fact]
    public void A_long_mod_id_is_cut_so_the_diagnostics_always_fit_the_field()
    {
        var line = RenderLabels.ModHeader(new string('m', 200), true, true);
        Assert.Equal(RenderLabels.ModFieldMax, line.Length);
        Assert.EndsWith(" | renderer=unified | autoPerformance=on", line);
    }

    [Fact]
    public void Hang_report_and_bug_report_use_the_labels()
    {
        var app = Path.Combine(RepoRoot(), "ConditioningControlPanel", "Services");
        var hang = File.ReadAllText(Path.Combine(app, "UI", "HangContext.cs"));
        Assert.Contains("\"renderer=\" + Safe(() => RenderLabels.Renderer(App.CompositorEnabled))", hang);
        Assert.Contains("\"autoPerformance=\"", hang);
        // BugReportService is Core on the Linux line: it asks a head seam, which the WPF App seeds.
        var bug = SourceRoots.ReadProductFile("Services", "BugReportService.cs");
        Assert.Contains("ActiveModId = ResolveActiveModHeader(),", bug);
        var wpfApp = File.ReadAllText(Path.Combine(RepoRoot(), "ConditioningControlPanel", "App.xaml.cs"));
        Assert.Contains("BugReportService.ActiveModHeaderProvider = mod => Services.RenderLabels.ModHeader(mod,", wpfApp);
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "ConditioningControlPanel", "Resources")))
            dir = dir.Parent;
        Assert.True(dir != null, "could not locate the repo root");
        return dir!.FullName;
    }
}
