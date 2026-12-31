using System;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Controls.Rows;
using ConditioningControlPanel.Avalonia.Controls.Super;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Super;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Lane j8 item 11. What a WPF 7.4.5 player sees in the Subliminal page's gold box: Afterglow's own rows
/// (SubliminalFeatureControl.xaml:207-268, already SuperPageRows.Afterglow here) and then the October
/// "Afterglow options" fold, placed Collapsed at :270 but shown by its own Loaded handler
/// (AfterglowOptionsBox.xaml.cs:25-30 -> RefreshVisibility :52-56) whenever Afterglow is switched on or
/// unlocked. Its sliders write the Afterglow* settings and save. Still: C:/Projects/ccp-p9-proof/j8/.
/// </summary>
public sealed class AfterglowOptionsBoxTests
{
    [Fact]
    public void The_subliminal_gold_box_shows_the_afterglow_options_fold_as_wpf_and_its_rows_write_the_settings() => AvaloniaTestDispatcher.Run(() =>
    {
        ShellTestPlatform.Ensure();
        var oldLanguage = LocalizationManager.Instance.CurrentLanguage;
        LocalizationManager.Instance.SetLanguage("en");
        var oldService = CoreSettings.ServiceProvider;
        var oldPremium = CoreEntitlement.HasPremiumProvider;
        var oldTrying = SuperAccess.TryingProvider;
        var service = new SettingsService();
        Window? window = null;
        try
        {
            CoreSettings.ServiceProvider = () => service;
            SuperAccess.TryingProvider = () => null;

            // Locked (free, no try) with the switch off: WPF never shows the box.
            CoreEntitlement.HasPremiumProvider = () => false;
            SuperAccess.Set(SuperEffect.Afterglow, false);
            var page = new SubliminalFeatureControl();
            window = new Window { Content = new ScrollViewer { Content = page }, Width = 1100, Height = 2200 };
            window.Show(); Dispatcher.UIThread.RunJobs();
            var gold = Assert.Single(page.GetLogicalDescendants().OfType<SuperBox>());
            var body = Assert.IsAssignableFrom<Panel>(gold.Body);
            var options = Assert.Single(body.Children.OfType<AfterglowOptionsBox>());
            var rows = Assert.Single(body.Children.OfType<SuperOptionRows>());
            Assert.True(body.Children.IndexOf(rows) < body.Children.IndexOf(options));   // after Afterglow's own rows
            Assert.Equal(SuperOptionRows.GoldHue, RowHue.GetHue(options));
            Assert.False(options.IsVisible);

            // Unlocked (BASIC and up): shown, folded behind its header, as WPF.
            CoreEntitlement.HasPremiumProvider = () => true;
            SuperAccess.Set(SuperEffect.Afterglow, true);   // raises SuperAccess.Changed
            Dispatcher.UIThread.RunJobs();
            Assert.True(options.IsVisible);
            Assert.False(options.IsOpen);
            Assert.Contains(options.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text == Loc.Get("super_afterglow_options"));

            options.SetOpen(true);
            Dispatcher.UIThread.RunJobs();
            var labels = options.GetLogicalDescendants().OfType<RowLabel>().ToList();
            Assert.Equal(new[]
            {
                Loc.Get("super_afterglow_frequency"), Loc.Get("super_afterglow_count"), Loc.Get("super_afterglow_size"),
                Loc.Get("super_afterglow_duration"), Loc.Get("super_afterglow_opacity"), Loc.Get("super_afterglow_tilt"),
            }, labels.Select(l => l.Text));
            Assert.All(labels, l => Assert.NotNull(l.Emblem));

            // Same settings as WPF, saved.
            var sliders = options.GetLogicalDescendants().OfType<Slider>().ToList();
            Assert.Equal(6, sliders.Count);
            sliders[0].Value = 8; sliders[1].Value = 3; sliders[2].Value = 2; sliders[3].Value = 9; sliders[4].Value = 40; sliders[5].Value = 1;
            var s = service.Current;
            Assert.Equal((8, 3, 2, 9, 40, 1), (s.AfterglowFrequency, s.AfterglowCount, s.AfterglowSize, s.AfterglowDuration, s.AfterglowOpacity, s.AfterglowTilt));
            Assert.Contains(options.GetLogicalDescendants().OfType<RowValue>(), v => v.Text == "40%");
            s.AfterglowColorA = "#112233";
            options.ResetColours();
            Assert.Equal(AfterglowOptions.ColorADefault, s.AfterglowColorA);
            Assert.Equal(AfterglowOptions.ColorBDefault, s.AfterglowColorB);
            // Defaults back for the still.
            sliders[0].Value = 5; sliders[1].Value = 1; sliders[2].Value = 5; sliders[3].Value = 5; sliders[4].Value = 100; sliders[5].Value = 5;
            Dispatcher.UIThread.RunJobs();

            if (Directory.Exists("C:/Projects"))
            {
                Directory.CreateDirectory("C:/Projects/ccp-p9-proof/j8");
                var size = new PixelSize((int)Math.Ceiling(window.Bounds.Width), (int)Math.Ceiling(window.Bounds.Height));
                using var rtb = new RenderTargetBitmap(size, new Vector(96, 96));
                rtb.Render(window);
                using var ms = new MemoryStream();
                rtb.Save(ms);
                ms.Position = 0;
                using var full = SkiaSharp.SKBitmap.Decode(ms);
                var at = gold.TranslatePoint(new Point(0, 0), window)!.Value;
                var r = new SkiaSharp.SKRectI((int)at.X, (int)Math.Max(0, at.Y - 10), (int)Math.Min(full.Width, at.X + gold.Bounds.Width + 10),
                    (int)Math.Min(full.Height, at.Y + gold.Bounds.Height + 10));
                using var crop = new SkiaSharp.SKBitmap();
                full.ExtractSubset(crop, r);
                using var img = SkiaSharp.SKImage.FromBitmap(crop);
                using var png = img.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
                File.WriteAllBytes("C:/Projects/ccp-p9-proof/j8/11-subliminal-goldbox-afterglow-options.png", png.ToArray());
            }

            // Switched off again but still unlocked: WPF keeps it shown (switched on OR unlocked).
            SuperAccess.Set(SuperEffect.Afterglow, false);
            Dispatcher.UIThread.RunJobs();
            Assert.True(options.IsVisible);
        }
        finally
        {
            window?.Close(); CoreSettings.ServiceProvider = oldService;
            CoreEntitlement.HasPremiumProvider = oldPremium; SuperAccess.TryingProvider = oldTrying;
            service.SealForReset();
            LocalizationManager.Instance.SetLanguage(oldLanguage);
        }
    });
}
