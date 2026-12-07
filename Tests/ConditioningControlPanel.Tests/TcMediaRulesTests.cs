using System;
using System.IO;
using System.Linq;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Fyp.Online;
using ConditioningControlPanel.Services.Tc;
using Newtonsoft.Json.Linq;
using Xunit;

namespace ConditioningControlPanel.Tests;

/// <summary>T&amp;C pictures (CONTRACT.md sections 1, 3.1 and 5) and the Sparkles medal claim.</summary>
public class TcMediaRulesTests
{
    [Fact]
    public void Every_theme_id_the_page_can_send_has_subs()
    {
        foreach (var id in TcFrameGate.Niches)
            Assert.True(TcMediaRules.ThemeSubs.TryGetValue(id, out var subs) && subs.Length > 0, id);
        Assert.Equal(TcFrameGate.Niches.Count, TcMediaRules.ThemeSubs.Count);
    }

    [Fact]
    public void No_list_or_no_known_id_is_the_general_mix()
    {
        Assert.Equal(TcMediaRules.GeneralSubs, TcMediaRules.SubsFor(Array.Empty<string>()));
        Assert.Equal(TcMediaRules.GeneralSubs, TcMediaRules.SubsFor(null));
        Assert.Equal(TcMediaRules.GeneralSubs, TcMediaRules.SubsFor(new[] { "nope" }));
    }

    [Fact]
    public void One_theme_is_its_subs_and_two_are_an_even_mix()
    {
        Assert.Equal(TcMediaRules.ThemeSubs["bimbo"], TcMediaRules.SubsFor(new[] { "bimbo" }));
        var mix = TcMediaRules.SubsFor(new[] { "bimbo", "drone" });
        Assert.Equal(new[] { "bimbofication", "Dronification", "Bimbos", "ShinyPorn", "bimbo", "LatexFetish" }, mix);
        Assert.Equal(TcMediaRules.ThemeSubs["goon"], TcMediaRules.SubsFor(new[] { "goon", "goon" }));
    }

    // ---- the pictures choice beside the theme (owner 2026-12-07; same rules as cclabs-web src/lib/tc-niches.ts) ----

    private static TcPictures Pick(bool keep, params string[] ids) => new(keep, ids);

    [Fact]
    public void The_catalog_is_ids_and_labels_only_in_the_apps_order()
    {
        var cat = TcMediaRules.PictureCatalog();
        Assert.Equal(FypOnlineCoordinator.Catalog.Select(n => n.Id), cat.Select(c => (string)c["id"]!));
        Assert.Equal(FypOnlineCoordinator.Catalog.Select(n => n.Label), cat.Select(c => (string)c["label"]!));
        foreach (JObject c in cat)
        {
            Assert.Equal(new[] { "id", "label" }, c.Properties().Select(p => p.Name));
            // The game's own check (ui/picture-choice.js readCatalog) drops anything else.
            Assert.Matches(@"^[a-z0-9_-]{1,32}\z", (string)c["id"]!);
            Assert.InRange(((string)c["label"]!).Length, 1, 32);
        }
        var cap = TcMediaRules.ScrolllerCap(false);
        Assert.True(JToken.DeepEquals(cat, cap["catalog"]));
        var init = TcHostRules.InitFrame("en", MotionLevel.Full, false, null, TcRules.Caps("small", false));
        Assert.Equal(cat.Count, ((JArray)init["caps"]!["scrolller"]!["catalog"]!).Count);
    }

    [Fact]
    public void HypnoHentai_is_still_refused_for_tc()
    {
        Assert.Contains("HypnoHentai", FypOnlineCoordinator.Catalog.First(n => n.Id == "hypno").Subs);
        Assert.DoesNotContain("HypnoHentai", TcMediaRules.CatalogSubs("hypno"));
        var rng = new Random(7);
        for (int i = 0; i < 50; i++)
            Assert.DoesNotContain("HypnoHentai", TcMediaRules.SubsFor(new[] { "trance" }, Pick(false, "hypno"), rng));
        Assert.Empty(TcMediaRules.CatalogSubs("nope"));
    }

    [Fact]
    public void Keep_adds_three_subs_of_each_picked_niche_to_the_themes_own()
    {
        var subs = TcMediaRules.SubsFor(new[] { "sissy" }, Pick(true, "bondage"), new Random(1));
        Assert.Equal(6, subs.Count);
        Assert.Equal(TcMediaRules.ThemeSubs["sissy"], subs.Where((_, i) => i % 2 == 0));   // interleaved: theme, pick, theme...
        var picked = subs.Where((_, i) => i % 2 == 1).ToList();
        Assert.Equal(TcMediaRules.PictureSubsPerNiche, picked.Distinct().Count());
        Assert.All(picked, s => Assert.Contains(s, FypOnlineCoordinator.Catalog.First(n => n.Id == "bondage").Subs));
        // Before Pick a Theme, keep adds to the general mix.
        var early = TcMediaRules.SubsFor(Array.Empty<string>(), Pick(true, "feet"), new Random(1));
        Assert.True(TcMediaRules.GeneralSubs.All(early.Contains));
        Assert.Equal(TcMediaRules.GeneralSubs.Count + 3, early.Count);
    }

    [Fact]
    public void No_keep_shows_only_the_picked_niches()
    {
        var subs = TcMediaRules.SubsFor(new[] { "bimbo", "drone" }, Pick(false, "men", "lesbian"), new Random(3));
        Assert.Equal(6, subs.Count);
        var allowed = FypOnlineCoordinator.Catalog.Where(n => n.Id is "men" or "lesbian").SelectMany(n => n.Subs).ToHashSet();
        Assert.All(subs, s => Assert.Contains(s, allowed));
        Assert.Equal(TcMediaRules.SubsFor(Array.Empty<string>(), Pick(false, "men", "lesbian"), new Random(3)), subs);   // the theme plays no part
    }

    [Fact]
    public void Every_list_shows_first_under_the_pools_sub_cap_and_a_shared_sub_is_asked_once()
    {
        // Two themes plus three picks is 15 subs; the shared pool keeps 8, and the interleave puts one of each list first.
        var subs = TcMediaRules.SubsFor(new[] { "bimbo", "drone" }, Pick(true, "feet", "milf", "curvy"), new Random(5));
        var kept = ConditioningControlPanel.Services.GoonGame.GoonOnlineMediaRules.CleanSubs(subs);
        Assert.Equal(8, kept.Count);
        foreach (var id in new[] { "feet", "milf", "curvy" })
            Assert.Contains(kept, s => FypOnlineCoordinator.Catalog.First(n => n.Id == id).Subs.Contains(s));
        Assert.Equal("bimbofication", kept[0]);
        Assert.Equal("Dronification", kept[1]);
        // Sissy's sissyhypno is also in Hypno: asked once.
        var shared = TcMediaRules.SubsFor(new[] { "sissy" }, Pick(true, "hypno"), new Random(1));
        Assert.Single(shared, s => s == "sissyhypno");
        Assert.Equal(shared.Count, shared.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void A_seed_draws_the_same_subs_and_no_choice_is_the_old_mapping()
    {
        Assert.Equal(TcMediaRules.SubsFor(new[] { "goon" }, Pick(true, "bigtits"), new Random(9)),
            TcMediaRules.SubsFor(new[] { "goon" }, Pick(true, "bigtits"), new Random(9)));
        Assert.Equal(TcMediaRules.SubsFor(new[] { "bimbo", "drone" }), TcMediaRules.SubsFor(new[] { "bimbo", "drone" }, null));
    }

    [Theory]
    [InlineData(null, "scrolller", true, false, false, true)]
    [InlineData(null, "scrolller", false, false, false, false)]   // no app consent, never
    [InlineData(null, "local", true, false, false, false)]        // the app's source is local, no yes in the game
    [InlineData(null, null, true, false, false, false)]
    [InlineData(null, "scrolller", true, true, false, false)]     // offline mode
    [InlineData(null, "scrolller", true, false, true, false)]     // switched off in this window
    // 7.4.2: the player's yes in the game opens its own pictures on a local Library source, never without consent,
    // offline, or after an off in this window.
    [InlineData(true, "local", true, false, false, true)]
    [InlineData(true, null, true, false, false, true)]
    [InlineData(true, "local", false, false, false, false)]
    [InlineData(true, "local", true, true, false, false)]
    [InlineData(true, "local", true, false, true, false)]
    public void The_gate(bool? gameYes, string? source, bool consent, bool offline, bool offInWindow, bool expected)
        => Assert.Equal(expected, TcMediaRules.PicturesOn(gameYes, source, consent, offline, offInWindow));

    [Theory]
    [InlineData(false, false, "declined")]
    [InlineData(true, false, null)]
    // Offline mode is "offline" whatever the consent, never "declined" (ccp-bugs 1771). A local Library source is no refusal any more.
    [InlineData(true, true, "offline")]
    [InlineData(false, true, "offline")]
    public void Refusal_reasons_use_the_contract_codes(bool consent, bool offline, string? expected)
        => Assert.Equal(expected, TcMediaRules.RefusalReason(consent, offline));

    [Theory]
    [InlineData(false, true)]   // a local source too: the yes is this game's choice (7.4 desk run)
    [InlineData(true, false)]   // Offline mode: asking could not turn anything on
    public void The_consent_question_is_asked_only_when_it_can_matter(bool offline, bool expected)
        => Assert.Equal(expected, TcMediaRules.ConsentAskMatters(offline));

    [Fact]
    public void The_host_asks_only_when_the_answer_can_matter()
    {
        var media = Src("TcHostService.Media.cs");
        var at = media.IndexOf("AskPictureConsent())", StringComparison.Ordinal);
        Assert.True(at > 0);
        var guard = media.Substring(Math.Max(0, at - 300), 300);
        Assert.Contains("TcMediaRules.ConsentAskMatters(s.OfflineMode)", guard);
    }

    [Fact]
    public void A_yes_in_the_game_is_the_games_own_and_never_moves_the_library_source()
    {
        var media = Src("TcHostService.Media.cs");
        var start = media.IndexOf("private static void OnPictureSetting(", StringComparison.Ordinal);
        var body = media.Substring(start, media.IndexOf("private static bool AskPictureConsent()", start, StringComparison.Ordinal) - start);
        Assert.Contains("if (s.HasRemoteMediaConsent && !s.OfflineMode) s.TcPictures = true;", body);
        Assert.Contains("s.TcPictures = null;", body);          // an off hands the choice back to the app's source
        Assert.DoesNotContain("s.TcPictures = false", body);
        Assert.DoesNotContain("MediaSource =", body);           // the Library's saved source is never changed
    }

    [Fact]
    public void The_setting_echo_carries_a_reason_only_when_off()
    {
        var off = TcMediaRules.SettingEcho(false, "declined");
        Assert.Equal("setting", (string?)off["type"]);
        Assert.Equal("media.remoteConsent", (string?)off["key"]);
        Assert.False((bool)off["value"]!);
        Assert.Equal("declined", (string?)off["reason"]);
        Assert.Null(TcMediaRules.SettingEcho(true, "declined")["reason"]);
    }

    [Fact]
    public void The_cap_is_device_origin_on_ccp_assets_with_clips()
    {
        var cap = TcMediaRules.ScrolllerCap(true);
        Assert.True((bool)cap["consent"]!);
        Assert.Equal("device", (string?)cap["origin"]);
        Assert.Equal("https://ccp.assets", (string?)cap["mediaOrigin"]);
        Assert.True((bool)cap["clips"]!);
        var init = TcHostRules.InitFrame("en", MotionLevel.Full, false, null, TcRules.Caps("small", false), picturesOn: true, sparkles: true);
        Assert.True((bool)init["caps"]!["scrolller"]!["consent"]!);
        Assert.True((bool)init["caps"]!["sparkles"]!);
    }

    [Fact]
    public void The_feed_holds_at_most_36_rows_about_a_third_clips()
    {
        var stills = Enumerable.Range(0, 50).Select(i => $"https://ccp.assets/.temp/s{i}.jpg").ToList();
        var clips = Enumerable.Range(0, 50).Select(i => $"https://ccp.assets/.temp/c{i}.mp4").ToList();
        var feed = TcMediaRules.Feed(stills, clips, 0);
        Assert.Equal("scrolller-feed", (string?)feed["type"]);
        Assert.Equal(1, (int)feed["v"]!);
        var rows = (JArray)feed["rows"]!;
        Assert.Equal(TcMediaRules.MaxRows, rows.Count);
        Assert.Equal(12, rows.Count(r => (string?)r["kind"] == "video"));
        Assert.All(rows, r => Assert.StartsWith("https://ccp.assets/", (string?)r["url"]));
    }

    [Fact]
    public void The_feed_moves_with_the_offset_and_wraps()
    {
        var stills = new[] { "a", "b", "c" };
        var rows = (JArray)TcMediaRules.Feed(stills, Array.Empty<string>(), 4)["rows"]!;
        Assert.Equal(new[] { "b", "c", "a" }, rows.Select(r => (string?)r["url"]));
        Assert.Empty((JArray)TcMediaRules.Feed(Array.Empty<string>(), Array.Empty<string>(), 0)["rows"]!);
        var onlyClips = (JArray)TcMediaRules.Feed(Array.Empty<string>(), new[] { "x" }, 0)["rows"]!;
        Assert.Single(onlyClips);
    }

    [Fact]
    public void The_set_setting_gate_reads_the_press()
    {
        Assert.True(TcFrameGate.Check(JToken.Parse("{\"type\":\"set-setting\",\"key\":\"media.remoteConsent\",\"value\":true,\"ask\":true}")).Frame!.Ask);
        Assert.False(TcFrameGate.Check(JToken.Parse("{\"type\":\"set-setting\",\"key\":\"media.remoteConsent\",\"value\":true}")).Frame!.Ask);
    }

    [Fact]
    public void The_claim_detail_is_the_ending_and_minutes_only()
    {
        var d = TcMediaRules.ClaimDetail("llama_expo", 71);
        Assert.Equal(2, d.Count);
        Assert.Equal("llama_expo", (string?)d["ending"]);
        Assert.Equal(71, (int)d["minutes"]!);
        Assert.Equal(0, (int)TcMediaRules.ClaimDetail("x", -3)["minutes"]!);
    }

    // ---- source pins: the media partial is never run in a test ----

    private static string Src(string file)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "ConditioningControlPanel", "Services", "Tc")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return File.ReadAllText(Path.Combine(dir!.FullName, "ConditioningControlPanel", "Services", "Tc", file));
    }

    [Fact]
    public void Pictures_use_the_shared_pool_behind_the_gate_and_close_releases_them()
    {
        var media = Src("TcHostService.Media.cs");
        Assert.Contains("GoonOnlineMedia.ForGame(", media);
        Assert.Contains("TcMediaRules.PicturesOn(s.TcPictures, s.MediaSource, s.HasRemoteMediaConsent, s.OfflineMode", media);
        Assert.Contains("if (PicturesOnNow) StartPictures();", media);
        Assert.Contains("TcMediaRules.SubsFor(_pictureNiches, f.Pictures)", media);
        Assert.Contains("DisposePictures();", Src("TcHostService.cs"));
    }

    /// <summary>ccp-bugs 1771: the Offline Mode refusal names Offline Mode and the place to switch it, with the
    /// same words the Settings tab shows, and every code the host can send has its own line on the card.</summary>
    [Fact]
    public void The_offline_refusal_names_offline_mode_and_where_to_switch_it()
    {
        var root = FindRoot();
        var terms = File.ReadAllText(Path.Combine(root, "ConditioningControlPanel", "Resources", "web", "fuzz", "data", "content", "terms.js"));
        var lang = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(Path.Combine(root, "ConditioningControlPanel", "Localization", "Languages", "en.json")));
        var line = System.Text.RegularExpressions.Regex.Match(terms, @"'offline': '([^']*)'").Groups[1].Value;
        Assert.Contains((string)lang["setting_offline_mode"]!, line);
        Assert.Contains("Settings > " + (string)lang["set2_section_data"]! + " > " + (string)lang["setting_offline_mode"]!, line);
        Assert.DoesNotContain("profile", line);
        foreach (var code in new[] { TcMediaRules.RefusalReason(false, true), TcMediaRules.RefusalReason(false, false) })
            Assert.Contains("'" + code + "':", terms);
    }

    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "ConditioningControlPanel", "Services", "Tc")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }

    [Fact]
    public void The_medal_is_always_the_same_claim_and_the_receipt_goes_back_unchanged()
    {
        var media = Src("TcHostService.Media.cs");
        Assert.Contains("SparklesGameEnd.Claim(GameId, \"solo\"", media);
        Assert.Contains("SparklesResult.ForMedal(TcRules.EndingMedal)", media);
        Assert.Contains("slipHost?.Post(new JRaw(json))", media);
        Assert.DoesNotContain("life", media);
    }
}
