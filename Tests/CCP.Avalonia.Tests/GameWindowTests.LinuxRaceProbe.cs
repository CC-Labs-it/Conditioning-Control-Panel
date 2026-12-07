using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed partial class GameWindowTests
{
    private const string SlowProbeBody = "sleep 30 &\nchild=$!\nprintf '%s %s\\n' \"$$\" \"$child\" > \"$1/pids.tmp\"\nmv \"$1/pids.tmp\" \"$1/pids\"\nwait \"$child\"\n";

    private static bool ProcessIsRunning(int pid)
    {
        try { var stat = File.ReadAllText($"/proc/{pid}/stat"); return stat[stat.LastIndexOf(')') + 2] != 'Z'; }
        catch (IOException) { return false; }
    }

    private static void KillPids(params int[] pids)
    { foreach (var pid in pids) if (pid != 0) try { Process.GetProcessById(pid).Kill(true); } catch { } }

    private static (string Dir, string Engine, string MainJs, string Args, string Started) MakeFakeRaceEngine()
    {
        var dir = Directory.CreateTempSubdirectory("ccp-race-probe-").FullName;
        var (engine, mainJs, args, started) = (Path.Combine(dir, "electron"), Path.Combine(dir, "main.js"), Path.Combine(dir, "args"), Path.Combine(dir, "started"));
        File.WriteAllText(mainJs, "");
        File.WriteAllText(engine, $"#!/bin/sh\ntouch '{started}'\nprintf '%s\\n' \"$@\" > '{args}'\nsleep 60\n");
        if (OperatingSystem.IsLinux()) File.SetUnixFileMode(engine, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return (dir, engine, mainJs, args, started);
    }

    [Theory, InlineData("--no-sandbox"), InlineData(null)]
    public void LinuxRaceProbe_TryLaunchPlacesNoSandboxBeforeMainJsAndOmitsWhenEmpty(string? probeArg) => RunGlassroad((_, _, _) =>
    {
        if (!OperatingSystem.IsLinux()) return;
        var (dir, engine, mainJs, argsFile, _) = MakeFakeRaceEngine();
        var oldProbe = LinuxRaceHost.ProbeEngine;
        string? seenScript = null, seenDir = null;
        LinuxRaceHost? host = null;
        try
        {
            LinuxRaceHost.ProbeEngine = (script, engineDir, _) => { seenScript = script; seenDir = engineDir; return Task.FromResult(probeArg); };
            var task = LinuxRaceHost.TryLaunchAsync(new GameWindow(), new Uri("http://127.0.0.1:1234/race"), engine, mainJs, CancellationToken.None);
            PumpUntil(() => task.IsCompleted);
            Assert.True(task.IsCompleted);
            host = task.GetAwaiter().GetResult();
            Assert.NotNull(host);
            Assert.Equal(Path.Combine(AppContext.BaseDirectory, "packaging", "linux", "rt-engine-check.sh"), seenScript);
            Assert.Equal(dir, seenDir);
            Assert.True(SpinWait.SpinUntil(() => File.Exists(argsFile) && new FileInfo(argsFile).Length > 0, 5000));
            Assert.Equal(probeArg == null ? new[] { "--ozone-platform=x11", mainJs } : new[] { "--ozone-platform=x11", "--no-sandbox", mainJs }, File.ReadAllLines(argsFile));
        }
        finally { host?.Dispose(); LinuxRaceHost.ProbeEngine = oldProbe; Directory.Delete(dir, true); }
    });

    [Fact]
    public void LinuxRaceProbe_FailingProbeMapsToStartFailedCard() => RunGlassroad((shell, _, _) =>
    {
        if (!OperatingSystem.IsLinux()) return;
        var (dir, engine, mainJs, _, started) = MakeFakeRaceEngine();
        var (oldLaunch, oldProbe) = (GameWindow.LaunchRaceShell, LinuxRaceHost.ProbeEngine);
        var (oldHandle, oldSet) = (NativeWindowOwner.HandleForTests, NativeWindowOwner.SetForTests);
        var lifetimeField = typeof(Application).GetField("_applicationLifetime", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var oldLifetime = lifetimeField.GetValue(Application.Current);
        try
        {
            // The late card must still get the panel owner (WPF GlassroadHostService.cs:118 OwnedByMainWindow).
            NativeWindowOwner.HandleForTests = _ => new PlatformHandle(new IntPtr(42), "HWND");
            NativeWindowOwner.SetForTests = (_, _) => true;
            lifetimeField.SetValue(Application.Current, new ClassicDesktopStyleApplicationLifetime { MainWindow = shell, ShutdownMode = ShutdownMode.OnExplicitShutdown });
            shell.Show();   // the owner link is live only while the panel is up
            GameWindow.UseLinuxRaceCard = () => true;
            LinuxRaceHost.ProbeEngine = async (_, _, _) => { await Task.Delay(20); throw new IOException("missing licence"); };
            GameWindow.LaunchRaceShell = (w, u, ct) => LinuxRaceHost.TryLaunchAsync(w, u, engine, mainJs, ct);
            var w = GameWindow.Launch(GameWindow.GlassroadId)!;
            PumpUntil(() => w.RaceLaunchPending.IsCompleted);
            Assert.True(w.RaceLaunchPending.IsCompleted && w.IsVisible && w.RaceShell == null && LinuxRaceHost.Current == null && !File.Exists(started));
            Assert.Equal(Loc.Get("rt_engine_start_failed"), w.RaceStatus.Text);
            Assert.True(w.JustDropOwnerLinked);
        }
        finally
        {
            (GameWindow.LaunchRaceShell, LinuxRaceHost.ProbeEngine) = (oldLaunch, oldProbe);
            (NativeWindowOwner.HandleForTests, NativeWindowOwner.SetForTests) = (oldHandle, oldSet);
            lifetimeField.SetValue(Application.Current, oldLifetime);
            Directory.Delete(dir, true);
        }
    });

    [Fact]
    public void LinuxRaceHost_ProbeScriptShipsInBuildOutput()
    {
        if (OperatingSystem.IsLinux()) Assert.True(File.Exists(LinuxRaceHost.ProbeScriptPath), LinuxRaceHost.ProbeScriptPath);
    }

    [Fact]
    public void LinuxRaceProbe_PanicWinsOverSlowProbeWithoutErrorCard() => RunGlassroad((_, _, _) =>
    {
        if (!OperatingSystem.IsLinux()) return;
        var (dir, engine, mainJs, _, started) = MakeFakeRaceEngine();
        var (slowScript, pidsFile) = (Path.Combine(dir, "slow-check.sh"), Path.Combine(dir, "pids"));
        File.WriteAllText(slowScript, SlowProbeBody);
        var (oldLaunch, oldProbe) = (GameWindow.LaunchRaceShell, LinuxRaceHost.ProbeEngine);
        int helper = 0, child = 0;
        try
        {
            GameWindow.UseLinuxRaceCard = () => true;
            LinuxRaceHost.ProbeEngine = (_, engineDir, ct) => LinuxRaceHost.ProbeEngineAsync(slowScript, engineDir, ct);
            GameWindow.LaunchRaceShell = (w, u, ct) => LinuxRaceHost.TryLaunchAsync(w, u, engine, mainJs, ct);
            var w = GameWindow.Launch(GameWindow.GlassroadId)!;
            Assert.True(SpinWait.SpinUntil(() => File.Exists(pidsFile), 4000));
            var pids = File.ReadAllText(pidsFile).Trim().Split(' ');
            (helper, child) = (int.Parse(pids[0]), int.Parse(pids[1]));
            Assert.True(GameWindow.IsAnyOpen());
            PanicSurfaces.All.Single(x => x.Id == "games").Stop(null!);
            // Well under the probe's 6 s deadline: panic cancels the check instead of waiting it out.
            PumpUntil(() => w.RaceLaunchPending.IsCompleted, 3000);
            Assert.True(w.RaceLaunchPending.IsCompleted && !GameWindow.IsAnyOpen() && !w.IsVisible && LinuxRaceHost.Current == null && !File.Exists(started));
            Assert.True(SpinWait.SpinUntil(() => !ProcessIsRunning(helper) && !ProcessIsRunning(child), 4000));
        }
        finally { (GameWindow.LaunchRaceShell, LinuxRaceHost.ProbeEngine) = (oldLaunch, oldProbe); KillPids(child, helper); Directory.Delete(dir, true); }
    });
}
