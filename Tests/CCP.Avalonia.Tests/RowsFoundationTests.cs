using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Controls.Rows;
using ConditioningControlPanel.Emblems;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Lane R0 of the parity push (2026-12-09): the Readable Rows names the page lanes write against exist
/// on the Avalonia head and behave as WPF 7.4.5 (DoorLabel, RowFraction + Inverse, RowComboFit, the
/// OptionRow and RowComboBoxStyle themes, and the PinkSlider fill that follows RowHue.SliderFill).
/// </summary>
public sealed class RowsFoundationTests
{
    private static readonly Color Green = Color.FromArgb(0xFF, 0x5C, 0xE0, 0xA5);

    private static void EnsureApp()
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
    }

    private static Window Show(Control content, double width = 400)
    {
        var w = new Window { Width = width, Height = 300, Content = content };
        w.Show();
        Dispatcher.UIThread.RunJobs();
        return w;
    }

    private static T Res<T>(string key) where T : class
    {
        Assert.True(Application.Current!.TryGetResource(key, ThemeVariant.Dark, out var v), "missing resource " + key);
        return Assert.IsAssignableFrom<T>(v);
    }

    [Fact]
    public void RowFraction_reads_value_over_max_and_the_inverse_reads_the_period()
    {
        Assert.Equal(0.5, RowFraction.Instance.Fraction(new object?[] { 90.0, 180.0 }), 6);
        Assert.Equal(1.0, RowFraction.Instance.Fraction(new object?[] { 400.0, 180.0 }), 6);
        Assert.Equal(0.0, RowFraction.Instance.Fraction(new object?[] { 5.0 }), 6);
        // "every N seconds": Minimum = most often = 1, Maximum = 0.
        Assert.Equal(1.0, RowFraction.Inverse.Fraction(new object?[] { 10.0, 60.0, 10.0 }), 6);
        Assert.Equal(0.0, RowFraction.Inverse.Fraction(new object?[] { 60.0, 60.0, 10.0 }), 6);
        Assert.Equal(0.5, RowFraction.Inverse.Fraction(new object?[] { 35.0, 60.0, 10.0 }), 6);
        Assert.Equal(0.75, RowFraction.Inverse.Fraction(new object?[] { 15.0, 60.0 }), 6);   // min defaults to 0
        Assert.True(RowFraction.Inverse.IsInverse);
        Assert.False(RowFraction.Instance.IsInverse);
    }

    [Fact]
    public Task A_door_label_wears_its_own_key_else_the_inherited_hue() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        var door = new DoorLabel { Text = "Benachrichtigungen" };
        var keyed = new DoorLabel { Text = "Audio", HueKey = "SectionHueAudioBrush" };
        var box = new StackPanel { Children = { door, keyed } };
        RowHue.SetHue(box, Green);
        var w = Show(box);
        try
        {
            Assert.Equal(Green, door.EffectiveHue);
            var audio = Res<ISolidColorBrush>("SectionHueAudioBrush").Color;
            Assert.Equal(audio, keyed.EffectiveHue);
            var light = Res<ISolidColorBrush>("TextLightBrush").Color;
            Assert.Equal(RowHue.ToColor(EmblemPalette.LabelTint(RowHue.ToArgb(light), RowHue.ToArgb(Green))),
                Assert.IsAssignableFrom<ISolidColorBrush>(door.Foreground).Color);
            Assert.Equal(RowFonts.DoorSize, door.FontSize);
            Assert.Equal(FontWeight.Bold, door.FontWeight);
            Assert.Equal(TextWrapping.Wrap, door.TextWrapping);
            Assert.Equal(TextTrimming.None, door.TextTrimming);

            keyed.HueKey = null;
            Assert.Equal(Green, keyed.EffectiveHue);
            RowHue.SetHue(box, Colors.Transparent);
            Assert.Equal(Res<ISolidColorBrush>("PinkBrush").Color, door.EffectiveHue);
        }
        finally { w.Close(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task The_row_themes_exist_with_the_WPF_values() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        var row = new Grid { Theme = Res<ControlTheme>("OptionRow") };
        var combo = new ComboBox { Theme = Res<ControlTheme>("RowComboBoxStyle"), ItemsSource = new[] { "One" } };
        var w = Show(new StackPanel { Children = { row, combo } });
        try
        {
            Assert.Equal(RowFonts.RowMinHeight, row.MinHeight);
            Assert.Equal(14, combo.FontSize);
            Assert.Equal(FontWeight.Bold, combo.FontWeight);
            Assert.True(RowComboFit.GetFit(combo));
            Assert.StartsWith("Nunito", combo.FontFamily.Name, StringComparison.Ordinal);
        }
        finally { w.Close(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task A_row_combo_grows_to_its_longest_value_and_trims_past_the_cap() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        var theme = Res<ControlTheme>("RowComboBoxStyle");
        var combo = new ComboBox
        {
            Theme = theme,
            Width = 80,
            HorizontalAlignment = HorizontalAlignment.Right,
            ItemsSource = new[] { "Short", "Default (follow multi-monitor)" },
            SelectedIndex = 1,
        };
        var label = new RowLabel { Text = "Monitor" };
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumn(combo, 1);
        row.Children.Add(label);
        row.Children.Add(combo);
        var w = Show(row, 700);
        try
        {
            RowComboFit.Refresh(combo);
            Dispatcher.UIThread.RunJobs();
            double need = RowComboFit.Need(combo);
            Assert.True(need > 150, "the longest value needs more than the authored 80 px: " + need);
            Assert.Equal(Math.Min(need, RowComboFit.HardCap), combo.MinWidth, 1);
            Assert.False(RowComboFit.SelectionCut(combo));

            // A narrow row: the box stops at the cap, the value is trimmed and the tip carries it whole.
            w.Width = 230;
            Dispatcher.UIThread.RunJobs();
            RowComboFit.Refresh(combo);
            Dispatcher.UIThread.RunJobs();
            RowComboFit.Refresh(combo);
            Dispatcher.UIThread.RunJobs();
            Assert.True(combo.MinWidth <= 230 * RowComboFit.RowShare + 0.5, "capped at 60% of the row: " + combo.MinWidth);
            Assert.True(RowComboFit.SelectionCut(combo));
            var tip = Assert.IsType<StackPanel>(ToolTip.GetTip(combo));
            Assert.Equal("Default (follow multi-monitor)", Assert.IsType<TextBlock>(tip.Children[0]).Text);
            Assert.Equal(TextTrimming.CharacterEllipsis, RowComboFit.ValueText(combo)?.TextTrimming);

            // A lock borrowing the tip gets the box's own (none) and hands it back.
            global::ConditioningControlPanel.Avalonia.Views.Features.SessionLock.ApplyLockToolTip(combo, true, "locked");
            Assert.Equal("locked", ToolTip.GetTip(combo));
            global::ConditioningControlPanel.Avalonia.Views.Features.SessionLock.ApplyLockToolTip(combo, false, null);
            Assert.IsType<StackPanel>(ToolTip.GetTip(combo));
        }
        finally { w.Close(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task A_pink_slider_fills_in_the_slider_fill_hue_and_falls_back_to_pink() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        var slider = new Slider { Minimum = 0, Maximum = 10, Value = 5, Width = 200 };
        var box = new StackPanel { Children = { slider } };
        var w = Show(box);
        try
        {
            var fill = slider.GetVisualDescendants().OfType<RepeatButton>().First(b => b.Name == "PART_DecreaseButton");
            Assert.Equal(Res<ISolidColorBrush>("PinkBrush").Color, Assert.IsAssignableFrom<ISolidColorBrush>(fill.Background).Color);
            RowHue.SetHue(box, Green);
            RowHue.SetTintSliders(box, true);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Green, Assert.IsAssignableFrom<ISolidColorBrush>(fill.Background).Color);
            RowHue.SetTintSliders(box, false);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Res<ISolidColorBrush>("PinkBrush").Color, Assert.IsAssignableFrom<ISolidColorBrush>(fill.Background).Color);
        }
        finally { w.Close(); }
        return Task.CompletedTask;
    });
}
