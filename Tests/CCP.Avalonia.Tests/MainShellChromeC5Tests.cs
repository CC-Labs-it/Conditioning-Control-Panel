using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Audit c5 (main window chrome) against WPF 7.4.5: the Start button's paint and label geometry, the
/// title-bar drag off a maximised window, the tray balloon's icon rule and the English chrome strings.</summary>
public sealed class MainShellChromeC5Tests
{
    private static Task Run(Action<MainShellWindow> test) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        var s = CoreSettings.Current;
        (s.MotionLevel, s.PerformanceMode) = (MotionLevel.Full, false);
        s.OfflineMode = true;
        s.OfflineUsername = "chrome-c5-test";
        var shell = new MainShellWindow();
        try
        {
            shell.Show();
            Dispatcher.UIThread.RunJobs();
            test(shell);
        }
        finally
        {
            shell.Close();
            Dispatcher.UIThread.RunJobs();
            CoreSettings.ServiceProvider = null;
        }
        return Task.CompletedTask;
    });

    /// <summary>Item 9: WPF StartStop.cs:1018/1037/1062/1086/1101 and :1028.</summary>
    [Fact]
    public Task StartButtonPaintsWpfsPinkAndHoldsTheLabelAtSixty() => Run(shell =>
    {
        var button = shell.FindControl<Button>("BtnStart")!;
        var icon = shell.FindControl<TextBlock>("TxtStartIcon")!;
        var label = shell.FindControl<TextBlock>("TxtStartLabel")!;
        shell.UpdateStartButton();
        Assert.Equal(60, label.Width);
        Assert.Equal(18, label.FontSize);
        Assert.Equal(20, icon.Width);
        Assert.Equal(new Thickness(0, 0, 10, 0), icon.Margin);
        Assert.Equal("▶", icon.Text);

        button.IsEnabled = false;   // not idle: the charge is handed back to what UpdateStartButton painted
        Dispatcher.UIThread.RunJobs();
        Assert.Same(button.FindResource("PinkBrush"), button.Background);
        button.IsEnabled = true;

        shell.UpdateStartButtonForRemoteControl(true);
        Assert.True(double.IsNaN(label.Width));
        Assert.Equal(14, label.FontSize);
        Assert.Equal(24, icon.Width);
        Assert.Equal(new Thickness(0, 0, 8, 0), icon.Margin);
        Assert.Equal(Loc.Get("label_remote_connected"), label.Text);

        shell.UpdateStartButtonForRemoteControl(false);
        Assert.Equal(60, label.Width);
        Assert.Equal(18, label.FontSize);
        Assert.Equal(20, icon.Width);
        Assert.Equal(Loc.Get("label_start"), label.Text);
    });

    /// <summary>Item 8: WPF WindowChrome.cs:45-52 (Left = x - Width/2, Top = y - 15), in device pixels.</summary>
    [Theory]
    [InlineData(1.0, 400, -5)]    // 100 %: exactly WPF's numbers
    [InlineData(1.5, 150, -12)]   // 150 %: the same DIP geometry in device pixels
    public void TitleBarDragOffAMaximisedWindowLandsCentredUnderTheCursor(double scaling, int left, int top) =>
        Assert.Equal(new PixelPoint(left, top), MainShellWindow.MaximizedDragAnchor(new PixelPoint(900, 10), 1000, scaling));

    /// <summary>Item 1: WPF's balloon is drawn by a tray icon that is up only while the panel is tucked away or leashed.</summary>
    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, false, true)]
    [InlineData(true, true, true)]
    [InlineData(false, true, true)]
    public void TheTrayBalloonFollowsWpfsIconRule(bool panelVisible, bool leashed, bool shows) =>
        Assert.Equal(shows, MainShellWindow.TrayBalloonShows(panelVisible, leashed));

    /// <summary>Items 5, 6, 7: the English a WPF player reads (SectionChrome.cs:400, Remember.cs:109-111 and
    /// MainWindow.xaml:2329, UiUpdates.cs:632-634; the icon only shows with a shield left, so its tooltip is
    /// always the "available" line).</summary>
    [Fact]
    public Task ChromeStringsReadAsWpfsEnglish() => Run(shell =>
    {
        var loc = LocalizationManager.Instance;
        var previous = loc.CurrentLanguage;
        try
        {
            loc.SetLanguage("en");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Cloud sync issue", Loc.Get("cloud_sync_issue"));
            Assert.Equal("Remember my current setup", ToolTip.GetTip(shell.FindControl<Button>("BtnRemember")!));
            Assert.Equal("Recall my saved setup (right-click to re-save)", Loc.Get("tooltip_remember_recall"));
            Assert.Equal("Streak shield available — protects your streak if you miss a day",
                ToolTip.GetTip(shell.FindControl<Control>("TxtStreakShieldIcon")!));
        }
        finally { loc.SetLanguage(previous); }
    });
}
