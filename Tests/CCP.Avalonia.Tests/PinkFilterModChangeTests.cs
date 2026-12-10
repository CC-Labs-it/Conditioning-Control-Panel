using System;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF PinkFilterFeatureControl.xaml.cs:35, :57-60: the rack keeps the page for good, so a mod
/// switch repaints the colour swatch (and with it the Two-tone "too close" line) when the user has no hex of their own.</summary>
public sealed class PinkFilterModChangeTests
{
    [Fact]
    public void A_mod_change_repaints_the_swatch() => AvaloniaTestDispatcher.Run(() =>
    {
        ShellTestPlatform.Ensure();
        var provider = CoreSettings.ServiceProvider;
        var filter = CoreMods.FilterColorRgbProvider;
        var service = new SettingsService();
        Window? window = null;
        try
        {
            CoreSettings.ServiceProvider = () => service;
            service.Current.PinkFilterColor = "";
            (byte R, byte G, byte B) modColour = (0xFF, 0x69, 0xB4);
            CoreMods.FilterColorRgbProvider = () => modColour;
            var page = new PinkFilterFeatureControl();
            window = new Window { Content = page, Width = 900, Height = 1400 };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Color.FromRgb(0xFF, 0x69, 0xB4), page.SwatchColor);

            modColour = (0x30, 0x90, 0xFF);
            CoreMods.RaiseModChanged(null, new ModPackage(new ModManifest(), null, true));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Color.FromRgb(0x30, 0x90, 0xFF), page.SwatchColor);

            // Off the tree the page no longer listens.
            window.Close();
            window = null;
            Dispatcher.UIThread.RunJobs();
            modColour = (0x10, 0x10, 0x10);
            CoreMods.RaiseModChanged(null, new ModPackage(new ModManifest(), null, true));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Color.FromRgb(0x30, 0x90, 0xFF), page.SwatchColor);
        }
        finally
        {
            window?.Close();
            CoreMods.FilterColorRgbProvider = filter;
            CoreSettings.ServiceProvider = provider;
            service.SealForReset();
        }
    });
}
