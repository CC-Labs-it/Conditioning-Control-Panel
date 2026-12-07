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
        finally { (WebProcessMemoryGuard.WebProcesses, WebProcessMemoryGuard.MemoryKb, WebProcessMemoryGuard.Kill) = (processes, memory, kill); }
    }

    [Fact]
    public void WebMemoryGuard_CountsSwapWithResidentMemory()
    {
        Assert.Equal(12_000L + 24_000L, WebProcessMemoryGuard.ParseStatusKb(new[] { "Name:\tWebKitWebProces", "VmRSS:\t   12000 kB", "VmSwap:\t   24000 kB" }));
        Assert.Null(WebProcessMemoryGuard.ParseStatusKb(new[] { "Name:\tzombie" }));
    }

    [Fact]
    public void Breakout_WebProcessFailureClosesTheWindow() => Run((_, launcher) =>
    {
        launcher.Hide();
        var window = GameWindow.Launch("breakoutdemo")!;
        Dispatcher.UIThread.RunJobs();
        Assert.True(window.IsVisible);
        window.Web.OnBrowserProcessFailed();
        Dispatcher.UIThread.RunJobs();
        Assert.False(window.IsVisible);
    });
}
