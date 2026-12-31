using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Localization;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// The two name dialogs keep WPF's window size (DisplayNameDialog.xaml:6 Height 240, OfflineUsernameDialog.xaml:6
/// Height 300) wherever the content fits, and never repeat WPF's cut: in WPF 7.4.5 the registration mode's warning
/// panel pushes the buttons row past the 240 px window (a WPF probe measured the Grid at 220.43 px in a 198 px slot,
/// buttons cut at y 219) and the star row holding the counter and the status line gets 0 px. Here the input, the
/// status line and both buttons stay whole in every mode, in English and German; the counter WPF never shows
/// stays hidden.
/// </summary>
public sealed class NameDialogSizeTests
{
    private static void SetupHeadless()
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
    }

    private static void AssertWhole(Window w, Control? c, string what)
    {
        if (c is not { IsVisible: true }) return;
        var top = c.TranslatePoint(new Point(0, 0), w)!.Value;
        var bottom = top.Y + c.Bounds.Height;
        // 1 px rim (DisplayNameDialog.xaml:16 BorderThickness 1) plus the Grid's 20 px margin below.
        Assert.True(bottom <= w.ClientSize.Height - 21 + 0.5, $"{what} ends at {bottom:0.##} in a {w.ClientSize.Height:0.##} px window");
        Assert.True(c.Bounds.Height > 0, $"{what} has no height");
    }

    private static void Still(Window w, string name)
    {
        if (Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is not { Length: > 0 } evidence) return;
        Directory.CreateDirectory(evidence);
        using var frame = w.CaptureRenderedFrame();
        frame?.Save(Path.Combine(evidence, name + ".png"));
    }

    private static void Check(Window w, double wpfHeight, string still, Action<Window>? shown = null)
    {
        w.Show();
        Dispatcher.UIThread.RunJobs();
        shown?.Invoke(w);
        Dispatcher.UIThread.RunJobs();
        w.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        try
        {
            Assert.True(w.ClientSize.Height >= wpfHeight - 0.5, $"{still}: {w.ClientSize.Height} under WPF's {wpfHeight}");
            foreach (var name in new[] { "TxtDisplayName", "TxtUsername", "TxtStatus", "BtnCancel", "BtnConfirm" })
                AssertWhole(w, w.FindControl<Control>(name), $"{still} {name}");
            Assert.False(w.FindControl<TextBlock>("TxtCharCount")!.IsVisible);
            Still(w, still);
        }
        finally { w.Close(); }
    }

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public Task Every_mode_keeps_input_status_and_buttons_whole(string lang) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        SetupHeadless();
        var loc = LocalizationManager.Instance;
        var old = loc.CurrentLanguage;
        loc.SetLanguage(lang);
        try
        {
            Check(new DisplayNameDialog(), 240, $"DisplayName-register-{lang}");
            Check(new DisplayNameDialog(isChangeName: true, currentName: "Someone"), 240, $"DisplayName-change-{lang}");
            Check(new DisplayNameDialog("delete"), 240, $"DisplayName-delete-{lang}");
            var required = new DisplayNameDialog("Suggested", _ => Task.FromResult<string?>(null));
            Check(required, 240, $"DisplayName-required-{lang}");
            // A failed save (DisplayNameDialog.axaml.cs SaveRequired): set after Show, since a text change clears the line.
            Check(new DisplayNameDialog("Suggested", _ => Task.FromResult<string?>(null)), 240, $"DisplayName-required-status-{lang}", w =>
            {
                typeof(DisplayNameDialog).GetMethod("ShowStatus", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(w, new object?[] { Loc.Get("msg_failed_to_change_display_name") });
                Assert.True(w.FindControl<TextBlock>("TxtStatus")!.IsVisible);
            });
            Check(new OfflineUsernameDialog(), 300, $"OfflineUsername-{lang}");
        }
        finally { loc.SetLanguage(old); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task Where_WPF_fits_the_window_is_WPFs_size() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        SetupHeadless();
        var loc = LocalizationManager.Instance;
        var old = loc.CurrentLanguage;
        loc.SetLanguage("en");
        try
        {
            // WPF probe: the required ask lays out in 198 of 198 px (no cut), so its window is WPF's 240.
            var required = new DisplayNameDialog("Suggested", _ => Task.FromResult<string?>(null));
            required.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(240, required.ClientSize.Height, 0);
            required.Close();
        }
        finally { loc.SetLanguage(old); }
        return Task.CompletedTask;
    });
}
