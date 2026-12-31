using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Controls.Rows;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Windows.Street;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>The big on and off button and its sixteen scenes (owner 2026-12-24). CCP_ROWS_DUMP=dir also draws every
/// feature off, just clicked, on, and as a picked rack row.</summary>
public sealed class FeatureButtonTests
{
    private static void Boot()
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
    }

    private static Task Run(bool calm, Action act) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Boot();
        StreetClock.CalmForTests = calm;
        StreetClock.ByHandForTests = true;
        try { act(); }
        finally { StreetClock.CalmForTests = null; StreetClock.ByHandForTests = false; }
        return Task.CompletedTask;
    });

    [Fact]
    public Task A_click_lights_it_and_it_rests_when_off_or_hidden() => Run(calm: false, () =>
    {
        var button = new FeatureButton { Feature = "bubbles", Content = "🫧 Bubble Pop", Width = 500 };
        var host = new Panel { Children = { button } };
        var window = new Window { Width = 560, Height = 200, Content = host };
        try
        {
            window.Show();
            HeadlessFrame.Publish(window);
            Assert.False(button.Scene!.IsMoving);
            Assert.Equal("Bubble Pop", AutomationProperties.GetName(button));
            var at = button.TranslatePoint(new Point(400, 60), window)!.Value;
            window.MouseDown(at, MouseButton.Left); window.MouseUp(at, MouseButton.Left);
            Assert.True(button.IsChecked);
            Assert.True(button.Scene.IsMoving);
            host.IsVisible = false;
            Assert.False(button.Scene.IsMoving);
            host.IsVisible = true;
            Assert.True(button.Scene.IsMoving);
            button.Focus();
            window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None); window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
            Assert.False(button.IsChecked);
            button.Scene.Clock.Advance(1);
            Assert.False(button.Scene.IsMoving);
        }
        finally { window.Close(); }
    });

    /// <summary>A session locks the button on a page that is already drawn: dimmed while locked, whole again after.</summary>
    [Fact]
    public Task Locked_is_dimmed_and_unlocked_is_whole_again() => Run(calm: true, () =>
    {
        var button = new FeatureButton { Feature = "bubbles", Content = "Bubble Pop", Width = 500 };
        var window = new Window { Width = 560, Height = 200, Content = button };
        try
        {
            window.Show();
            HeadlessFrame.Publish(window);
            Assert.Equal(1, button.Opacity);
            button.IsEnabled = false;
            Assert.Equal(.6, button.Opacity);
            button.IsEnabled = true;
            Assert.Equal(1, button.Opacity);
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task Calm_never_moves() => Run(calm: true, () =>
    {
        var button = new FeatureButton { Feature = "spiral", Content = "Spiral", IsChecked = true, Width = 500 };
        var window = new Window { Width = 560, Height = 200, Content = button };
        try
        {
            window.Show();
            HeadlessFrame.Publish(window);
            Assert.False(button.Scene!.IsMoving);
            Assert.True(button.Scene.Lit);
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task A_page_that_refuses_the_click_gets_no_burst() => Run(calm: false, () =>
    {
        var button = new FeatureButton { Feature = "spiral", Content = "Spiral", Width = 500 };
        var asked = 0;
        button.IsCheckedChanged += (_, _) => { if (button.IsChecked == true) { asked++; button.IsChecked = false; } };
        var window = new Window { Width = 560, Height = 200, Content = button };
        try
        {
            window.Show();
            HeadlessFrame.Publish(window);
            button.Focus();
            window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None); window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
            Assert.Equal(1, asked);
            Assert.False(button.IsChecked);
            button.Scene!.Clock.Advance(1);
            Assert.False(button.Scene.IsMoving);
            Assert.False(button.Scene.Lit);
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task A_click_on_the_name_flips_the_switch_and_a_locked_one_stays() => Run(calm: true, () =>
    {
        var toggle = new CheckBox { Width = 50 };
        var label = new RowLabel { Text = "Auto-connect" };
        var row = new RowCell { Width = 400, Background = Brushes.Transparent, Children = { label, toggle } };
        var window = new Window { Width = 440, Height = 200, Content = row };
        try
        {
            window.Show();
            HeadlessFrame.Publish(window);
            var clicks = 0;
            toggle.Click += (_, _) => clicks++;
            void Tap(Control c)
            {
                var at = c.TranslatePoint(new Point(12, c.Bounds.Height / 2), window)!.Value;
                window.MouseDown(at, MouseButton.Left); window.MouseUp(at, MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
            }
            Tap(label);
            Assert.True(toggle.IsChecked);
            Assert.Equal(1, clicks);
            Tap(toggle);   // the switch itself still flips once
            Assert.False(toggle.IsChecked);
            Assert.Equal(2, clicks);
            toggle.IsEnabled = false;
            Tap(label);
            Assert.False(toggle.IsChecked);
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(500)]
    [InlineData(294)]
    public Task A_long_name_stays_inside(double width) => Run(calm: true, () =>
    {
        foreach (var name in new[] { "Bouncing Text", "Intensitätssteigerung", "Подсознательные сообщения", "Contagem de Bolhas" })
        {
            var button = new FeatureButton { Feature = "ramp", Content = name, Width = width };
            var window = new Window { Width = 560, Height = 200, Content = button };
            try
            {
                window.Show();
                HeadlessFrame.Publish(window);
                var title = global::Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(button).OfType<TextBlock>().First(t => t.Text == name);
                Assert.True(title.TextLayout.WidthIncludingTrailingWhitespace <= title.Bounds.Width + 1, $"{name} at {width}");
                Assert.DoesNotContain(title.TextLayout.TextLines, l => l.HasCollapsed);
                Assert.True(title.FontSize >= 14);
            }
            finally { window.Close(); }
        }
    });

    [Fact]
    public Task Sheet() => Run(calm: false, () =>
    {
        var keys = FeatureScenes.Keys.ToArray();
        Assert.Equal(19, keys.Length);   // sixteen Studio features and the three sources of Library > Assets
        var grid = new StackPanel { Background = new SolidColorBrush(Color.Parse("#0A0812")) };
        var scenes = new System.Collections.Generic.List<(FeatureScene Scene, int Column)>();
        var clicked = new System.Collections.Generic.List<FeatureButton>();
        foreach (var key in keys)
        {
            var line = new StackPanel { Orientation = global::Avalonia.Layout.Orientation.Horizontal, Spacing = 18, Margin = new Thickness(14, 8) };
            for (int i = 0; i < 3; i++)
            {
                var b = new FeatureButton { Feature = key, Content = key, Width = 420, IsChecked = i > 0 };
                line.Children.Add(b);
                clicked.Add(b);
            }
            foreach (bool lit in new[] { true, false })
                line.Children.Add(new FeatureScene(key, 8, row: true) { Width = 212, Height = 56, Lit = lit });
            grid.Children.Add(line);
        }
        var window = new Window { Width = 1810, Height = 19 * 156, Content = grid };
        try
        {
            window.Show();
            HeadlessFrame.Publish(window);
            foreach (var b in clicked) b.Scene!.Clock.Advance(3);
            for (int i = 1; i < clicked.Count; i += 3)
            {
                clicked[i].Scene!.Kick();
                for (int k = 0; k < 9; k++) clicked[i].Scene!.Clock.Advance(.04);
            }
            HeadlessFrame.Publish(window);
            if (Environment.GetEnvironmentVariable("CCP_ROWS_DUMP") is not { Length: > 0 } dir) return;
            Directory.CreateDirectory(dir);
            using var bmp = new RenderTargetBitmap(new PixelSize(1810, 19 * 156), new Vector(96, 96));
            bmp.Render(window);
            bmp.Save(Path.Combine(dir, "scenes.png"), PngBitmapEncoderOptions.Default);
        }
        finally { window.Close(); }
    });
}
