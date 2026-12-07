using System;
using System.Globalization;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Services.BackRoom;
using ConditioningControlPanel.Services.Friends;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ConditioningControlPanel.Services.Season;

/// <summary>Today's gift as the server sees it. <see cref="On"/> false = the proxy flag is off (or
/// the account is unknown there): the present stays hidden.</summary>
public sealed record WinterGiftStatus(bool On, bool Open, bool Claimed, int Amount, string? Day, string? LastDay, long NextInMs, YearOnePresent? YearOne = null)
{
    public static readonly WinterGiftStatus Off = new(false, false, false, 0, null, null, 0);

    /// <summary>Today is the last gift day (the 24th).</summary>
    public bool IsLastDay => Day != null && Day == LastDay;
}

/// <summary>What the anniversary gift held (owner 2026-12-02), for the card's Year One face: the Sparkles booked
/// in all, the day a gifted Prime pass runs to (null: none, the account already pays for Prime), whether the account owns
/// the Year One set, and the last day a free account can still earn it by subscribing.</summary>
public sealed record YearOnePresent(int Sparkles, DateTime? PrimeUntil, bool Set, DateTime SetBy);

/// <summary>What one claim came to. <see cref="Sp"/> is the server balance after the booking.</summary>
public sealed record WinterGiftClaimOutcome(int? Sp, int Credited, string? Reason, YearOnePresent? YearOne = null)
{
    public bool Ok => Reason == null;
    public static WinterGiftClaimOutcome Refused(string reason) => new(null, 0, reason);
}

/// <summary>
/// EMI'S GIFT A DAY, client wire (CCP-Server <c>winter-gift.js</c>, flag <c>WINTER_GIFT</c>):
/// <c>POST /v2/winter/gift/status</c> and <c>POST /v2/winter/gift/claim</c> through the desktop door
/// (unified_id in the body + X-Auth-Token, the Sparkles claim's way). The SERVER books the gift and
/// answers a receipt; the client never makes a credit. Never throws.
/// </summary>
public sealed class WinterGiftApi
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(8);
    private static readonly HttpClient SharedHttp = new() { Timeout = System.Threading.Timeout.InfiniteTimeSpan };

    private readonly HttpClient _http;
    private readonly Func<(string UnifiedId, string Token)?> _identity;
    private readonly string _baseUrl;

    public WinterGiftApi(HttpClient? http = null, Func<(string UnifiedId, string Token)?>? identity = null, string? baseUrl = null)
    {
        _http = http ?? SharedHttp;
        _identity = identity ?? BackRoomApi.AppIdentity;
        _baseUrl = baseUrl ?? BackRoomApi.BaseUrl;
    }

    // ------------------------------------------------------------------ pure reading

    /// <summary>A status reply. Null = no answer worth reading (keep what we had).</summary>
    public static WinterGiftStatus? ParseStatus(JObject? reply)
    {
        if (reply == null) return null;
        if (!IsOk(reply))
        {
            var reason = reply["reason"]?.Type == JTokenType.String ? reply.Value<string>("reason") : null;
            return reason is "disabled" or "signin" ? WinterGiftStatus.Off : null;
        }
        if (!Valid(reply, "on", JTokenType.Boolean) || !Valid(reply, "open", JTokenType.Boolean)
            || !Valid(reply, "claimed", JTokenType.Boolean) || !Valid(reply, "amount", JTokenType.Integer)
            || !Valid(reply, "day", JTokenType.String) || !Valid(reply, "to", JTokenType.String)
            || !Valid(reply, "nextInMs", JTokenType.Integer)) return null;
        try { return new WinterGiftStatus(
            On: reply.Value<bool?>("on") ?? true,
            Open: reply.Value<bool?>("open") ?? false,
            Claimed: reply.Value<bool?>("claimed") ?? false,
            Amount: Math.Max(reply.Value<int?>("amount") ?? 0, 0),
            Day: reply.Value<string?>("day"),
            LastDay: reply.Value<string?>("to"),
            NextInMs: Math.Max(reply.Value<long?>("nextInMs") ?? 0, 0),
            YearOne: ParseYearOne(reply["year_one"])); }
        catch (Exception ex) when (ex is OverflowException or FormatException or InvalidCastException) { return null; }
    }

    /// <summary>A claim reply: the receipt's balance and credit, or the server's reason.</summary>
    public static WinterGiftClaimOutcome ParseClaim(JObject? reply)
    {
        if (reply == null) return WinterGiftClaimOutcome.Refused("unreachable");
        if (IsOk(reply) && reply["receipt"] is JObject r)
        {
            // WPF: a missing sp books nothing to the wallet, a missing or negative credit reads as 0.
            if (!Valid(r, "sp", JTokenType.Integer) || !Valid(r, "credited", JTokenType.Integer))
                return WinterGiftClaimOutcome.Refused("bad");
            try { return new(r.Value<int?>("sp"), Math.Max(r.Value<int?>("credited") ?? 0, 0), null, ParseYearOne(reply["year_one"])); }
            catch (Exception ex) when (ex is OverflowException or FormatException or InvalidCastException)
            { return WinterGiftClaimOutcome.Refused("bad"); }
        }
        var reason = reply["reason"]?.Type == JTokenType.String ? reply.Value<string>("reason") : null;
        return WinterGiftClaimOutcome.Refused(string.IsNullOrEmpty(reason) ? "bad" : reason!);
    }

    private static bool IsOk(JObject reply) => reply["ok"] is JValue { Type: JTokenType.Boolean } ok && (bool)ok;

    private static bool Valid(JObject obj, string name, JTokenType type) =>
        obj[name] == null || obj[name]!.Type == JTokenType.Null || obj[name]!.Type == type;

    /// <summary>The anniversary gift on a reply (<c>year_one: { sparkles, prime_until, set, set_by, card }</c>, CCP-Server
    /// year-one.js <c>view</c>), read only while its card is still OWED: a card the account has seen is never shown
    /// again. Null on every ordinary day and against a server that does not send one.</summary>
    public static YearOnePresent? ParseYearOne(JToken? t)
    {
        if (t is not JObject o || o["card"]?.ToString() != "owed") return null;
        if (ReadUtc(o["set_by"]) is not DateTime setBy) return null;
        int sparkles = o["sparkles"] is JValue { Type: JTokenType.Integer or JTokenType.Float } n ? (int)Math.Clamp((double)n, 0, 1_000_000) : 0;
        bool set = o["set"] is JValue { Type: JTokenType.Boolean } b && (bool)b;
        return new YearOnePresent(sparkles, ReadUtc(o["prime_until"]), set, setBy);
    }

    /// <summary>An ISO time off the wire as UTC (the JSON reader may already have made a date of it).</summary>
    private static DateTime? ReadUtc(JToken? t)
    {
        if (t is not JValue v || v.Value == null) return null;
        if (v.Value is DateTime d) return d.Kind == DateTimeKind.Local ? d.ToUniversalTime() : DateTime.SpecifyKind(d, DateTimeKind.Utc);
        if (v.Value is DateTimeOffset dto) return dto.UtcDateTime;
        return v.Value is string s && DateTime.TryParse(s, CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var parsed) ? parsed : null;
    }

    // ------------------------------------------------------------------ the wire

    /// <summary>Null = no answer (offline, 5xx); <see cref="WinterGiftStatus.Off"/> = signed out or flag off.</summary>
    public async Task<WinterGiftStatus?> StatusAsync(CancellationToken ct = default)
    {
        (string UnifiedId, string Token)? id;
        try { id = _identity(); } catch { id = null; }
        if (id == null) return WinterGiftStatus.Off;
        var (status, reply) = await SendAsync("/v2/winter/gift/status", id.Value, ct).ConfigureAwait(false);
        if (status == 401) return WinterGiftStatus.Off;
        return ParseStatus(reply);
    }

    /// <summary>Books today's gift. One retry on a busy lock or no answer: the server replays the
    /// same receipt for the same day, so a second send can never pay twice.</summary>
    public async Task<(WinterGiftClaimOutcome Outcome, string? Account)> ClaimAsync(CancellationToken ct = default)
    {
        (string UnifiedId, string Token)? id;
        try { id = _identity(); } catch { id = null; }
        if (id == null) return (WinterGiftClaimOutcome.Refused("signin"), null);
        var outcome = WinterGiftClaimOutcome.Refused("unreachable");
        for (var attempt = 0; attempt < 2; attempt++)
        {
            if (attempt > 0)
            {
                try { await Task.Delay(1200, ct).ConfigureAwait(false); } catch (OperationCanceledException) { break; }
            }
            var (status, reply) = await SendAsync("/v2/winter/gift/claim", id.Value, ct).ConfigureAwait(false);
            if (status == 401) return (WinterGiftClaimOutcome.Refused("signin"), id.Value.UnifiedId);
            outcome = ParseClaim(reply);
            if (outcome.Reason is not ("busy" or "unreachable")) break;
        }
        return (outcome, id.Value.UnifiedId);
    }

    /// <summary>Tells the server the Year One card was shown (<c>POST /v2/winter/gift/seen</c>), so no other device
    /// offers it again. True when it landed; a miss is sent again with the next status that still says owed.</summary>
    public async Task<bool> SeenAsync(CancellationToken ct = default)
    {
        (string UnifiedId, string Token)? id;
        try { id = _identity(); } catch { id = null; }
        if (id == null) return false;
        var (_, reply) = await SendAsync("/v2/winter/gift/seen", id.Value, ct).ConfigureAwait(false);
        return reply?.Value<bool?>("ok") == true;
    }

    private async Task<(int Status, JObject? Reply)> SendAsync(string path, (string UnifiedId, string Token) id, CancellationToken ct)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(Timeout);
        try
        {
            var body = new JObject { ["unified_id"] = id.UnifiedId }.ToString(Formatting.None);
            using var req = new HttpRequestMessage(HttpMethod.Post, $"{_baseUrl}{path}")
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
            req.Headers.Add("X-Auth-Token", id.Token);
            using var res = await _http.SendAsync(req, budget.Token).ConfigureAwait(false);
            var text = await res.Content.ReadAsStringAsync(budget.Token).ConfigureAwait(false);
            var status = (int)res.StatusCode;
            return (status, FriendsApi.Read(status, text));
        }
        catch (OperationCanceledException) { return (0, null); }
        catch (Exception ex)
        {
            Serilog.Log.Debug("Winter gift {Path} failed: {E}", path, ex.Message);
            return (0, null);
        }
    }
}
