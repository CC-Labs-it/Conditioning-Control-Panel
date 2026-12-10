using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Audit c32 items 8 and 9: WPF SettingsPaletteWindow.LaunchGame (:450-457) and ResolveFirst (:471).</summary>
public sealed class PaletteGameRowTests
{
    private static void WithShell(Action<MainShellWindow, List<string>> body) => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var (oldLogin, oldLaunch, oldIn) = (SettingsPaletteWindow.OpenLogin, SettingsPaletteWindow.LaunchThroughLauncher, CoreAccount.IsLoggedInProvider);
        var (oldDue, oldPresent) = (MainShellWindow.LeashGateDueProvider, MainShellWindow.PresentLeashGateProvider);
        var calls = new List<string>();
        SettingsPaletteWindow.OpenLogin = _ => { calls.Add("login"); return Task.CompletedTask; };
        SettingsPaletteWindow.LaunchThroughLauncher = (_, id) => { calls.Add("launch " + id); return true; };
        MainShellWindow.PresentLeashGateProvider = _ => calls.Add("leash gate");
        MainShellWindow.LeashGateDueProvider = () => false;
        var shell = new MainShellWindow();
        try { body(shell, calls); }
        finally
        {
            (SettingsPaletteWindow.OpenLogin, SettingsPaletteWindow.LaunchThroughLauncher, CoreAccount.IsLoggedInProvider) = (oldLogin, oldLaunch, oldIn);
            (MainShellWindow.LeashGateDueProvider, MainShellWindow.PresentLeashGateProvider) = (oldDue, oldPresent);
            shell.Close();
        }
    });

    [Fact]
    public void SignedOutAccountGameOpensTheUnifiedSignInOverThePanel() => WithShell((shell, calls) =>
    {
        CoreAccount.IsLoggedInProvider = () => false;
        MainShellWindow.LeashGateDueProvider = () => true;   // WPF asks for the account before the leash
        SettingsPaletteWindow.LaunchGame(shell, "intake");
        Assert.Equal(new[] { "login" }, calls);
        Assert.True(LauncherWindow.Instance?.IsVisible != true);
    });

    [Fact]
    public void ASignedOutPlayerStillStartsAGameThatNeedsNoAccount() => WithShell((shell, calls) =>
    {
        CoreAccount.IsLoggedInProvider = () => false;
        SettingsPaletteWindow.LaunchGame(shell, "breakout");
        Assert.Equal(new[] { "launch breakout" }, calls);
    });

    [Fact]
    public void ALeashPunishmentOpensItsGateThenNothingStarts() => WithShell((shell, calls) =>
    {
        CoreAccount.IsLoggedInProvider = () => true;
        MainShellWindow.LeashGateDueProvider = () => true;
        SettingsPaletteWindow.LaunchGame(shell, "intake");
        Assert.Equal(new[] { "leash gate" }, calls);
    });

    [Fact]
    public void SignedInAndFreeTheGameStartsTheLaunchersWay() => WithShell((shell, calls) =>
    {
        CoreAccount.IsLoggedInProvider = () => true;
        SettingsPaletteWindow.LaunchGame(shell, "intake");
        Assert.Equal(new[] { "launch intake" }, calls);
    });

    [Fact]
    public void LockdownRefusesEveryGameRow() => WithShell((shell, calls) =>
    {
        CoreAccount.IsLoggedInProvider = () => false;
        var old = LockdownService.Current;
        var lockdown = new LockdownService();
        try
        {
            LockdownService.Current = lockdown;
            lockdown.Activate(TimeSpan.FromMinutes(30));
            SettingsPaletteWindow.LaunchGame(shell, "intake");
            SettingsPaletteWindow.LaunchGame(shell, "breakout");
            Assert.Empty(calls);
        }
        finally { lockdown.Dispose(); LockdownService.Current = old; }
    });

    [Fact]
    public void AHighlightOutsideTheTabRootIsFoundInTheWholeWindow() => WithShell((shell, _) =>
    {
        shell.Show();
        Dispatcher.UIThread.RunJobs();
        // A name that lives only in the title bar, asked for from a tab entry: WPF finds it (whole window).
        var bug = shell.FindControl<Button>("BtnTitleBarBugReport")!;
        var entry = new SettingsPaletteEntry { TabKey = "lockdown", ElementNames = new[] { "NoSuchName", bug.Name! } };
        Assert.DoesNotContain(bug, shell.TabRoot("lockdown")!.GetVisualDescendants());
        Assert.Same(bug, SettingsPaletteWindow.FindHighlight(shell, entry));
    });
}
