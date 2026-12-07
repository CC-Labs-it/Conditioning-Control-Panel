using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Skia;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Safety;
using ConditioningControlPanel.Services.Season;
using ConditioningControlPanel.Services.Startup;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF Services/Season/HolidayCard.cs and Windows/PromoCardWindow.Holiday.cs (f568111bcb, 79d52de34b) on this head.</summary>
public sealed class HolidayCardTests
{
    private static readonly WinterGiftStatus OpenToday = new(true, true, false, 25, "2026-12-20", "2026-12-31", 3_600_000);
    private static readonly DateTime Dec20 = new(2026, 12, 20, 21, 0, 0);

    private sealed class Scope : IDisposable
    {
        private readonly Func<DateTime> _clock = WinterSeason.Clock;
        private readonly Func<SettingsService?>? _provider = CoreSettings.ServiceProvider;
        private readonly string _dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ccp-holiday-" + Guid.NewGuid().ToString("N"));
        private readonly SettingsService _settings;

        public Scope()
        {
            if (Application.Current is null)
                global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
            System.IO.Directory.CreateDirectory(_dir);
            _settings = new SettingsService(System.IO.Path.Combine(_dir, "settings.json"));
            CoreSettings.ServiceProvider = () => _settings;
            CoreSettings.Current.WinterLook = true;
            CoreSettings.Current.DismissedAnnouncementId = null;
            WinterSeason.Clock = () => Dec20;
            WinterSeason.SetServer(true, null, null);
            PanicAftermath.EndQuiet();   // a panic test before this one leaves the process-wide quiet armed
        }

        public void Dispose()
        {
            PromoCardWindow.CloseForPanic();
            HolidayCardHead.Disabled = true;
            HolidayCardHead.Delay = TimeSpan.FromSeconds(2.5);
            HolidayCardHead.ResetForTests();
            WinterSeason.Clock = _clock;
            _settings.TrySaveImmediate(suppressCloudBackup: true);
            CoreSettings.ServiceProvider = _provider;
            try { System.IO.Directory.Delete(_dir, true); } catch { }
        }
    }

    private static StackPanel Menu(Window w) => w.FindControl<StackPanel>("MenuStack")!;

    private static async Task Until(Func<bool> done, int tries = 300)
    {
        for (var i = 0; i < tries && !done(); i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(10); }
    }

    [Fact]
    public Task GiftFaceClaimsOnceThenOpensAndLeavesWithoutAnsweringTheAnnouncement() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        using var scope = new Scope();
        var status = OpenToday;
        var claims = 0;
        PromoCardWindow.ShowHoliday(new HolidayCardModel
        {
            Today = () => Dec20, Status = () => status, Body = () => null, Snow = false,
            Claim = () => { claims++; status = status with { Open = false, Claimed = true }; },
        });
        Dispatcher.UIThread.RunJobs();
        var card = Assert.Single(PromoCardWindow.OpenForTests);
        Assert.Equal(PromoCardWindow.HolidayFace.Gift, card.HolidayState);
        Assert.Equal(Loc.Get("holiday_card_gift_body"), card.FindControl<TextBlock>("MessageText")!.Text);
        var buttons = Menu(card).Children.OfType<Button>().ToList();
        Assert.Equal(2, buttons.Count);   // open the gift, Not now

        buttons[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        buttons[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(1, claims);
        Assert.Equal(PromoCardWindow.HolidayFace.Opened, card.HolidayState);
        Assert.Empty(Menu(card).Children.OfType<Button>());

        await Until(() => PromoCardWindow.OpenForTests.Count == 0);
        Assert.Empty(PromoCardWindow.OpenForTests);
        Assert.True(string.IsNullOrEmpty(CoreSettings.Current.DismissedAnnouncementId));
    });

    [Fact]
    public Task NoGiftIsTheThanksCardAndEscapeClosesItAtOnce() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        using var scope = new Scope();
        // January: a status that still says open is the thanks card all the same.
        var january = PromoCardWindow.NewHoliday(new HolidayCardModel { Today = () => new DateTime(2027, 1, 3), Status = () => OpenToday, Body = () => null, Snow = false });
        Assert.Equal(PromoCardWindow.HolidayFace.Thanks, january.HolidayState);

        PromoCardWindow.ShowHoliday(new HolidayCardModel { Today = () => Dec20, Status = () => null, Body = () => null, Snow = false });
        Dispatcher.UIThread.RunJobs();
        var card = Assert.Single(PromoCardWindow.OpenForTests);
        Assert.Equal(PromoCardWindow.HolidayFace.Thanks, card.HolidayState);
        Assert.Equal(Loc.Get("holiday_card_thanks_body"), card.FindControl<TextBlock>("MessageText")!.Text);
        Assert.Single(Menu(card).Children.OfType<Button>());

        card.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(PromoCardWindow.OpenForTests);
        Assert.True(string.IsNullOrEmpty(CoreSettings.Current.DismissedAnnouncementId));
        return Task.CompletedTask;
    });

    private sealed class Relay : System.Net.Http.HttpMessageHandler
    {
        public string Poll = "{}";
        protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage request, System.Threading.CancellationToken ct)
        {
            var body = request.RequestUri!.AbsolutePath.EndsWith("/start") ? "{\"code\":\"ABC123\"}" : "{}";
            if (request.RequestUri.AbsolutePath.EndsWith("/poll")) { body = Poll; Poll = "{}"; }
            return Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new System.Net.Http.StringContent(body) });
        }
    }

    // The card is stamped seen when it opens: only the controller's trigger_panic may take it away, not a session end or disconnect.
    [Theory]
    [InlineData("panic", true)]
    [InlineData("end", false)]
    [InlineData("disconnect", false)]
    public Task ControllerPanicClosesAnOpenPromoCard(string cause, bool closes) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        using var scope = new Scope();
        var prev = PanicSurfaces.All;
        PanicSurfaces.All = prev.Where(s => s.Id == "promo-card").ToArray();
        var fake = new Relay();
        CoreSettings.Current.StopEffectsOnRemoteDisconnect = cause == "disconnect";
        using var relay = global::ConditioningControlPanel.Avalonia.App.WireRemoteQuestProgress(
            new RemoteRelay(() => "tok", () => "uid-1", "9.9.9", (_, _) => null, _ => { }, fake) { AutoPoll = false });
        StartupLadder.ResetForTests();   // before the card opens: the reset forgets the passive windows up
        var held = 0;
        try
        {
            PromoCardWindow.ShowHoliday(new HolidayCardModel { Today = () => Dec20, Status = () => null, Body = () => null, Snow = false });
            Dispatcher.UIThread.RunJobs();
            Assert.Single(PromoCardWindow.OpenForTests);
            StartupLadder.PresentOrInbox(new InboxItem { Key = "held-behind-promo", Open = () => held++ });   // waits for the card
            Assert.Equal("ABC123", await relay.StartAsync("light"));
            if (cause == "panic")
            {
                fake.Poll = "{\"controller_connected\":true,\"commands\":[{\"id\":\"1\",\"action\":\"trigger_panic\"}]}";
                await relay.PollOnceAsync();
            }
            else if (cause == "disconnect")
            {
                fake.Poll = "{\"controller_connected\":true}";
                await relay.PollOnceAsync();
                fake.Poll = "{\"controller_connected\":false}";
                await relay.PollOnceAsync();
            }
            else await relay.StopAsync();
            await Until(() => PromoCardWindow.OpenForTests.Count == 0, closes ? 300 : 20);
            Assert.Equal(closes ? 0 : 1, PromoCardWindow.OpenForTests.Count);
            // past the passive re-check and spacing: the held card never opens after a panic, it waits in the Inbox
            ((StartupLadder.TestClock)StartupLadder.Time).Advance(StartupQueueCore.PassiveSettle + TimeSpan.FromSeconds(2));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0, held);
            Assert.Equal(closes, StartupLadder.Inbox.Contains("held-behind-promo"));
        }
        finally
        {
            if (relay.IsActive) await relay.StopAsync();
            Dispatcher.UIThread.RunJobs();
            PanicSurfaces.All = prev;
            StartupLadder.ResetForTests();
        }
    });

    // Any panic route arms PanicAftermath; that alone (no WinterSeason.Panic) files a pending offer, and no card shows this session.
    [Fact]
    public Task PanicDropsAPendingOfferIntoTheInboxAndNoCardShowsThisSession() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        using var scope = new Scope();
        StartupLadder.ResetForTests();
        HolidayCardHead.ResetForTests();
        HolidayCardHead.Delay = TimeSpan.FromMilliseconds(60);
        HolidayCardHead.Disabled = false;
        var panel = new Window();
        HolidayCardHead.Watch(panel);
        try
        {
            panel.Show();               // armed
            PanicAftermath.ArmQuiet();
            await Until(() => PromoCardWindow.OpenForTests.Count > 0 || StartupLadder.Inbox.Contains(HolidayCardRules.StampKey), tries: 40);
            Assert.Empty(PromoCardWindow.OpenForTests);
            Assert.Single(StartupLadder.Inbox.Items, i => i.Key == HolidayCardRules.StampKey);

            PanicAftermath.EndQuiet();
            panel.Hide(); panel.Show(); // a later panel show
            WinterSeason.RaiseChanged();
            await Until(() => PromoCardWindow.OpenForTests.Count > 0, tries: 40);
            Assert.Empty(PromoCardWindow.OpenForTests);
            Assert.Single(StartupLadder.Inbox.Items, i => i.Key == HolidayCardRules.StampKey);
        }
        finally { panel.Close(); PanicAftermath.EndQuiet(); StartupLadder.ResetForTests(); }
    });

    // During the panic quiet a season change arms nothing (no card, no row); the user's START ends the quiet and the card may come.
    [Fact]
    public Task PanicQuietHoldsTheOfferUntilTheUsersStart() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        using var scope = new Scope();
        StartupLadder.ResetForTests();
        HolidayCardHead.ResetForTests();
        HolidayCardHead.Delay = TimeSpan.FromMilliseconds(60);
        HolidayCardHead.Disabled = false;
        var panel = new Window();
        HolidayCardHead.Watch(panel);
        try
        {
            PanicAftermath.ArmQuiet();
            panel.Show();
            WinterSeason.RaiseChanged();
            await Until(() => PromoCardWindow.OpenForTests.Count > 0, tries: 40);
            Assert.Empty(PromoCardWindow.OpenForTests);
            Assert.False(StartupLadder.Inbox.Contains(HolidayCardRules.StampKey));
            Assert.False(HolidayCardHead.Offered);

            PanicAftermath.EndQuiet();  // the user's START
            WinterSeason.RaiseChanged();
            await Until(() => PromoCardWindow.OpenForTests.Count > 0);
            Assert.Single(PromoCardWindow.OpenForTests);
            Assert.True(HolidayCardHead.Offered);
        }
        finally { panel.Close(); PanicAftermath.EndQuiet(); StartupLadder.ResetForTests(); }
    });
}
