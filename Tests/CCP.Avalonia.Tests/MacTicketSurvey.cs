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

// Temporary same-process fixture. No account, payment route or outside page.
public sealed class MacTicketSurvey
{
    [Theory]
    [InlineData("ja")]
    [InlineData("zh-CN")]
    [InlineData("en")]
    public Task LocalComparison(string lang) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        ChatThresholdLinksTests.Setup();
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
                    HeadlessRendering.RenderLiveTree(dialog);
                    var name = lang + (yearly ? "-year" : "-month");
                    var root = Environment.GetEnvironmentVariable("CCP_TICKETS")!;
                    Assert.True(Path.IsPathFullyQualified(root));
                    string Number(double n) => n.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
                    var blocks = card.GetVisualDescendants().OfType<TextBlock>()
                        .Where(x => x.IsEffectivelyVisible && !string.IsNullOrEmpty(x.Text))
                        .Select(x => string.Join("/", Number(x.FontSize), Number(x.Bounds.Width), Number(x.Bounds.Height), x.Text!.Length));
                    var dims = Number(card.Bounds.Width) + "x" + Number(card.Bounds.Height);
                    File.WriteAllText(Path.Combine(root, name + ".txt"), dims + " " + string.Join(" ", blocks));
                    var size = new PixelSize((int)Math.Ceiling(card.Bounds.Width), (int)Math.Ceiling(card.Bounds.Height));
                    using var bmp = new global::Avalonia.Media.Imaging.RenderTargetBitmap(size);
                    bmp.Render(card);
                    using var stream = new FileStream(Path.Combine(root, name + ".png"), FileMode.CreateNew);
                    bmp.Save(stream);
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
