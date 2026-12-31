using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Xunit;
using Env = ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env;

namespace CCP.Avalonia.Tests;

/// <summary>WPF 7.4.4 PanelQuiet (206eb40a0e, 5fa1725d9a, a3c4252225; WPF PanelQuietTests): while the engine,
/// a session or a Lockdown runs the panel's ambient loops park (AllowAmbientLoops = AmbientAllowedByLevel
/// &amp;&amp; !PanelQuiet), whatever Auto performance says; the show's own surfaces and the launcher ask the
/// level-only gate and keep moving.</summary>
public sealed class PanelQuietTests
{
    [Fact]
    public void LinuxIdlePressureKeepsGpuMarqueeAndRespectsGameAndShowGates() => Run(() =>
    {
        try
        {
            Env.SetLinuxIdlePressure(true);
            Assert.False(Env.AllowAmbientLoops);
            Assert.True(Env.AllowMarqueeScroll);
            Env.SetLinuxGame(true);
            Assert.False(Env.AllowMarqueeScroll);
            Env.SetLinuxIdlePressure(false);
            Assert.True(Env.PanelQuiet);
            Env.SetLinuxGame(false);
            Assert.False(Env.PanelQuiet);
            Env.SetShowRunning(true);
            Assert.False(Env.AllowMarqueeScroll);
        }
        finally
        {
            Env.SetLinuxIdlePressure(false);
            Env.SetLinuxGame(false);
        }
    });

    [Fact]
    public void SoftwareMarqueeRestsOnlyAfterIdlePressureAndWakesOnInput() => Run(() =>
    {
        try
        {
            ConditioningControlPanel.Avalonia.Platform.SoftwareRender.Report(true);
            Assert.True(Env.AllowMarqueeScroll);
            Env.SetLinuxIdlePressure(true);
            Assert.True(Env.SoftwareIdle);
            Assert.False(Env.AllowMarqueeScroll);
            Env.SetLinuxIdlePressure(false);
            Assert.True(Env.AllowMarqueeScroll);
        }
        finally
        {
            Env.SetLinuxIdlePressure(false);
            ConditioningControlPanel.Avalonia.Platform.SoftwareRender.ResetForTests();
        }
    });

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    public void Quiet_while_the_show_or_a_lockdown_runs(bool show, bool lockdown, bool expected)
        => Assert.Equal(expected, Env.QuietRule(show, lockdown));

    private static void Run(Action body) => AvaloniaTestDispatcher.Run(() =>
    {
        AmbientBeatLoopsTests.Setup();
        var s = CoreSettings.Current;
        var old = (s.MotionLevel, s.PerformanceMode, s.AutoPerformanceMode);
        (s.MotionLevel, s.PerformanceMode) = (MotionLevel.Full, false);
        try { body(); }
        finally
        {
            Env.SetShowRunning(false);
            Env.SetLockdownRunning(false);
            Flush();
            (s.MotionLevel, s.PerformanceMode, s.AutoPerformanceMode) = old;
        }
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PanelQuiet_ignores_auto_performance(bool auto) => Run(() =>
    {
        CoreSettings.Current.AutoPerformanceMode = auto;
        Assert.True(Env.AllowAmbientLoops);
        Env.SetShowRunning(true); Flush();
        Assert.True(Env.PanelQuiet);
        Assert.True(Env.ShowOnScreen);
        Assert.False(Env.AllowAmbientLoops);
        Assert.False(Env.AllowParticles);
        Assert.True(Env.AmbientAllowedByLevel);
        Env.SetShowRunning(false); Flush();
        Assert.False(Env.PanelQuiet);
        Assert.True(Env.AllowAmbientLoops);
    });

    [Fact]
    public void MotionGateChanged_fires_on_each_flag_change() => Run(() =>
    {
        int raised = 0;
        void Count() => raised++;
        Env.MotionGateChanged += Count;
        try
        {
            Env.SetShowRunning(true); Assert.Equal(0, raised);   // queued, never inline (WPF BeginInvoke)
            Flush(); Assert.Equal(1, raised);
            Env.SetShowRunning(true); Flush(); Assert.Equal(1, raised);   // no change, no event
            Env.SetLockdownRunning(true); Flush(); Assert.Equal(2, raised);
            Env.SetLockdownRunning(true); Flush(); Assert.Equal(2, raised);
            Env.SetShowRunning(false); Flush(); Assert.Equal(3, raised);
            Env.SetLockdownRunning(false); Flush(); Assert.Equal(4, raised);
        }
        finally { Env.MotionGateChanged -= Count; }
    });

    private static void Flush() => Dispatcher.UIThread.RunJobs();

    /// <summary>WPF MotionFx.RaiseAmbientChanged queues the event and logs a throwing handler, so a broken
    /// panel handler can neither cut the engine-stop teardown short nor stop Lockdown arming its other
    /// listeners.</summary>
    [Fact]
    public void A_throwing_gate_handler_does_not_stop_engine_stop_or_lockdown() => Run(() =>
    {
        void Boom() => throw new InvalidOperationException("panel handler");
        var shell = new global::ConditioningControlPanel.Avalonia.Views.Windows.MainShellWindow();
        using var lockdown = new LockdownService();
        Env.WatchLockdown(lockdown);
        bool armed = false, stopped = false;
        lockdown.LockdownActivated += () => armed = true;   // subscribed after the watch, as Possession is
        shell.EngineStopped += (_, _) => stopped = true;
        Env.MotionGateChanged += Boom;
        try
        {
            Env.SetShowRunning(true); Flush();
            shell.OnEngineStopped();
            Assert.True(stopped, "OnEngineStopped was cut short");
            Assert.False(Env.ShowRunning);
            lockdown.Activate(TimeSpan.FromMinutes(30));
            Assert.True(armed, "a later Lockdown listener never ran");
            Flush();   // the queued raise swallows the throw
        }
        finally
        {
            Env.MotionGateChanged -= Boom;
            if (lockdown.IsActive) lockdown.Deactivate();
            shell.Close();
        }
    });

    private static Window Host(Control c)
    {
        var w = new Window { Content = new StackPanel { Children = { c } }, Width = 400, Height = 400 };
        w.Show();
        w.Activate();
        Dispatcher.UIThread.RunJobs();
        return w;
    }

    [Fact]
    public void A_panel_surface_parks_while_the_show_runs() => Run(() =>
    {
        var chip = new ChasterRailChip();
        var w = Host(chip);
        try
        {
            Assert.True(chip.Breathing, "the idle loop never started - the test proves nothing");
            Env.SetShowRunning(true); Flush();
            Assert.False(chip.Breathing);
            Env.SetShowRunning(false); Flush();
            Assert.True(chip.Breathing);
        }
        finally { w.Close(); }
    });

    [Fact]
    public void A_show_surface_keeps_moving_while_the_show_runs() => Run(() =>
    {
        var orb = new TakeoverOrb { Width = 200, Height = 200 };
        var w = Host(orb);
        try
        {
            orb.Restart();
            Dispatcher.UIThread.RunJobs();
            Assert.True(orb.IsRunning, "the orb never ran - the test proves nothing");
            Env.SetShowRunning(true); Flush();
            Assert.True(orb.IsRunning);
            Env.SetLockdownRunning(true); Flush();
            Assert.True(orb.IsRunning);
        }
        finally { w.Close(); }
    });

    [Fact]
    public void Lockdown_quiets_the_panel() => Run(() =>
    {
        using var lockdown = new LockdownService();
        Env.WatchLockdown(lockdown);
        var chip = new ChasterRailChip();
        var w = Host(chip);
        try
        {
            Assert.True(chip.Breathing);
            lockdown.Activate(TimeSpan.FromMinutes(30)); Flush();
            Assert.True(Env.LockdownRunning);
            Assert.True(Env.PanelQuiet);
            Assert.False(chip.Breathing);
            lockdown.Deactivate(); Flush();
            Assert.False(Env.PanelQuiet);
            Assert.True(chip.Breathing);
        }
        finally { if (lockdown.IsActive) lockdown.Deactivate(); w.Close(); }
    });

    /// <summary>WPF PanelQuietTests.Show_surfaces_ask_the_level_only_gate: what the show draws, and the
    /// launcher, must never ask the panel's gate, which is closed exactly while they are on screen.</summary>
    [Theory]
    [InlineData("Views/Overlays")]
    [InlineData("Views/AvatarTube")]
    [InlineData("Views/Windows/RemoteHudWindow.cs")]
    [InlineData("Views/Windows/TeaseRevealPopup.axaml.cs")]
    [InlineData("Views/Windows/WelcomeShow")]
    [InlineData("Controls/TakeoverOrb.cs")]
    [InlineData("Views/Windows/LauncherWindow*.cs")]
    public void Show_surfaces_ask_the_level_only_gate(string rel)
    {
        var head = Path.Combine(RepoRoot(), "CCP.Avalonia");
        var dir = Path.GetDirectoryName(Path.Combine(head, rel))!;
        var name = Path.GetFileName(rel);
        var files = name.Contains('.') ? Directory.GetFiles(dir, name)
            : Directory.GetFiles(Path.Combine(head, rel), "*.cs", SearchOption.AllDirectories);
        Assert.NotEmpty(files);
        var bad = files.Where(f =>
        {
            var text = File.ReadAllText(f);
            return text.Contains("Env.AllowAmbientLoops ") || text.Contains("Env.AllowAmbientLoops)")
                || text.Contains("Env.AllowAmbientLoops;") || text.Contains("Env.AllowParticles")
                || text.Contains("Env.AllowFeedbackParticles");
        }).Select(Path.GetFileName).ToArray();
        Assert.True(bad.Length == 0, "asks the panel gate: " + string.Join(", ", bad));
    }

    [Fact]
    public void AllowFeedbackParticles_respects_PanelQuiet() => Run(() =>
    {
        Assert.False(Env.PanelQuiet);
        Assert.True(Env.AllowFeedbackParticles);
        Assert.True(Env.FeedbackParticlesAllowedByLevel);

        Env.SetShowRunning(true); Flush();
        Assert.True(Env.PanelQuiet);
        Assert.False(Env.AllowFeedbackParticles);
        Assert.True(Env.FeedbackParticlesAllowedByLevel);

        Env.SetShowRunning(false); Flush();
        Assert.False(Env.PanelQuiet);
        Assert.True(Env.AllowFeedbackParticles);

        Env.SetLockdownRunning(true); Flush();
        Assert.True(Env.PanelQuiet);
        Assert.False(Env.AllowFeedbackParticles);
        Assert.True(Env.FeedbackParticlesAllowedByLevel);

        Env.SetLockdownRunning(false); Flush();
        Assert.False(Env.PanelQuiet);
        Assert.True(Env.AllowFeedbackParticles);
    });

    [Fact]
    public void Panel_burst_stands_down_while_PanelQuiet_but_show_canvas_bursts() => Run(() =>
    {
        var panelCanvas = new AmbientFxCanvas { Width = 300, Height = 200 };
        var showCanvas = new AmbientFxCanvas { Width = 300, Height = 200, RunDuringShow = true };
        var w = new Window { Width = 300, Height = 200, Content = new Grid { Children = { panelCanvas, showCanvas } } };
        w.Show(); w.Activate(); Flush();
        try
        {
            Env.SetShowRunning(true); Flush();
            panelCanvas.Burst(150, 100, null, 80);
            showCanvas.Burst(150, 100, null, 80);
            Assert.Equal(0, panelCanvas.BurstCount);
            Assert.Equal(80, showCanvas.BurstCount);

            Env.SetShowRunning(false); Flush();
            panelCanvas.Burst(150, 100, null, 80);
            Assert.Equal(80, panelCanvas.BurstCount);
        }
        finally { w.Close(); }
    });

    private static string RepoRoot([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));
}
