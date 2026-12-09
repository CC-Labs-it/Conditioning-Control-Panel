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
using ConditioningControlPanel.Avalonia.Controls.Super;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Super;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Lane y7, audit c6-3 and c6-5: the Deck look rows fold and lock with the Deck rows (WPF
/// FlashFeatureControl.xaml:474-516), and the corner's tip slip. Stills in C:/Projects/ccp-p9-proof/y7/ when C:/Projects exists.</summary>
public sealed class SuperBoxDeckStillTests
{
    private const string ProofDir = "C:/Projects/ccp-p9-proof/y7";

    [Fact]
    public void The_deck_look_rows_hide_dim_and_show_with_the_deck_rows() => AvaloniaTestDispatcher.Run(() =>
    {
        ShellTestPlatform.Ensure();
        var oldLanguage = LocalizationManager.Instance.CurrentLanguage;
        LocalizationManager.Instance.SetLanguage("en");
        var (oldService, oldPremium, oldTrying) = (CoreSettings.ServiceProvider, CoreEntitlement.HasPremiumProvider, SuperAccess.TryingProvider);
        var all = Environment.GetEnvironmentVariable("CCP_SUPER_ALL");
        var service = new SettingsService();
        Window? window = null;
        try
        {
            Environment.SetEnvironmentVariable("CCP_SUPER_ALL", null);
            CoreSettings.ServiceProvider = () => service;
            SuperAccess.TryingProvider = () => null;
            CoreEntitlement.HasPremiumProvider = () => true;
            SuperAccess.Set(SuperEffect.FlickerDeck, false);
            var page = new FlashFeatureControl();
            window = new Window { Content = new ScrollViewer { Content = page }, Width = 1100, Height = 2600 };
            window.Show(); Dispatcher.UIThread.RunJobs();
            var gold = Assert.Single(page.GetLogicalDescendants().OfType<SuperBox>());
            var rows = Assert.IsType<SuperOptionRows>(gold.Body);
            var looks = rows.Children.OfType<global::ConditioningControlPanel.Avalonia.Views.Controls.LookRow>().ToList();
            Assert.Equal(2, looks.Count);

            // Unlocked, switched off: the rows (looks included) are folded away, as WPF's DeckRows.
            Assert.False(rows.IsVisible);
            Assert.All(looks, l => Assert.False(l.IsEffectivelyVisible));

            // Switched on: shown, lit, the looks with them.
            SuperAccess.Set(SuperEffect.FlickerDeck, true);
            Dispatcher.UIThread.RunJobs();
            Assert.True(rows.IsVisible);
            Assert.Equal(1, rows.Opacity);
            Assert.All(looks, l => Assert.True(l.IsEffectivelyVisible));
            Save(window, gold, "c6-3-deck-rows-with-looks.png");

            // Locked (free, no try): shown dimmed and untouchable, the looks too.
            CoreEntitlement.HasPremiumProvider = () => false;
            rows.Refresh();
            Dispatcher.UIThread.RunJobs();
            Assert.True(rows.IsVisible);
            Assert.Equal(SuperRows.LockedOpacity, rows.Opacity);
            Assert.False(rows.IsHitTestVisible);
            Save(window, gold, "c6-3-deck-rows-locked.png");
        }
        finally
        {
            SuperAccess.Set(SuperEffect.FlickerDeck, false);
            window?.Close();
            (CoreSettings.ServiceProvider, CoreEntitlement.HasPremiumProvider, SuperAccess.TryingProvider) = (oldService, oldPremium, oldTrying);
            Environment.SetEnvironmentVariable("CCP_SUPER_ALL", all);
            LocalizationManager.Instance.SetLanguage(oldLanguage);
            service.SealForReset();
        }
    });

    [Fact]
    public void The_corner_tip_slip_renders() => AvaloniaTestDispatcher.Run(() =>
    {
        ShellTestPlatform.Ensure();
        var oldLanguage = LocalizationManager.Instance.CurrentLanguage;
        LocalizationManager.Instance.SetLanguage("en");
        Window? window = null;
        try
        {
            var corner = new SuperCorner(SuperEffect.Scrawl, bottomRight: false);
            var tip = Assert.IsType<ToolTip>(corner.BuildTip());
            var content = Assert.IsAssignableFrom<Control>(tip.Content);
            tip.Content = null;   // the slip's panel moves onto the still's own border
            // The slip's own look, drawn as a plain control on a dark page.
            window = new Window
            {
                Width = 320, Height = 200,
                Background = new global::Avalonia.Media.Immutable.ImmutableSolidColorBrush(global::Avalonia.Media.Color.FromRgb(0x24, 0x20, 0x30)),
                Content = new Border
                {
                    Margin = new Thickness(20), HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Left,
                    VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Top,
                    Background = tip.Background, BorderBrush = tip.BorderBrush, BorderThickness = tip.BorderThickness,
                    Padding = tip.Padding, CornerRadius = new CornerRadius(4), Child = content,
                },
            };
            window.Show(); Dispatcher.UIThread.RunJobs();
            Save(window, null, "c6-5-corner-tip.png");
        }
        finally
        {
            window?.Close();
            LocalizationManager.Instance.SetLanguage(oldLanguage);
        }
    });

    private static void Save(Window window, Control? crop, string name)
    {
        if (!Directory.Exists("C:/Projects")) return;
        Directory.CreateDirectory(ProofDir);
        var size = new PixelSize((int)Math.Ceiling(window.Bounds.Width), (int)Math.Ceiling(window.Bounds.Height));
        using var rtb = new RenderTargetBitmap(size, new Vector(96, 96));
        rtb.Render(window);
        using var ms = new MemoryStream();
        rtb.Save(ms);
        ms.Position = 0;
        using var full = SkiaSharp.SKBitmap.Decode(ms);
        var r = new SkiaSharp.SKRectI(0, 0, full.Width, full.Height);
        if (crop != null && crop.TranslatePoint(new Point(0, 0), window) is { } at)
            r = new SkiaSharp.SKRectI((int)at.X, (int)Math.Max(0, at.Y - 10), (int)Math.Min(full.Width, at.X + crop.Bounds.Width + 10),
                (int)Math.Min(full.Height, at.Y + crop.Bounds.Height + 10));
        using var part = new SkiaSharp.SKBitmap();
        full.ExtractSubset(part, r);
        using var img = SkiaSharp.SKImage.FromBitmap(part);
        using var png = img.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(Path.Combine(ProofDir, name), png.ToArray());
    }
}
