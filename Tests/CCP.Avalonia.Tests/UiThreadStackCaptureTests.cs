using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using ConditioningControlPanel.Avalonia.Platform;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF Tests/UiThreadStackCaptureTests.cs on this head: on Windows the pinned ClrMD snapshot resolves at
/// run time and names a parked thread's frames; on Linux the report carries the one line that says why it cannot.</summary>
public class UiThreadStackCaptureTests
{
    public UiThreadStackCaptureTests() => UiThreadStacks.ResetAbandonedLatchForTests();

    [Fact]
    public void LinuxNamesWhyThereIsNoStack()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("Linux line; Windows captures the stack");
        var text = UiThreadStacks.CaptureWithBudget(1, 90_000);
        if (OperatingSystem.IsMacOS())
        {
            Assert.StartsWith(MacThreadFacts.Unavailable, text);
            Assert.Contains(" threads in all", text);
            Assert.DoesNotContain("Linux", text);
            return;
        }
        Assert.StartsWith(UiThreadStacks.LinuxUnavailable, text);
        Assert.Contains(" threads in all", text);   // the kernel's account of the threads stands in for the stack
    }

    [Fact]
    public void AnAbandonedCaptureLatchesSoTheSessionNeverStacksSnapshots()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows only: the snapshot is a Windows API");
        Assert.Contains("budget", UiThreadStacks.CaptureWithBudget(Environment.CurrentManagedThreadId, 0));
        Assert.Contains("skipped", UiThreadStacks.CaptureWithBudget(Environment.CurrentManagedThreadId, 90_000));
    }

    [Fact]
    public void AnUnknownThreadIdDegradesInsteadOfThrowing()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows only: the snapshot is a Windows API");
        var text = UiThreadStacks.CaptureWithBudget(-1, 90_000);
        Assert.Contains("not present in the snapshot", text);
    }

    [Fact]
    public void ASnapshotYieldsAParkedThreadsManagedFrames()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows only: the snapshot is a Windows API");
        using var release = new ManualResetEvent(false);
        using var entered = new ManualResetEvent(false);
        uint osThreadId = 0;
        var parked = new Thread(() => ParkedInAKnownFrame(release, entered, ref osThreadId)) { IsBackground = true, Name = "ParkedTarget" };
        parked.Start();
        try
        {
            var deadline = Stopwatch.StartNew();
            Assert.True(entered.WaitOne(10_000), "target never entered the named frame");
            using var process = Process.GetCurrentProcess();
            while (true)
            {
                // Entry AND an OS kernel wait, so the walk never meets a moving transition (WPF flakes.md, 2026-10-13).
                process.Refresh();
                using var native = process.Threads.Cast<ProcessThread>().First(t => t.Id == osThreadId);
                if ((parked.ThreadState & System.Threading.ThreadState.WaitSleepJoin) != 0
                    && native.ThreadState == System.Diagnostics.ThreadState.Wait) break;
                Assert.True(deadline.ElapsedMilliseconds < 10_000, "target thread never parked in the kernel");
                Thread.Yield();
            }

            var text = UiThreadStacks.CaptureWithBudget(parked.ManagedThreadId, 90_000);
            Assert.Contains(nameof(ParkedInAKnownFrame), text);
            Assert.Contains("UI thread", text);
        }
        finally
        {
            release.Set();
            parked.Join();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ParkedInAKnownFrame(ManualResetEvent release, ManualResetEvent entered, ref uint osThreadId)
    {
        osThreadId = GetCurrentThreadId();
        entered.Set();
        release.WaitOne();
        GC.KeepAlive(entered);
    }

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();
}
