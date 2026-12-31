using System;
using System.IO;
using System.Runtime.CompilerServices;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Port 7.2 fix wave, lane B: this head's Remote Control end paths follow main 4adc4c476 + 2a712d9da
/// through Core RemoteWearer (the rules are tested in CCP.Core.Tests/RemoteRelayTests). Pinned here: the
/// crash heal runs at launch AFTER Lockdown's own recovery, the relay builds with Core's executor and stop
/// (so every end path reaches RemoteWearer), and the leash cut drops the unpushed leash time.</summary>
public sealed class RemoteWearerWiringTests
{
    [Fact]
    public void The_crash_heal_runs_after_lockdowns_recovery()
    {
        // Row B146: the order lives in Core's callable launch sequence (run for real in CCP.Core.Tests
        // RecoveryRuleRemoteTests), which the app calls at launch.
        var app = File.ReadAllText(Path.Combine(RepoRoot(), "CCP.Avalonia", "App.axaml.cs"));
        Assert.Contains("LaunchSafetyRecovery.Run();", app);
        var run = File.ReadAllText(Path.Combine(RepoRoot(), "CCP.Core", "Services", "Settings", "LaunchSafetyRecovery.cs"));
        int recover = run.IndexOf("LockdownService.RecoverIfNeeded();", StringComparison.Ordinal);
        int heal = run.IndexOf("RemoteWearer.HealOnLaunch();", StringComparison.Ordinal);
        Assert.True(recover > 0 && heal > recover, "RemoteWearer.HealOnLaunch must run after LockdownService.RecoverIfNeeded");
    }

    [Fact]
    public void The_relay_runs_cores_executor_and_stop_so_every_end_path_hands_back()
    {
        var tab = File.ReadAllText(Path.Combine(RepoRoot(), "CCP.Avalonia", "Views", "Tabs", "RemoteControlTabView.axaml.cs"));
        // The head intercepts pause_session and stop_session (they need the shell); every other verb falls through to Core.
        Assert.Contains("Relay = NewRelay();", tab);
        Assert.Contains("ExecuteRemoteCommand, RemoteCommands.StopEffects", tab);
        var exec = tab.Substring(tab.IndexOf("internal static string? ExecuteRemoteCommand(", StringComparison.Ordinal));
        exec = exec.Substring(0, exec.IndexOf("\n        }", StringComparison.Ordinal));
        // The Chaster head books an overlapping video attempt, then always runs Core's executor and returns its reason.
        Assert.EndsWith("return Platform.ChasterHead.ExecuteRemote(action, parameters);", exec.TrimEnd());
        var head = File.ReadAllText(Path.Combine(RepoRoot(), "CCP.Avalonia", "Platform", "ChasterHead.cs"));
        var run = head.Substring(head.IndexOf("internal static string? ExecuteRemote(", StringComparison.Ordinal));
        run = run.Substring(0, run.IndexOf("\n    }", StringComparison.Ordinal));
        Assert.Contains("var reason = RemoteCommands.Execute(action, parameters);", run);
        Assert.EndsWith("return reason;", run.TrimEnd());
        Assert.DoesNotContain("return null", run);
        var commands = File.ReadAllText(Path.Combine(RepoRoot(), "CCP.Core", "Services", "RemoteControl", "RemoteCommands.cs"));
        var stop = commands.Substring(commands.IndexOf("public static void StopEffects(bool force", StringComparison.Ordinal));
        Assert.Contains("Remote.RemoteWearer.ReleaseSafetyState();", stop);
        Assert.DoesNotContain("s.StrictLockEnabled = false;", stop);
    }

    [Fact]
    public void The_leash_cut_drops_the_unpushed_leash_time()
    {
        var leash = File.ReadAllText(Path.Combine(RepoRoot(), "CCP.Avalonia", "Platform", "LeashHead.cs"));
        Assert.Contains("ChasterHead.Service?.DropUnpushedLeash()", leash);
        Assert.DoesNotContain("DropUnpushedLeashBookings() => false", leash);
    }

    private static string RepoRoot([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));
}
