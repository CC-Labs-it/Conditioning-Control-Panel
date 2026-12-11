using System;
using System.Collections.Generic;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Games;
using Xunit;

namespace CCP.Avalonia.Tests;

// 2026-12-07: a Breakout page drove its WebKitWebProcess to 12 GB RSS plus 24 GB swap. The guard kills a web process
// over the limit (swap counted), and the killed page's Breakout window closes through BrowserProcessFailed.
public sealed partial class GameWindowTests
{
    [Fact]
    public void WebMemoryGuard_KillsOnlyAWebProcessOverTheLimit()
    {
        WebProcessMemoryGuard.Stop();
        var (processes, memory, kill) = (WebProcessMemoryGuard.WebProcesses, WebProcessMemoryGuard.MemoryKb, WebProcessMemoryGuard.Kill);
        var killed = new List<int>();
        try
        {
            var kb = new Dictionary<int, long?> { [10] = WebProcessMemoryGuard.LimitKb, [11] = WebProcessMemoryGuard.LimitKb + 1, [12] = null };
            WebProcessMemoryGuard.WebProcesses = () => kb.Keys;
            WebProcessMemoryGuard.MemoryKb = pid => kb[pid];
            WebProcessMemoryGuard.Kill = killed.Add;
            Assert.Equal(1, WebProcessMemoryGuard.Sweep());
            Assert.Equal(new[] { 11 }, killed);
        }
        finally
        {
            (WebProcessMemoryGuard.WebProcesses, WebProcessMemoryGuard.MemoryKb, WebProcessMemoryGuard.Kill) = (processes, memory, kill);
            WebProcessMemoryGuard.Stop();
        }
    }

    [Fact]
    public void WebMemoryGuard_CountsSwapWithResidentMemory()
    {
        const int parent = 4242;
        Assert.Equal(12_000L + 24_000L, WebProcessMemoryGuard.ParseStatusKb(
            new[] { "Name:\tWebKitWebProces", "State:\tS (sleeping)", $"PPid:\t{parent}", "VmRSS:\t   12000 kB", "VmSwap:\t   24000 kB" }, parent));
        Assert.Equal(8_000L, WebProcessMemoryGuard.ParseStatusKb(
            new[] { "Name:\tWPEWebProcess", "State:\tR (running)", $"PPid:\t{parent}", "VmRSS:\t   8000 kB" }, parent));
        // Wrong Name, wrong or missing PPid, zombie state, or missing memory lines are rejected.
        Assert.Null(WebProcessMemoryGuard.ParseStatusKb(
            new[] { "Name:\tbash", "State:\tS (sleeping)", $"PPid:\t{parent}", "VmRSS:\t   99999999 kB" }, parent));
        Assert.Null(WebProcessMemoryGuard.ParseStatusKb(
            new[] { "Name:\tWebKitWebProces", "State:\tS (sleeping)", "PPid:\t9999", "VmRSS:\t   99999999 kB" }, parent));
        Assert.Null(WebProcessMemoryGuard.ParseStatusKb(
            new[] { "Name:\tWebKitWebProces", "State:\tS (sleeping)", "VmRSS:\t   99999999 kB" }, parent));
        Assert.Null(WebProcessMemoryGuard.ParseStatusKb(
            new[] { "Name:\tWebKitWebProces", "State:\tZ (zombie)", $"PPid:\t{parent}", "VmRSS:\t   99999999 kB" }, parent));
        Assert.Null(WebProcessMemoryGuard.ParseStatusKb(
            new[] { "Name:\tWebKitWebProces", "State:\tS (sleeping)", $"PPid:\t{parent}" }, parent));
    }

    [Fact]
    public void WebMemoryGuard_SkipsOverlappingSweep()
    {
        WebProcessMemoryGuard.Stop();
        var (processes, memory, kill) = (WebProcessMemoryGuard.WebProcesses, WebProcessMemoryGuard.MemoryKb, WebProcessMemoryGuard.Kill);
        var killed = new List<int>();
        int innerResult = -1;
        try
        {
            WebProcessMemoryGuard.WebProcesses = () =>
            {
                innerResult = WebProcessMemoryGuard.Sweep();
                return new[] { 11 };
            };
            WebProcessMemoryGuard.MemoryKb = _ => WebProcessMemoryGuard.LimitKb + 1;
            WebProcessMemoryGuard.Kill = killed.Add;
            Assert.Equal(1, WebProcessMemoryGuard.Sweep());
            Assert.Equal(0, innerResult);
            Assert.Equal(new[] { 11 }, killed);
        }
        finally
        {
            (WebProcessMemoryGuard.WebProcesses, WebProcessMemoryGuard.MemoryKb, WebProcessMemoryGuard.Kill) = (processes, memory, kill);
            WebProcessMemoryGuard.Stop();
        }
    }

    [Fact]
    public void WebMemoryGuard_AcquireReleaseAndStopManageTimerLifecycle()
    {
        WebProcessMemoryGuard.Stop();
        try
        {
            Assert.Equal(0, WebProcessMemoryGuard.ActiveCount);
            Assert.False(WebProcessMemoryGuard.IsRunning);

            WebProcessMemoryGuard.Acquire();
            Assert.Equal(1, WebProcessMemoryGuard.ActiveCount);
            Assert.Equal(OperatingSystem.IsLinux(), WebProcessMemoryGuard.IsRunning);

            WebProcessMemoryGuard.Acquire();
            Assert.Equal(2, WebProcessMemoryGuard.ActiveCount);
            Assert.Equal(OperatingSystem.IsLinux(), WebProcessMemoryGuard.IsRunning);

            WebProcessMemoryGuard.Release();
            Assert.Equal(1, WebProcessMemoryGuard.ActiveCount);
            Assert.Equal(OperatingSystem.IsLinux(), WebProcessMemoryGuard.IsRunning);

            WebProcessMemoryGuard.Release();
            Assert.Equal(0, WebProcessMemoryGuard.ActiveCount);
            Assert.False(WebProcessMemoryGuard.IsRunning);

            // Extra release never underflows.
            WebProcessMemoryGuard.Release();
            Assert.Equal(0, WebProcessMemoryGuard.ActiveCount);
            Assert.False(WebProcessMemoryGuard.IsRunning);

            WebProcessMemoryGuard.Acquire();
            WebProcessMemoryGuard.Acquire();
            WebProcessMemoryGuard.Stop();
            Assert.Equal(0, WebProcessMemoryGuard.ActiveCount);
            Assert.False(WebProcessMemoryGuard.IsRunning);
        }
        finally { WebProcessMemoryGuard.Stop(); }
    }

    [Fact]
    public void Breakout_WebProcessFailureClosesTheWindow() => Run((_, launcher) =>
    {
        WebProcessMemoryGuard.Stop();
        launcher.Hide();
        var unopened = new GameWindow();   // unopened construction must not arm the guard
        Assert.False(unopened.IsVisible);
        Assert.Equal(0, WebProcessMemoryGuard.ActiveCount);
        Assert.False(WebProcessMemoryGuard.IsRunning);

        var window = GameWindow.Launch("breakoutdemo")!;
        Dispatcher.UIThread.RunJobs();
        Assert.True(window.IsVisible);
        Assert.Equal(1, WebProcessMemoryGuard.ActiveCount);
        Assert.Equal(OperatingSystem.IsLinux(), WebProcessMemoryGuard.IsRunning);

        window.Web.OnBrowserProcessFailed();
        Dispatcher.UIThread.RunJobs();
        Assert.False(window.IsVisible);
        Assert.Equal(0, WebProcessMemoryGuard.ActiveCount);
        Assert.False(WebProcessMemoryGuard.IsRunning);
    });

    [Fact]
    public void WebMemoryGuard_TriggersSoftPressureAboveSoftLimitWithCooldownWithoutKilling()
    {
        WebProcessMemoryGuard.Stop();
        var (processes, memory, kill, notify, nowMs, cooldown) = (
            WebProcessMemoryGuard.WebProcesses,
            WebProcessMemoryGuard.MemoryKb,
            WebProcessMemoryGuard.Kill,
            WebProcessMemoryGuard.NotifyPressure,
            WebProcessMemoryGuard.NowMs,
            WebProcessMemoryGuard.SoftPressureCooldown);
        var killed = new List<int>();
        int pressures = 0;
        long clock = 100_000;
        try
        {
            var kb = new Dictionary<int, long?> { [21] = WebProcessMemoryGuard.SoftLimitKb + 1 };
            WebProcessMemoryGuard.WebProcesses = () => kb.Keys;
            WebProcessMemoryGuard.MemoryKb = pid => kb[pid];
            WebProcessMemoryGuard.Kill = killed.Add;
            WebProcessMemoryGuard.NotifyPressure = () => pressures++;
            WebProcessMemoryGuard.NowMs = () => clock;
            WebProcessMemoryGuard.SoftPressureCooldown = TimeSpan.FromSeconds(15);

            Assert.Equal(0, WebProcessMemoryGuard.Sweep());
            Assert.Empty(killed);
            Assert.Equal(1, pressures);

            // Within cooldown: does not re-trigger.
            clock += 10_000;
            Assert.Equal(0, WebProcessMemoryGuard.Sweep());
            Assert.Equal(1, pressures);

            // Past cooldown: triggers again without killing.
            clock += 6_000;
            Assert.Equal(0, WebProcessMemoryGuard.Sweep());
            Assert.Empty(killed);
            Assert.Equal(2, pressures);

            // Below soft limit: stays quiet.
            kb[21] = WebProcessMemoryGuard.SoftLimitKb;
            clock += 20_000;
            Assert.Equal(0, WebProcessMemoryGuard.Sweep());
            Assert.Equal(2, pressures);
        }
        finally
        {
            (WebProcessMemoryGuard.WebProcesses, WebProcessMemoryGuard.MemoryKb, WebProcessMemoryGuard.Kill,
                WebProcessMemoryGuard.NotifyPressure, WebProcessMemoryGuard.NowMs, WebProcessMemoryGuard.SoftPressureCooldown) =
                (processes, memory, kill, notify, nowMs, cooldown);
            WebProcessMemoryGuard.Stop();
        }
    }
}
