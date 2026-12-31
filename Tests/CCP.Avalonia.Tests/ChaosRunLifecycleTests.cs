using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Headless;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Chaos;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Services.Chaos;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class ChaosRunLifecycleTests
{
    [Fact]
    public async Task Starting_a_run_stops_the_engine_and_panic_closes_the_run()
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            if (Application.Current is null)
                global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
            var settings = CoreSettings.Current;
            var audioOnly = settings.AudioOnlySession;
            try
            {
                settings.AudioOnlySession = true;
                CoreEngine.Start(systemInitiated: true);
                Assert.True(CoreEngine.IsRunning);
                ChaosRunHost.StartRun(new ChaosRunConfig { DurationSec = 60, WaveCount = 3 });
                Assert.False(CoreEngine.IsRunning);
                Assert.True(ChaosRunHost.IsActive);
                ChaosRunHost.ForceShutdown();
                Assert.False(ChaosRunHost.IsActive);
                Assert.False(CoreEngine.IsRunning);
            }
            finally
            {
                ChaosRunHost.ForceShutdown();
                CoreEngine.Stop();
                settings.AudioOnlySession = audioOnly;
            }
            return Task.CompletedTask;
        });
    }
    [Fact]
    public Task Starting_a_run_cancels_a_queued_engine_start() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (!OperatingSystem.IsLinux()) return;
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static;
        var type = typeof(MainShellWindow);
        var allowed = type.GetField("_portalAllowed", flags)!;
        var failed = type.GetField("_portalFailed", flags)!;
        var binding = type.GetField("_portalBind", flags)!;
        var oldPortal = (allowed.GetValue(null), failed.GetValue(null), binding.GetValue(null));
        var oldDisplay = Environment.GetEnvironmentVariable("WAYLAND_DISPLAY");
        var oldPost = MainShellWindow.PostPortalStart;
        var oldPanic = CoreSettings.Current.PanicKeyEnabled;
        var bind = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var posted = new TaskCompletionSource<Action>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            CoreEngine.Stop();
            Environment.SetEnvironmentVariable("WAYLAND_DISPLAY", "ccp-test");
            CoreSettings.Current.PanicKeyEnabled = true;
            allowed.SetValue(null, true);
            failed.SetValue(null, false);
            binding.SetValue(null, bind.Task);
            MainShellWindow.PostPortalStart = action => posted.TrySetResult(action);
            var shell = (MainShellWindow)RuntimeHelpers.GetUninitializedObject(typeof(MainShellWindow));
            shell.StartEngine();
            Assert.False(CoreEngine.IsRunning);
            ChaosRunHost.StartRun(new ChaosRunConfig { DurationSec = 60, WaveCount = 3 });
            ChaosRunHost.ForceShutdown();
            bind.SetResult();
            var queued = await posted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            queued();
            Assert.False(CoreEngine.IsRunning);
            Assert.False(ChaosRunHost.IsActive);
        }
        finally
        {
            ChaosRunHost.ForceShutdown();
            CoreEngine.Stop();
            MainShellWindow.PostPortalStart = oldPost;
            CoreSettings.Current.PanicKeyEnabled = oldPanic;
            allowed.SetValue(null, oldPortal.Item1);
            failed.SetValue(null, oldPortal.Item2);
            binding.SetValue(null, oldPortal.Item3);
            Environment.SetEnvironmentVariable("WAYLAND_DISPLAY", oldDisplay);
        }
    });

}
