using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Localization;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF Views/Deeper/UrlPromptDialog.xaml.cs:22-37: the field opens focused with its text selected, and only an
/// absolute http(s) URL is accepted; anything else shows "deeper_url_prompt_invalid" and keeps the dialog open.
/// Still: C:/Projects/ccp-p9-proof/y24/.</summary>
public sealed class DeeperUrlPromptTests
{
    [Fact]
    public Task OnlyAnAbsoluteHttpUrlIsAccepted() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var lang = LocalizationManager.Instance.CurrentLanguage;
        LocalizationManager.Instance.SetLanguage("en");
        var dialog = new UrlPromptDialog();
        try
        {
            dialog.Show();
            Dispatcher.UIThread.RunJobs();
            var url = dialog.FindControl<TextBox>("TxtUrl")!;
            var ok = dialog.FindControl<Button>("BtnOk")!;
            var error = dialog.FindControl<TextBlock>("TxtError")!;
            Assert.True(url.IsFocused);

            foreach (var bad in new[] { "example.com/a.ccpenh.json", "file:///C:/a.ccpenh.json", "ftp://host/a.ccpenh.json", "  " })
            {
                error.IsVisible = false;
                url.Text = bad;
                ok.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.True(error.IsVisible, bad);
                Assert.Equal(Loc.Get("deeper_url_prompt_invalid"), error.Text);
                Assert.Null(dialog.Result);
                Assert.True(dialog.IsVisible);
            }

            if (Directory.Exists("C:/Projects"))
            {
                url.Text = "example.com/a.ccpenh.json";
                Dispatcher.UIThread.RunJobs();
                Directory.CreateDirectory("C:/Projects/ccp-p9-proof/y24");
                var size = new PixelSize((int)Math.Ceiling(dialog.Bounds.Width), (int)Math.Ceiling(dialog.Bounds.Height));
                using var rtb = new RenderTargetBitmap(size, new Vector(96, 96));
                rtb.Render(dialog);
                rtb.Save("C:/Projects/ccp-p9-proof/y24/19-deeper-url-prompt-invalid.png");
            }

            url.Text = "  https://example.com/a.ccpenh.json ";
            ok.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("https://example.com/a.ccpenh.json", dialog.Result);
        }
        finally { dialog.Close(); LocalizationManager.Instance.SetLanguage(lang); }
        return Task.CompletedTask;
    });
}
