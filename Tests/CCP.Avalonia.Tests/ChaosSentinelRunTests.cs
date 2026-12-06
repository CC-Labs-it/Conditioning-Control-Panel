using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Headless;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Chaos;
using ConditioningControlPanel.Services.Chaos;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class ChaosSentinelRunTests
{
    [Fact]
    public async Task Live_run_marks_sentinel_and_shutdown_clears_it()
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            if (Application.Current == null)
                ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
            string path = Path.Combine(CorePaths.UserData, "logs", "chaos_session.active");
            ChaosCrashSentinel.Clear();
            try
            {
                ChaosRunHost.StartRun(new ChaosRunConfig { DurationSec = 60 });
                ChaosRunHost.Overlay!.FinishCountdown();
                ChaosRunHost.StopTimerForTests();
                Assert.True(File.Exists(path));
                ChaosRunHost.ForceShutdown();
                Assert.False(File.Exists(path));
            }
            finally { ChaosRunHost.ForceShutdown(); ChaosCrashSentinel.Clear(); }
            return Task.CompletedTask;
        });
    }
    [Fact]
    public async Task Shutdown_clears_an_armed_run_sentinel()
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            if (Application.Current == null)
                ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
            string path = Path.Combine(CorePaths.UserData, "logs", "chaos_session.active");
            try
            {
                ChaosRunHost.StartRun(new ChaosRunConfig { DurationSec = 60 });
                ChaosRunHost.Overlay!.FinishCountdown();
                ChaosRunHost.StopTimerForTests();
                ChaosCrashSentinel.Mark("test");
                ChaosRunHost.ForceShutdown();
                Assert.False(File.Exists(path));
            }
            finally { ChaosRunHost.ForceShutdown(); ChaosCrashSentinel.Clear(); }
            return Task.CompletedTask;
        });
    }

}
