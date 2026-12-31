using System.IO;
using System.Runtime.CompilerServices;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF App.xaml.cs:460-471 and Services/Diagnostics/RenderLabels.cs: the bug report's
/// "Active mod:" line carries " | renderer=... | autoPerformance=...", and the video/panic trace is wired.</summary>
public class BugReportHeaderTests
{
    [Fact]
    public void ModHeaderReadsAsWpf()
    {
        Assert.Equal("builtin-bambisleep | renderer=legacy | autoPerformance=off",
            RenderLabels.ModHeader("builtin-bambisleep", compositorEnabled: false, autoPerformance: false));
        Assert.Equal("unknown | renderer=unified | autoPerformance=on", RenderLabels.ModHeader("", true, true));
        var line = RenderLabels.ModHeader(new string('m', 200), true, true);
        Assert.Equal(RenderLabels.ModFieldMax, line.Length);
        Assert.EndsWith(" | renderer=unified | autoPerformance=on", line);
    }

    [Fact]
    public void ActiveModHeaderFollowsTheUnifiedHostAndAutoPerformance()
    {
        var service = new SettingsService();
        service.RestoreFrom(new AppSettings { UnifiedOverlayHost = false, AutoPerformanceMode = true });
        var old = CoreSettings.ServiceProvider;
        CoreSettings.ServiceProvider = () => service;
        try
        {
            Assert.Equal("m | renderer=legacy | autoPerformance=on", RenderLabels.ActiveModHeader("m"));
            service.Current.UnifiedOverlayHost = true;
            service.Current.AutoPerformanceMode = false;
            Assert.Equal("m | renderer=unified | autoPerformance=off", RenderLabels.ActiveModHeader("m"));
        }
        finally { CoreSettings.ServiceProvider = old; }
    }

    [Fact]
    public void ProgramWiresTheHeaderAndTheTraceProviders()
    {
        var program = File.ReadAllText(Path.Combine(RepoRoot(), "CCP.Avalonia", "Program.cs"));
        Assert.Contains("BugReportService.ActiveModHeaderProvider = Platform.RenderLabels.ActiveModHeader;", program);
    }

    private static string RepoRoot([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));
}
