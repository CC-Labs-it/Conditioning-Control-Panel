using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Safety;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Owner decision 2026-12-07 (follow-up 130): Home moved to its own WebView2 profile folder, so a Windows user
/// who used Home in the shared browser_data_avalonia is signed out once. One notice, once per user, never on a
/// fresh install. Headless: no window reaches the desktop.
/// </summary>
[Collection(RunsAloneCollection.Name)] // flips the session provider and the panic quiet
public class HomeProfileNoticeTests
{
    private static string State(string userData) => Path.Combine(userData, AppUpdater.HomeProfileNoticeState);

    [Fact]
    public void OnlyAnUpgradingWindowsUserIsOwedTheNoticeAndTheDecisionSticks()
    {
        var root = Directory.CreateTempSubdirectory("ccp-home-profile-").FullName;
        try
        {
            var upgrader = Path.Combine(root, "upgrader");
            var fresh = Directory.CreateDirectory(Path.Combine(root, "fresh")).FullName;
            var moved = Path.Combine(root, "moved");
            var linux = Path.Combine(root, "linux");
            Directory.CreateDirectory(Path.Combine(upgrader, WebViewProfile.FolderName));
            Directory.CreateDirectory(Path.Combine(moved, WebViewProfile.FolderName));
            Directory.CreateDirectory(Path.Combine(moved, WebViewProfile.HomeFolderName));
            Directory.CreateDirectory(Path.Combine(linux, WebViewProfile.FolderName));

            Assert.False(AppUpdater.DecideHomeProfileNotice(linux, false)); // Linux never moved Home
            Assert.False(File.Exists(State(linux)));
            Assert.False(AppUpdater.DecideHomeProfileNotice(moved, true));
            Assert.False(AppUpdater.DecideHomeProfileNotice(fresh, true));
            // A later launch of the fresh install: some web view made the shared profile since, still no notice.
            Directory.CreateDirectory(Path.Combine(fresh, WebViewProfile.FolderName));
            Assert.False(AppUpdater.DecideHomeProfileNotice(fresh, true));

            Assert.True(AppUpdater.DecideHomeProfileNotice(upgrader, true));
            // Not shown yet (app closed first) and Home made its folder meanwhile: still owed.
            Directory.CreateDirectory(Path.Combine(upgrader, WebViewProfile.HomeFolderName));
            Assert.True(AppUpdater.DecideHomeProfileNotice(upgrader, true));
        }
        finally
        {
            AppUpdater.DecideHomeProfileNotice(root, false);
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task UpgraderSeesTheNoticeOnceAndNeverAgain() => await AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .WithInterFont().With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var root = Directory.CreateTempSubdirectory("ccp-home-profile-").FullName;
        Directory.CreateDirectory(Path.Combine(root, WebViewProfile.FolderName));
        var owner = new Window();
        try
        {
            owner.Show();
            var fresh = Directory.CreateDirectory(Path.Combine(root, "fresh")).FullName;
            Assert.False(AppUpdater.DecideHomeProfileNotice(fresh, true));
            var none = AppUpdater.ShowHomeProfileNoticeAsync(owner);
            Assert.Null(AppUpdater.HomeProfileDialog); // fresh install: nothing opens
            await none;

            Assert.True(AppUpdater.DecideHomeProfileNotice(root, true));
            var shown = AppUpdater.ShowHomeProfileNoticeAsync(owner);
            var dialog = Assert.IsType<MessageDialog>(AppUpdater.HomeProfileDialog);
            Assert.Equal(Loc.Get("title_home_profile_signed_out"), dialog.FindControl<TextBlock>("TxtTitle")!.Text);
            Assert.Equal(Loc.Get("msg_home_profile_signed_out"), dialog.FindControl<TextBlock>("TxtMessage")!.Text);
            Assert.Equal("shown", File.ReadAllText(State(root)));
            dialog.Close(); // the window X counts as seen
            await shown;
            Assert.Null(AppUpdater.HomeProfileDialog);

            // Same launch and the next launch: never twice.
            await AppUpdater.ShowHomeProfileNoticeAsync(owner);
            Assert.Null(AppUpdater.HomeProfileDialog);
            Assert.False(AppUpdater.DecideHomeProfileNotice(root, true));
            await AppUpdater.ShowHomeProfileNoticeAsync(owner);
            Assert.Null(AppUpdater.HomeProfileDialog);
        }
        finally
        {
            AppUpdater.HomeProfileDialog?.Close();
            owner.Close();
            AppUpdater.DecideHomeProfileNotice(root, false);
            Directory.Delete(root, true);
        }
    });

    [Fact]
    public async Task NeverOverASessionOrAPanicQuietAndAPanicClosesIt() => await AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .WithInterFont().With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var root = Directory.CreateTempSubdirectory("ccp-home-profile-").FullName;
        Directory.CreateDirectory(Path.Combine(root, WebViewProfile.FolderName));
        var oldSession = CoreSession.IsSessionRunningProvider;
        var owner = new Window();
        try
        {
            owner.Show();
            Assert.True(AppUpdater.DecideHomeProfileNotice(root, true));

            CoreSession.IsSessionRunningProvider = () => true;
            var held = AppUpdater.ShowHomeProfileNoticeAsync(owner);
            Assert.Null(AppUpdater.HomeProfileDialog);
            await held;
            CoreSession.IsSessionRunningProvider = oldSession;
            Assert.True(AppUpdater.HomeProfileNoticeOwed);
            Assert.Equal("owed", File.ReadAllText(State(root)));

            PanicAftermath.ArmQuiet();
            held = AppUpdater.ShowHomeProfileNoticeAsync(owner);
            Assert.Null(AppUpdater.HomeProfileDialog);
            await held;
            PanicAftermath.EndQuiet();
            Assert.True(AppUpdater.HomeProfileNoticeOwed);
            Assert.Equal("owed", File.ReadAllText(State(root)));

            var shown = AppUpdater.ShowHomeProfileNoticeAsync(owner);
            Assert.NotNull(AppUpdater.HomeProfileDialog);
            PanicSurfaces.All.Single(s => s.Id == "home-profile-notice").Stop(null);
            await shown;
            Assert.Null(AppUpdater.HomeProfileDialog);
        }
        finally
        {
            CoreSession.IsSessionRunningProvider = oldSession;
            PanicAftermath.EndQuiet();
            AppUpdater.HomeProfileDialog?.Close();
            owner.Close();
            AppUpdater.DecideHomeProfileNotice(root, false);
            Directory.Delete(root, true);
        }
    });
}
