using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services.LocalLlm;
using ConditioningControlPanel.Tests;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Real processes, mostly Linux only: sh and sleep stand in for the server. Alone: the proxy is process-wide.</summary>
[Collection(RunsAloneCollection.Name)]
public sealed class LocalEngineProcessHostTests : IDisposable
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);
    private readonly string _folder = Directory.CreateTempSubdirectory("ccp-engine-").FullName;
    private string RecordPath => Path.Combine(_folder, "running.json");

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static EngineLaunch Shell(string script, string folder, params (string, string)[] env) => new("/bin/sh", new[] { "-c", script },
        env.ToDictionary(e => e.Item1, e => e.Item2), folder, new Uri("http://127.0.0.1:9/"));

    [Fact]
    public async Task PassesTheLaunchOnAndKeepsABoundedTailOfBothPipes()
    {
        if (!OperatingSystem.IsLinux()) return;
        // Far more than a pipe holds: an undrained one would block the loop for ever.
        var server = new LocalEngineProcessHost(RecordPath).Start(Shell(
            "i=0; while [ $i -lt 20000 ]; do echo line $i; echo error $i >&2; i=$((i+1)); done; "
            + "while [ ! -e seen ]; do echo \"$KEY in $PWD\"; echo end >&2; sleep 0.05; done; exit 3",
            _folder, ("KEY", "secret")));
        // The markers repeat until both pipes are drained: either one can be thousands of lines behind the other.
        await Until(() => server.OutputTail.Contains("secret in " + _folder) && server.OutputTail.Contains("end"), TimeSpan.FromSeconds(30));
        File.WriteAllText(Path.Combine(_folder, "seen"), "");
        Assert.Equal(3, await server.Exited.WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.Equal(40, server.OutputTail.Count);
    }

    [Fact]
    public async Task AServerThatIgnoresTheStopIsKilledWithItsChildren()
    {
        if (!OperatingSystem.IsLinux()) return;
        var server = new LocalEngineProcessHost(RecordPath).Start(Shell("trap '' TERM; sleep 300 & echo $$ $!; while :; do sleep 1; done", _folder));
        var pids = await PidsFrom(() => server.OutputTail.FirstOrDefault());
        var clock = Stopwatch.StartNew();
        await server.StopAsync(TimeSpan.FromMilliseconds(300)).WaitAsync(Patience);
        Assert.InRange(clock.ElapsedMilliseconds, 290, 5000);
        await AllGone(pids);
    }

    [Fact]
    public async Task AStopRightAfterTheStartWorks()
    {
        if (!OperatingSystem.IsLinux()) return;
        for (int i = 0; i < 20; i++)
            await new LocalEngineProcessHost(RecordPath).Start(Shell("sleep 300", _folder)).StopAsync(TimeSpan.Zero).WaitAsync(Patience);
    }

    [Fact]
    public async Task APoliteServerGetsTheChanceToStopItself()
    {
        if (!OperatingSystem.IsLinux()) return;
        var server = new LocalEngineProcessHost(RecordPath).Start(Shell("trap 'exit 7' TERM; echo up; while :; do sleep 0.05; done", _folder));
        await Until(() => server.OutputTail.Count > 0);
        await server.StopAsync(Patience).WaitAsync(Patience);
        Assert.Equal(7, await server.Exited);
    }

    [Fact]
    public async Task TheServerAndItsChildrenDieWhenTheAppIsKilled()
    {
        if (!OperatingSystem.IsLinux()) return;
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "SingleInstanceProbe", "CCP.Avalonia"))
        { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true };
        foreach (var arg in new[] { "engine", RecordPath, "/bin/sh", "-c", "trap '' TERM; sleep 300 & echo $$ $!; while :; do sleep 1; done" })
            start.ArgumentList.Add(arg);
        using var app = Process.Start(start)!;
        var servers = Array.Empty<LocalEngineProcessHost.Identity?>();
        try
        {
            var line = await app.StandardOutput.ReadLineAsync().WaitAsync(Patience);
            var pids = await PidsFrom(() => line);
            servers = pids.Select(LocalEngineProcessHost.Identify).ToArray();
            Assert.All(servers, server => Assert.NotNull(server));
            app.Kill();   // SIGKILL, this process only
            await app.WaitForExitAsync().WaitAsync(Patience);
            await AllGone(pids);
        }
        finally
        {
            if (!app.HasExited) app.Kill();
            foreach (var server in servers)   // a failed run must not leave them behind
                if (server != null && LocalEngineProcessHost.Identify(server.Pid) == server)
                    using (var left = Process.GetProcessById(server.Pid)) left.Kill();
        }
    }

    [Fact]
    public async Task ALeftoverIsKilledOnlyWhenItsWholeIdentityMatches()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var leftover = Process.Start(new ProcessStartInfo("/usr/bin/setsid") { ArgumentList = { "/bin/sleep", "300" } })!;
        using var otherApp = Process.Start("/bin/sleep", "300");
        try
        {
            await Until(() => LocalEngineProcessHost.Identify(leftover.Id)?.Executable.EndsWith("setsid", StringComparison.Ordinal) == false);
            var identity = LocalEngineProcessHost.Identify(leftover.Id)!;
            var host = new LocalEngineProcessHost(RecordPath);
            var gone = identity with { Started = 1 };
            var running = LocalEngineProcessHost.Identify(otherApp.Id);
            foreach (var other in new LocalEngineProcessHost.Record[]
                { new(identity with { Started = identity.Started + 1 }, gone), new(identity with { Executable = "/opt/other" }, gone), new(identity, running) })
            {
                File.WriteAllText(RecordPath, JsonSerializer.Serialize(other));
                Assert.False(host.KillLeftover());
                Assert.False(leftover.HasExited);
            }
            File.WriteAllText(RecordPath, "not json");
            Assert.False(host.KillLeftover());

            File.WriteAllText(RecordPath, JsonSerializer.Serialize(new LocalEngineProcessHost.Record(identity, gone)));
            Assert.True(host.KillLeftover());
            await leftover.WaitForExitAsync().WaitAsync(Patience);
            Assert.False(File.Exists(RecordPath));
        }
        finally { foreach (var process in new[] { leftover, otherApp }) if (!process.HasExited) process.Kill(); }
    }

    [Fact]
    public async Task AReadyServerIsRecordedUntilItIsGone()
    {
        if (!OperatingSystem.IsLinux()) return;
        var server = new LocalEngineProcessHost(RecordPath).Start(Shell("echo $$; while :; do sleep 0.05; done", _folder));
        var pid = (await PidsFrom(() => server.OutputTail.FirstOrDefault()))[0];
        server.MarkReady();
        var recorded = JsonSerializer.Deserialize<LocalEngineProcessHost.Record>(File.ReadAllText(RecordPath));
        Assert.Equal(new LocalEngineProcessHost.Record(LocalEngineProcessHost.Identify(pid)!, LocalEngineProcessHost.Identify(Environment.ProcessId)), recorded);
        await server.StopAsync(TimeSpan.Zero).WaitAsync(Patience);
        Assert.False(File.Exists(RecordPath));
    }

    [Fact]
    public async Task WindowsJobObjectStopsTheServerAndItsChildren()
    {
        if (!OperatingSystem.IsWindows()) return;
        var cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        var launch = new EngineLaunch(cmd, new[] { "/c", "start /b ping -n 60 127.0.0.1 >nul & ping -n 60 127.0.0.1 >nul" },
            new Dictionary<string, string>(), _folder, new Uri("http://127.0.0.1:9/"));
        var server = new LocalEngineProcessHost(RecordPath).Start(launch);
        await server.StopAsync(TimeSpan.Zero).WaitAsync(Patience);
        Assert.True(server.Exited.IsCompleted);
    }

    [Fact]
    public Task HealthChecksNeverGoThroughTheProxy() => WithTheAppsEngineBehindAProxy(() => Task.CompletedTask);

    [Fact]
    public async Task AppExitStopsTheEngineInItsOwnTryBlock()
    {
        await WithTheAppsEngineBehindAProxy(() =>
        {
            LocalAiHead.StopOnExit();
            Assert.Equal(EngineState.Stopped, LocalAiHead.Supervisor.Status.State);
            return Task.CompletedTask;
        });
        var source = File.ReadAllText(Path.Combine(SourceRoots.RepoRoot, "CCP.Avalonia", "App.axaml.cs"));
        Assert.Contains("try { Platform.LocalAiHead.StopOnExit(); }",
            source[source.IndexOf("private void OnDesktopExit", StringComparison.Ordinal)..]);
    }

    /// <summary>StopOnExit also saves that a running stress test was no crash (LocalAiManagerTests, "exit").</summary>
    [Fact]
    public Task AFactoryResetStopsLocalAiBeforeItExits() => WithTheAppsEngineBehindAProxy(async () =>
    {
        var atExit = new TaskCompletionSource<EngineState>();
        ConditioningControlPanel.Avalonia.Views.Controls.AppSettings.DataSettingsSection.ExitAfterReset(
            exit: _ => atExit.SetResult(LocalAiHead.Supervisor.Status.State), terminate: _ => { });
        Assert.Equal(EngineState.Stopped, await atExit.Task.WaitAsync(Patience));
    });

    /// <summary>Both routes of a panic: the surface, and the watchdog's fallback for a UI thread that hangs.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public Task APanicStopsTheRealEngineProcess(bool fallback) => AvaloniaTestDispatcher.RunAsync(() => WithTheAppsEngineBehindAProxy(async () =>
    {
        var record = Path.Combine(ConditioningControlPanel.CorePaths.UserData, "engines", "running.json");
        await Until(() => File.Exists(record));
        // Only the pid: this health server answers before the shell has become the engine, so the recorded path can be the shell's.
        var pid = JsonSerializer.Deserialize<LocalEngineProcessHost.Record>(File.ReadAllText(record))!.Server.Pid;
        Assert.NotNull(LocalEngineProcessHost.Identify(pid));

        if (fallback) await PanicLeftoversTests.RunRealTeardownAsync();
        else PanicSurfaces.All.Single(s => s.Id == "local-ai").Stop(null);
        await Until(() => LocalAiHead.Supervisor.Status.State == EngineState.Stopped);
        await AllGone([pid]);
    }));

    /// <summary>The app's own supervisor with a real process, a real health server and a proxy that answers nothing.</summary>
    private static async Task WithTheAppsEngineBehindAProxy(Func<Task> whenReady)
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var health = new Uri($"http://127.0.0.1:{((IPEndPoint)probe.LocalEndpoint).Port}/");
        probe.Stop();
        using var server = new HttpListener { Prefixes = { health.AbsoluteUri } };
        server.Start();
        _ = Task.Run(async () => { try { while (true) (await server.GetContextAsync()).Response.Close(); } catch (Exception) { /* closed */ } });

        var proxy = HttpClient.DefaultProxy;
        HttpClient.DefaultProxy = new WebProxy("http://127.0.0.1:9");
        try
        {
            var launch = OperatingSystem.IsWindows()
                ? new EngineLaunch(Path.Combine(Environment.SystemDirectory, "ping.exe"), new[] { "-n", "300", "127.0.0.1" }, new Dictionary<string, string>(), Path.GetTempPath(), health)
                : new EngineLaunch("/bin/sleep", new[] { "300" }, new Dictionary<string, string>(), Path.GetTempPath(), health);
            Assert.Equal(EngineState.Ready, (await LocalAiHead.Supervisor.StartAsync(launch).WaitAsync(Patience)).State);
            await whenReady();
        }
        finally
        {
            HttpClient.DefaultProxy = proxy;
            await LocalAiHead.Supervisor.StopAsync().WaitAsync(Patience);
        }
    }

    private static async Task<int[]> PidsFrom(Func<string?> line)
    {
        await Until(() => line() != null);
        return line()!.Split(' ').Select(int.Parse).ToArray();
    }

    // A zombie has no exe link any more, so it counts as gone.
    private static Task AllGone(IEnumerable<int> pids) => Until(() => pids.All(pid => LocalEngineProcessHost.Identify(pid) == null));

    private static async Task Until(Func<bool> done, TimeSpan? patience = null)
    {
        using var limit = new CancellationTokenSource(patience ?? Patience);
        while (!done()) await Task.Delay(20, limit.Token);
    }
}
