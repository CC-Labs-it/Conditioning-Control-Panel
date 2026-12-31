using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Controls.AppSettings;
using ConditioningControlPanel.Avalonia.Views.Controls.Companion;
using ConditioningControlPanel.Avalonia.Views.Controls.Companion.Runtime;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF MainWindow.SessionIO.cs:1213 BtnChatShortcut_Click / :1332 RefreshChatShortcutLabel: one rebind
/// repaints the Devices row, the Workshop pill and the hero hint together.</summary>
public sealed class ChatShortcutRebindTests
{
    [Fact]
    public Task ResetFromDevicesRepaintsEveryChatLabel() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        LabWebcamStatusTests.Setup();
        var p = CoreSettings.Current.CompanionPrompt!;
        var old = (p.ChatShortcutKey, p.ChatShortcutModifiers, p.ChatShortcutGlobal);
        var shell = new MainShellWindow();
        try
        {
            (p.ChatShortcutKey, p.ChatShortcutModifiers, p.ChatShortcutGlobal) = ("F9", "Control", false);
            var devices = new DevicesSettingsSection();
            var cell = new WorkshopBehaviorCell();
            var hero = new CompanionHeroCard();
            shell.Content = new StackPanel { Children = { devices, cell, hero } };
            shell.Show();
            hero.ViewModel!.Sync();
            Assert.Equal("Ctrl+F9", cell.FindControl<TextBlock>("TxtChatShortcutLabel")!.Text);
            Assert.Equal("Ctrl+F9", hero.ViewModel.ChatShortcutHint);

            devices.FindControl<Button>("BtnChatShortcutDevices")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (DateTime.UtcNow < deadline && !shell.OwnedWindows.OfType<ChatShortcutCaptureDialog>().Any())
            { Dispatcher.UIThread.RunJobs(); await Task.Yield(); }
            var capture = Assert.Single(shell.OwnedWindows.OfType<ChatShortcutCaptureDialog>());
            capture.FindControl<Button>("BtnReset")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            deadline = DateTime.UtcNow.AddSeconds(10);
            while (DateTime.UtcNow < deadline && p.ChatShortcutKey != "T") { Dispatcher.UIThread.RunJobs(); await Task.Yield(); }
            Dispatcher.UIThread.RunJobs();

            Assert.Equal("Control", p.ChatShortcutModifiers);
            Assert.Equal("Ctrl+T", devices.FindControl<TextBlock>("TxtChatShortcutLabelDevices")!.Text);
            Assert.Equal("Ctrl+T", cell.FindControl<TextBlock>("TxtChatShortcutLabel")!.Text);
            Assert.Equal("Ctrl+T", hero.ViewModel.ChatShortcutHint);
        }
        finally
        {
            foreach (var w in shell.OwnedWindows.ToArray()) w.Close();
            shell.RequestExit();
            (p.ChatShortcutKey, p.ChatShortcutModifiers, p.ChatShortcutGlobal) = old;
        }
    });
}
