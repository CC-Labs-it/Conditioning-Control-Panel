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
            // Quests stays eager: its view announces a completion (voice, popup, burst) from any tab.
            Assert.NotNull(shell.NamedIfCreated<QuestsTabView>("QuestsTab"));
            // Only the MainShellWindow-typed FindControl materializes; a Control-typed lookup or a tree walk sees no cold tab.
            Assert.Null(global::Avalonia.Controls.ControlExtensions.FindControl<LeaderboardTabView>(shell, "LeaderboardTab"));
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
    public Task AClosedShellNeverMaterializesAColdTab() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        var shell = new MainShellWindow();
        shell.Show();
        Dispatcher.UIThread.RunJobs();
        shell.Close();
        Dispatcher.UIThread.RunJobs();

        // A lookup posted before Close must not build a tab whose static subscriptions never detach.
        Assert.Null(shell.FindControl<LeaderboardTabView>("LeaderboardTab"));
        Assert.Null(shell.Named<AwarenessTabView>("AwarenessTab"));
        Assert.Empty(shell.MaterializedLazyTabs);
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

    [Fact]
    public Task TakeoverActivatedWhileColdReplaysActiveStatusOnOpen() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        var s = CoreSettings.Current;
        var prevConsent = s.AutonomyConsentGiven;
        var prevResume = s.AutonomyResumeOnStartup;
        var prevEnabled = s.AutonomyModeEnabled;
        var prevPremium = CoreEntitlement.HasPremiumProvider;
        s.AutonomyConsentGiven = true;
        s.AutonomyResumeOnStartup = false;
        CoreEntitlement.HasPremiumProvider = () => true;
        MainShellWindow? shell = null;
        try
        {
            shell = new MainShellWindow();
            shell.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(shell.MaterializedLazyTabs);

            Assert.True(shell.SetAutonomyEnabled(true));
            Dispatcher.UIThread.RunJobs();
            Assert.True(shell.Autonomy.IsEnabled);
            shell.ShowVoiceHeard("hello");
            shell.SetVoiceLevel(0.1);
            Assert.Empty(shell.MaterializedLazyTabs);

            shell.ShowTab("bambitakeover");
            Dispatcher.UIThread.RunJobs();

            var tab = shell.NamedIfCreated<BambiTakeoverTabView>("BambiTakeoverTab");
            Assert.NotNull(tab);
            Assert.Equal("● ACTIVE", tab!.FindControl<TextBlock>("TxtTakeoverStatus")?.Text);
            Assert.Equal(
                ConditioningControlPanel.Localization.Loc.Get("takeover_status_sub_active"),
                tab.FindControl<TextBlock>("TxtTakeoverStatusSub")?.Text);
        }
        finally
        {
            shell?.SetAutonomyEnabled(false);
            shell?.Close();
            Dispatcher.UIThread.RunJobs();
            CoreEntitlement.HasPremiumProvider = prevPremium;
            s.AutonomyConsentGiven = prevConsent;
            s.AutonomyResumeOnStartup = prevResume;
            s.AutonomyModeEnabled = prevEnabled;
        }
        return Task.CompletedTask;
    });
}
