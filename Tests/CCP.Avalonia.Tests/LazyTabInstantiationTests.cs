using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using Xunit;

namespace CCP.Avalonia.Tests;

[Collection(RunsAloneCollection.Name)]
public sealed class LazyTabInstantiationTests
{
    private static void EnsureApp()
    {
        if (Application.Current is not null) return;
        global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
            .WithInterFont()
            .With(AppFonts.Options())
            .ConfigureFonts(AppFonts.Register)
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .SetupWithoutStarting();
    }

    [Fact]
    public Task StartupCreatesOnlySettingsTabAndDefersColdTabsAcrossBroadcasts() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        var shell = new MainShellWindow();
        try
        {
            shell.Show();
            Dispatcher.UIThread.RunJobs();

            var home = shell.NamedIfCreated<SettingsTabView>("SettingsTab");
            Assert.NotNull(home);
            Assert.True(home!.IsVisible);
            Assert.Empty(shell.MaterializedLazyTabs);

            shell.RefreshEntitlementVeils();
            shell.RefreshSessionFeatureLock();
            shell.UpdateQuickLoginUI();
            shell.SyncOfflineModeState();
            Dispatcher.UIThread.RunJobs();

            Assert.Empty(shell.MaterializedLazyTabs);
        }
        finally
        {
            shell.Close();
            Dispatcher.UIThread.RunJobs();
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task ShowTabAndFindControlMaterializeOnlyRequestedTabAndSyncState() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        var s = CoreSettings.Current;
        var prevOffline = s.OfflineMode;
        s.OfflineMode = true;
        MainShellWindow? shell = null;
        try
        {
            shell = new MainShellWindow();
            shell.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(shell.MaterializedLazyTabs);

            shell.ShowTab("playeyes");
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(new[] { "PlayTab" }, shell.MaterializedLazyTabs);
            Assert.True(shell.NamedIfCreated<PlayTabView>("PlayTab")?.IsVisible);
            Assert.False(shell.NamedIfCreated<SettingsTabView>("SettingsTab")?.IsVisible);
            Assert.Null(shell.NamedIfCreated<StudioTabView>("StudioTab"));
            Assert.Null(shell.NamedIfCreated<DiscordTabView>("DiscordTab"));
            Assert.Null(shell.NamedIfCreated<AppSettingsTabView>("AppSettingsTab"));

            var board = shell.FindControl<LeaderboardTabView>("LeaderboardTab");
            Assert.NotNull(board);
            Assert.False(board!.IsVisible);
            Assert.Contains("LeaderboardTab", shell.MaterializedLazyTabs);

            shell.ShowTab("appsettings");
            Dispatcher.UIThread.RunJobs();

            var appSettings = shell.NamedIfCreated<AppSettingsTabView>("AppSettingsTab");
            Assert.NotNull(appSettings);
            Assert.True(appSettings!.IsVisible);
            Assert.False(appSettings.SectionAccount.FindControl<Button>("BtnDiscordLogin")?.IsEnabled ?? true);
        }
        finally
        {
            s.OfflineMode = prevOffline;
            shell?.Close();
            Dispatcher.UIThread.RunJobs();
        }
        return Task.CompletedTask;
    });
}
