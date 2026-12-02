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
    [Theory]
    [InlineData(false, true, false)]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]   // Auto performance off is the user's opt-out
    [InlineData(false, false, false)]
    public void Quiet_only_while_the_show_runs_with_auto_performance(bool show, bool auto, bool expected)
        => Assert.Equal(expected, MotionFx.QuietRule(show, auto));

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
        var text = File.ReadAllText(Path.Combine(AppDir(), "Services", "Season", "WinterSeason.cs"));
        Assert.Contains("MotionFx.AmbientChanged += RaiseChanged", text);
    }

    [Theory]
    [InlineData(Services.Season.WinterWindowKind.Panel, false, false, true)]
    [InlineData(Services.Season.WinterWindowKind.Card, false, false, true)]
    [InlineData(Services.Season.WinterWindowKind.Launcher, false, true, false)]   // the launcher keeps its own rule
    [InlineData(Services.Season.WinterWindowKind.Panel, true, false, false)]
    // "Auto performance" off keeps the panel gate open while the show runs: the dressing still stands down
    [InlineData(Services.Season.WinterWindowKind.Panel, true, true, true)]
    [InlineData(Services.Season.WinterWindowKind.Card, true, true, true)]
    public void The_winter_dressing_stands_down_with_the_panel(Services.Season.WinterWindowKind kind, bool allowLoops, bool showOnScreen, bool expected)
        => Assert.Equal(expected, Services.Season.WinterLayer.StandsDown(kind, allowLoops, showOnScreen));

    [Fact]
    public void The_show_on_screen_gate_counts_lockdown_and_ignores_auto_performance()
    {
        var src = File.ReadAllText(Path.Combine(AppDir(), "Services", "MotionFx.cs"));
        Assert.Contains("public static bool ShowOnScreen => _showRunning || _lockdownRunning;", src);
        var lockdown = File.ReadAllText(Path.Combine(AppDir(), "Services", "Haptics", "LockdownService.cs"));
        Assert.Contains("MotionFx.SetLockdownRunning(true)", lockdown);
        Assert.Contains("MotionFx.SetLockdownRunning(false)", lockdown);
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
