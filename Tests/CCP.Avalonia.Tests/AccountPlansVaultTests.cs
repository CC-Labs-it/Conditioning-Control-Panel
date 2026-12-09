using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Controls.AppSettings;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF AccountSettingsSection PlansView (PlansMode) + AppSettingsTabView.CheckPill -> OnPlansVisibilityChanged:
/// Settings > Account &amp; Plans carries the vault header and a link to Premium; its motion follows the lit pill.</summary>
public sealed class AccountPlansVaultTests
{
    [Fact]
    public void PlansCopyShowsTheHeaderAndLinkAndItsMotionFollowsTheAccountPill()
    {
        AvaloniaTestDispatcher.Run(() =>
        {
            if (Application.Current is null)
                global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            var s = CoreSettings.Current;
            var old = (s.MotionLevel, s.PerformanceMode);
            MainShellWindow? shell = null;
            try
            {
                (s.MotionLevel, s.PerformanceMode) = (MotionLevel.Full, false);
                shell = new MainShellWindow { Width = 1400, Height = 900 };
                shell.Show();
                shell.ShowTab("appsettings");
                Dispatcher.UIThread.RunJobs();
                var page = shell.Named<AppSettingsTabView>("AppSettingsTab")!;
                var plans = page.FindControl<AccountSettingsSection>("SectionAccount")!.FindControl<ExclusivesTabView>("PlansView")!;

                Assert.False(plans.MotionRunning); // General is initially checked
                Assert.True(plans.PlansMode);
                Assert.Equal(global::Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                    plans.FindControl<ScrollViewer>("ContentScroll")!.VerticalScrollBarVisibility);
                Assert.True(plans.FindControl<Border>("InvitesHost")!.IsVisible);
                Assert.False(shell.Named<ExclusivesTabView>("ExclusivesTab")!.FindControl<Control>("InvitesHost")!.IsVisible);
                Assert.False(plans.FindControl<ItemsControl>("ExclusivesShelf")!.IsVisible);
                Assert.False(plans.FindControl<Border>("SpotlightCard")!.IsVisible);
                Assert.Equal(Loc.Get("plans_header_title"), plans.FindControl<TextBlock>("TxtVaultTitle")!.Text);
                Assert.Equal(Loc.Get("plans_header_sub"), plans.FindControl<TextBlock>("TxtVaultSub")!.Text);

                page.FocusSection("data");
                Dispatcher.UIThread.RunJobs();
                Assert.False(plans.MotionRunning);   // parked off Account
                page.FocusSection("account");
                Dispatcher.UIThread.RunJobs();
                Assert.True(plans.MotionRunning);    // runs while Account is lit
                shell.ShowTab("settings");
                Dispatcher.UIThread.RunJobs();
                Assert.False(plans.MotionRunning);
                shell.ShowTab("appsettings");
                Dispatcher.UIThread.RunJobs();
                Assert.True(plans.MotionRunning);
                page.FocusSection("general");
                Dispatcher.UIThread.RunJobs();
                Assert.False(plans.MotionRunning);

                var see = plans.FindControl<Button>("BtnSeePremium")!;
                Assert.True(see.IsVisible);
                see.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                Assert.Equal("premium", shell.CurrentTab);
                Assert.False(shell.Named<ExclusivesTabView>("ExclusivesTab")!.PlansMode);
            }
            finally
            {
                shell?.Close();
                (s.MotionLevel, s.PerformanceMode) = old;
            }
        });
    }

    /// <summary>WPF ExclusivesTabView.xaml.cs:150-158 lifts the Plans copy out of its own ScrollViewer so a wheel
    /// notch over it reaches the Settings page scroller; here the disabled inner scroller must let it through.</summary>
    [Fact]
    public void AWheelNotchOverThePlansCopyScrollsTheSettingsPage()
    {
        AvaloniaTestDispatcher.Run(() =>
        {
            if (Application.Current is null)
                global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            var plans = new ExclusivesTabView { PlansMode = true };
            var outer = new ScrollViewer { Content = new StackPanel { Children = { plans, new Border { Height = 3000 } } } };
            var host = new Window { Width = 900, Height = 600, Content = outer };
            try
            {
                host.Show();
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                var title = plans.FindControl<TextBlock>("TxtVaultTitle")!;
                var point = title.TranslatePoint(new Point(4, 4), host)!.Value;
                Assert.InRange(point.Y, 0, host.Bounds.Height);
                Assert.Equal(0, outer.Offset.Y, 1);
                host.MouseWheel(point, new Vector(0, -1));
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                Assert.True(outer.Offset.Y > 0, "the wheel died inside the Plans copy");
            }
            finally { host.Close(); }
        });
    }
}
