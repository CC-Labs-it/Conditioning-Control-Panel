using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Controls.AppSettings;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class DevicesPanicKeyCaptureTests
{
    [Theory]
    [InlineData("BtnPanicKey", Key.F9)]
    [InlineData("BtnPauseKey", Key.Escape)]
    public void PendingCaptureIgnoresKeyDuringLockdown(string buttonName, Key key) => AvaloniaTestDispatcher.Run(() =>
    {
        var settings = CoreSettings.Current;
        settings.PanicKey = "F8";
        settings.PauseKey = "F10";
        using var lockdown = new LockdownService();
        LockdownService.Current = lockdown;
        var section = new DevicesSettingsSection();
        var window = new Window { Content = section };
        try
        {
            window.Show();
            var button = section.FindControl<Button>(buttonName)!;
            var idleLabel = button.Content;
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var waitingLabel = Assert.IsType<TextBlock>(button.Content);
            Assert.NotSame(idleLabel, waitingLabel);

            lockdown.Activate(TimeSpan.FromMinutes(30));
            var keyDown = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key };
            button.RaiseEvent(keyDown);

            Assert.Equal(("F8", "F10"), (settings.PanicKey, settings.PauseKey));
            Assert.Same(waitingLabel, button.Content);
            Assert.False(keyDown.Handled);
        }
        finally
        {
            window.Close();
            lockdown.Deactivate();
        }
    });
}
