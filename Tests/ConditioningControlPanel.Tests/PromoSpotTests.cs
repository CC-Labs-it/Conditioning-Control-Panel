using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ConditioningControlPanel.Controls.Billboard;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Billboard;
using ConditioningControlPanel.Services.Billboard.Promo;
using Newtonsoft.Json.Linq;
using Xunit;

namespace ConditioningControlPanel.Tests;

/// <summary>The partner offer: what the file may say, when the card shows, and what it draws.</summary>
[Collection(CompanionWpfRenderCollection.Name)]
public class PromoSpotTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc);
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ccp-promo-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (DirectoryNotFoundException) { }
    }

    private static JObject Offer() => new()
    {
        ["id"] = "placeholder-1",
        ["title"] = "PLACEHOLDER TITLE",
        ["line"] = "Placeholder line for the partner offer",
        ["image"] = "https://cclabs.app/promo/placeholder.png",
        ["code"] = "PLACEHOLDER",
        ["link"] = "https://www.lovense.com/",
        ["accent"] = "#5fe3ff",
        ["start"] = "2026-12-20T00:00:00Z",
        ["end"] = "2026-12-27T00:00:00Z",
    };

    private static string File_(JObject? offer) => new JObject { ["promo"] = offer }.ToString();

    private static PromoSpot? With(string key, JToken? value)
    {
        var o = Offer();
        if (value == null) o.Remove(key); else o[key] = value;
        return PromoSpotRules.Parse(File_(o));
    }

    private PromoSpotProvider Provider(string json, List<Uri>? asked = null, bool offline = false, byte[]? image = null) =>
        new(_root, (uri, _) =>
        {
            asked?.Add(uri);
            return Task.FromResult(uri.AbsoluteUri == PromoSpotProvider.ConfigUrl ? Encoding.UTF8.GetBytes(json) : image);
        }, () => Now, () => offline, k => k);

    // ---- the file -----------------------------------------------------------------------------

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{\"promo\":null}")]
    public void An_empty_or_broken_file_is_no_offer(string? json) => Assert.Null(PromoSpotRules.Parse(json));

    [Fact]
    public void A_good_file_reads_whole()
    {
        var p = PromoSpotRules.Parse(File_(Offer()))!;
        Assert.Equal("PLACEHOLDER TITLE", p.Title);
        Assert.Equal("PLACEHOLDER", p.Code);
        Assert.Equal("www.lovense.com", p.Link.Host);
        Assert.Equal("#5fe3ff", p.Accent);
    }

    [Fact]
    public void Line_code_image_and_accent_may_be_left_out()
    {
        foreach (var key in new[] { "line", "code", "image", "accent" }) Assert.NotNull(With(key, null));
        foreach (var key in new[] { "id", "title", "link", "start", "end" }) Assert.Null(With(key, null));
    }

    [Theory]
    [InlineData("link", "http://www.lovense.com/")]
    [InlineData("link", "https://lovense.com.evil.example/")]
    [InlineData("link", "javascript:alert(1)")]
    [InlineData("image", "https://www.lovense.com/banner.png")]
    [InlineData("code", "NO SPACES")]
    [InlineData("id", "Bad Id")]
    [InlineData("title", "a title that runs on for much longer than one card can hold")]
    [InlineData("end", "2026-12-19T00:00:00Z")]
    [InlineData("start", "soon")]
    public void One_bad_field_drops_the_offer(string key, string value) => Assert.Null(With(key, value));

    [Fact]
    public void The_dates_hold_at_both_ends()
    {
        var p = PromoSpotRules.Parse(File_(Offer()))!;
        Assert.False(p.IsLive(p.Start.AddSeconds(-1)));
        Assert.True(p.IsLive(p.Start));
        Assert.True(p.IsLive(p.End.AddSeconds(-1)));
        Assert.False(p.IsLive(p.End));
    }

    // ---- the provider -------------------------------------------------------------------------

    [Fact]
    public async Task A_live_offer_is_one_snoozable_card_and_the_disk_copy_outlives_the_network()
    {
        var provider = Provider(File_(Offer()), image: new byte[] { 1, 2, 3 });
        await provider.RefreshAsync();
        var card = Assert.Single(provider.Current(new BillboardContext(BillboardTier.Prime, Now, Now)));
        Assert.Equal("promo:placeholder-1", card.Id);
        Assert.True(DashboardBillboard.CanSnooze(card));
        Assert.True(DashboardBillboard.IsActionAllowed(card.Action, hasProvider: true));
        Assert.NotNull(Assert.IsType<PromoArt>(card.ArtData).ImagePath);

        var later = new PromoSpotProvider(_root, (_, _) => Task.FromResult<byte[]?>(null), () => Now, () => false, k => k);
        Assert.NotNull(later.LiveCard(Now));
        Assert.Null(later.LiveCard(Now.AddDays(30)));
    }

    [Fact]
    public async Task An_empty_file_shows_nothing_and_clears_what_was_kept()
    {
        await Provider(File_(Offer()), image: new byte[] { 1 }).RefreshAsync();
        var provider = Provider(File_(null));
        Assert.NotNull(provider.LiveCard(Now));
        await provider.RefreshAsync();
        Assert.Null(provider.LiveCard(Now));
        Assert.Empty(Directory.GetFiles(_root, "img-*"));
    }

    [Fact]
    public async Task Offline_mode_asks_nobody_and_shows_nothing()
    {
        var asked = new List<Uri>();
        var provider = Provider(File_(Offer()), asked, offline: true);
        await provider.RefreshAsync();
        Assert.Empty(provider.Current(new BillboardContext(BillboardTier.Free, Now, Now)));
        Assert.Empty(asked);
    }

    // ---- the card -----------------------------------------------------------------------------

    /// <summary>The host turns straight to the offer. With CCP_PROMO_SHOTS set to a folder, the card
    /// is also written there as PNGs, with and without a picture (CCP_PROMO_IMAGE).</summary>
    [Fact]
    public void The_board_turns_to_the_offer_and_draws_it() => WpfRenderHarness.OnStaThread(() =>
    {
        BuiltInArt.Register();
        BillboardArt.Register(PromoSpotProvider.ArtKey, d => new PromoArtView(d as PromoArt));
        var shots = Environment.GetEnvironmentVariable("CCP_PROMO_SHOTS");
        var picture = Environment.GetEnvironmentVariable("CCP_PROMO_IMAGE");
        var image = picture != null && File.Exists(picture) ? File.ReadAllBytes(picture) : null;

        foreach (var withPicture in new[] { false, true })
        {
            var offer = Offer();
            if (!withPicture) offer.Remove("image");
            var promo = new PromoSpotProvider(Path.Combine(_root, withPicture.ToString()),
                (uri, _) => Task.FromResult(uri.AbsoluteUri == PromoSpotProvider.ConfigUrl ? Encoding.UTF8.GetBytes(File_(offer)) : image),
                () => Now, () => false, English);
            promo.RefreshAsync().Wait();

            var deck = new BillboardDeck(() => new IBillboardProvider[] { new HouseProvider(English), promo },
                () => new BillboardContext(BillboardTier.Free, Now, Now));
            var host = new BillboardCardHost(deck);
            var page = new Grid { Background = new SolidColorBrush(Color.FromRgb(0x12, 0x10, 0x1F)) };
            page.Children.Add(host);
            page.Measure(new Size(730, 540));
            page.Arrange(new Rect(0, 0, 730, 540));
            host.Begin();
            host.Advance();
            Assert.False(host.ShowCard("promo:gone"));
            Assert.True(host.ShowCard("promo:placeholder-1"));
            Assert.Equal("PLACEHOLDER TITLE", host.CurrentCard!.Spec.Title);
            page.UpdateLayout();

            if (string.IsNullOrWhiteSpace(shots)) continue;
            Directory.CreateDirectory(shots);
            var bmp = new RenderTargetBitmap(1460, 1080, 192, 192, PixelFormats.Pbgra32);
            bmp.Render(page);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bmp));
            using var file = File.Create(Path.Combine(shots, withPicture ? "app-card-picture.png" : "app-card-plain.png"));
            png.Save(file);
        }
    });

    private static readonly Lazy<JObject> Strings = new(() =>
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "ConditioningControlPanel", "Localization"))) dir = dir.Parent;
        return JObject.Parse(File.ReadAllText(Path.Combine(dir!.FullName, "ConditioningControlPanel", "Localization", "Languages", "en.json")));
    });

    private static string English(string key) => (string?)Strings.Value[key] ?? key;
}
