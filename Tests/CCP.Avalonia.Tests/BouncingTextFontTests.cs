using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF Helpers/FontPickerHelper.cs: the Bouncing Text picker offers "Fredoka (bundled)" first (:76) and a
/// stored pick draws the app's own Fredoka (Resolve, :163).</summary>
public sealed class BouncingTextFontTests
{
    [Fact]
    public Task Fredoka_is_offered_first_and_a_stored_pick_draws_the_bundled_face() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        SubliminalSilentHintTests.EnsureAvalonia();
        var provider = CoreSettings.ServiceProvider;
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        var host = new Window();
        try
        {
            service.Current.BouncingTextFont = BouncingTextOverlay.BundledFredoka;
            Assert.True(FontManager.Current.TryGetGlyphTypeface(
                new Typeface(BouncingTextOverlay.Family(), FontStyle.Normal, FontWeight.Bold), out var face));
            Assert.StartsWith("Fredoka", face!.FamilyName);

            var card = new BouncingTextFeatureControl();
            host.Content = card;
            host.Show();
            var cmb = card.FindControl<ComboBox>("CmbFont")!;
            var first = Assert.IsType<ComboBoxItem>(cmb.Items.Cast<object>().First());
            Assert.Equal("Fredoka (bundled)", first.Content);
            Assert.Equal("Fredoka (bundled)", first.Tag);
            Assert.Same(first, cmb.SelectedItem);

            if (Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is { Length: > 0 } evidence)
            {
                System.IO.Directory.CreateDirectory(evidence);
                host.Width = 720; host.Height = 1400;
                global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                using (var frame = host.CaptureRenderedFrame())
                    frame?.Save(System.IO.Path.Combine(evidence, "BouncingTextCard-fredoka.png"));
                host.Content = new Border
                {
                    Background = Brushes.Black,
                    Child = new TextBlock
                    {
                        Text = "GOOD GIRL", FontSize = 96, FontWeight = FontWeight.Bold, Foreground = Brushes.HotPink,
                        FontFamily = BouncingTextOverlay.Family(), Margin = new global::Avalonia.Thickness(40),
                    },
                };
                host.Width = 720; host.Height = 220;
                global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                using (var frame = host.CaptureRenderedFrame())
                    frame?.Save(System.IO.Path.Combine(evidence, "BouncingText-fredoka-word.png"));
            }
        }
        finally
        {
            host.Close();
            CoreSettings.ServiceProvider = provider;
        }
        return Task.CompletedTask;
    });

    // WPF BouncingTextService.MeasureText (:247-273) bounces the box FormattedText.Width gives: trailing spaces excluded.
    [Fact]
    public Task Bounce_box_leaves_out_trailing_spaces() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        SubliminalSilentHintTests.EnsureAvalonia();
        var provider = CoreSettings.ServiceProvider;
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        try
        {
            service.Current.BouncingTextFont = "Segoe UI";
            var (bare, height) = BouncingTextOverlay.Measure("GOOD GIRL", 60);
            var (spaced, _) = BouncingTextOverlay.Measure("GOOD GIRL   ", 60);
            Assert.True(bare > 0 && height > 0);
            Assert.Equal(bare, spaced, 3);
        }
        finally { CoreSettings.ServiceProvider = provider; }
        return Task.CompletedTask;
    });
}
