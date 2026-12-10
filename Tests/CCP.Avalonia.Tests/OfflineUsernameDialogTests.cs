using System;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using Xunit;
using AvApp = ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;

/// <summary>Lane y13, unread file OfflineUsernameDialog (WPF Dialogs/OfflineUsernameDialog.xaml(.cs)):
/// the 450-wide card (320 tall, see below), Confirm only from two trimmed characters, Enter accepts, Escape cancels, the
/// count line reads label_char_count_of_max. Still: C:/Projects/ccp-p9-proof/y13/.</summary>
public sealed class OfflineUsernameDialogTests
{
    private static void Platform()
    {
        if (Application.Current is null)
            AppBuilder.Configure<AvApp>()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
    }

    [Fact]
    public void Offline_dialog_matches_the_wpf_card_and_keys() => AvaloniaTestDispatcher.Run(() =>
    {
        Platform();
        var dialog = new OfflineUsernameDialog();
        try
        {
            dialog.Show();
            Dispatcher.UIThread.RunJobs();
            var proof = Environment.GetEnvironmentVariable("CCP_Y13_PROOF");
            if (!string.IsNullOrEmpty(proof))
            {
                Directory.CreateDirectory(proof);
                using var frame = dialog.CaptureRenderedFrame()!;
                frame.Save(Path.Combine(proof, $"offline-username-{dialog.Height}.png"));
            }

            Assert.Equal(450, dialog.Width);
            // WPF OfflineUsernameDialog.xaml:6 Height="300". Lane q11 (f6e32579c2) sizes the card to its content over a
            // 300 floor, so English, which fits, opens at WPF's 300; a longer language grows just enough to keep the
            // buttons whole (NameDialogSizeTests pins every language).
            Assert.Equal(300, dialog.Height);
            var box = dialog.FindControl<TextBox>("TxtUsername")!;
            var confirm = dialog.FindControl<Button>("BtnConfirm")!;
            box.Text = " a ";
            Dispatcher.UIThread.RunJobs();
            Assert.False(confirm.IsEnabled);
            box.Text = "ab";
            Dispatcher.UIThread.RunJobs();
            Assert.True(confirm.IsEnabled);
            Assert.Equal(ConditioningControlPanel.Localization.Loc.GetF("label_char_count_of_max", 2, 30),
                dialog.FindControl<TextBlock>("TxtCharCount")!.Text);

            box.Focus();
            dialog.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("ab", dialog.Username);
            Assert.False(dialog.IsVisible);
        }
        finally { dialog.Close(); }

        var cancelled = new OfflineUsernameDialog();
        try
        {
            cancelled.Show();
            Dispatcher.UIThread.RunJobs();
            var box = cancelled.FindControl<TextBox>("TxtUsername")!;
            box.Text = "abc";
            box.Focus();
            cancelled.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, "");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("", cancelled.Username);
            Assert.False(cancelled.IsVisible);
        }
        finally { cancelled.Close(); }
    });
}
