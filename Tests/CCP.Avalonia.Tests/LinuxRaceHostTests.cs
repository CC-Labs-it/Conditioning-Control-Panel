using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Controls.Fx;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Services.Race;
using Newtonsoft.Json.Linq;
using Xunit;
namespace CCP.Avalonia.Tests;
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
            var clock = new FrameClock(panel) { Interval = TimeSpan.FromMilliseconds(33) };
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
