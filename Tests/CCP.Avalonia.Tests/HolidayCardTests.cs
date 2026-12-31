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
using Avalonia.VisualTree;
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

    /// <summary>Seen on 24 Dec 2026: the panel closed for good with this card up, and the app stayed on behind it.</summary>
    [Fact]
    public Task TheCardsGoWithThePanel() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        using var scope = new Scope();
        PromoCardWindow.ShowHoliday(new HolidayCardModel { Today = () => Dec20, Status = () => null, Body = () => null, Snow = false });
        Dispatcher.UIThread.RunJobs();
        var card = Assert.Single(PromoCardWindow.OpenForTests);
        global::ConditioningControlPanel.Avalonia.App.CloseCardsWithShell();
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(PromoCardWindow.OpenForTests);
        Assert.False(card.IsVisible);
        return Task.CompletedTask;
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
    // Lane j9: WPF StepHoliday (PromoCardWindow.Holiday.cs:338-345) - EMI blinks every 4.2 s on the card's ambient clock.
    [Fact]
    public Task EmiBlinksEveryFourPointTwoSecondsWhileTheCardIdles() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        using var scope = new Scope();
        var wpf = WpfMotionParityTests.Wpf("Windows/PromoCardWindow.Holiday.cs");
        Assert.Contains($"seconds - _lastBlink < {WpfMotionParityTests.Inv(PromoCardWindow.HolidayBlinkSeconds)}) return;", wpf);
        Assert.Contains("if (_holiday != null) StepHoliday(_ambientSeconds);", WpfMotionParityTests.Wpf("Windows/PromoCardWindow.Art.cs"));
        Assert.Contains($"Interval = TimeSpan.FromMilliseconds({ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk.EmiFace.BlinkMs})",
            WpfMotionParityTests.Wpf("Services/EmiDesk/EmiFace.cs"));

        var png = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ccp-holiday-body-" + Guid.NewGuid().ToString("N") + ".png");
        using (var rt = new global::Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(4, 4))) rt.Save(png);
        try
        {
            var card = PromoCardWindow.NewHoliday(new HolidayCardModel { Today = () => Dec20, Status = () => null, Body = () => png, Snow = false });
            var face = card.GetVisualDescendants().OfType<ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk.EmiFace>().SingleOrDefault()
                ?? Assert.IsType<ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk.EmiFace>(
                    typeof(PromoCardWindow).GetField("_emiFace", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(card));
            var idle = face.Face;
            card.StepHoliday(1.0);
            Assert.Equal(idle, face.Face);          // not yet: 4.2 s from the clock's start
            card.StepHoliday(4.3);
            Assert.Equal("-_-", face.Face);         // the blink's closed frame
            await Until(() => face.Face != "-_-");
            Assert.Equal(idle, face.Face);          // back after 110 ms
            card.StepHoliday(8.0);
            Assert.Equal(idle, face.Face);          // 3.7 s since the last blink
            card.StepHoliday(8.6);
            Assert.Equal("-_-", face.Face);
            card.Close();
        }
        finally { try { System.IO.File.Delete(png); } catch { } }
    });

    /// <summary>Lane j9 item 11: WPF PromoCardWindow.YearOne.cs:356-379, the Deck preview shows its picture (uniform to
    /// fill, centred) inside the Year One frame, with the Deck's own "via Scrolller" mark inside the band; with no picture
    /// it is the plain pink card. Set CCP_J9_PROOF_DIR to save the previews as PNGs.</summary>
    [Fact]
    public Task YearOneDeckPreviewShowsItsPictureAndCreditMark() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        using var scope = new Scope();
        var wpf = WpfMotionParityTests.Wpf("Windows/PromoCardWindow.YearOne.cs");
        Assert.Contains("canvas.DrawImage(_yearOneFace, src, card, paint);", wpf);
        Assert.Contains("float x = card.Right - band - 10, y = card.Bottom - band - 9;", wpf);
        Assert.Contains("float x = card.Right - band - 10, y = card.Bottom - band - 9;", WpfMotionParityTests.Head("Views/Windows/PromoCardWindow.YearOne.cs"));

        var png = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ccp-deck-face-" + Guid.NewGuid().ToString("N") + ".png");
        using (var sk = new SkiaSharp.SKBitmap(300, 420))
        {
            using (var c = new SkiaSharp.SKCanvas(sk)) { c.Clear(new SkiaSharp.SKColor(0x10, 0xB4, 0xA8)); }
            using var data = sk.Encode(SkiaSharp.SKEncodedImageFormat.Png, 90);
            System.IO.File.WriteAllBytes(png, data.ToArray());
        }
        var present = new YearOnePresent(1000, null, true, new DateTime(2027, 1, 14));
        var dir = Environment.GetEnvironmentVariable("CCP_J9_PROOF_DIR");
        try
        {
            uint Centre(PromoCardWindow card, string name)
            {
                var bmp = Assert.IsType<global::Avalonia.Media.Imaging.WriteableBitmap>(
                    typeof(PromoCardWindow).GetField("_yearOneBmp", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(card));
                if (!string.IsNullOrEmpty(dir))
                {
                    System.IO.Directory.CreateDirectory(dir);
                    bmp.Save(System.IO.Path.Combine(dir, name + ".png"));
                }
                using var fb = bmp.Lock();
                return (uint)System.Runtime.InteropServices.Marshal.ReadInt32(fb.Address + (bmp.PixelSize.Height / 2) * fb.RowBytes + bmp.PixelSize.Width / 2 * 4) & 0x00FFFFFFu;
            }

            var withFace = PromoCardWindow.NewHoliday(new HolidayCardModel { Today = () => Dec20, Status = () => null, Body = () => null, Snow = false,
                Present = () => present, StartOnPresent = true, DeckFace = () => png, DeckFaceCredit = true });
            Assert.Equal(PromoCardWindow.HolidayFace.YearOne, withFace.HolidayState);
            Assert.Equal(0x10B4A8u, Centre(withFace, "11-yearone-deck-picture"));   // the picture fills the card
            withFace.Close();

            var plain = PromoCardWindow.NewHoliday(new HolidayCardModel { Today = () => Dec20, Status = () => null, Body = () => null, Snow = false,
                Present = () => present, StartOnPresent = true });
            Assert.NotEqual(0x10B4A8u, Centre(plain, "11-yearone-deck-plain"));
            plain.Close();
            Dispatcher.UIThread.RunJobs();
        }
        finally { try { System.IO.File.Delete(png); } catch { } }
        return Task.CompletedTask;
    });

    /// <summary>Lane s10 item 3: WPF PromoCardWindow.Holiday.cs:113-150 BuildEmi - EMI on the holiday card wears the pixel
    /// Santa hat from the winter hats, anchored on her CRT box as the desk does (575/859, 176/869), always on, laid over
    /// the whole sprite box. Set CCP_S10_PROOF_DIR to save the card as a PNG.</summary>
    [Fact]
    public Task HolidayCardEmiWearsThePixelSantaHat() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        using var scope = new Scope();
        var wpf = WpfMotionParityTests.Wpf("Windows/PromoCardWindow.Holiday.cs");
        Assert.Contains("AnchorX = 575.0 / 859, AnchorY = 176.0 / 869, Pixel = true, Always = true,", wpf);
        var body = ConditioningControlPanel.Services.EmiDesk.EmiChains.BodyPath("idle");
        Assert.True(body != null && System.IO.File.Exists(body), "the shipped EMI body sprite is in the test output");
        var card = PromoCardWindow.NewHoliday(new HolidayCardModel { Today = () => Dec20, Status = () => null, Body = () => body, Snow = false });
        try
        {
            card.Show();
            // The entrance (PopIn after 240 ms, then its fade) settles before the still and the checks.
            var settle = DateTime.UtcNow.AddSeconds(2);
            while (DateTime.UtcNow < settle) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); await Task.Delay(16); }
            var dir = Environment.GetEnvironmentVariable("CCP_S10_PROOF_DIR");
            if (!string.IsNullOrEmpty(dir))
            {
                System.IO.Directory.CreateDirectory(dir);
                using var frame = card.CaptureRenderedFrame();
                frame?.Save(System.IO.Path.Combine(dir, Environment.GetEnvironmentVariable("CCP_S10_PROOF_NAME") ?? "holiday-card.png"));
            }
            var emi = (Grid)typeof(PromoCardWindow).GetField("_emi", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(card)!;
            var hat = Assert.Single(emi.Children.OfType<ConditioningControlPanel.Avalonia.Views.Overlays.SantaHat>());
            Assert.Same(hat, emi.Children[^1]);   // over the body and the face
            Assert.True(hat.Pixel);
            Assert.True(hat.Always);
            Assert.Equal((575.0 / 859, 176.0 / 869), (hat.AnchorX, hat.AnchorY));
            Assert.Equal((global::Avalonia.Layout.HorizontalAlignment.Stretch, global::Avalonia.Layout.VerticalAlignment.Stretch), (hat.HorizontalAlignment, hat.VerticalAlignment));
            Assert.True(hat.IsVisible);
            Assert.Equal(1, hat.Opacity);
            Assert.Equal(emi.Bounds.Size, hat.Bounds.Size);
        }
        finally { card.Close(); Dispatcher.UIThread.RunJobs(); }
    });

    /// <summary>WPF PromoCardWindow.Holiday.cs:91-96: on the 420 px card the spiral is centred behind EMI (left mid-543,
    /// top 24+emiH*0.52-543) and the promo's three sparkles give way to Gold (mid+118, 58), Violet (30, 132) and Pink
    /// (mid+150, 214), mid = (420-6)/2.</summary>
    [Fact]
    public Task HolidayCardMovesTheSpiralBehindEmiAndRedrawsTheSparkles() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        using var scope = new Scope();
        var wpf = WpfMotionParityTests.Wpf("Windows/PromoCardWindow.Holiday.cs");
        Assert.Contains("Sparkle(mid + 118, 58, 18, Gold); Sparkle(30, 132, 13, Violet); Sparkle(mid + 150, 214, 12, Pink);", wpf);
        var card = PromoCardWindow.NewHoliday(new HolidayCardModel { Today = () => Dec20, Status = () => null, Body = () => null, Snow = false });
        try
        {
            double mid = (420 - 6) / 2.0, emiH = 176.0 * 869 / 859;
            var spiral = card.FindControl<Image>("SpiralImage")!;
            Assert.Equal(mid - 543, Canvas.GetLeft(spiral), 6);
            Assert.Equal(24 + emiH * 0.52 - 543, Canvas.GetTop(spiral), 6);
            var stars = card.FindControl<Canvas>("SparkleLayer")!.Children.OfType<global::Avalonia.Controls.Shapes.Path>().ToList();
            Assert.Equal(new[] { (mid + 118, 58.0, 18.0), (30.0, 132.0, 13.0), (mid + 150, 214.0, 12.0) },
                stars.Select(s => (Canvas.GetLeft(s), Canvas.GetTop(s), s.Width)).ToArray());
        }
        finally { card.Close(); Dispatcher.UIThread.RunJobs(); }
        return Task.CompletedTask;
    });
}
