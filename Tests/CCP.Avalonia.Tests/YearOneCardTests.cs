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
        // the set came with it: "Wear them" beside "Not now" (WPF PromoCardWindow.YearOne.cs:98-107)
        Assert.Equal(2, card.FindControl<StackPanel>("MenuStack")!.Children.OfType<StackPanel>().Single(c => c.Name == "YearOneButtons").Children.OfType<Button>().Count());
        Assert.False(WinterGiftHead.YearOneCardOwed); Assert.Equal("u_me:set", CoreSettings.Current.InboxStamps[YearOneRules.StampKey]);
        PromoCardWindow.CloseForPanic(); Dispatcher.UIThread.RunJobs(); Assert.Empty(PromoCardWindow.OpenForTests);
    }));

    [Fact]
    public Task PanicFilesPendingYearOneOfferToInboxWithoutOpeningCard() => AvaloniaTestDispatcher.RunAsync(() => Run(async panel =>
    {
        // Fires trunk's safe panic/close seam right after Watch queues the Background offer, before Background runs.
        void PanicOnQueue() { if (!WinterGiftHead.YearOneCardOwed) return; WinterGiftHead.Changed -= PanicOnQueue; StartupLadder.CancelDeferred(); PromoCardWindow.CloseForPanic(); PanicAftermath.ArmQuiet(); }
        WinterGiftHead.Changed += PanicOnQueue;
        PanicOnQueue(); // the answer can already be in: a finished request goes on inside Watch, before this line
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
        PanicOnQueue(); // the answer can already be in: a finished request goes on inside Watch, before this line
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

    /// <summary>EMI stands whole inside her small box once her entrance has played. The pop used to overwrite the shrink, so
    /// members saw her full size with only the top left corner left (7.5.0, 23 December). Every other test here has no EMI.</summary>
    [Fact]
    public Task EmiFitsHerBoxOnTheYearOneCardAfterHerEntrance() => AvaloniaTestDispatcher.RunAsync(() => Run(async panel =>
    {
        var body = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ccp-emi-" + Guid.NewGuid().ToString("N") + ".png");
        using (var art = new global::Avalonia.Media.Imaging.WriteableBitmap(new PixelSize(859, 869), new Vector(96, 96), global::Avalonia.Platform.PixelFormat.Bgra8888, global::Avalonia.Platform.AlphaFormat.Premul))
            art.Save(body);
        var real = ConditioningControlPanel.Services.EmiDesk.EmiChains.BodyPath("idle");
        var present = new YearOnePresent(1060, null, Set: true, SetBy: new DateTime(2027, 1, 14, 23, 59, 59, DateTimeKind.Utc));
        try
        {
            PromoCardWindow.ShowHoliday(new HolidayCardModel { Present = () => present, StartOnPresent = true, Body = () => System.IO.File.Exists(real) ? real : body, Snow = false, Wear = () => { } });
            Dispatcher.UIThread.RunJobs();
            var card = Assert.Single(PromoCardWindow.OpenForTests);
            for (var tick = 0; tick < 40; tick++)
            {
                global::Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(35);
            }
            if (Environment.GetEnvironmentVariable("CCP_PROOF_SHOTS") is { Length: > 0 } dir)
            {
                System.IO.Directory.CreateDirectory(dir);
                foreach (var scale in new[] { 1.0, 1.25, 1.5 })
                {
                    using var image = new global::Avalonia.Media.Imaging.RenderTargetBitmap(
                        PixelSize.FromSize(card.Bounds.Size, scale), new Vector(96 * scale, 96 * scale));
                    image.Render(card);
                    image.Save(System.IO.Path.Combine(dir, FormattableString.Invariant($"year-one-emi-{scale}.png")));
                }
            }
            var box = card.FindControl<Canvas>("HeroBox")!;
            var emi = Assert.Single(box.GetVisualDescendants().OfType<Image>(), i => i.Source is global::Avalonia.Media.Imaging.Bitmap { PixelSize: { Width: 859, Height: 869 } });
            Assert.True(emi.Bounds.Width > 0);
            var topLeft = emi.TranslatePoint(default, box)!.Value;
            var bottomRight = emi.TranslatePoint(new Point(emi.Bounds.Width, emi.Bounds.Height), box)!.Value;
            Assert.InRange(topLeft.X, -1, 1);
            Assert.InRange(topLeft.Y, -1, 1);
            Assert.InRange(bottomRight.X, box.Width - 1, box.Width + 1);
            Assert.InRange(bottomRight.Y, box.Height - 1, box.Height + 1);
        }
        finally
        {
            PromoCardWindow.CloseForPanic(); Dispatcher.UIThread.RunJobs();
            try { System.IO.File.Delete(body); } catch { }
        }
    }));

    /// <summary>WPF PromoCardWindow.YearOne.cs:98-107 and OnYearOneWear: an account that got the set sees "Wear them"
    /// beside "Not now"; Wear puts the set on and closes the card. Without a Wear action the card keeps its one close.</summary>
    [Fact]
    public Task YearOneCardWithTheSetOffersWearThemAndWearClosesTheCard() => AvaloniaTestDispatcher.RunAsync(() => Run(async panel =>
    {
        var present = new YearOnePresent(1000, null, Set: true, SetBy: new DateTime(2027, 1, 14, 23, 59, 59, DateTimeKind.Utc));
        var worn = 0;
        PromoCardWindow.ShowHoliday(new HolidayCardModel { Present = () => present, StartOnPresent = true, Body = () => null, Snow = false, Wear = () => worn++ });
        Dispatcher.UIThread.RunJobs();
        var card = Assert.Single(PromoCardWindow.OpenForTests);
        Assert.Equal(PromoCardWindow.HolidayFace.YearOne, card.HolidayState);
        var row = card.FindControl<StackPanel>("MenuStack")!.Children.OfType<StackPanel>().Single(c => c.Name == "YearOneButtons");
        var deck = Assert.Single(card.GetVisualDescendants().OfType<Image>()
            .Select(i => i.Source).OfType<global::Avalonia.Media.Imaging.WriteableBitmap>(),
            b => b.PixelSize.Height > b.PixelSize.Width);
        Assert.Equal(new Vector(96, 96), deck.Dpi);
        // The stamp starts invisible at 1.9x. Measure its settled, visible bounds.
        for (int tick = 0; tick < 32; tick++)
        {
            global::Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(35);
        }
        Assert.True(card.Opacity > .99);
        var dates = card.FindControl<TextBlock>("HookText")!;
        var stamp = card.FindControl<Border>("TagStamp")!;
        Assert.True(stamp.Opacity > .99);
        var start = dates.TranslatePoint(default, card)!.Value.Y;
        var bottom = stamp.TranslatePoint(new Point(0, stamp.Bounds.Height), card)!.Value.Y;
        Assert.True(start > bottom, $"Date row starts at {start}, stamp ends at {bottom}");
        if (Environment.GetEnvironmentVariable("CCP_PROOF_SHOTS") is { Length: > 0 } dir)
        {
            System.IO.Directory.CreateDirectory(dir);
            using var image = new global::Avalonia.Media.Imaging.RenderTargetBitmap(
                PixelSize.FromSize(card.Bounds.Size, 1));
            image.Render(card);
            image.Save(System.IO.Path.Combine(dir, "year-one.png"));
        }
        var buttons = row.Children.OfType<Button>().ToArray();
        Assert.Equal(2, buttons.Length);
        Assert.Equal(Loc.Get("year_one_card_wear"), global::Avalonia.Automation.AutomationProperties.GetName(buttons[0]));
        buttons[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, worn);
        PromoCardWindow.CloseForPanic(); Dispatcher.UIThread.RunJobs();

        PromoCardWindow.ShowHoliday(new HolidayCardModel { Present = () => present, StartOnPresent = true, Body = () => null, Snow = false });
        Dispatcher.UIThread.RunJobs();
        var plain = Assert.Single(PromoCardWindow.OpenForTests);
        Assert.Empty(plain.FindControl<StackPanel>("MenuStack")!.Children.OfType<StackPanel>().Where(c => c.Name == "YearOneButtons"));
        Assert.Single(plain.FindControl<StackPanel>("MenuStack")!.Children.OfType<Button>());
        PromoCardWindow.CloseForPanic(); Dispatcher.UIThread.RunJobs();
    }));

    /// <summary>WPF YearOneWear: both halves are tried; a refusal asks for the grants once and tries again when they
    /// land, and a second press while waiting asks nothing more.</summary>
    [Fact]
    public void WearThemTriesBothHalvesAndRetriesOnceWhenTheGrantsLand()
    {
        var hooks = (YearOneWear.WearFrame, YearOneWear.WearBand, YearOneWear.AskForGrants);
        try
        {
            YearOneWear.ResetForTests();
            var frames = new System.Collections.Generic.List<string>();
            int bands = 0, asks = 0;
            bool owned = false;
            YearOneWear.WearFrame = id => { frames.Add(id); return owned; };
            YearOneWear.WearBand = () => { bands++; return owned; };
            YearOneWear.AskForGrants = () => asks++;

            YearOneWear.Wear();
            YearOneWear.Wear();
            Assert.Equal(new[] { YearOneRules.Frame, YearOneRules.Frame }, frames);
            Assert.Equal(2, bands);
            Assert.Equal(1, asks);

            owned = true;
            ConditioningControlPanel.Services.Prizes.PrizeGrants.RaiseGrantsChanged();
            Assert.Equal(3, frames.Count);
            ConditioningControlPanel.Services.Prizes.PrizeGrants.RaiseGrantsChanged();
            Assert.Equal(3, frames.Count);   // unhooked after the one retry

            YearOneWear.Wear();
            Assert.Equal(1, asks);           // both on: nothing to wait for
        }
        finally
        {
            (YearOneWear.WearFrame, YearOneWear.WearBand, YearOneWear.AskForGrants) = hooks;
            YearOneWear.ResetForTests();
        }
    }

    /// <summary>WPF YearOneWear.WearBand = LookWardrobe.Wear(card, band) over the real account store: "Wear them" puts
    /// the band on the Deck cards at once (the card row shows the gift worn) and pushes it as the card look through
    /// <c>/v2/equip</c> family looks, as WPF does.</summary>
    [Fact]
    public async Task WearThemPutsTheBandOnAndPushesItThroughTheEquipLooks()
    {
        var calls = new System.Collections.Generic.List<(HttpMethod Method, string Path, Newtonsoft.Json.Linq.JObject? Body)>();
        var server = new EquipServer(calls);
        var store = new ConditioningControlPanel.Services.Prizes.AccountLooks.AccountLookStore(new HttpClient(server), () => "u_me",
            () => ("u_me", "tok"), g => g == "cos." + YearOneRules.Band, null, null, "https://equip.test");
        var hooks = (YearOneWear.WearFrame, YearOneWear.AskForGrants, LookWardrobe.Store, ConditioningControlPanel.Services.Prizes.WornLooks.Source);
        try
        {
            YearOneWear.ResetForTests();
            LookWardrobe.Store = store;
            ConditioningControlPanel.Services.Prizes.WornLooks.Source = LookWardrobe.ReadWorn;
            var frames = 0;
            YearOneWear.WearFrame = _ => { frames++; return true; };
            YearOneWear.AskForGrants = () => throw new InvalidOperationException("both halves wore: nothing to wait for");

            YearOneWear.Wear();
            Assert.Equal(1, frames);
            Assert.Equal(YearOneRules.Band, ConditioningControlPanel.Services.Prizes.WornLooks.Get(ConditioningControlPanel.Services.Prizes.WornLooks.Card));
            var gift = LookWardrobe.Choices(ConditioningControlPanel.Services.Prizes.WornLooks.Card).Single(c => c.Gift);
            Assert.True(gift.Worn);
            await store.PushAsync();
            var put = Assert.Single(calls, c => c.Method == HttpMethod.Put);
            Assert.Equal("/v2/equip", put.Path);
            Assert.Equal("looks", (string?)put.Body!["family"]);
            Assert.Equal(YearOneRules.Band, (string?)put.Body["value"]!["card"]);
        }
        finally
        {
            (YearOneWear.WearFrame, YearOneWear.AskForGrants, LookWardrobe.Store, ConditioningControlPanel.Services.Prizes.WornLooks.Source) = hooks;
            YearOneWear.ResetForTests();
        }
    }

    private sealed class EquipServer(System.Collections.Generic.List<(HttpMethod, string, Newtonsoft.Json.Linq.JObject?)> calls) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            var body = req.Content == null ? null : Newtonsoft.Json.Linq.JObject.Parse(await req.Content.ReadAsStringAsync(ct));
            lock (calls) calls.Add((req.Method, req.RequestUri!.AbsolutePath, body));
            var reply = new Newtonsoft.Json.Linq.JObject { ["ok"] = true, ["equip"] = new Newtonsoft.Json.Linq.JObject { ["looks"] = body?["value"]?.DeepClone() } };
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(reply.ToString()) };
        }
    }
}
