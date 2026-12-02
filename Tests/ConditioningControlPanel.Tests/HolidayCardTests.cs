using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Season;
using Xunit;

namespace ConditioningControlPanel.Tests;

/// <summary>
/// The holiday card's rules: when it is owed (once per winter, only while the winter look is on) and which
/// card a day gets (the gift card until the 31st while a gift can be opened, the thanks card otherwise).
/// </summary>
public class HolidayCardRulesTests
{
    private static readonly WinterGiftStatus OpenToday = new(true, true, false, 25, "2026-12-20", "2026-12-31", 3_600_000);
    private static readonly DateTime Dec20 = new(2026, 12, 20, 21, 0, 0);

    [Fact]
    public void It_is_owed_once_per_winter_and_only_while_the_winter_look_is_on()
    {
        var stamps = new Dictionary<string, string>(StringComparer.Ordinal);
        Assert.False(HolidayCardRules.Owed(false, stamps, Dec20));
        Assert.True(HolidayCardRules.Owed(true, stamps, Dec20));
        Assert.True(HolidayCardRules.Owed(true, null, Dec20));

        stamps[HolidayCardRules.StampKey] = HolidayCardRules.SeasonKey(Dec20);
        Assert.False(HolidayCardRules.Owed(true, stamps, Dec20));
        Assert.False(HolidayCardRules.Owed(true, stamps, new DateTime(2026, 12, 31)));
        // January belongs to the winter that began in December
        Assert.False(HolidayCardRules.Owed(true, stamps, new DateTime(2027, 1, 6)));
        // and the next winter owes a new card
        Assert.True(HolidayCardRules.Owed(true, stamps, new DateTime(2027, 12, 15)));
    }

    [Fact]
    public void The_debug_switch_shows_it_whatever_was_seen()
    {
        var stamps = new Dictionary<string, string> { [HolidayCardRules.StampKey] = "2026" };
        Assert.True(HolidayCardRules.Owed(false, stamps, Dec20, forced: true));
    }

    [Fact]
    public void The_gift_card_needs_a_gift_that_opens_today()
    {
        Assert.Equal(HolidayCardKind.Gift, HolidayCardRules.Kind(Dec20, OpenToday));
        Assert.Equal(HolidayCardKind.Gift, HolidayCardRules.Kind(new DateTime(2026, 12, 24, 23, 59, 0), OpenToday));
        // the window runs to the 31st since 2026-12-01 (owner): Christmas, the 26th and New Year's Eve still give
        Assert.Equal(HolidayCardKind.Gift, HolidayCardRules.Kind(new DateTime(2026, 12, 25, 9, 0, 0), OpenToday));
        Assert.Equal(HolidayCardKind.Gift, HolidayCardRules.Kind(new DateTime(2026, 12, 31, 23, 59, 0), OpenToday));
        // signed out, offline or never fetched; the server switch off; today's already opened
        Assert.Equal(HolidayCardKind.Thanks, HolidayCardRules.Kind(Dec20, null));
        Assert.Equal(HolidayCardKind.Thanks, HolidayCardRules.Kind(Dec20, OpenToday with { On = false }));
        Assert.Equal(HolidayCardKind.Thanks, HolidayCardRules.Kind(Dec20, OpenToday with { Open = false, Claimed = true }));
    }

    [Fact]
    public void After_the_31st_the_card_only_says_thanks()
    {
        Assert.Equal(HolidayCardKind.Thanks, HolidayCardRules.Kind(new DateTime(2027, 1, 1), OpenToday));
        Assert.Equal(HolidayCardKind.Thanks, HolidayCardRules.Kind(new DateTime(2027, 1, 3), OpenToday));
        Assert.Equal(HolidayCardKind.Thanks, HolidayCardRules.Kind(new DateTime(2027, 1, 6, 23, 0, 0), OpenToday));
    }
}

/// <summary>
/// The holiday card drawn for real (the promo window in its holiday mode), in every language. Set
/// <c>CCP_HOLIDAY_DUMP</c> to a folder to also write PNGs at twice the size.
/// </summary>
[Collection(CompanionWpfRenderCollection.Name)]
public class HolidayCardShotTests
{
    private static readonly WinterGiftStatus OpenToday = new(true, true, false, 25, "2026-12-20", "2026-12-31", 3_600_000);
    private static readonly DateTime Dec20 = new(2026, 12, 20, 21, 0, 0);

    public static IEnumerable<object[]> Languages() => PromoCardShotTests.Languages();

    private sealed class Rig
    {
        public WinterGiftStatus? Status;
        public int Claims;
        public Action<Rig>? OnClaim;
        public PromoCardWindow Window = null!;
        public Grid Host = null!;
    }

    [Theory]
    [MemberData(nameof(Languages))]
    public void Both_cards_fit_and_no_line_is_cut(string lang)
    {
        Assert.True(PackUriBootstrap.Failure == null, PackUriBootstrap.Failure);
        var loc = LocalizationManager.Instance;
        var previous = loc.CurrentLanguage;
        try
        {
            loc.SetLanguage(lang);
            WpfRenderHarness.OnStaThread(() =>
            {
                foreach (var (name, day, status) in new[] { ("gift", Dec20, OpenToday), ("thanks", new DateTime(2027, 1, 2), (WinterGiftStatus?)null) })
                {
                    var rig = Realize(day, status);
                    var what = $"{lang}, {name}";
                    if (Environment.GetEnvironmentVariable("CCP_HOLIDAY_DUMP") is { Length: > 0 } dir)
                        Save(rig.Host, Path.Combine(dir, $"holiday-{lang}-{name}.png"));
                    Assert.True(rig.Host.ActualHeight <= 826, $"{what}: the card is {rig.Host.ActualHeight:0} px tall");
                    var lines = Descendants(rig.Host).OfType<TextBlock>()
                        .Where(t => t.Visibility == Visibility.Visible && t.TextWrapping == TextWrapping.NoWrap && t.Text.Length > 0).ToList();
                    Assert.NotEmpty(lines);
                    foreach (var t in lines)
                    {
                        var probe = new TextBlock { Text = t.Text, FontSize = t.FontSize, FontFamily = t.FontFamily, FontWeight = t.FontWeight };
                        probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                        Assert.True(t.ActualWidth + 0.5 >= probe.DesiredSize.Width, $"{what}: '{t.Text}' needs {probe.DesiredSize.Width:0} px, gets {t.ActualWidth:0}");
                    }
                    // the plate never needs its scroll bar
                    var scroll = Descendants(rig.Host).OfType<ScrollViewer>().First();
                    Assert.True(scroll.ExtentHeight <= scroll.ViewportHeight + 0.5, $"{what}: the message is {scroll.ExtentHeight:0} px in a {scroll.ViewportHeight:0} px plate");
                }
            });
        }
        finally { loc.SetLanguage(previous); }
    }

    [Fact]
    public void The_gift_card_has_the_gift_button_Not_now_and_the_close_coin()
    {
        Assert.True(PackUriBootstrap.Failure == null, PackUriBootstrap.Failure);
        WpfRenderHarness.OnStaThread(() =>
        {
            var rig = Realize(Dec20, OpenToday);
            Assert.Equal(PromoCardWindow.HolidayFace.Gift, rig.Window.HolidayState);
            Assert.Equal(new[] { Loc.Get("holiday_card_open_gift"), Loc.Get("promo_not_now"), Loc.Get("btn_close") }.OrderBy(x => x), Buttons(rig).OrderBy(x => x));
            var texts = Texts(rig);
            Assert.Contains(Loc.Get("holiday_card_gift_body"), texts);
            Assert.Contains(Loc.Get("holiday_card_tag"), texts);
        });
    }

    [Fact]
    public void After_the_31st_the_card_only_says_thanks()
    {
        Assert.True(PackUriBootstrap.Failure == null, PackUriBootstrap.Failure);
        WpfRenderHarness.OnStaThread(() =>
        {
            var rig = Realize(new DateTime(2027, 1, 1, 9, 0, 0), OpenToday);
            Assert.Equal(PromoCardWindow.HolidayFace.Thanks, rig.Window.HolidayState);
            Assert.Equal(new[] { Loc.Get("holiday_card_close"), Loc.Get("btn_close") }.OrderBy(x => x), Buttons(rig).OrderBy(x => x));
            Assert.Contains(Loc.Get("holiday_card_thanks_body"), Texts(rig));
            Assert.DoesNotContain(Loc.Get("holiday_card_open_gift"), Texts(rig));
        });
    }

    [Fact]
    public void Christmas_day_still_has_a_gift_to_open()
    {
        Assert.True(PackUriBootstrap.Failure == null, PackUriBootstrap.Failure);
        WpfRenderHarness.OnStaThread(() =>
        {
            var rig = Realize(new DateTime(2026, 12, 25, 9, 0, 0), OpenToday with { Day = "2026-12-25", Amount = 500 });
            Assert.Equal(PromoCardWindow.HolidayFace.Gift, rig.Window.HolidayState);
            Assert.Contains(Loc.Get("holiday_card_open_gift"), Buttons(rig));
        });
    }

    [Theory]
    [MemberData(nameof(Languages))]
    public void The_thanks_body_is_two_lines_the_second_on_its_own(string lang)
    {
        // owner 2026-12-01: "Thanks for a year of clicks, pops and questionable choices." / "We counted every one :3".
        // The break is a real line break: the second line starts on its own and fits on one line. The card steps
        // the text down (15 to 12.5 px) so a first line a little wider than the plate does not wrap; a longer
        // first line keeps 15 px and wraps.
        Assert.True(PackUriBootstrap.Failure == null, PackUriBootstrap.Failure);
        var loc = LocalizationManager.Instance;
        var previous = loc.CurrentLanguage;
        try
        {
            loc.SetLanguage(lang);
            WpfRenderHarness.OnStaThread(() =>
            {
                var body = Loc.Get("holiday_card_thanks_body");
                var parts = body.Split((char)10);
                Assert.Equal(2, parts.Length);
                Assert.EndsWith(":3", parts[1]);
                var rig = Realize(new DateTime(2027, 1, 1, 9, 0, 0), null);
                var message = Descendants(rig.Host).OfType<TextBlock>().Single(t => t.Text == body);
                double Tall(string text)
                {
                    var probe = new TextBlock
                    {
                        Text = text, Width = message.ActualWidth, TextWrapping = TextWrapping.Wrap, FontSize = message.FontSize,
                        FontFamily = message.FontFamily, FontWeight = message.FontWeight, LineHeight = message.LineHeight,
                        LineStackingStrategy = message.LineStackingStrategy,
                    };
                    probe.Measure(new Size(message.ActualWidth, double.PositiveInfinity));
                    return probe.DesiredSize.Height;
                }
                Assert.True(Math.Abs(Tall(parts[1]) - message.LineHeight) < 0.5, $"{lang}: '{parts[1]}' wraps");
                Assert.True(Math.Abs(message.ActualHeight - (Tall(parts[0]) + message.LineHeight)) < 0.5,
                    $"{lang}: the body is {message.ActualHeight:0} px, the first line {Tall(parts[0]):0} px plus one line");
                // English, the owner's own words: exactly two lines on the card, no word left alone
                if (lang == "en")
                    Assert.True(Math.Abs(message.ActualHeight - 2 * message.LineHeight) < 0.5,
                        $"en: the thanks body is {message.ActualHeight:0} px at {message.FontSize} px in {message.ActualWidth:0} px; '{parts[0]}' needs "
                        + string.Join(", ", new[] { 15.0, 14, 13 }.Select(s => $"{new FormattedText(parts[0], System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface(message.FontFamily, message.FontStyle, message.FontWeight, message.FontStretch), s, Brushes.Black, 1).WidthIncludingTrailingWhitespace:0} px at {s}")));
                Assert.InRange(message.FontSize, 12.5, 15);
            });
        }
        finally { loc.SetLanguage(previous); }
    }

    [Fact]
    public void No_gift_to_open_is_the_thanks_card_never_an_error()
    {
        Assert.True(PackUriBootstrap.Failure == null, PackUriBootstrap.Failure);
        WpfRenderHarness.OnStaThread(() =>
        {
            foreach (var status in new[] { null, OpenToday with { On = false }, OpenToday with { Open = false, Claimed = true } })
            {
                var rig = Realize(Dec20, status);
                Assert.Equal(PromoCardWindow.HolidayFace.Thanks, rig.Window.HolidayState);
                Assert.DoesNotContain(Loc.Get("holiday_card_open_gift"), Buttons(rig));
            }
        });
    }

    [Fact]
    public void Opening_the_gift_claims_once_and_shows_the_opened_line()
    {
        Assert.True(PackUriBootstrap.Failure == null, PackUriBootstrap.Failure);
        WpfRenderHarness.OnStaThread(() =>
        {
            var rig = Realize(Dec20, OpenToday, r => r.Status = OpenToday with { Open = false, Claimed = true });
            var gift = Button(rig, Loc.Get("holiday_card_open_gift"));
            gift.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            gift.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Assert.Equal(1, rig.Claims);
            Assert.Equal(PromoCardWindow.HolidayFace.Opened, rig.Window.HolidayState);
            Relayout(rig);
            Assert.Contains(Loc.Get("winter_gift_tip_done"), Texts(rig));
            Assert.DoesNotContain(Loc.Get("holiday_card_open_gift"), Buttons(rig));
        });
    }

    [Fact]
    public void A_gift_that_went_away_before_the_click_claims_nothing_and_says_thanks()
    {
        Assert.True(PackUriBootstrap.Failure == null, PackUriBootstrap.Failure);
        WpfRenderHarness.OnStaThread(() =>
        {
            foreach (var gone in new[] { null, OpenToday with { On = false }, OpenToday with { Open = false, Claimed = true } })
            {
                var rig = Realize(Dec20, OpenToday);
                var gift = Button(rig, Loc.Get("holiday_card_open_gift"));
                rig.Status = gone;
                gift.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.Equal(0, rig.Claims);
                Assert.Equal(PromoCardWindow.HolidayFace.Thanks, rig.Window.HolidayState);
                Relayout(rig);
                Assert.Contains(Loc.Get("holiday_card_thanks_body"), Texts(rig));
            }
        });
    }

    [Fact]
    public void A_claim_that_throws_is_swallowed_and_the_card_says_thanks()
    {
        Assert.True(PackUriBootstrap.Failure == null, PackUriBootstrap.Failure);
        WpfRenderHarness.OnStaThread(() =>
        {
            var rig = Realize(Dec20, OpenToday, _ => throw new InvalidOperationException("offline"));
            Button(rig, Loc.Get("holiday_card_open_gift")).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Assert.Equal(PromoCardWindow.HolidayFace.Thanks, rig.Window.HolidayState);
        });
    }

    [Fact]
    public void Every_language_has_the_holiday_strings()
    {
        var loc = LocalizationManager.Instance;
        var previous = loc.CurrentLanguage;
        try
        {
            foreach (var lang in Languages().Select(l => (string)l[0]))
            {
                loc.SetLanguage(lang);
                foreach (var key in new[] { "holiday_card_title", "holiday_card_gift_body", "holiday_card_thanks_body", "holiday_card_open_gift",
                             "holiday_card_tag", "holiday_card_close", "holiday_card_summary" })
                {
                    var text = Loc.Get(key);
                    Assert.False(string.IsNullOrWhiteSpace(text) || text == key, $"{lang}: {key} is missing");
                    Assert.DoesNotContain('!', text);
                    Assert.DoesNotContain('—', text);
                    Assert.DoesNotContain('–', text);
                }
            }
        }
        finally { loc.SetLanguage(previous); }
    }

    // ---- rig ----

    /// <summary>CCP_YEARONE_DUMP=&lt;dir&gt;: the Year One face of the card as a free player, a Basic and a Prime
    /// subscriber see it after opening the anniversary gift. CCP_YEARONE_PICS names a folder whose first tall picture
    /// goes on the Deck card (a reviewed Scrolller still, so the Deck's mark is on).</summary>
    [Fact]
    public void The_year_one_face_shows_what_the_gift_held()
    {
        Assert.True(PackUriBootstrap.Failure == null, PackUriBootstrap.Failure);
        var dump = Environment.GetEnvironmentVariable("CCP_YEARONE_DUMP");
        var pics = Environment.GetEnvironmentVariable("CCP_YEARONE_PICS");
        string? face = null;
        if (!string.IsNullOrEmpty(pics) && Directory.Exists(pics))
            face = Directory.GetFiles(pics).OrderBy(p => p, StringComparer.Ordinal).Skip(3).FirstOrDefault(p =>
            {
                using var b = SkiaSharp.SKBitmap.Decode(p);
                return b != null && b.Height > b.Width * 1.15 && b.Width >= 600;
            });
        string? avatar = null;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null && avatar == null; dir = dir.Parent)
        {
            var p = Path.Combine(dir.FullName, "ConditioningControlPanel", "Resources", "web", "prizecounter", "assets", "preview", "profile", "profile.avatar.rain-portrait.png");
            if (File.Exists(p) && new FileInfo(p).Length > 2048) avatar = p;
        }
        var day = new DateTime(2026, 12, 22, 21, 0, 0);
        var open = new WinterGiftStatus(true, true, false, 500, "2026-12-22", "2026-12-31", 3_600_000);
        var setBy = new DateTime(2027, 1, 14, 12, 0, 0);
        var cases = new (string Name, YearOnePresent Present, bool Wear)[]
        {
            ("free", new YearOnePresent(500, new DateTime(2027, 1, 5, 12, 0, 0), false, setBy), false),
            ("basic", new YearOnePresent(1000, new DateTime(2027, 1, 5, 12, 0, 0), true, setBy), true),   // Basic is lifted to Prime for the 14 days (owner 2026-12-02)
            ("prime", new YearOnePresent(1500, null, true, setBy), true),
        };
        WpfRenderHarness.OnStaThread(() =>
        {
            foreach (var c in cases)
            {
                var rig = Realize(day, open, r => r.Status = open with { Open = false, Claimed = true }, c.Present, avatar, face, c.Wear ? () => { } : null);
                var gift = Button(rig, Loc.Get("holiday_card_open_gift"));
                gift.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.Equal(PromoCardWindow.HolidayFace.YearOne, rig.Window.HolidayState);
                Relayout(rig);
                var texts = Texts(rig);
                Assert.Contains(PromoCardWindow.YearOneCopy.Tag, texts);
                Assert.Contains(PromoCardWindow.YearOneCopy.Dates, texts);
                Assert.Contains(PromoCardWindow.YearOneCopy.Wrapped, texts);
                Assert.Contains(PromoCardWindow.YearOneCopy.Set, texts);
                Assert.Equal(c.Present.PrimeUntil != null, texts.Contains(PromoCardWindow.YearOneCopy.Pass));
                Assert.Equal(c.Wear, Buttons(rig).Contains(PromoCardWindow.YearOneCopy.Wear));
                // the holiday card's own bound (Both_cards_fit_and_no_line_is_cut): it has to fit a small laptop screen
                Assert.True(rig.Host.ActualHeight <= 826, $"{c.Name}: the card is {rig.Host.ActualHeight:0} px tall");
                if (!string.IsNullOrEmpty(dump)) Save(rig.Host, Path.Combine(dump, $"card-{c.Name}.png"));
            }
        });
    }

    /// <summary>The Year One face in each of the ten languages, as a free player (pass + "subscribe by" line, the
    /// longest card) and as a Basic (pass, set, two buttons): it keeps the holiday card's height bound and no row
    /// label is cut. CCP_YEARONE_DUMP writes card-&lt;case&gt;-&lt;lang&gt;.png.</summary>
    [Theory]
    [InlineData("en")] [InlineData("it")] [InlineData("de")] [InlineData("fr")] [InlineData("es")]
    [InlineData("ja")] [InlineData("ko")] [InlineData("pt-BR")] [InlineData("ru")] [InlineData("zh-CN")]
    public void The_year_one_face_fits_in_every_language(string lang)
    {
        Assert.True(PackUriBootstrap.Failure == null, PackUriBootstrap.Failure);
        var dump = Environment.GetEnvironmentVariable("CCP_YEARONE_DUMP");
        var day = new DateTime(2026, 12, 22, 21, 0, 0);
        var setBy = new DateTime(2027, 1, 14, 23, 59, 59, DateTimeKind.Utc);
        var until = new DateTime(2027, 1, 5, 12, 0, 0, DateTimeKind.Utc);
        WpfRenderHarness.OnStaThread(() => RowsRender.InLanguage(lang, () =>
        {
            foreach (var (name, present, wear) in new[]
                     {
                         ("free", new YearOnePresent(500, until, false, setBy), false),
                         ("basic", new YearOnePresent(1000, until, true, setBy), true),
                     })
            {
                var rig = Realize(day, null, null, present, null, null, wear ? () => { } : null, startOnPresent: true);
                Assert.Equal(PromoCardWindow.HolidayFace.YearOne, rig.Window.HolidayState);
                var texts = Texts(rig);
                Assert.Contains(PromoCardWindow.YearOneCopy.Wrapped, texts);
                Assert.Contains(PromoCardWindow.YearOneCopy.Pass, texts);
                Assert.Equal(wear, Buttons(rig).Contains(PromoCardWindow.YearOneCopy.Wear));
                if (!string.IsNullOrEmpty(dump)) Save(rig.Host, Path.Combine(dump, $"card-{name}-{lang}.png"));
                Assert.True(rig.Host.ActualHeight <= 826, $"{lang} {name}: the card is {rig.Host.ActualHeight:0} px tall");
            }
            return 0;
        }));
    }

    /// <summary>The card owed from a claim made elsewhere (the title bar present, the website) or from a later
    /// subscription opens straight on the Year One face; a card for the set alone has no Sparkles row; and the same
    /// present leaves an ordinary holiday card alone.</summary>
    [Fact]
    public void A_card_owed_from_elsewhere_opens_on_the_year_one_face()
    {
        Assert.True(PackUriBootstrap.Failure == null, PackUriBootstrap.Failure);
        var day = new DateTime(2027, 1, 8, 9, 0, 0);
        var late = new YearOnePresent(0, null, true, new DateTime(2027, 1, 14, 23, 59, 59, DateTimeKind.Utc));
        WpfRenderHarness.OnStaThread(() =>
        {
            var rig = Realize(day, null, null, late, null, null, () => { }, startOnPresent: true);
            Assert.Equal(PromoCardWindow.HolidayFace.YearOne, rig.Window.HolidayState);
            var texts = Texts(rig);
            Assert.Contains(PromoCardWindow.YearOneCopy.Dates, texts);
            Assert.Contains(PromoCardWindow.YearOneCopy.Set, texts);
            Assert.DoesNotContain(PromoCardWindow.YearOneCopy.InWallet, texts);
            Assert.DoesNotContain(PromoCardWindow.YearOneCopy.Pass, texts);
            Assert.Contains(PromoCardWindow.YearOneCopy.Wear, Buttons(rig));
            Assert.True(rig.Host.ActualHeight <= 826, $"the card is {rig.Host.ActualHeight:0} px tall");

            var plain = Realize(day, null, null, late);
            Assert.Equal(PromoCardWindow.HolidayFace.Thanks, plain.Window.HolidayState);
        });
    }

    private static Rig Realize(DateTime day, WinterGiftStatus? status, Action<Rig>? onClaim = null,
        YearOnePresent? present = null, string? avatar = null, string? deckFace = null, Action? wear = null, bool startOnPresent = false)
    {
        var rig = new Rig { Status = status, OnClaim = onClaim };
        var model = new HolidayCardModel
        {
            Today = () => day,
            Status = () => rig.Status,
            Claim = () => { rig.Claims++; rig.OnClaim?.Invoke(rig); },
            Body = EmiBody,
            Snow = false,
            Present = () => present,
            Avatar = () => avatar,
            DeckFace = () => deckFace,
            DeckFaceCredit = deckFace != null,
            Wear = wear,
            StartOnPresent = startOnPresent,
        };
        rig.Window = PromoCardWindow.NewHoliday(model);
        var root = (FrameworkElement)rig.Window.Content;
        rig.Window.Content = null;
        rig.Window.Close();
        rig.Host = new Grid { Background = new SolidColorBrush(Color.FromRgb(0x26, 0x27, 0x33)) };
        rig.Host.Children.Add(root);
        Relayout(rig);
        return rig;
    }

    private static void Relayout(Rig rig)
    {
        rig.Host.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        rig.Host.Arrange(new Rect(rig.Host.DesiredSize));
        rig.Host.UpdateLayout();
    }

    /// <summary>EMI's body sprite from the app's source tree (the test output does not carry the web tree).</summary>
    private static string? EmiBody()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, "ConditioningControlPanel", "Resources", "web", "arcademy", "art", "emi", "body-idle.png");
            // an LFS pointer is a small text file, not a picture
            if (File.Exists(path) && new FileInfo(path).Length > 2048) return path;
        }
        return null;
    }

    private static List<string> Buttons(Rig rig) =>
        Descendants(rig.Host).OfType<Button>().Select(AutomationProperties.GetName).ToList();

    private static Button Button(Rig rig, string name) =>
        Descendants(rig.Host).OfType<Button>().Single(b => AutomationProperties.GetName(b) == name);

    private static List<string> Texts(Rig rig) =>
        Descendants(rig.Host).OfType<TextBlock>().Select(t => t.Text).ToList();

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var d in Descendants(child)) yield return d;
        }
    }

    private static void Save(FrameworkElement el, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var bmp = new RenderTargetBitmap((int)Math.Ceiling(el.ActualWidth * 2), (int)Math.Ceiling(el.ActualHeight * 2), 192, 192, PixelFormats.Pbgra32);
        bmp.Render(el);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(path);
        enc.Save(fs);
    }
}
