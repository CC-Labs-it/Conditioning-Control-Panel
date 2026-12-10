using System;
using Avalonia.Controls;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Controls.Super;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Super;
using Xunit;
using Env = ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env;

namespace CCP.Avalonia.Tests;

/// <summary>Lane G7: the BASIC sign's rare sheen on the gold box (WPF Controls/SuperBox.cs :119-122, :388-435,
/// rules in Core SuperChromeJuice). An ambient loop: it stands down while the show or a Lockdown runs and is
/// still under Reduced or Off motion.</summary>
public sealed class SuperBoxSheenTests
{
    private static void WithBox(bool premium, Action<SuperBox, AppSettings> body) => AvaloniaTestDispatcher.Run(() =>
    {
        ShellTestPlatform.Ensure();
        var provider = CoreSettings.ServiceProvider;
        var hasPremium = CoreEntitlement.HasPremiumProvider;
        var service = new SettingsService();
        Window? window = null;
        try
        {
            CoreSettings.ServiceProvider = () => service;
            CoreEntitlement.HasPremiumProvider = () => premium;
            var s = service.Current;
            (s.MotionLevel, s.PerformanceMode, s.AutoPerformanceMode, s.GentleVisuals) = (MotionLevel.Full, false, false, false);
            var box = new SuperBox { Kind = SuperEffect.Scrawl };
            window = new Window { Content = box, Width = 600, Height = 300 };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            body(box, s);
        }
        finally
        {
            Env.SetShowRunning(false);
            Env.SetLockdownRunning(false);
            Dispatcher.UIThread.RunJobs();
            window?.Close();
            CoreEntitlement.HasPremiumProvider = hasPremium;
            CoreSettings.ServiceProvider = provider;
            service.SealForReset();
        }
    });

    [Fact]
    public void A_sweep_crosses_the_sign_and_hides_again() => WithBox(premium: false, (box, _) =>
    {
        Assert.True(Env.AllowAmbientLoops);
        Assert.False(box.SheenShowing);   // shown only for the sweep
        Assert.True(box.TryPlaySheen());
        Assert.True(box.SheenShowing);
        box.StepSheen(SuperChromeJuice.SheenMs / 2000.0);
        Assert.Equal(SuperChromeJuice.SheenPeak, box.SheenOpacity, 6);
        box.StepSheen(SuperChromeJuice.SheenMs / 1000.0);
        Assert.False(box.SheenShowing);
        Assert.Equal(0, box.SheenOpacity);
    });

    [Theory]
    [InlineData(MotionLevel.Reduced)]
    [InlineData(MotionLevel.Off)]
    public void Reduced_or_off_motion_keeps_the_sign_still(MotionLevel level) => WithBox(premium: false, (box, s) =>
    {
        s.MotionLevel = level;
        Assert.False(box.TryPlaySheen());
        Assert.False(box.SheenShowing);
    });

    [Fact]
    public void The_sheen_stands_down_while_the_show_runs() => WithBox(premium: false, (box, _) =>
    {
        Env.SetShowRunning(true); Dispatcher.UIThread.RunJobs();
        Assert.False(box.TryPlaySheen());
        Env.SetShowRunning(false); Dispatcher.UIThread.RunJobs();
        // A sweep in flight ends the moment the show starts (MotionGateChanged), not at its next tick.
        Assert.True(box.TryPlaySheen());
        Env.SetShowRunning(true); Dispatcher.UIThread.RunJobs();
        Assert.False(box.SheenShowing);
    });

    [Fact]
    public void A_supporter_has_no_sign_so_no_sheen() => WithBox(premium: true, (box, _) =>
    {
        Assert.False(box.TryPlaySheen());
        Assert.False(box.SheenShowing);
    });
}
