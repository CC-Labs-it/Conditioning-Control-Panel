using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class TabHistoryTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task OverlayAndLeashHoldHistoryUntilDismissed(bool leash) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        var shell = new MainShellWindow();
        try
        {
            shell.Show();
            Dispatcher.UIThread.RunJobs();
            shell.ShowTab("studio");
            var hold = leash ? (Control)shell.LeashGate! : shell.Named<Border>("RemoteControlOverlay")!;
            Assert.NotNull(hold);
            hold.IsVisible = true;
            Assert.False(shell.TabHistoryStep(back: true));
            Assert.Equal("studio", shell.CurrentTab);
            hold.IsVisible = false;
            Assert.True(shell.TabHistoryStep(back: true));
            hold.IsVisible = true;
            Assert.False(shell.TabHistoryStep(back: false));
            Assert.Equal("settings", shell.CurrentTab);
            hold.IsVisible = false;
            Assert.True(shell.TabHistoryStep(back: false));
            Assert.Equal("studio", shell.CurrentTab);
        }
        finally { shell.Close(); CoreSettings.ServiceProvider = null; }
        return Task.CompletedTask;
    });

    [Fact]
    public void LeashPanicStopsAndReleasesHistory() => LeashGateCardTests.Run(true, (shell, launcher, _) =>
    {
        var oldSurfaces = PanicSurfaces.All;
        var stops = new List<string>();
        PanicSurfaces.All = new[] { new PanicSurfaces.Surface("probe", _ => stops.Add("probe")) };
        try
        {
            shell.ShowTab("studio");
            LeashGateCardTests.PressTile(launcher);
            Assert.True(shell.LeashGate!.IsUp);
            Assert.False(shell.TabHistoryStep(back: true));
            Assert.Equal("studio", shell.CurrentTab);
            LeashGateCardTests.Click(LeashGateCardTests.Find(shell, "leash-gate-panic"));
            Assert.Equal(new[] { "probe" }, stops);
            Assert.False(shell.LeashGate.IsUp);
            Assert.True(shell.TabHistoryStep(back: true));
        }
        finally { PanicSurfaces.All = oldSurfaces; }
    });

    [Fact]
    public Task ActiveStartupModalHoldsHistoryUntilClosed() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        StartupLadder.ResetForTests();
        StartupLadder.ModalWindowReady = () => true;
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        var shell = new MainShellWindow();
        var closed = new TaskCompletionSource();
        try
        {
            shell.Show();
            Dispatcher.UIThread.RunJobs();
            shell.ShowTab("studio");
            StartupLadder.ResetForTests();
            MainShellWindow.IsStartupDialogShowing = false;
            StartupLadder.ModalWindowReady = () => true;
            StartupLadder.EnqueueModal("history-test", 10, () => closed.Task);
            Dispatcher.UIThread.RunJobs();
            ((StartupLadder.TestClock)StartupLadder.Time).Advance(StartupLadder.ModalSettle);
            for (var i = 0; i < 5; i++) await Task.Yield();
            Assert.True(MainShellWindow.IsStartupDialogShowing);
            Assert.False(shell.TabHistoryStep(back: true));
            Assert.Equal("studio", shell.CurrentTab);
            closed.SetResult();
            for (var i = 0; i < 100 && MainShellWindow.IsStartupDialogShowing; i++)
            {
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(10);
            }
            Assert.False(MainShellWindow.IsStartupDialogShowing);
            Assert.True(shell.TabHistoryStep(back: true));
        }
        finally
        {
            closed.TrySetResult();
            StartupLadder.ResetForTests();
            shell.Close();
            CoreSettings.ServiceProvider = null;
        }
    });
}
