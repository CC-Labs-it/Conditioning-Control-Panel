using System;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Skia;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Safety;
using ConditioningControlPanel.Services.Season;
using Xunit;

namespace CCP.Avalonia.Tests;

[Collection(RunsAloneCollection.Name)]
public sealed class YearOneCardTests
{
    private const string StatusWithYearOne = "{\"ok\":true,\"on\":true,\"open\":false,\"claimed\":true,\"amount\":25,\"day\":\"2026-12-22\",\"to\":\"2026-12-31\",\"nextInMs\":3600000,\"year_one\":{\"sparkles\":1000,\"prime_until\":\"2027-01-05T10:30:00.000Z\",\"set\":true,\"set_by\":\"2027-01-14T23:59:59.999Z\",\"card\":\"owed\"}}";
    private sealed class Fake : HttpMessageHandler { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct) => Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(req.RequestUri!.AbsolutePath.EndsWith("/seen") ? "{\"ok\":true}" : StatusWithYearOne) }); }

    private static async Task Run(Func<Window, Task> body)
    {
        if (Application.Current is null) global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var (clock, provider, secrets, granted) = (WinterSeason.Clock, CoreSettings.ServiceProvider, CoreSecrets.RetrieveProvider, PrizeOwnership.IsGranted);
        var dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ccp-y1-" + Guid.NewGuid().ToString("N")); System.IO.Directory.CreateDirectory(dir);
        var settings = new SettingsService(System.IO.Path.Combine(dir, "settings.json"));
        using var http = new HttpClient(new Fake());
        (CoreSettings.ServiceProvider, CoreSecrets.RetrieveProvider, PrizeOwnership.IsGranted) = (() => settings, k => k == CoreSecrets.AuthToken ? "test-token" : null, _ => true);
        (CoreSettings.Current.OfflineMode, CoreSettings.Current.UnifiedId, CoreSettings.Current.WinterLook) = (false, "u_me", true);
        WinterSeason.Clock = () => new DateTime(2026, 12, 22, 12, 0, 0); WinterSeason.SetServer(true, null, null);
        WinterGiftHead.Stop(); WinterGiftHead.Reset(); WinterGiftHead.UseApi(new WinterGiftApi(http, () => ("u_me", "test-token"), "https://gift.test"));
        StartupLadder.ResetForTests(); YearOneCardHead.ResetForTests(); YearOneCardHead.Disabled = false; PanicAftermath.EndQuiet();
        var panel = new Window(); YearOneCardHead.Watch(panel);
        try { await body(panel); }
        finally
        {
            panel.Close(); PromoCardWindow.CloseForPanic(); YearOneCardHead.Disabled = true; YearOneCardHead.ResetForTests();
            Dispatcher.UIThread.RunJobs();
            WinterGiftHead.Reset(); WinterGiftHead.Stop(); WinterGiftHead.UseApi(new WinterGiftApi(identity: () => null));
            WinterSeason.SetServer(true, null, null);
            (PrizeOwnership.IsGranted, WinterSeason.Clock, CoreSettings.ServiceProvider, CoreSecrets.RetrieveProvider) = (granted, clock, provider, secrets);
            PanicAftermath.EndQuiet(); StartupLadder.ResetForTests(); settings.TrySaveImmediate(suppressCloudBackup: true);
            try { System.IO.Directory.Delete(dir, true); } catch { }
        }
    }

    private static async Task Until(Func<bool> done, int tries = 100) { for (var i = 0; i < tries && !done(); i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(10); } }

    [Fact]
    public Task YearOneOfferOpensCardStampsShownAndClosesOnPanic() => AvaloniaTestDispatcher.RunAsync(() => Run(async panel =>
    {
        panel.Show(); await Until(() => PromoCardWindow.OpenForTests.Count > 0);
        var card = Assert.Single(PromoCardWindow.OpenForTests);
        Assert.Equal(PromoCardWindow.HolidayFace.YearOne, card.HolidayState);
        Assert.Equal(Loc.Get("year_one_card_tag"), card.FindControl<TextBlock>("TagText")!.Text);
        Assert.Equal(Loc.Get("year_one_card_dates"), card.FindControl<TextBlock>("HookText")!.Text);
        Assert.Single(card.FindControl<StackPanel>("MenuStack")!.Children.OfType<Button>()); // Close only, no Wear them
        Assert.False(WinterGiftHead.YearOneCardOwed); Assert.Equal("u_me:set", CoreSettings.Current.InboxStamps[YearOneRules.StampKey]);
        PromoCardWindow.CloseForPanic(); Dispatcher.UIThread.RunJobs(); Assert.Empty(PromoCardWindow.OpenForTests);
    }));

    [Fact]
    public Task PanicFilesPendingYearOneOfferToInboxWithoutOpeningCard() => AvaloniaTestDispatcher.RunAsync(() => Run(async panel =>
    {
        // Fires trunk's safe panic/close seam right after Watch queues the Background offer, before Background runs.
        void PanicOnQueue() { if (!WinterGiftHead.YearOneCardOwed) return; WinterGiftHead.Changed -= PanicOnQueue; StartupLadder.CancelDeferred(); PromoCardWindow.CloseForPanic(); PanicAftermath.ArmQuiet(); }
        WinterGiftHead.Changed += PanicOnQueue;
        try
        {
            panel.Show();
            await Until(() => StartupLadder.Inbox.Contains(YearOneRules.StampKey) || PromoCardWindow.OpenForTests.Count > 0);
            Assert.Empty(PromoCardWindow.OpenForTests);
            var row = Assert.Single(StartupLadder.Inbox.Items, i => i.Key == YearOneRules.StampKey);
            Assert.True(WinterGiftHead.YearOneCardOwed);
            PanicAftermath.EndQuiet(); row.Open(); Dispatcher.UIThread.RunJobs();
            Assert.Equal(PromoCardWindow.HolidayFace.YearOne, Assert.Single(PromoCardWindow.OpenForTests).HolidayState);
            Assert.False(WinterGiftHead.YearOneCardOwed);
        }
        finally { WinterGiftHead.Changed -= PanicOnQueue; }
    }));

    [Fact]
    public Task HolidayCardClaimFlipsToYearOneFaceAndFreeAccountShowsSetLater() => AvaloniaTestDispatcher.RunAsync(() => Run(panel =>
    {
        var setBy = new DateTime(2027, 1, 14, 23, 59, 59, DateTimeKind.Utc);
        var present = new YearOnePresent(1000, new DateTime(2027, 1, 5, 10, 30, 0, DateTimeKind.Utc), Set: false, SetBy: setBy);
        var status = new WinterGiftStatus(true, true, false, 25, "2026-12-22", "2026-12-31", 3_600_000);
        YearOnePresent? current = null;
        var shown = 0;
        PromoCardWindow.ShowHoliday(new HolidayCardModel
        {
            Today = () => new DateTime(2026, 12, 22, 12, 0, 0),
            Status = () => status,
            Present = () => current,
            PresentShown = () => shown++,
            Body = () => null,
            Snow = false,
            Claim = () => { status = status with { Open = false, Claimed = true }; current = present; },
        });
        Dispatcher.UIThread.RunJobs();
        var card = Assert.Single(PromoCardWindow.OpenForTests);
        Assert.Equal(PromoCardWindow.HolidayFace.Gift, card.HolidayState);
        Assert.Equal(0, shown);

        card.FindControl<StackPanel>("MenuStack")!.Children.OfType<Button>().First().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(PromoCardWindow.HolidayFace.YearOne, card.HolidayState);
        Assert.Equal(1, shown);
        var expectedLine = string.Format(CultureInfo.CurrentCulture, Loc.Get("year_one_card_set_later"), PromoCardWindow.ShortDay(setBy.ToUniversalTime()));
        Assert.Contains(card.GetVisualDescendants().OfType<TextBlock>(), tb => tb.Text == expectedLine);
        Assert.Single(card.FindControl<StackPanel>("MenuStack")!.Children.OfType<Button>());

        PromoCardWindow.CloseForPanic(); Dispatcher.UIThread.RunJobs();
        Assert.Empty(PromoCardWindow.OpenForTests);
        return Task.CompletedTask;
    }));

    [Fact]
    public Task StaleInboxRowDoesNotReopenAndPanelCloseUnwatches() => AvaloniaTestDispatcher.RunAsync(() => Run(async panel =>
    {
        void PanicOnQueue() { if (!WinterGiftHead.YearOneCardOwed) return; WinterGiftHead.Changed -= PanicOnQueue; StartupLadder.CancelDeferred(); PromoCardWindow.CloseForPanic(); PanicAftermath.ArmQuiet(); }
        WinterGiftHead.Changed += PanicOnQueue;
        try
        {
            panel.Show();
            await Until(() => StartupLadder.Inbox.Contains(YearOneRules.StampKey) || PromoCardWindow.OpenForTests.Count > 0);
            var row = Assert.Single(StartupLadder.Inbox.Items, i => i.Key == YearOneRules.StampKey);

            // Already stamped (or signed out) while waiting in Inbox: opening the stale row shows nothing.
            WinterGiftHead.YearOneShown();
            Dispatcher.UIThread.RunJobs();
            PanicAftermath.EndQuiet();
            row.Open();
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(PromoCardWindow.OpenForTests);

            // Closing the watched panel detaches cleanly so later gift refreshes never offer a card.
            panel.Close();
            Dispatcher.UIThread.RunJobs();
            CoreSettings.Current.InboxStamps.Clear();
            StartupLadder.Inbox.Items.Clear();
            await WinterGiftHead.RefreshAsync();
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(PromoCardWindow.OpenForTests);
            Assert.Empty(StartupLadder.Inbox.Items);
        }
        finally { WinterGiftHead.Changed -= PanicOnQueue; }
    }));
}
