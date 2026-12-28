using System;
using System.Collections.Generic;
using System.Linq;
using ConditioningControlPanel.Services.Fyp.Online;
using Newtonsoft.Json.Linq;

namespace ConditioningControlPanel.Services.Tc;

/// <summary>The player's pictures choice beside the theme (CONTRACT.md <c>scrolller-niches</c> <c>pictures</c>), checked:
/// <paramref name="Keep"/> = the theme's own pictures stay and the picked niches are added, else only the picked niches
/// show; <paramref name="Niches"/> = one to <see cref="TcMediaRules.PicturePicks"/> catalog ids.</summary>
internal sealed record TcPictures(bool Keep, IReadOnlyList<string> Niches);

/// <summary>
/// The pure half of T&amp;C's Scrolller pictures and its Sparkles medal (CONTRACT.md sections 1, 2, 3.1 and 5).
/// The theme ids map to subs the host owns (index checked 2026-11-08,
/// <c>handoff-1108/tc-scrolller-niches/index.json</c>); the page can only name a theme, never a sub.
/// Nothing is fetched unless the app's online source is on and consent was given (<see cref="PicturesOn"/>).
/// </summary>
internal static class TcMediaRules
{
    public const string SettingKey = "media.remoteConsent";

    /// <summary>The page's feed holds at most this many rows.</summary>
    public const int MaxRows = 36;

    /// <summary>Every theme's subs, from the checked index (pictures on the first top page).</summary>
    public static readonly IReadOnlyDictionary<string, string[]> ThemeSubs = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["trance"] = new[] { "EroticHypnosis", "HypnoGoneWild", "HypnoCaptions" },
        ["bimbo"] = new[] { "bimbofication", "Bimbos", "bimbo" },
        ["drone"] = new[] { "Dronification", "ShinyPorn", "LatexFetish" },
        ["sissy"] = new[] { "sissyhypno", "Sissies", "sissycaptions" },
        ["goon"] = new[] { "GOONED", "gooncaptions", "edging" },
        ["chastity"] = new[] { "chastity", "chastitytraining", "ChastityCouples" },
        ["censored"] = new[] { "censoredporn", "Censored_Porn", "BetaCensored" },
        ["infection"] = new[] { "BimboTransformation", "Dollification", "BimboHypno" },
    };

    /// <summary>The general hypno mix: before Pick a Theme, and for a list with no known id.</summary>
    public static readonly IReadOnlyList<string> GeneralSubs = new[] { "EroticHypnosis", "bimbofication", "Dronification", "sissyhypno" };

    // THE PICTURES CHOICE (owner 2026-12-07, handoff-1207/NICHE-ROLLOUT-BRIEF.md lane C; same rules as cclabs-web
    // src/lib/tc-niches.ts and tc-standalone): the theme keeps its words and gameplay, and beside it the player picks the
    // theme's own pictures, those plus up to three CCP niches, or up to three CCP niches instead. The niches are
    // FypOnlineCoordinator.Catalog; the page gets ids and labels only (caps.scrolller.catalog) and never names a sub.

    /// <summary>How many CCP niches the pictures choice may hold.</summary>
    public const int PicturePicks = 3;

    /// <summary>Subs asked per picked CCP niche, drawn afresh for each new ask (a theme asks three; Bondage lists seven).</summary>
    public const int PictureSubsPerNiche = 3;

    /// <summary>Subs a T&amp;C feed never asks, even when a CCP niche lists them: HypnoHentai was rejected for T&amp;C on
    /// 2026-11-08 (handoff-1108/tc-scrolller-niches) and still sits in the Hypno niche.</summary>
    public static readonly IReadOnlySet<string> RefusedSubs = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "HypnoHentai" };

    /// <summary>A catalog niche's subs without the refused ones; empty for an unknown id.</summary>
    public static string[] CatalogSubs(string? id)
    {
        foreach (var n in FypOnlineCoordinator.Catalog)
            if (string.Equals(n.Id, id, StringComparison.Ordinal))
                return n.Subs.Where(s => !RefusedSubs.Contains(s)).ToArray();
        return Array.Empty<string>();
    }

    /// <summary><c>caps.scrolller.catalog</c>: the CCP niches the game may offer, as ids and labels, in the catalog's order.</summary>
    public static JArray PictureCatalog()
    {
        var list = new JArray();
        foreach (var n in FypOnlineCoordinator.Catalog)
            if (CatalogSubs(n.Id).Length > 0) list.Add(new JObject { ["id"] = n.Id, ["label"] = n.Label });
        return list;
    }

    /// <summary>The page's <c>pictures</c>, checked: known catalog ids only, no repeats, <see cref="PicturePicks"/> at most;
    /// <c>keep</c> is false only for a JSON <c>false</c>. Null when it says nothing beyond the theme's own (absent, not an
    /// object, or no known niche, whatever <c>keep</c> says).</summary>
    public static TcPictures? ReadPictures(JToken? raw)
    {
        if (raw is not JObject o) return null;
        var ids = new List<string>(PicturePicks);
        if (o["niches"] is JArray arr)
            foreach (var t in arr)
            {
                if (t is not JValue { Type: JTokenType.String } v) continue;
                var id = (string)v!;
                if (ids.Contains(id) || CatalogSubs(id).Length == 0) continue;
                ids.Add(id);
                if (ids.Count == PicturePicks) break;
            }
        if (ids.Count == 0) return null;
        bool keep = o["keep"] is not JValue { Type: JTokenType.Boolean } k || (bool)k!;
        return new TcPictures(keep, ids);
    }

    /// <summary>Subs for the page's niche list: <c>[]</c> = the general mix, one theme = its subs, two
    /// themes = an even mix (interleaved). Unknown ids are dropped; nothing known left = general.
    /// With a pictures choice: the theme's lists plus one list per picked niche (<c>keep</c>), or only the picked
    /// niches' lists; a picked niche asks <see cref="PictureSubsPerNiche"/> of its subs, drawn with <paramref name="rng"/>.
    /// Lists are interleaved, so each one is represented first under the pool's sub cap, and a repeat sub is asked once.</summary>
    public static IReadOnlyList<string> SubsFor(IReadOnlyList<string>? niches, TcPictures? pictures = null, Random? rng = null)
    {
        var lists = new List<string[]>();
        if (niches != null)
            foreach (var id in niches)
                if (id != null && ThemeSubs.TryGetValue(id, out var subs) && !lists.Contains(subs)) lists.Add(subs);
        if (lists.Count == 0) lists.Add(GeneralSubs.ToArray());
        if (pictures != null)
        {
            rng ??= Random.Shared;
            var picked = pictures.Niches.Select(id => Draw(CatalogSubs(id), PictureSubsPerNiche, rng)).Where(l => l.Length > 0).ToList();
            if (!pictures.Keep && picked.Count > 0) lists.Clear();
            lists.AddRange(picked);
        }
        var mix = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; ; i++)
        {
            bool any = false;
            foreach (var l in lists)
                if (i < l.Length) { if (seen.Add(l[i])) mix.Add(l[i]); any = true; }
            if (!any) break;
        }
        return mix;
    }

    /// <summary><paramref name="n"/> of <paramref name="subs"/>, shuffled (Fisher-Yates).</summary>
    private static string[] Draw(string[] subs, int n, Random rng)
    {
        var pool = (string[])subs.Clone();
        for (int i = pool.Length - 1; i > 0; i--)
        {
            int j = rng.Next(i + 1);
            (pool[i], pool[j]) = (pool[j], pool[i]);
        }
        return pool.Length <= n ? pool : pool[..n];
    }

    /// <summary>The Scrolller gate: the app's consent given, not offline, the player has not switched pictures off
    /// in this window, and either the app's online source is on or the player said yes in this game
    /// (<paramref name="gameYes"/> = <c>AppSettings.TcPictures</c>, the Racing Thoughts pattern,
    /// <c>GlassroadRules.PicturesOn</c>). The game's yes never changes the Library's own source.</summary>
    public static bool PicturesOn(bool? gameYes, string? mediaSource, bool consent, bool offline, bool offInWindow)
        => consent && !offline && !offInWindow
           && (gameYes == true || !string.Equals(mediaSource ?? "local", "local", StringComparison.OrdinalIgnoreCase));

    /// <summary>Why a player's YES on the picture card could not switch pictures on: <c>offline</c> (the app's Offline Mode,
    /// which no answer to the consent question can change), <c>declined</c> (no app consent), or null (on).
    /// 7.4.2: a local app source is no longer a refusal: the player's yes in the game turns the game's own
    /// pictures on (<see cref="PicturesOn"/>). 7.4.3: Offline Mode answers <c>offline</c>, not <c>disabled</c>, so the card
    /// names Offline Mode and where to switch it (ccp-bugs 1771: "off in your CC Labs profile" sent players looking for a
    /// profile setting that does not exist).</summary>
    public static string? RefusalReason(bool consent, bool offline)
    {
        if (!ConsentAskMatters(offline)) return "offline";
        if (!consent) return "declined";
        return null;
    }

    /// <summary>Whether the app's consent question can change anything: not while Offline mode is on (the host then
    /// answers <c>offline</c> at once and never asks). On a local app source it can: a yes is this game's choice
    /// (7.4 desk run: a fresh profile on the default local source was asked, said Yes, and was refused anyway).</summary>
    public static bool ConsentAskMatters(bool offline) => !offline;

    /// <summary>The <c>setting</c> echo for the consent key, with its reason code when it stayed off.</summary>
    public static JObject SettingEcho(bool on, string? reason)
    {
        var o = new JObject { ["type"] = "setting", ["key"] = SettingKey, ["value"] = on };
        if (!on && !string.IsNullOrEmpty(reason)) o["reason"] = reason;
        return o;
    }

    /// <summary><c>caps.scrolller</c>: device origin, files served from ccp.assets, clips allowed, and the CCP niches the
    /// pictures choice may offer (<see cref="PictureCatalog"/>; without it the game shows no Niches row).</summary>
    public static JObject ScrolllerCap(bool consent)
        => new() { ["consent"] = consent, ["origin"] = "device", ["mediaOrigin"] = "https://ccp.assets", ["clips"] = true, ["catalog"] = PictureCatalog() };

    /// <summary>
    /// <c>scrolller-feed</c>: up to <see cref="MaxRows"/> rows, about one clip in three when the pool has
    /// clips, the rest stills, read from <paramref name="offset"/> so a refresh deals new ones first.
    /// </summary>
    internal static JObject Feed(IReadOnlyList<string> stills, IReadOnlyList<string> clips, int offset, ScrolllerMiss miss)
    {
        var feed = Feed(stills, clips, offset);
        if (stills.Count == 0 && MissCode(miss) is { } reason) feed["reason"] = reason;
        return feed;
    }

    /// <summary>The page's word for a feed without pictures (ui/pictures.js REASONS), or null: the page then says it is waiting.</summary>
    internal static string? MissCode(ScrolllerMiss miss) => miss switch
    {
        ScrolllerMiss.ShareUsedUp => "used-up",
        ScrolllerMiss.NotSaved => "not-saved",
        ScrolllerMiss.Unreachable => "unreachable",
        ScrolllerMiss.Empty => "empty",
        _ => null,
    };

    public static JObject Feed(IReadOnlyList<string> stills, IReadOnlyList<string> clips, int offset)
    {
        var rows = new JArray();
        int clipRows = Math.Min(clips.Count, stills.Count == 0 ? MaxRows : MaxRows / 3);
        int stillRows = Math.Min(stills.Count, MaxRows - clipRows);
        for (int i = 0; i < clipRows; i++)
            rows.Add(new JObject { ["url"] = clips[Wrap(offset + i, clips.Count)], ["kind"] = "video" });
        for (int i = 0; i < stillRows; i++)
            rows.Add(new JObject { ["url"] = stills[Wrap(offset + i, stills.Count)], ["kind"] = "image" });
        return new JObject { ["type"] = "scrolller-feed", ["v"] = 1, ["rows"] = rows };
    }

    private static int Wrap(int i, int n) => ((i % n) + n) % n;

    /// <summary>The <c>fuzz-ended</c> claim detail: the ending id and minutes, nothing else. The server
    /// prices it (first ever paid T&amp;C ending gold, one a day); the host never guesses.</summary>
    public static JObject ClaimDetail(string ending, int minutes)
        => new() { ["ending"] = ending, ["minutes"] = Math.Max(0, minutes) };
}
