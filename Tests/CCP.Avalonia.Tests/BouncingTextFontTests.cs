using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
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
        }
        finally
        {
            host.Close();
            CoreSettings.ServiceProvider = provider;
        }
        return Task.CompletedTask;
    });
}
