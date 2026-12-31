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

    [Fact]
    public void WebKitMemoryPressure_AppliesPreSpawnSettingsWithZeroKillThresholdAndFrees()
    {
        var handle = new IntPtr(0x123456);
        uint? limit = null;
        double? conservative = null, strict = null, kill = null, poll = null;
        var applied = new List<IntPtr>();
        var freed = new List<IntPtr>();
        var api = new WebKitContextPin.MemoryPressureApi(
            () => handle,
            (s, mb) => { Assert.Equal(handle, s); limit = mb; },
            (s, v) => { Assert.Equal(handle, s); conservative = v; },
            (s, v) => { Assert.Equal(handle, s); strict = v; },
            (s, v) => { Assert.Equal(handle, s); kill = v; },
            (s, v) => { Assert.Equal(handle, s); poll = v; },
            applied.Add,
            freed.Add);

        Assert.True(WebKitContextPin.ConfigureMemoryPressure(api, 3072));
        Assert.Equal(3072u, limit);
        Assert.InRange(conservative!.Value, 0.01, 0.99);
        Assert.InRange(strict!.Value, conservative.Value + 0.01, 0.99);
        Assert.Equal(0.0, kill);   // never kill Breakout (~2.7 GB) or DtRH (~1.4 GB)
        Assert.True(poll > 0.0);
        Assert.Equal(new[] { handle }, applied);
        Assert.Equal(new[] { handle }, freed);

        // Null handle from webkit_memory_pressure_settings_new degrades cleanly without calling setters or free.
        var nullApi = new WebKitContextPin.MemoryPressureApi(
            () => IntPtr.Zero,
            (_, _) => Assert.Fail("unexpected setter"),
            (_, _) => Assert.Fail("unexpected setter"),
            (_, _) => Assert.Fail("unexpected setter"),
            (_, _) => Assert.Fail("unexpected setter"),
            (_, _) => Assert.Fail("unexpected setter"),
            _ => Assert.Fail("unexpected apply"),
            _ => Assert.Fail("unexpected free"));
        Assert.False(WebKitContextPin.ConfigureMemoryPressure(nullApi, 3072));
    }

    [Fact]
    public void WebKitMemoryPressure_FreesSettingsOnExceptionAndScalesLimitAcrossHostRam()
    {
        var handle = new IntPtr(0x654321);
        var freed = 0;
        var api = new WebKitContextPin.MemoryPressureApi(
            () => handle,
            (_, _) => { },
            (_, _) => { },
            (_, _) => { },
            (_, _) => { },
            (_, _) => { },
            _ => throw new InvalidOperationException("boom"),
            s => { if (s == handle) freed++; });

        Assert.Throws<InvalidOperationException>(() => WebKitContextPin.ConfigureMemoryPressure(api, 2048));
        Assert.Equal(1, freed);

        Assert.Equal(1024u, WebKitContextPin.ChooseMemoryLimitMb(1024));
        Assert.Equal(2048u, WebKitContextPin.ChooseMemoryLimitMb(4096));
        Assert.Equal(3072u, WebKitContextPin.ChooseMemoryLimitMb(65536));
        Assert.Equal(3072u, WebKitContextPin.ChooseMemoryLimitMb(null));
        Assert.Equal(64187UL, WebKitContextPin.ParseMemTotalMb(new[] { "MemTotal:       65728264 kB", "MemFree: 100 kB" }));
        Assert.Null(WebKitContextPin.ParseMemTotalMb(new[] { "MemFree: 100 kB" }));
    }

    [Fact]
    public void WebHost_ConfiguresWebKitMemoryPressureBeforeConstructingNativeView()
    {
        var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "CCP.Avalonia", "CCP.Avalonia.csproj"))) dir = dir.Parent;
        Assert.NotNull(dir);
        var source = System.IO.File.ReadAllText(System.IO.Path.Combine(dir!.FullName, "CCP.Avalonia", "Views", "Controls", "WebHost.axaml.cs"));
        var create = source.IndexOf("private bool CreateNativeView()", StringComparison.Ordinal);
        Assert.True(create >= 0);
        var body = source.Substring(create, source.IndexOf("internal void BindNativeBackground(", create, StringComparison.Ordinal) - create);
        var ensureIdx = body.IndexOf("Platform.WebKitContextPin.EnsureConfigured(", StringComparison.Ordinal);
        var newIdx = body.IndexOf("new NativeWebView()", StringComparison.Ordinal);
        Assert.True(ensureIdx >= 0 && newIdx > ensureIdx, "EnsureConfigured must run before new NativeWebView()");
        Assert.Equal(1, WebKitContextPin.DocumentBrowserCacheModel);   // WEBKIT_CACHE_MODEL_DOCUMENT_BROWSER
    }
}
