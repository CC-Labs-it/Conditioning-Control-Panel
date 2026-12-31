using System;
using System.IO;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Controls.AppSettings;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF OnGlobalKeyPressed (MainWindow.xaml.cs:932) returns on Lockdown before both capture
/// branches: a pending panic or pause capture keeps waiting and neither binding changes.</summary>
public sealed class DevicesPanicKeyCaptureTests
{
    [Theory]
    [InlineData("BtnPanicKey", Key.F9)]
    [InlineData("BtnPauseKey", Key.Escape)]
    public void PendingCaptureIgnoresKeyDuringLockdown(string buttonName, Key key) => AvaloniaTestDispatcher.Run(() =>
    {
        var dir = Directory.CreateTempSubdirectory("ccp-capture-lockdown-");
        var oldProvider = CoreSettings.ServiceProvider;
        var service = new SettingsService(Path.Combine(dir.FullName, "settings.json"));
        CoreSettings.ServiceProvider = () => service;
        var oldLockdown = LockdownService.Current;
        var lockdown = new LockdownService();
        LockdownService.Current = lockdown;
        Window? window = null;
        try
        {
            var settings = CoreSettings.Current;
            settings.PanicKey = "F8";
            settings.PauseKey = "F10";
            var section = new DevicesSettingsSection();
            window = new Window { Content = section };
            window.Show();
            var button = section.FindControl<Button>(buttonName)!;
            var idleLabel = button.Content;
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var waitingLabel = Assert.IsType<TextBlock>(button.Content);
            Assert.NotSame(idleLabel, waitingLabel);

            if (System.OperatingSystem.IsWindows())
            {
                var unmapped = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.ImeProcessed };
                button.RaiseEvent(unmapped);
                Assert.Equal(("F8", "F10"), (settings.PanicKey, settings.PauseKey));
                Assert.Same(waitingLabel, button.Content);
            }

            lockdown.Activate(TimeSpan.FromMinutes(30));
            var keyDown = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key };
            button.RaiseEvent(keyDown);

            Assert.Equal(("F8", "F10"), (settings.PanicKey, settings.PauseKey));
            Assert.Same(waitingLabel, button.Content);
            Assert.False(keyDown.Handled);
        }
        finally
        {
            window?.Close();
            lockdown.Deactivate();
            lockdown.Dispose();
            LockdownService.Current = oldLockdown;
            MainShellWindow.CapturingPanicKey = false;
            DevicesSettingsSection.CapturingPauseKey = false;
            service.SealForReset();
            CoreSettings.ServiceProvider = oldProvider;
            try { dir.Delete(true); } catch (IOException) { }
        }
    });
}
