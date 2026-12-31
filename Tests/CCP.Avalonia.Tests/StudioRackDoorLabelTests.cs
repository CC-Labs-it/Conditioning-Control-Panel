using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Controls.Rows;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.UI;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Audit c33 item 1. WPF StudioTabView.xaml.cs:833-838 and :988-994: every rack row's caption, resting and checked,
/// is a <see cref="DoorLabel"/> (up to 16 Bold Nunito tinted with the Studio hue, wrapping so the row grows, never
/// trimmed). With CCP_TEST_EVIDENCE_DIR set, the rack is drawn in English and in German for the eye check.
/// </summary>
public sealed class StudioRackDoorLabelTests
{
    private static readonly string[] Keys =
    {
        "flash", "video", "subliminal", "spiral", "pinkfilter", "visuals", "bubbles", "bubblecount",
        "lockcard", "bouncingtext", "mindwipe", "haptics", "scheduler", "ramp",
    };

    [Fact]
    public Task Every_rack_caption_is_the_studio_door_label_resting_and_checked() => Run((shell, rack) =>
    {
        var studio = ((ISolidColorBrush)Application.Current!.FindResource(StudioRackRules.SelectedBarBrushKey)!).Color;
        foreach (var key in Keys)
        {
            var label = Assert.IsType<DoorLabel>(rack.LabelFor(key));
            AssertDoorLabel(label, studio);
            Assert.False(string.IsNullOrWhiteSpace(label.Text));
            Assert.Equal(new Thickness(0, 4, 0, 4), label.Margin);
        }
        // The checked tile wears the same label (only rows with art have a tile).
        foreach (var key in new[] { "flash", "bubbles", "subliminal" })
        {
            var tileLabel = Assert.IsType<DoorLabel>(rack.RowStatesFor(key).TileLabel);
            AssertDoorLabel(tileLabel, studio);
            Assert.Equal(rack.LabelFor(key)!.Text, tileLabel.Text);
        }
    });

    [Fact]
    public Task A_long_German_caption_wraps_and_its_row_holds_it() => Run((shell, rack) =>
    {
        var lang = LocalizationManager.Instance.CurrentLanguage;
        try
        {
            Still(shell, rack, "en");
            var ramp = Row(rack, "ramp");
            Assert.Equal(48, ramp.Bounds.Height, 0.5);                 // one line stays inside 48

            LocalizationManager.Instance.SetLanguage("de");
            rack.OnTabShown();
            Dispatcher.UIThread.RunJobs();
            HeadlessFrame.Publish(shell);
            var label = rack.LabelFor("ramp")!;
            Assert.Equal(Loc.Get("section_intensity_ramp").TrimStart('⚡', ' '), label.Text);
            Assert.Equal(TextTrimming.None, label.TextTrimming);
            Assert.True(label.Bounds.Height > 30, $"the German caption should wrap onto two lines ({label.Bounds.Height})");
            Assert.True(ramp.Bounds.Height >= Math.Max(48, label.Bounds.Height), $"both lines should fit in the row ({ramp.Bounds.Height})");
            Still(shell, rack, "de");
            Still(shell, rack, "de-ramp", ramp);
        }
        finally
        {
            LocalizationManager.Instance.SetLanguage(lang);
            rack.OnTabShown();
            Dispatcher.UIThread.RunJobs();
        }
    });

    private static void AssertDoorLabel(DoorLabel label, Color studio)
    {
        Assert.Equal(StudioRackRules.SelectedBarBrushKey, label.HueKey);
        Assert.InRange(label.FontSize, OneLineCaption.SmallestWord, RowFonts.DoorSize);   // 16, less for a long name
        Assert.Equal(FontWeight.Bold, label.FontWeight);
        Assert.Equal(RowFonts.Nunito, label.FontFamily);
        Assert.Equal(TextWrapping.Wrap, label.TextWrapping);
        Assert.Equal(TextTrimming.None, label.TextTrimming);
        Assert.Equal(studio, label.EffectiveHue);
    }

    internal static RadioButton Row(StudioTabView rack, string key) =>
        rack.GetVisualDescendants().OfType<RadioButton>().First(r => r.Tag as string == key);

    private static void Still(MainShellWindow shell, StudioTabView rack, string lang, Control? inView = null)
    {
        if (Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is not { Length: > 0 } evidence) return;
        Directory.CreateDirectory(evidence);
        rack.FocusRackEntry("flash");
        Dispatcher.UIThread.RunJobs();
        if (inView != null) { inView.BringIntoView(); Dispatcher.UIThread.RunJobs(); }
        HeadlessFrame.Publish(shell);
        using var frame = shell.CaptureRenderedFrame();
        frame?.Save(Path.Combine(evidence, $"StudioRack-{lang}.png"));
    }

    internal static Task Run(Action<MainShellWindow, StudioTabView> body, Action? after = null) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        LocalizationManager.Instance.SetLanguage("en");
        var shell = new MainShellWindow { Width = 1400, Height = 1000 };
        try
        {
            shell.Show();
            shell.ShowTab("studio");
            HeadlessFrame.Publish(shell);
            body(shell, shell.StudioRack!);
        }
        finally
        {
            shell.Close();
            after?.Invoke();
        }
        return Task.CompletedTask;
    });
}
