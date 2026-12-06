using System;
using System.IO;
using System.Threading;
using ConditioningControlPanel.Services;
using Xunit;

namespace ConditioningControlPanel.Tests;

/// <summary>
/// ccp-bugs #1808: the ambient bubble hook ran on the UI thread, so during a UI stall every mouse
/// event on the PC waited on it ("can't click anything"). It now runs on its own thread, with a
/// cheap watchdog that reinstalls it if it ever goes quiet while the pointer moves.
/// </summary>
public class MouseHookOwnThreadTests
{
    [Theory]
    [InlineData(true, GlobalMouseHook.QuietMs, GlobalMouseHook.ReinstallGapMs, true)]       // moved, quiet, not recent: put it back
    [InlineData(false, 60_000, GlobalMouseHook.ReinstallGapMs, false)]                      // pointer still: silence is normal
    [InlineData(true, GlobalMouseHook.QuietMs - 1, GlobalMouseHook.ReinstallGapMs, false)]  // heard something just now
    [InlineData(true, 60_000, GlobalMouseHook.ReinstallGapMs - 1, false)]                   // reinstalled moments ago
    public void The_watchdog_reinstalls_only_a_hook_that_went_quiet_while_the_pointer_moved(
        bool moved, long sinceEvent, long sinceReinstall, bool expected)
        => Assert.Equal(expected, GlobalMouseHook.ShouldReinstall(moved, sinceEvent, sinceReinstall));

    [Fact]
    public void The_watchdog_looks_more_often_than_the_quiet_window()
        => Assert.True(GlobalMouseHook.WatchdogMs < GlobalMouseHook.QuietMs);

    [Fact]
    public void An_own_thread_hook_runs_its_thread_hooks_off_the_caller_and_ends_on_dispose()
    {
        int started = 0, exited = 0;
        using var exitedSignal = new ManualResetEventSlim(false);
        var hook = new GlobalMouseHook(ownThread: true)
        {
            HookThreadStarted = () => started = Environment.CurrentManagedThreadId,
            HookThreadExiting = () => { exited = Environment.CurrentManagedThreadId; exitedSignal.Set(); },
        };
        hook.Start();
        try
        {
            Assert.NotEqual(0u, hook.HookThreadId);
            Assert.NotEqual(0, started);
            Assert.NotEqual(Environment.CurrentManagedThreadId, started);
        }
        finally
        {
            hook.Dispose();
        }
        Assert.True(exitedSignal.Wait(3000), "the hook thread never ended after Dispose");
        Assert.Equal(started, exited);
        Assert.False(hook.IsInstalled);
        Assert.Equal(0u, hook.HookThreadId);
    }

    [Fact]
    public void A_stop_that_races_the_thread_start_is_not_lost()
    {
        for (int i = 0; i < 20; i++)
        {
            using var exitedSignal = new ManualResetEventSlim(false);
            var hook = new GlobalMouseHook(ownThread: true) { HookThreadExiting = () => exitedSignal.Set() };
            hook.Start();
            hook.Stop();
            Assert.True(exitedSignal.Wait(3000), $"run {i}: the hook thread outlived Stop");
        }
    }

    [Fact]
    public void The_ambient_bubble_hook_runs_on_its_own_thread_with_the_press_catcher()
    {
        var src = File.ReadAllText(Path.Combine(RepoRoot(), "ConditioningControlPanel", "Services", "BubbleService.cs"));
        Assert.Contains("_ambientHook = new Services.GlobalMouseHook(ownThread: true)", src);
        Assert.Contains("HookThreadStarted = BubblePressCatcher.EnsureCreated", src);
        Assert.Contains("HookThreadExiting = BubblePressCatcher.Destroy", src);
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
