using System;
using System.IO;
using System.Linq;
using ConditioningControlPanel.Services;
using Xunit;

namespace ConditioningControlPanel.Tests;

/// <summary>
/// The panel stands down while the show runs: overlay frames are recorded on the UI dispatcher, so a
/// panel ambient loop is paid out of overlay frame time (tier-2 report on 7.3.2). The show's own
/// surfaces and the launcher keep their motion: they ask the level-only gate.
/// </summary>
public class PanelQuietTests
{
    // Owner call 2026-12-02 (ccp-bugs #1808): the panel stands down whenever the show runs, engine,
    // session or Lockdown, whatever "Auto performance" says, and resumes when it stops.
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]    // a Lockdown counts as the show
    [InlineData(true, true, true)]
    public void Quiet_whenever_the_show_or_a_lockdown_runs(bool show, bool lockdown, bool expected)
        => Assert.Equal(expected, MotionFx.QuietRule(show, lockdown));

    [Fact]
    public void Panel_quiet_and_show_on_screen_are_one_rule_and_ignore_auto_performance()
    {
        var src = File.ReadAllText(Path.Combine(AppDir(), "Services", "MotionFx.cs"));
        Assert.Contains("public static bool PanelQuiet => ShowOnScreen;", src);
        Assert.Contains("public static bool ShowOnScreen => QuietRule(_showRunning, _lockdownRunning);", src);
        Assert.DoesNotContain("AutoPerformanceMode", src);
    }

    private static string AppDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "ConditioningControlPanel", "Services")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "ConditioningControlPanel");
    }

    /// <summary>What the show draws, and the launcher, must never ask the panel's gate: it is closed
    /// exactly while they are on screen.</summary>
    [Theory]
    [InlineData("Services/Compositor")]
    [InlineData("Services/BubbleService.cs")]
    [InlineData("Windows/Launcher")]
    [InlineData("AvatarTube")]
    [InlineData("Windows/RemoteHud")]
    public void Show_surfaces_ask_the_level_only_gate(string rel)
    {
        var path = Path.Combine(AppDir(), rel.Replace('/', Path.DirectorySeparatorChar));
        var files = File.Exists(path) ? new[] { path } : Directory.GetFiles(path, "*.cs", SearchOption.AllDirectories);
        var bad = files.Where(f =>
        {
            var text = File.ReadAllText(f);
            return text.Contains("MotionFx.AllowAmbientLoops ") || text.Contains("MotionFx.AllowAmbientLoops)")
                || text.Contains("MotionFx.AllowAmbientLoops;") || text.Contains("MotionFx.AllowParticles");
        }).Select(Path.GetFileName).ToArray();
        Assert.True(bad.Length == 0, "asks the panel gate: " + string.Join(", ", bad));
    }

    /// <summary>Panel chrome that owns a loop must ask the panel gate and stand down while the show runs.
    /// The winter dressing kept frame-rate redraws and edge walks on the UI dispatcher during sessions
    /// (7.4.3, ccp-bugs #1808 lane); it now asks the gate and re-reads it via WinterSeason.Changed.</summary>
    [Theory]
    [InlineData("Services/Season/WinterLayer.cs")]
    public void Panel_chrome_loops_ask_the_panel_gate(string rel)
    {
        var text = File.ReadAllText(Path.Combine(AppDir(), rel.Replace('/', Path.DirectorySeparatorChar)));
        Assert.Contains("MotionFx.AllowAmbientLoops", text);
    }

    [Fact]
    public void Winter_season_re_reads_the_gate_when_it_moves()
    {
        // WinterSeason moved to Core on the Linux line (s22-winter-core, #6259); the WPF head feeds it
        // MotionFx's gate and re-raises Changed when that gate moves, as the 7.4.5 static constructor did.
        var app = File.ReadAllText(Path.Combine(AppDir(), "App.xaml.cs"));
        Assert.Contains("Services.MotionFx.AmbientChanged += Services.Season.WinterSeason.RaiseChanged;", app);
        Assert.Contains("Services.Season.WinterSeason.AllowAmbientLoopsProvider = () => Services.MotionFx.AllowAmbientLoops;", app);
        var core = SourceRoots.ReadProductFile("Services", "Season", "WinterSeason.cs");
        Assert.Contains("AllowAmbientLoopsProvider?.Invoke()", core);
    }

    [Theory]
    [InlineData(Services.Season.WinterWindowKind.Panel, false, false, true)]
    [InlineData(Services.Season.WinterWindowKind.Card, false, false, true)]
    [InlineData(Services.Season.WinterWindowKind.Launcher, false, true, false)]   // the launcher keeps its own rule
    [InlineData(Services.Season.WinterWindowKind.Panel, true, false, false)]
    // The panel gate open while the show is on screen (no longer reachable since the 2026-12-02 rule): still down
    [InlineData(Services.Season.WinterWindowKind.Panel, true, true, true)]
    [InlineData(Services.Season.WinterWindowKind.Card, true, true, true)]
    public void The_winter_dressing_stands_down_with_the_panel(Services.Season.WinterWindowKind kind, bool allowLoops, bool showOnScreen, bool expected)
        => Assert.Equal(expected, Services.Season.WinterLayer.StandsDown(kind, allowLoops, showOnScreen));

    [Fact]
    public void The_show_on_screen_gate_counts_lockdown_and_ignores_auto_performance()
    {
        var src = File.ReadAllText(Path.Combine(AppDir(), "Services", "MotionFx.cs"));
        Assert.Contains("public static bool ShowOnScreen => QuietRule(_showRunning, _lockdownRunning);", src);
        // LockdownService lives in Core on the Linux line: it raises RunningChanged at start and end,
        // and the WPF head points that seam at MotionFx.SetLockdownRunning.
        var lockdown = SourceRoots.ReadProductFile("Services", "Haptics", "LockdownService.cs");
        Assert.Contains("RaiseRunningChanged(true)", lockdown);
        Assert.Contains("RaiseRunningChanged(false)", lockdown);
        var app = File.ReadAllText(Path.Combine(AppDir(), "App.xaml.cs"));
        Assert.Contains("LockdownService.RunningChanged = MotionFx.SetLockdownRunning;", app);
        var winter = File.ReadAllText(Path.Combine(AppDir(), "Services", "Season", "WinterLayer.cs"));
        Assert.Contains("MotionFx.ShowOnScreen", winter);
    }

    [Fact]
    public void Stood_down_the_winter_layer_ticks_slower_and_walks_less()
    {
        Assert.True(Services.Season.WinterLayer.QuietIdleMs > Services.Season.WinterLayer.IdleMs);
        Assert.True(Services.Season.WinterLayer.QuietWalkEvery > Services.Season.WinterLayer.WalkEvery);
    }
}
