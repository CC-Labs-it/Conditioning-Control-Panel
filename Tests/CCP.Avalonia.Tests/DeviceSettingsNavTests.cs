using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF MainWindow.LabTab.cs OpenDeviceSettings: every "Configure in Settings" link (the webcam chips on
/// Play, Blink Trainer and Deeper, She's Listening's mic row, the quick-toggles Webcam pill) opens the Settings door
/// on Devices. On this head a Devices open after a Data open read as Data (`--nav-check` FAIL), because the
/// previous scroll's late ScrollChanged reached the scroll spy after the new pill was lit.</summary>
public sealed class DeviceSettingsNavTests
{
    private static void Setup()
    {
        if (Application.Current == null)
            AppBuilder.Configure<ConditioningControlPanel.Avalonia.App>().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
    }

    private static void Invoke(object view, string handler)
    {
        var m = view.GetType().GetMethod(handler, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        Assert.NotNull(m);
        m!.Invoke(view, new object?[] { null, new RoutedEventArgs() });
        Dispatcher.UIThread.RunJobs();
    }

    [Fact]
    public void EveryDeviceSettingsLinkLandsOnDevicesAfterAnotherSection() => AvaloniaTestDispatcher.Run(() =>
    {
        Setup();
        var shell = new MainShellWindow();
        try
        {
            shell.Show();
            Dispatcher.UIThread.RunJobs();
            string? Section() => shell.Named<AppSettingsTabView>("AppSettingsTab")!.CheckedSectionKey;

            void FromData(string what, System.Action open)
            {
                shell.OpenAppSettingsSection("data");
                Assert.Equal("data", Section());
                open();
                Assert.Equal("appsettings", shell.CurrentTab);
                Assert.True(Section() == "devices", $"{what} lands on Devices (saw {Section()})");
            }

            FromData("OpenDeviceSettings", shell.OpenDeviceSettings);
            shell.ShowTab("play");
            FromData("Play webcam chip", () => Invoke(shell.Named<PlayTabView>("PlayTab")!, "BtnOpenDeviceSettings_Click"));
            shell.ShowTab("blinktrainer");
            FromData("Blink Trainer webcam chip", () => Invoke(shell.Named<BlinkTrainerTabView>("BlinkTrainerTab")!, "BtnOpenDeviceSettings_Click"));
            shell.ShowTab("deeper");
            FromData("Deeper webcam chip", () => Invoke(shell.Named<DeeperTabView>("DeeperTab")!, "BtnOpenDeviceSettings_Click"));
            FromData("quick-toggles Webcam pill", () => Invoke(shell.Named<SettingsTabView>("SettingsTab")!, "VelvetBtnWebcam_Click"));

            // An unknown section still opens the door and changes nothing (nav-check's second FAIL).
            shell.ShowTab("presets");
            shell.OpenAppSettingsSection("no-such-section");
            Assert.Equal("appsettings", shell.CurrentTab);
            Assert.Equal("devices", Section());
        }
        finally
        {
            shell.Close();
            Dispatcher.UIThread.RunJobs();
        }
    });
}
