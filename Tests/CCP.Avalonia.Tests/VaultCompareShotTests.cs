using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Invites;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Avalonia twin of WPF <c>VaultCompareShotTests</c>: the tier compare face (two tickets) as it lays out
/// in every language, monthly and yearly. The card fits a 1280x720 window (less a 48 px taskbar and its
/// 12 px margin) without scrolling, and no single-line TextBlock clips inside its slot.
/// </summary>
public sealed class VaultCompareShotTests
{
    public static IEnumerable<object[]> Languages() =>
        new[] { "en", "de", "es", "fr", "it", "ja", "ko", "pt-BR", "ru", "zh-CN" }.Select(l => new object[] { l });

    [Theory]
    [MemberData(nameof(Languages))]
    public Task The_compare_card_fits_a_small_window_whole(string lang) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var loc = LocalizationManager.Instance;
        var previousLanguage = loc.CurrentLanguage;
        var oldProvider = CoreSettings.ServiceProvider;
        var oldOsProbe = UiMotionPreference.OsProbe;
        var oldProxy = InviteApi.DefaultBaseUrl;
        var oldSale = VaultGateDialog.Sale;
        var dir = Path.Combine(Path.GetTempPath(), "ccp-vault-compare-shot-" + Guid.NewGuid().ToString("N"));
        SettingsService? service = null;
        try
        {
            Directory.CreateDirectory(dir);
            service = new SettingsService(Path.Combine(dir, "settings.json"))
            {
                SaveDebounceDueTimeMilliseconds = Timeout.Infinite,
            };
            service.Current.OfflineMode = true;
            service.Current.MotionLevel = MotionLevel.Off;
            CoreSettings.ServiceProvider = () => service;
            UiMotionPreference.OsProbe = () => true;
            UiMotionPreference.CacheStamp = long.MinValue;
            InviteApi.DefaultBaseUrl = () => null;
            VaultGateDialog.Sale = null;
            loc.SetLanguage(lang);

            var dialog = VaultGateDialog.ShowOffer(null, null, 1, () => { });
            try
            {
                VaultCompareTests.Click(dialog, Loc.Get("vaultgate_compare"));
                foreach (var yearly in new[] { false, true })
                {
                    if (yearly) VaultCompareTests.Click(dialog, Loc.Get("vaultgate_billing_yearly"));
                    Dispatcher.UIThread.RunJobs();
                    dialog.UpdateLayout();
                    var card = Assert.IsType<Border>(dialog.Content);
                    var what = $"{lang} {(yearly ? "yearly" : "monthly")}";

                    // The window is the card plus its 12 px margin: 720 px less a 48 px taskbar.
                    Assert.True(card.Bounds.Height + 24 <= 672, $"{what}: the card is {card.Bounds.Height:0} px tall");
                    Assert.True(card.Bounds.Width + 24 <= 1280, $"{what}: the card is {card.Bounds.Width:0} px wide");

                    var lines = card.GetVisualDescendants().OfType<TextBlock>()
                        .Where(t => t.IsEffectivelyVisible && t.TextWrapping == TextWrapping.NoWrap && !string.IsNullOrEmpty(t.Text))
                        .ToList();
                    Assert.NotEmpty(lines);
                    foreach (var t in lines)
                    {
                        var probe = new TextBlock
                        {
                            Text = t.Text,
                            FontSize = t.FontSize,
                            FontFamily = t.FontFamily,
                            FontWeight = t.FontWeight,
                            FontStyle = t.FontStyle,
                            LetterSpacing = t.LetterSpacing,
                            Padding = t.Padding,
                        };
                        probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                        Assert.True(t.Bounds.Width + 0.5 >= probe.DesiredSize.Width,
                            $"{what}: '{t.Text}' needs {probe.DesiredSize.Width:0.#} px, gets {t.Bounds.Width:0.#}");
                    }
                }
            }
            finally { dialog.Close(); Dispatcher.UIThread.RunJobs(); }
        }
        finally
        {
            VaultGateDialog.Sale = oldSale;
            InviteApi.DefaultBaseUrl = oldProxy;
            CoreSettings.ServiceProvider = oldProvider;
            UiMotionPreference.OsProbe = oldOsProbe;
            UiMotionPreference.CacheStamp = long.MinValue;
            loc.SetLanguage(previousLanguage);
            service?.SealForReset();
            try { Directory.Delete(dir, true); } catch { }
        }
        return Task.CompletedTask;
    });
}
