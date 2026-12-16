using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Skia;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Xunit;
using AvApp = ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;

/// <summary>The Graded Intake gate paints off the Core weekly pass, as WPF MainWindow.Lab.cs:343.</summary>
public sealed class GradedIntakeGateTests
{
    [Fact]
    public async Task GateFollowsThePassThroughLoginRunAndPremium()
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            EnsureAvalonia();
            var service = new SettingsService();
            var prevSettings = CoreSettings.ServiceProvider;
            CoreSettings.ServiceProvider = () => service;
            var (week, utc) = (service.Current.IntakePassSpentWeek, service.Current.IntakePassSpentUtc);
            var (loggedIn, lab) = (CoreAccount.IsLoggedInProvider, CoreAccount.HasPremiumAccessProvider);
            bool isLoggedIn = false, isPaid = false;
            CoreAccount.IsLoggedInProvider = () => isLoggedIn;
            CoreAccount.HasPremiumAccessProvider = () => isPaid;
            service.Current.IntakePassSpentWeek = "";
            service.Current.IntakePassSpentUtc = null;
            var view = new GradedIntakeTabView();
            var host = new Window { Width = 1400, Height = 900, Content = view };
            try
            {
                host.Show();
                host.UpdateLayout();
                Dispatcher.UIThread.RunJobs(DispatcherPriority.Default);
                var gate = view.FindControl<Border>("GradedIntakeGate")!;
                var banner = view.FindControl<Border>("GradedIntakePassBanner")!;
                var gated = view.FindControl<Border>("GradedIntakeGatedContent")!;
                var headline = view.FindControl<TextBlock>("TxtGradedIntakeGateHeadline")!;

                // Signed out: the door asks for a sign-in and the launch zone is dead.
                Assert.True(gate.IsVisible);
                Assert.False(gated.IsEnabled);
                Assert.False(banner.IsVisible);
                Assert.Equal(Loc.Get("intake_gate_login_headline"), headline.Text);

                // Signed in, week unspent: open, with the pass banner.
                isLoggedIn = true;
                AvApp.IntakePass.RaiseChanged();
                Dispatcher.UIThread.RunJobs(DispatcherPriority.Default);
                Assert.False(gate.IsVisible);
                Assert.True(gated.IsEnabled);
                Assert.True(banner.IsVisible);

                // A completed run spends the week and the page repaints from the event alone.
                AvApp.IntakePass.ConsumeForCompletedIntake();
                Dispatcher.UIThread.RunJobs(DispatcherPriority.Default);
                Assert.Equal(IntakePassService.CurrentWeekKey(), service.Current.IntakePassSpentWeek);
                Assert.True(gate.IsVisible);
                Assert.False(banner.IsVisible);
                Assert.Equal(Loc.Get("intake_gate_spent_headline"), headline.Text);

                // Any paid tier (WPF 2a1fd1e88, was Prime only): no door, no banner, whatever the week says.
                isPaid = true;
                AvApp.IntakePass.RaiseChanged();
                Dispatcher.UIThread.RunJobs(DispatcherPriority.Default);
                Assert.False(gate.IsVisible);
                Assert.False(banner.IsVisible);
                Assert.True(gated.IsEnabled);
            }
            finally
            {
                host.Close();
                CoreAccount.IsLoggedInProvider = loggedIn;
                CoreAccount.HasPremiumAccessProvider = lab;
                service.Current.IntakePassSpentWeek = week;
                service.Current.IntakePassSpentUtc = utc;
                service.SaveImmediate();
                CoreSettings.ServiceProvider = prevSettings;
            }
            return Task.CompletedTask;
        });
    }

    /// <summary>The real head wiring: AccountSeed.Seed() hooks the pass onto the providers it builds,
    /// so a TierChanged that resolves premium re-raises PassStateChanged and refunds a spend charged
    /// before it (WPF IntakePassService.RefundLateResolvedPremium, App.xaml.cs:2937).</summary>
    [Fact]
    public void SeededProvidersTierChangeRefundsThisSessionsSpend()
    {
        var service = new SettingsService();
        var prevSettings = CoreSettings.ServiceProvider;
        CoreSettings.ServiceProvider = () => service;
        var s = service.Current;
        var (week, utc) = (s.IntakePassSpentWeek, s.IntakePassSpentUtc);
        var saved = (CoreAccount.IsLoggedInProvider, CoreAccount.DisplayNameProvider, CoreAccount.IsWhitelistedProvider,
            CoreAccount.HasPremiumAccessProvider, CoreAccount.HasLabAccessProvider, CoreEntitlement.HasPremiumProvider,
            CoreEntitlement.HasLabProvider, CoreProgram.HasPremiumProvider);
        Assert.False(s.HasCachedLabAccess);   // a free account until the TierChanged below
        (s.IntakePassSpentWeek, s.IntakePassSpentUtc) = ("", null);   // seeded here: an unspent week, whatever ran before
        var raised = 0;
        EventHandler onChanged = (_, _) => raised++;
        try
        {
            Assert.True(AccountSeed.Seed(p => new ProviderSubscription(p, () => new AppSettings())));
            AvApp.IntakePass.PassStateChanged += onChanged;

            AvApp.IntakePass.ConsumeForCompletedIntake();
            Assert.Equal(IntakePassService.CurrentWeekKey(), s.IntakePassSpentWeek);

            AccountSeed.Patreon!.SetWhitelistStatus(true);   // a real TierChanged, resolving tier 2
            Assert.Equal("", s.IntakePassSpentWeek);
            Assert.Null(s.IntakePassSpentUtc);
            Assert.Equal(2, raised);
        }
        finally
        {
            AvApp.IntakePass.PassStateChanged -= onChanged;
            (CoreAccount.IsLoggedInProvider, CoreAccount.DisplayNameProvider, CoreAccount.IsWhitelistedProvider,
                CoreAccount.HasPremiumAccessProvider, CoreAccount.HasLabAccessProvider, CoreEntitlement.HasPremiumProvider,
                CoreEntitlement.HasLabProvider, CoreProgram.HasPremiumProvider) = saved;
            (s.IntakePassSpentWeek, s.IntakePassSpentUtc) = (week, utc);
            service.SaveImmediate();
            CoreSettings.ServiceProvider = prevSettings;
        }
    }

    /// <summary>A second Seed() re-points the pass at the new providers: a TierChanged on the
    /// first Patreon provider must no longer reach PassStateChanged (IntakePassService detach).</summary>
    [Fact]
    public void ReseedDetachesThePreviousProviders()
    {
        var service = new SettingsService();
        var prevSettings = CoreSettings.ServiceProvider;
        CoreSettings.ServiceProvider = () => service;
        var s = service.Current;
        var (week, utc) = (s.IntakePassSpentWeek, s.IntakePassSpentUtc);
        var saved = (CoreAccount.IsLoggedInProvider, CoreAccount.DisplayNameProvider, CoreAccount.IsWhitelistedProvider,
            CoreAccount.HasPremiumAccessProvider, CoreAccount.HasLabAccessProvider, CoreEntitlement.HasPremiumProvider,
            CoreEntitlement.HasLabProvider, CoreProgram.HasPremiumProvider);
        var raised = 0;
        EventHandler onChanged = (_, _) => raised++;
        try
        {
            Assert.True(AccountSeed.Seed(p => new ProviderSubscription(p, () => new AppSettings())));
            var first = AccountSeed.Patreon!;
            Assert.True(AccountSeed.Seed(p => new ProviderSubscription(p, () => new AppSettings())));
            Assert.NotSame(first, AccountSeed.Patreon);
            AvApp.IntakePass.PassStateChanged += onChanged;

            first.SetWhitelistStatus(true);   // TierChanged on the stale provider
            Assert.Equal(0, raised);
        }
        finally
        {
            AvApp.IntakePass.PassStateChanged -= onChanged;
            (CoreAccount.IsLoggedInProvider, CoreAccount.DisplayNameProvider, CoreAccount.IsWhitelistedProvider,
                CoreAccount.HasPremiumAccessProvider, CoreAccount.HasLabAccessProvider, CoreEntitlement.HasPremiumProvider,
                CoreEntitlement.HasLabProvider, CoreProgram.HasPremiumProvider) = saved;
            (s.IntakePassSpentWeek, s.IntakePassSpentUtc) = (week, utc);
            service.SaveImmediate();
            CoreSettings.ServiceProvider = prevSettings;
        }
    }

    /// <summary>WPF Patreon.cs:294: sign-in and sign-out (UpdateQuickLoginUI) repaint the intake door.</summary>
    [Fact]
    public async Task SignInOrOutRaisesPassStateChanged()
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            EnsureAvalonia();
            var raised = 0;
            EventHandler onChanged = (_, _) => raised++;
            var shell = new MainShellWindow();
            try
            {
                shell.Show();
                shell.UpdateLayout();
                Dispatcher.UIThread.RunJobs(DispatcherPriority.Default);
                AvApp.IntakePass.PassStateChanged += onChanged;
                shell.UpdateQuickLoginUI(accountChanged: true);
                Assert.Equal(1, raised);
            }
            finally
            {
                AvApp.IntakePass.PassStateChanged -= onChanged;
                shell.Close();
            }
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void GateUnlockUsesSharedReconnectAccountAndLockdownRoutes() => AvaloniaTestDispatcher.Run(() =>
    {
        var oldProvider = TierGate.ReconnectIsTheAnswerProvider;
        var oldLockdown = LockdownService.Current;
        var shell = new MainShellWindow();
        try
        {
            shell.Show();
            var unlock = shell.Named<GradedIntakeTabView>("GradedIntakeTab")!.FindControl<Button>("BtnGradedIntakeGateUnlock")!;
            var reconnects = 0;
            shell.ReconnectFromGateOverride = () => { reconnects++; return Task.CompletedTask; };
            TierGate.ReconnectIsTheAnswerProvider = () => true;
            var lockdown = LockdownService.Current = new LockdownService();
            shell.ShowTab("achievements");
            lockdown.Activate(TimeSpan.FromMinutes(30));
            unlock.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(0, reconnects);
            Assert.Equal("achievements", shell.CurrentTab);
            lockdown.Deactivate();
            unlock.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(1, reconnects);
            TierGate.ReconnectIsTheAnswerProvider = () => false;
            unlock.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("account", shell.AppSettingsPage!.CheckedSectionKey);
            Assert.True(shell.AppSettingsPage.IsVisible);
        }
        finally
        {
            TierGate.ReconnectIsTheAnswerProvider = oldProvider;
            LockdownService.Current = oldLockdown;
            shell.Close();
        }
    });

    [Fact]
    public void OpeningGradedIntakeRechecksTheWeeklyPass() => AvaloniaTestDispatcher.Run(() =>
    {
        var service = new SettingsService();
        var previousSettings = CoreSettings.ServiceProvider;
        var previousLogin = CoreAccount.IsLoggedInProvider;
        var previousPaid = CoreAccount.HasPremiumAccessProvider;
        CoreSettings.ServiceProvider = () => service;
        CoreAccount.IsLoggedInProvider = () => true;
        CoreAccount.HasPremiumAccessProvider = () => false;
        service.Current.IntakePassSpentWeek = IntakePassService.CurrentWeekKey();
        var shell = new MainShellWindow();
        try
        {
            shell.Show();
            shell.ShowTab("gradedintake");
            var view = shell.Named<GradedIntakeTabView>("GradedIntakeTab")!;
            var gate = view.FindControl<Border>("GradedIntakeGate")!;
            Assert.True(gate.IsVisible);
            // Simulate a new week without sending PassStateChanged.
            service.Current.IntakePassSpentWeek = "old-week";
            shell.ShowTab("gradedintake");
            Assert.False(gate.IsVisible);
            Assert.True(view.FindControl<Border>("GradedIntakePassBanner")!.IsVisible);
        }
        finally
        {
            shell.Close();
            CoreSettings.ServiceProvider = previousSettings;
            CoreAccount.IsLoggedInProvider = previousLogin;
            CoreAccount.HasPremiumAccessProvider = previousPaid;
        }
    });

    /// <summary>WPF OnGraceClosed runs UpdatePatreonUI (MainWindow.Patreon.cs:452,471-481): a closed grace is no
    /// TierChanged, yet the intake door has to close on the lapsed patron.</summary>
    [Fact]
    public void GraceCloseRepaintsTheIntakeGate() => AvaloniaTestDispatcher.Run(() =>
    {
        var service = new SettingsService();
        var previousSettings = CoreSettings.ServiceProvider;
        var previousLogin = CoreAccount.IsLoggedInProvider;
        var previousPaid = CoreAccount.HasPremiumAccessProvider;
        var paid = true;
        CoreSettings.ServiceProvider = () => service;
        CoreAccount.IsLoggedInProvider = () => true;
        CoreAccount.HasPremiumAccessProvider = () => paid;
        service.Current.IntakePassSpentWeek = IntakePassService.CurrentWeekKey();
        var shell = new MainShellWindow();
        try
        {
            shell.Show();
            shell.ShowTab("gradedintake");
            var gate = shell.Named<GradedIntakeTabView>("GradedIntakeTab")!.FindControl<Border>("GradedIntakeGate")!;
            Dispatcher.UIThread.RunJobs();   // drain the tab's own attach work first
            Assert.False(gate.IsVisible);
            paid = false;
            var closed = (Action?)typeof(AccountSeed).GetField("GraceClosed",
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!.GetValue(null);
            closed!.Invoke();
            Dispatcher.UIThread.RunJobs();
            Assert.True(gate.IsVisible);
        }
        finally
        {
            shell.Close();
            CoreSettings.ServiceProvider = previousSettings;
            CoreAccount.IsLoggedInProvider = previousLogin;
            CoreAccount.HasPremiumAccessProvider = previousPaid;
        }
    });

    private static void EnsureAvalonia()
    {
        if (Application.Current is not null) return;
        AppBuilder.Configure<AvApp>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .SetupWithoutStarting();
    }
}
