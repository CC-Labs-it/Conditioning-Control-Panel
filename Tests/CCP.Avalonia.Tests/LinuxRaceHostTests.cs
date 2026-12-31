using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Controls.Fx;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Services.Race;
using Newtonsoft.Json.Linq;
using Serilog.Core;
using Serilog.Events;
using Xunit;
namespace CCP.Avalonia.Tests;
[Collection(RunsAloneCollection.Name)]
public sealed class LinuxRaceHostTests
{
    internal static Process StartCat(string program = "/bin/cat") => Process.Start(new ProcessStartInfo("/usr/bin/setsid", program) { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true })!;
    [Theory, InlineData(true), InlineData(false)]
    public void EscapeDeliveryHasOneSourceAndDeduplicatesBySequence(bool x11Source)
    {
        long last = 0;
        Assert.Equal(new[] { !x11Source, false, !x11Source }, Array.ConvertAll(new long[] { 1, 1, 2 }, seq => RaceShellProtocol.AcceptEscape(ref last, seq, x11Source)));
    }
    [Fact]
    public void ProtocolRejectsMalformedAndUnboundedFrames()
    {
        Assert.ThrowsAny<Exception>(() => RaceShellProtocol.Parse("[]"));
        Assert.Throws<FormatException>(() => RaceShellProtocol.Parse(new string(' ', 65537)));
        Assert.Equal("ready", (string?)RaceShellProtocol.Parse("{\"type\":\"ready\"}")["type"]);
    }

    [Fact]
    public void ConfigureShellEnvironment_ScrubsElectronRunAsNodeAndInjectsConditionalGpuOffload()
    {
        var dualNvidia = new RenderBudget.LinuxHardwareCapabilities(
            SkiaSoftware: false,
            SoftwareWebKitOrGlEnv: false,
            Gpus: new[]
            {
                new RenderBudget.LinuxGpuDevice("card0", 0x1002, 0x13c0, BootVga: false),
                new RenderBudget.LinuxGpuDevice("card1", 0x10de, 0x2704, BootVga: true),
            },
            MemTotalKb: 64L * 1024 * 1024,
            MemAvailableKb: 32L * 1024 * 1024,
            ProcessorCount: 16);

        var env = new Dictionary<string, string?> { ["ELECTRON_RUN_AS_NODE"] = "1", ["VK_LOADER_DRIVERS_SELECT"] = "*custom*" };
        LinuxRaceHost.ConfigureShellEnvironment(env, dualNvidia, softwareRender: false);
        Assert.False(env.ContainsKey("ELECTRON_RUN_AS_NODE"));
        Assert.Equal("1", env["__NV_PRIME_RENDER_OFFLOAD"]);
        Assert.Equal("nvidia", env["__GLX_VENDOR_LIBRARY_NAME"]);
        Assert.Equal("NVIDIA_only", env["__VK_LAYER_NV_optimus"]);
        Assert.Equal("*custom*", env["VK_LOADER_DRIVERS_SELECT"]);
        Assert.False(env.ContainsKey("CCP_RACE_SW_RENDER"));

        // Discrete AMD behind Intel iGPU gets DRI_PRIME=1
        var dualAmd = dualNvidia with
        {
            Gpus = new[]
            {
                new RenderBudget.LinuxGpuDevice("card0", 0x8086, 0x46a6, BootVga: true),
                new RenderBudget.LinuxGpuDevice("card1", 0x1002, 0x744c, BootVga: false),
            },
        };
        var amdEnv = new Dictionary<string, string?>();
        LinuxRaceHost.ConfigureShellEnvironment(amdEnv, dualAmd, softwareRender: false);
        Assert.Equal("1", amdEnv["DRI_PRIME"]);
        Assert.False(amdEnv.ContainsKey("__NV_PRIME_RENDER_OFFLOAD"));

        // Discrete AMD paired with AMD 9800X3D iGPU (0x13c0) gets DRI_PRIME=1 to exclude the iGPU
        var dualAmdApu = dualNvidia with
        {
            Gpus = new[]
            {
                new RenderBudget.LinuxGpuDevice("card0", 0x1002, 0x13c0, BootVga: true),
                new RenderBudget.LinuxGpuDevice("card1", 0x1002, 0x744c, BootVga: false),
            },
        };
        var amdApuEnv = new Dictionary<string, string?>();
        LinuxRaceHost.ConfigureShellEnvironment(amdApuEnv, dualAmdApu, softwareRender: false);
        Assert.Equal("1", amdApuEnv["DRI_PRIME"]);
        Assert.False(amdApuEnv.ContainsKey("__NV_PRIME_RENDER_OFFLOAD"));

        // Single GPU leaves PRIME vars unset
        var singleEnv = new Dictionary<string, string?>();
        LinuxRaceHost.ConfigureShellEnvironment(singleEnv, dualNvidia with { Gpus = new[] { dualNvidia.Gpus[1] } }, softwareRender: false);
        Assert.False(singleEnv.ContainsKey("__NV_PRIME_RENDER_OFFLOAD"));
        Assert.False(singleEnv.ContainsKey("DRI_PRIME"));

        // Software render floor sets CCP_RACE_SW_RENDER=1 and suppresses offload
        var swEnv = new Dictionary<string, string?> { ["ELECTRON_RUN_AS_NODE"] = "1" };
        LinuxRaceHost.ConfigureShellEnvironment(swEnv, dualNvidia, softwareRender: true);
        Assert.False(swEnv.ContainsKey("ELECTRON_RUN_AS_NODE"));
        Assert.Equal("1", swEnv["CCP_RACE_SW_RENDER"]);
        Assert.False(swEnv.ContainsKey("__NV_PRIME_RENDER_OFFLOAD"));
        Assert.False(env.ContainsKey("CCP_RACE_FORCE_WEBGL2"));

        // Non-WebGPU games get CCP_RACE_FORCE_WEBGL2=1 unless already set by the user
        var webgl2Env = new Dictionary<string, string?>();
        LinuxRaceHost.ConfigureShellEnvironment(webgl2Env, dualNvidia, softwareRender: false, forceWebgl2: true);
        Assert.Equal("1", webgl2Env["CCP_RACE_FORCE_WEBGL2"]);
        Assert.Equal("1", webgl2Env["__NV_PRIME_RENDER_OFFLOAD"]);

        var overrideEnv = new Dictionary<string, string?> { ["CCP_RACE_FORCE_WEBGL2"] = "0" };
        LinuxRaceHost.ConfigureShellEnvironment(overrideEnv, dualNvidia, softwareRender: false, forceWebgl2: true);
        Assert.Equal("0", overrideEnv["CCP_RACE_FORCE_WEBGL2"]);
    }

    [Fact]
    public async Task StartReading_LogsBoundedStderrLinesWithoutDroppingStdout()
    {
        if (!OperatingSystem.IsLinux()) return;
        await AvaloniaTestDispatcher.RunAsync(async () =>
        {
            if (Application.Current is null)
                AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia()
                    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();

            TopLevelFrameSource.ResetSharedBeatsForTests();
            var oldLogger = Serilog.Log.Logger;
            var sink = new StderrLogCapture();
            Serilog.Log.Logger = new Serilog.LoggerConfiguration().MinimumLevel.Warning().WriteTo.Sink(sink).CreateLogger();
            var win = new GameWindow(GameWindow.Games[GameWindow.BackRoomId]);
            win.ShellFailedHandler = () => { };
            var start = new ProcessStartInfo("/usr/bin/setsid")
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            start.ArgumentList.Add("/bin/sh");
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add(
                "printf '{\"type\":\"shell-loaded\",\"displayBackend\":\"x11\"}\\n'; " +
                "printf '\\n   \\n' >&2; " +
                "i=1; while [ $i -le 40 ]; do " +
                "  if [ $i -eq 1 ]; then printf 'err-01-%0600d\\n' 0 >&2; " +
                "  else printf 'err-%02d\\n' $i >&2; fi; " +
                "  i=$((i+1)); " +
                "done; " +
                "cat >/dev/null");
            var proc = Process.Start(start)!;
            LinuxRaceHost? host = null;
            try
            {
                host = new LinuxRaceHost(win, proc, x11Listening: () => true, launchBackend: "x11");
                host.StartReading();

                var deadline = DateTime.UtcNow.AddSeconds(5);
                while (DateTime.UtcNow < deadline && (sink.Events.Count < 32 || host.IsAlive))
                {
                    if (sink.Events.Count >= 32)
                    {
                        proc.StandardInput.Close();
                        Dispatcher.UIThread.RunJobs();
                        if (!host.IsAlive) break;
                    }
                    await Task.Delay(25);
                    Dispatcher.UIThread.RunJobs();
                }

                var stderrEvents = System.Linq.Enumerable.ToArray(sink.Events);
                Assert.Equal(32, stderrEvents.Length);
                var lines = Array.ConvertAll(stderrEvents, e => ((ScalarValue)e.Properties["Line"]).Value as string ?? "");
                Assert.All(lines, line => Assert.False(string.IsNullOrWhiteSpace(line)));
                Assert.StartsWith("err-01-", lines[0], StringComparison.Ordinal);
                Assert.EndsWith("...", lines[0], StringComparison.Ordinal);
                Assert.Equal(515, lines[0].Length);
                Assert.Equal("err-32", lines[31]);
            }
            finally
            {
                try { if (!proc.HasExited) proc.StandardInput.Close(); } catch { }
                host?.Dispose();
                win.Close();
                GameWindow.ResetShellFailedGamesForTests();
                Serilog.Log.Logger = oldLogger;
                TopLevelFrameSource.ResetSharedBeatsForTests();
            }
        });
    }

    private sealed class StderrLogCapture : ILogEventSink
    {
        internal readonly ConcurrentQueue<LogEvent> Events = new();
        public void Emit(LogEvent logEvent)
        {
            if (logEvent.Level == LogEventLevel.Warning && logEvent.MessageTemplate.Text.StartsWith("[GameShell:", StringComparison.Ordinal))
                Events.Enqueue(logEvent);
        }
    }

    [Fact]
    public Task ExternalGamePaused_GatesFrameClocksAndResumesWhenCleared() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();

        TopLevelFrameSource.ResetSharedBeatsForTests();
        var win = new Window { Width = 200, Height = 200 };
        var panel = new StackPanel();
        win.Content = panel;
        win.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            var src = TopLevelFrameSource.For(win);
            int requests = 0;
            Action<TimeSpan>? pendingCb = null;
            src.RequestFrameOverride = (_, cb) => { requests++; pendingCb = cb; };
            var clock = new FrameClock(panel) { Interval = TimeSpan.FromMilliseconds(33), PauseForGame = true };
            int ticks = 0;
            clock.Tick += (_, _) => ticks++;
            clock.Start();

            Assert.True(src.Gated(clock) == false);
            Assert.Equal(1, requests);
            pendingCb!(TimeSpan.FromMilliseconds(100));
            Assert.Equal(1, ticks);

            TopLevelFrameSource.ExternalGamePaused = true;
            Assert.True(src.Gated(clock));
            Assert.True(src.IsAsleep);
            Assert.Equal(TimeSpan.MaxValue, src.UntilNextBeat(TimeSpan.FromMilliseconds(150)));
            int beforePaused = ticks;
            pendingCb?.Invoke(TimeSpan.FromMilliseconds(200));
            Assert.Equal(beforePaused, ticks);

            TopLevelFrameSource.ExternalGamePaused = false;
            Dispatcher.UIThread.RunJobs();
            Assert.False(src.Gated(clock));
            Assert.False(src.IsAsleep);
            pendingCb!(TimeSpan.FromMilliseconds(250));
            Assert.True(ticks > beforePaused);

            // ccp-bugs #2010, #2011: a fold, a shop slide or a hover box still arrives while a game is open.
            TopLevelFrameSource.ExternalGamePaused = true;
            Assert.True(src.IsAsleep);
            var fold = new FrameClock(panel) { Interval = TimeSpan.FromMilliseconds(16) };
            int folds = 0, resting = ticks;
            fold.Tick += (_, _) => folds++;
            fold.Start();
            Assert.False(src.Gated(fold));
            Assert.True(src.Gated(clock));
            for (var ms = 300; ms < 500; ms += 20) pendingCb!(TimeSpan.FromMilliseconds(ms));
            Assert.True(folds >= 5, $"{folds} steps");
            Assert.Equal(resting, ticks);   // the ambience beside it stays paused
            fold.Stop();
            Assert.True(src.IsAsleep, "the window did not go back to rest");
            TopLevelFrameSource.ExternalGamePaused = false;

            clock.Stop();
        }
        finally
        {
            TopLevelFrameSource.ExternalGamePaused = false;
            win.Close();
            TopLevelFrameSource.ResetSharedBeatsForTests();
        }
        return Task.CompletedTask;
    });

    /// <summary>ccp-bugs #2010, #2011: an entrance started while a game is open arrives; a loop that never ends rests.</summary>
    [Fact]
    public Task ABeatLoopArrivesDuringAGameAndRestsWhenItIsEndless() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();

        TopLevelFrameSource.ResetSharedBeatsForTests();
        var time = new SteppedTime();
        var realTime = BeatLoop.Time;
        BeatLoop.Time = time;
        var panel = new StackPanel();
        var win = new Window { Width = 200, Height = 200, Content = panel };
        win.Show();
        Dispatcher.UIThread.RunJobs();
        BeatLoop? loop = null;
        try
        {
            var src = TopLevelFrameSource.For(win);
            Action<TimeSpan>? pendingCb = null;
            src.RequestFrameOverride = (_, cb) => pendingCb = cb;
            TopLevelFrameSource.ExternalGamePaused = true;
            var seen = 0.0;
            loop = new BeatLoop(panel, t => seen = t);
            loop.Start();
            Assert.False(src.IsAsleep, "the entrance never started");
            time.Advance(TimeSpan.FromSeconds(1));
            pendingCb!(TimeSpan.FromMilliseconds(100));
            Assert.Equal(1, seen, 3);

            time.Advance(BeatLoop.ActTime);
            pendingCb!(TimeSpan.FromMilliseconds(200));
            Assert.True(src.IsAsleep, "an endless loop kept the window drawing under the game");
            Assert.True(loop.IsRunning);

            TopLevelFrameSource.ExternalGamePaused = false;
            Dispatcher.UIThread.RunJobs();
            Assert.False(src.IsAsleep);
            time.Advance(TimeSpan.FromSeconds(1));
            pendingCb!(TimeSpan.FromMilliseconds(400));
            Assert.Equal(14, seen, 3);
        }
        finally
        {
            loop?.Stop();
            win.Close();
            BeatLoop.Time = realTime;
            TopLevelFrameSource.ResetSharedBeatsForTests();
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task EnterExitExternalGame_RefcountsConcurrentSessions() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();

        TopLevelFrameSource.ResetSharedBeatsForTests();
        try
        {
            Assert.False(TopLevelFrameSource.ExternalGamePaused);
            Assert.Equal(0, TopLevelFrameSource.ExternalGameSessions);

            TopLevelFrameSource.EnterExternalGame();
            Assert.True(TopLevelFrameSource.ExternalGamePaused);
            Assert.Equal(1, TopLevelFrameSource.ExternalGameSessions);

            TopLevelFrameSource.EnterExternalGame();
            Assert.True(TopLevelFrameSource.ExternalGamePaused);
            Assert.Equal(2, TopLevelFrameSource.ExternalGameSessions);

            TopLevelFrameSource.ExitExternalGame();
            Assert.True(TopLevelFrameSource.ExternalGamePaused);
            Assert.Equal(1, TopLevelFrameSource.ExternalGameSessions);

            TopLevelFrameSource.ExitExternalGame();
            Assert.False(TopLevelFrameSource.ExternalGamePaused);
            Assert.Equal(0, TopLevelFrameSource.ExternalGameSessions);

            // Extra exit is a safe no-op
            TopLevelFrameSource.ExitExternalGame();
            Assert.False(TopLevelFrameSource.ExternalGamePaused);
            Assert.Equal(0, TopLevelFrameSource.ExternalGameSessions);
        }
        finally
        {
            TopLevelFrameSource.ResetSharedBeatsForTests();
        }
        return Task.CompletedTask;
    });

    [Fact]
    public void WebKitRaceLaunchUrl_AcceptsAllSevenHeavy3dGamesAndRejectsOthers()
    {
        foreach (var page in RaceShellProtocol.GamePages)
        {
            Assert.True(global::ConditioningControlPanel.Avalonia.Program.IsValidWebKitRaceLaunchUrl(
                $"http://127.0.0.1:4567{page}?ccp_t=0123456789ABCDEF0123456789ABCDEF", out var uri), page);
            Assert.NotNull(uri);
        }

        foreach (var bad in new[]
        {
            "http://127.0.0.1:4567/intake/index.html",
            "http://localhost:4567/glassroad/index.html",
            "https://127.0.0.1:4567/dtrh/index.html",
            "http://127.0.0.1/dtrh/index.html",
            "http://127.0.0.1:4567/dressing/bake/index.html",
            "",
            null,
        })
        {
            Assert.False(global::ConditioningControlPanel.Avalonia.Program.IsValidWebKitRaceLaunchUrl(bad, out _), bad ?? "<null>");
        }
    }
}
