using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Haptics;
using ConditioningControlPanel.Services.Haptics.Core;
using ConditioningControlPanel.Services.Remote;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Review Y7 (row B29): the last stop a fail-fast exit or a terminating crash makes for the toys is one bounded
/// attempt. A stop that hangs returns within the limit, a stop that throws is swallowed, and a quick stop runs.
/// The helper's tests use stand-in stops; the order test swaps the process-wide haptics, so the class runs alone.
/// </summary>
[Collection(RunsAloneCollection.Name)]
public sealed class ToyLastStopTests
{
    [Fact]
    public void Volume_restore_starts_while_the_toy_stop_is_still_waiting()
    {
        using var release = new ManualResetEventSlim();
        using var restored = new ManualResetEventSlim();
        var pending = ToyLastStop.Begin(() => release.Wait(), () => restored.Set());
        try { Assert.True(restored.Wait(TimeSpan.FromSeconds(5))); }
        finally { release.Set(); Assert.True(pending.Finish(10000)); }
    }

    [Fact]
    public void A_stop_that_hangs_returns_within_the_limit()
    {
        using var never = new ManualResetEventSlim(false);
        var clock = Stopwatch.StartNew();
        // Row C32: run as a task with a 10 s wait, so a last stop that went back to an unbounded wait FAILS here
        // instead of hanging the suite; the bound allows a loaded machine 1000 ms more.
        var run = System.Threading.Tasks.Task.Run(() => ToyLastStop.TryStop(() => never.Wait(), ToyLastStop.LimitMs));
        try
        {
            Assert.True(run.Wait(TimeSpan.FromSeconds(10)), "the last stop never returned");
            Assert.False(run.Result);
            Assert.InRange(clock.ElapsedMilliseconds, 0, ToyLastStop.LimitMs + 1400);
        }
        finally { never.Set(); }   // let the parked background thread end
    }

    [Fact]
    public void A_stop_that_throws_is_swallowed()
    {
        Assert.True(ToyLastStop.TryStop(() => throw new InvalidOperationException("toy gone"), ToyLastStop.LimitMs));
    }

    [Fact]
    public void A_quick_stop_runs_and_the_limit_is_short()
    {
        var ran = 0;
        Assert.True(ToyLastStop.TryStop(() => Interlocked.Increment(ref ran), ToyLastStop.LimitMs));
        Assert.Equal(1, ran);
        Assert.InRange(ToyLastStop.LimitMs, 100, 1000);
    }

    /// <summary>Row C4: the real last stop runs the mixer's exit stop even when the remote stop hangs on its
    /// driver's lock (held here by the test, as a frozen or crashing thread would hold it).</summary>
    [Fact]
    public void The_mixer_stop_runs_even_while_the_remote_stop_hangs()
    {
        var prevRemote = RemoteCommands.RemoteHaptics;
        var prevHaptics = CoreHaptics.Service;
        var haptics = new HapticService(new HapticSettings());
        var remote = new CoreRemoteHapticDriver(() => 1.0, TimeProvider.System) { Sink = _ => null };
        var remoteLock = typeof(CoreRemoteHapticDriver).GetField("_gate", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(remote)!;
        RemoteCommands.RemoteHaptics = remote;
        CoreHaptics.Service = haptics;
        Monitor.Enter(remoteLock);
        try
        {
            ToyLastStop.Run();
            var draining = (bool)typeof(HapticMixer).GetField("_draining", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(haptics.Mixer)!;
            Assert.True(draining, "the mixer's exit stop never ran");
        }
        finally
        {
            Monitor.Exit(remoteLock);   // the parked remote stop finishes on its own thread
            RemoteCommands.RemoteHaptics = prevRemote;
            CoreHaptics.Service = prevHaptics;
            haptics.Dispose();
        }
    }

    /// <summary>Row C4: a SOURCE SCAN that pins the two call sites (the helper's tests above would pass with both
    /// removed): a terminating crash and the lock card dead-man switch's kill each run the last stop, the kill
    /// before it ends the process.</summary>
    [Fact]
    public void A_terminating_crash_and_the_dead_man_kill_both_run_the_last_stop()
    {
        var crash = Read("CCP.Avalonia/Platform/CrashLog.cs");
        var handler = crash.IndexOf("AppDomain.CurrentDomain.UnhandledException +=", StringComparison.Ordinal);
        Assert.True(handler >= 0, "the domain fault handler is gone");
        var body = crash.Substring(handler, crash.IndexOf(";", handler, StringComparison.Ordinal) + 1 - handler);
        // Row C45: the handler goes through OnDomainFault (the stop starts before the report, see the test below),
        // and the render-failure exit's backstop goes through Backstop (a last stop before its fail-fast).
        Assert.Contains("OnDomainFault(e, ev => Current?.DomainFault(ev, LogPipeline.WriteSessionFooter));", body);
        Assert.Contains("() => Backstop(() => Environment.FailFast(\"Unrecoverable render failure\")), 5000);", crash);

        var deadMan = Read("CCP.Avalonia/Platform/LockCardDeadManSwitch.cs");
        var kill = deadMan.IndexOf("private static void Kill(string message)", StringComparison.Ordinal);
        Assert.True(kill >= 0, "the dead-man kill is gone");
        var killBody = deadMan.Substring(kill, deadMan.IndexOf("\n    }\n", kill, StringComparison.Ordinal) - kill);
        var stop = killBody.IndexOf("ToyLastStop.Run();", StringComparison.Ordinal);
        Assert.True(stop >= 0, "the dead-man kill no longer stops the toys");
        Assert.True(stop < killBody.IndexOf("Environment.FailFast(message);", StringComparison.Ordinal), "the toys must stop before the process ends");
        Assert.Contains("internal static Action<string> ProcessKill { get; set; } = Kill;", deadMan);
    }

    /// <summary>Row C45: on a terminating fault the toys' last stop STARTS before the crash report is written and
    /// runs while the report is still being written. The report here blocks on a gate the test opens only after it
    /// has seen the stop start; the five-second waits are failure guards, not timings.</summary>
    [Fact]
    public void A_terminating_fault_starts_the_toy_stop_while_the_report_is_still_written()
    {
        var prev = ToyLastStop.Stop;
        using var started = new ManualResetEventSlim(false);
        using var reportGate = new ManualResetEventSlim(false);
        var reportReturned = 0;
        ToyLastStop.Stop = () => started.Set();
        try
        {
            var fault = new Thread(() => CrashLog.OnDomainFault(new UnhandledExceptionEventArgs(new InvalidOperationException("crash"), true),
                _ => { reportGate.Wait(); Interlocked.Exchange(ref reportReturned, 1); }))
            { IsBackground = true };
            fault.Start();

            Assert.True(started.Wait(TimeSpan.FromSeconds(5)), "the toy stop did not start while the report was blocked");
            Assert.Equal(0, Volatile.Read(ref reportReturned));   // the report is still blocked on its gate
            reportGate.Set();
            Assert.True(fault.Join(TimeSpan.FromSeconds(5)));
            Assert.Equal(1, Volatile.Read(ref reportReturned));
        }
        finally
        {
            reportGate.Set();
            ToyLastStop.Stop = prev;
        }
    }

    /// <summary>Row C61: a fault that does NOT end the process writes its report and never stops the toys (the session
    /// goes on).</summary>
    [Fact]
    public void A_fault_that_does_not_end_the_process_never_stops_the_toys()
    {
        var prev = ToyLastStop.Stop;
        var stops = 0;
        var reports = 0;
        ToyLastStop.Stop = () => Interlocked.Increment(ref stops);
        try
        {
            CrashLog.OnDomainFault(new UnhandledExceptionEventArgs(new InvalidOperationException("not fatal"), false),
                _ => Interlocked.Increment(ref reports));
            Assert.Equal(1, Volatile.Read(ref reports));
            Assert.Equal(0, Volatile.Read(ref stops));
        }
        finally { ToyLastStop.Stop = prev; }
    }

    /// <summary>Row C45: the render-failure exit's backstop sends the toys one last stop before its fail-fast.</summary>
    [Fact]
    public void The_render_failure_backstop_stops_the_toys_before_it_fails_fast()
    {
        var prev = ToyLastStop.Stop;
        var order = new System.Collections.Concurrent.ConcurrentQueue<string>();
        ToyLastStop.Stop = () => order.Enqueue("toys");
        try
        {
            CrashLog.Backstop(() => order.Enqueue("fail-fast"));
            Assert.Equal(new[] { "toys", "fail-fast" }, order);
        }
        finally { ToyLastStop.Stop = prev; }
    }

    /// <summary>Row B212: the factory reset's exit sends the toys one bounded last stop on the exit thread before
    /// the exit, and one on the backstop thread before it ends the process. Stand-in exit and kill; the five-second
    /// waits are failure guards, not timings.</summary>
    [Fact]
    public void The_factory_reset_exit_stops_the_toys_before_it_exits_and_before_its_backstop_kills()
    {
        var prev = ToyLastStop.Stop;
        var stops = 0;
        int atExit = -1, atKill = -1;
        using var exited = new ManualResetEventSlim(false);
        using var killed = new ManualResetEventSlim(false);
        ToyLastStop.Stop = () => Interlocked.Increment(ref stops);
        try
        {
            ConditioningControlPanel.Avalonia.Views.Controls.AppSettings.DataSettingsSection.ExitAfterReset(
                exit: _ => { Volatile.Write(ref atExit, Volatile.Read(ref stops)); exited.Set(); },
                terminate: _ => { Volatile.Write(ref atKill, Volatile.Read(ref stops)); killed.Set(); },
                graceMs: 0);
            Assert.True(exited.Wait(TimeSpan.FromSeconds(5)), "the exit never ran");
            Assert.True(killed.Wait(TimeSpan.FromSeconds(5)), "the backstop never ran");
            Assert.True(Volatile.Read(ref atExit) >= 1, "the exit ran before any toy stop");
            Assert.True(Volatile.Read(ref atKill) >= 1, "the backstop ended the process before any toy stop");
            Assert.Equal(2, Volatile.Read(ref stops));   // one on each thread
        }
        finally { ToyLastStop.Stop = prev; }

        var reset = Read("CCP.Avalonia/Views/Controls/AppSettings/DataSettingsSection.axaml.cs");
        var perform = reset.Substring(reset.IndexOf("private bool PerformFactoryReset(out string failure)", StringComparison.Ordinal));
        perform = perform.Substring(0, perform.IndexOf("return true;   // back to the UI pump", StringComparison.Ordinal));
        Assert.Contains("ExitAfterReset();", perform);
        Assert.DoesNotContain("UiThreadExit.Begin(", perform);
    }

    private static string Read(string file) =>
        File.ReadAllText(Path.Combine(RepoRoot(), file)).ReplaceLineEndings("\n");

    private static string RepoRoot([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));
}
