using System;
using System.IO;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Controls.AppSettings;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

public class DevicesQuickRecalHintTests
{
    [Fact]
    public void TooltipRefreshesOnOpenAndLanguageChange() => AvaloniaTestDispatcher.Run(() =>
    {
        var loc = LocalizationManager.Instance;
        var language = loc.CurrentLanguage;
        var oldHint = WebcamQuickRecalWindow.HotkeyHint;
        var settings = CoreSettings.Current;
        var camera = settings.CompanionPrompt;
        var old = (settings.WebcamQuickRecalHotkeyEnabled, camera.CameraShortcutGlobal, camera.CameraShortcutKey, camera.CameraShortcutModifiers);
        var section = new DevicesSettingsSection();
        var window = new Window { Content = section };
        var button = section.FindControl<Button>("BtnWebcamDebugQuickRecal")!;
        try
        {
            loc.SetLanguage("en");
            (settings.WebcamQuickRecalHotkeyEnabled, camera.CameraShortcutGlobal, camera.CameraShortcutKey, camera.CameraShortcutModifiers) = (false, false, "J", "Control,Shift");
            WebcamQuickRecalWindow.HotkeyHint = () => null;
            window.Show();
            section.OnSectionShown();
            var english = Loc.Get("tooltip_devices_quick_recal");
            Assert.Equal(english + "\n\n" + Loc.GetF("webcam_quick_recal_hotkey_hint", "Ctrl+Alt+G", "Ctrl+Shift+J"), ToolTip.GetTip(button));
            WebcamQuickRecalWindow.HotkeyHint = () => "Ctrl+Alt+G / Ctrl+Alt+C";
            section.OnSectionShown();
            Assert.Equal(english + "\n\n" + Loc.GetF("webcam_quick_recal_hotkey_hint", "Ctrl+Alt+G", "Ctrl+Shift+J"), ToolTip.GetTip(button));
            WebcamQuickRecalWindow.HotkeyHint = () => null;
            section.OnSectionShown();
            Assert.Equal(english + "\n\n" + Loc.GetF("webcam_quick_recal_hotkey_hint", "Ctrl+Alt+G", "Ctrl+Shift+J"), ToolTip.GetTip(button));
            WebcamQuickRecalWindow.HotkeyHint = () => "Ctrl+Alt+G / Ctrl+Alt+C";
            loc.SetLanguage("de");
            Dispatcher.UIThread.RunJobs();
            Assert.NotEqual(english, Loc.Get("tooltip_devices_quick_recal"));
            Assert.Equal(Loc.Get("tooltip_devices_quick_recal") + "\n\n" + Loc.GetF("webcam_quick_recal_hotkey_hint", "Ctrl+Alt+G", "Ctrl+Shift+J"), ToolTip.GetTip(button));
        }
        finally
        {
            window.Close();
            WebcamQuickRecalWindow.HotkeyHint = oldHint;
            (settings.WebcamQuickRecalHotkeyEnabled, camera.CameraShortcutGlobal, camera.CameraShortcutKey, camera.CameraShortcutModifiers) = old;
            loc.SetLanguage(language);
            Dispatcher.UIThread.RunJobs();
        }
    });

    [Theory]
    [InlineData("BtnPanicKey", Key.F8)]
    [InlineData("BtnPauseKey", Key.Escape)]
    public void KeyCaptureUpdatesQuickRecalBeforePolling(string buttonName, Key releaseKey) => AvaloniaTestDispatcher.Run(() =>
    {
        // The capture handlers save: keep that write in a private file, not the shared settings.json.
        var oldProvider = CoreSettings.ServiceProvider;
        var dir = Path.Combine(Path.GetTempPath(), "ccp-quickrecal-rebind-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var service = new SettingsService(Path.Combine(dir, "settings.json"));
        CoreSettings.ServiceProvider = () => service;
        var settings = CoreSettings.Current;
        var shell = new MainShellWindow { QuickRecalWayland = false, RegisterChatHotkey = (_, _, _, _) => null };
        Registration? registration = null;
        shell.RegisterQuickRecal = (_, _) => registration = new Registration();
        try
        {
            (settings.WebcamQuickRecalHotkeyEnabled, settings.PanicKeyEnabled, settings.PanicKey, settings.PauseKey) = (true, true, "F8", "");
            shell.Show();
            shell.OpenDeviceSettings();
            Dispatcher.UIThread.RunJobs();
            var page = shell.Named<AppSettingsTabView>("AppSettingsTab")!;
            var section = page.FindControl<DevicesSettingsSection>("SectionDevices")!;
            var button = section.FindControl<Button>(buttonName)!;
            Assert.Same(shell, TopLevel.GetTopLevel(button));

            // Arm the registration without starting the polling timer.
            shell.ApplyQuickRecalHotkey();
            var initial = Assert.IsType<Registration>(registration);
            Assert.True(shell.QuickRecalHotkeyArmed);

            Capture(Key.G);
            Assert.True(initial.Disposed);
            Assert.False(shell.QuickRecalHotkeyArmed);

            Capture(releaseKey);
            Assert.True(shell.QuickRecalHotkeyArmed);
            Assert.NotSame(initial, registration);

            void Capture(Key key)
            {
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var press = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key };
                button.RaiseEvent(press);
                Assert.True(press.Handled);
            }
        }
        finally
        {
            MainShellWindow.CapturingPanicKey = false;           // the 300 ms latches outlive the test (P02)
            DevicesSettingsSection.CapturingPauseKey = false;
            shell.StopQuickRecalHotkey();
            shell.Close();
            service.SealForReset();
            CoreSettings.ServiceProvider = oldProvider;
            Directory.Delete(dir, recursive: true);
        }
    });

    private sealed class Registration : IDisposable
    {
        public bool Disposed { get; private set; }

        public void Dispose() => Disposed = true;
    }
}
