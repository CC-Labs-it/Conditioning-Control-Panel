using System;
using System.IO;
using System.Linq;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Diagnostics;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF Services/UI/UiHangWatchdog.cs:419-458 with HangContext.Describe (HangContext.cs:129-256): a hang
/// report from this head carries the last UI mark, the HangContext block (op, stall times, the state lines with
/// renderer and Auto performance, the live features and the breadcrumbs) and the UI-thread stack block.</summary>
public class HangReportLinesTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ccp-hangctx-" + Guid.NewGuid().ToString("N"));

    public HangReportLinesTests() => HangContext.ResetForTests();

    public void Dispose()
    {
        HangContext.ResetForTests();
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    [Fact]
    public void TheReportCarriesWpfsLinesInWpfsOrder()
    {
        var dog = new UiHangWatchdog(_dir) { CaptureStacks = id => "UI thread  managed=" + id + Environment.NewLine };
        var path = dog.WriteHangReport(12_000, startedPumping: true, mark: "LockCardWindow.Show(fullscreen layered) (entered 11000ms ago)", uiManagedThreadId: 7);
        Assert.NotNull(path);
        var text = File.ReadAllText(path!);

        string[] inOrder =
        {
            "CCP UI-hang report", "when       : ", "version    : ", "pid        : ", "silence    : 12s",
            "phase      : running", "lastUiMark : LockCardWindow.Show(fullscreen layered) (entered 11000ms ago)",
            "uptime=", "op=(untracked)", "lastUiMark=", "uiStallMs=", "uiInputStallMs=", "state:",
            "  sessionRunning=", "  program=", "  lockCardRunning=", "  cornerGifWindows=", "  sessionCornerGif=",
            "  compositor=on", "  renderer=", "  autoPerformance=", "activeFeatures: ", "recent:",
            "ui thread managed stack (captured in-process at hang time)", "UI thread  managed=7",
        };
        int at = 0;
        foreach (var line in inOrder)
        {
            int next = text.IndexOf(line, at, StringComparison.Ordinal);
            Assert.True(next >= 0, "missing or out of order: " + line + Environment.NewLine + text);
            at = next + line.Length;
        }
        // The copy that survives a task-kill carries the stack too (WPF :517-520).
        Assert.Equal(text, File.ReadAllText(Path.Combine(_dir, "ui_hang.pending")));
    }

    [Fact]
    public void RendererAndAutoPerformanceLinesFollowTheSettings()
    {
        var service = new SettingsService();
        service.RestoreFrom(new AppSettings { UnifiedOverlayHost = false, AutoPerformanceMode = true });
        var old = CoreSettings.ServiceProvider;
        CoreSettings.ServiceProvider = () => service;
        try
        {
            var lines = HangContext.DescribeServices();
            Assert.Contains("renderer=legacy", lines);
            Assert.Contains("autoPerformance=on", lines);
            service.Current.UnifiedOverlayHost = true;
            service.Current.AutoPerformanceMode = false;
            lines = HangContext.DescribeServices();
            Assert.Contains("renderer=unified", lines);
            Assert.Contains("autoPerformance=off", lines);
        }
        finally { CoreSettings.ServiceProvider = old; }
    }

    [Fact]
    public void FeatureStateLinesReadAsWpfWhenNothingRuns()
    {
        var lines = HangContext.DescribeServices();
        Assert.Equal(new[] { "sessionRunning=", "program=", "lockCardRunning=", "cornerGifWindows=", "sessionCornerGif=",
                             "compositor=", "renderer=", "autoPerformance=" },
            lines.Select(l => l.Substring(0, l.IndexOf('=') + 1)).ToArray());
        Assert.Matches("^[0-9]+[+][0-9]+pending$", CornerGifOverlay.ActiveWindowCount);
        Assert.Equal("(no session)", CornerGifOverlay.DescribeSessionCornerGif(sessionRunning: false));
        Assert.Equal("none", CornerGifOverlay.DescribeSessionCornerGif(sessionRunning: true));
    }

    [Fact]
    public void LiveFeaturesAndBreadcrumbsReachTheReport()
    {
        HangContext.SeedCore();
        CoreHangContext.Enter("session:Deep Focus");   // what Core's SessionRunner.Start marks
        using (HangContext.Scope("lockCard.show"))
        {
            HangContext.Note("MainWindow DPI transition 1x -> 1.5x");
            var full = HangContext.Describe();
            Assert.Contains("activeFeatures: ", full);
            Assert.Contains("session:Deep Focus(", full);
            Assert.Contains("lockCard.show(", full);
            Assert.Contains("+ session:Deep Focus", full);
            Assert.Contains("MainWindow DPI transition 1x -> 1.5x", full);
            Assert.Contains(" active=[", HangContext.DescribeCompact());
            Assert.Contains(" last=", HangContext.DescribeCompact());
        }
        CoreHangContext.Leave("session:Deep Focus");
        var after = HangContext.Describe();
        Assert.Contains("activeFeatures: (none)", after);
        Assert.Contains("- lockCard.show", after);
        Assert.Contains("- session:Deep Focus", after);
    }

    [Fact]
    public void TheSessionRunnerMarksItsSessionWhereWpfsEngineDoes()
    {
        var src = File.ReadAllText(Path.Combine(RepoRoot(), "CCP.Core", "Services", "Session", "SessionRunner.cs"));
        Assert.Contains("CoreHangContext.Enter(\"session:\" + (session.Name ?? \"?\"));", src);
        Assert.Contains("CoreHangContext.Leave(\"session:\" + (session.Name ?? \"?\"));", src);
        var app = File.ReadAllText(Path.Combine(RepoRoot(), "CCP.Avalonia", "App.axaml.cs"));
        Assert.Contains("Platform.HangContext.SeedCore();", app);
        Assert.Contains("Platform.HangContext.WatchShell();", app);   // ccp-bugs #1918: presses and windows outside a session
        var card = File.ReadAllText(Path.Combine(RepoRoot(), "CCP.Avalonia", "Views", "Windows", "LockCardWindow.axaml.cs"));
        Assert.Contains("HangContext.Scope(\"lockCard.show\")", card);
        var corner = File.ReadAllText(Path.Combine(RepoRoot(), "CCP.Avalonia", "Views", "Overlays", "CornerGifOverlay.cs"));
        Assert.Contains("HangContext.Enter(\"session.cornerGif\")", corner);
        Assert.Contains("HangContext.Leave(\"session.cornerGif\")", corner);
    }

    private static string RepoRoot([System.Runtime.CompilerServices.CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));
}
