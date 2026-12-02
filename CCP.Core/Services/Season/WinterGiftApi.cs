using System;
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
public sealed record WinterGiftStatus(bool On, bool Open, bool Claimed, int Amount, string? Day, string? LastDay, long NextInMs)
{
    public static readonly WinterGiftStatus Off = new(false, false, false, 0, null, null, 0);

    /// <summary>Today is the last gift day (the 24th).</summary>
    public bool IsLastDay => Day != null && Day == LastDay;
}

/// <summary>What one claim came to. <see cref="Sp"/> is the server balance after the booking.</summary>
public sealed record WinterGiftClaimOutcome(int? Sp, int Credited, string? Reason)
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
        if (reply["ok"]?.Type != JTokenType.Boolean) return null;
        if (reply.Value<bool?>("ok") != true)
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
            NextInMs: Math.Max(reply.Value<long?>("nextInMs") ?? 0, 0)); }
        catch (Exception ex) when (ex is OverflowException or FormatException or InvalidCastException) { return null; }
    }

    /// <summary>A claim reply: the receipt's balance and credit, or the server's reason.</summary>
    public static WinterGiftClaimOutcome ParseClaim(JObject? reply)
    {
        if (reply == null) return WinterGiftClaimOutcome.Refused("unreachable");
        if (reply["ok"]?.Type == JTokenType.Boolean && reply.Value<bool>("ok") && reply["receipt"] is JObject r)
        {
            if (r["sp"]?.Type != JTokenType.Integer || r["credited"]?.Type != JTokenType.Integer)
                return WinterGiftClaimOutcome.Refused("bad");
            try
            {
                var sp = r.Value<int>("sp");
                var credited = r.Value<int>("credited");
                return sp >= 0 && credited >= 0 ? new(sp, credited, null) : WinterGiftClaimOutcome.Refused("bad");
            }
            catch (Exception ex) when (ex is OverflowException or FormatException or InvalidCastException)
            { return WinterGiftClaimOutcome.Refused("bad"); }
        }
        var reason = reply["reason"]?.Type == JTokenType.String ? reply.Value<string>("reason") : null;
        return WinterGiftClaimOutcome.Refused(string.IsNullOrEmpty(reason) ? "bad" : reason!);
    }

    private static bool Valid(JObject obj, string name, JTokenType type) =>
        obj[name] == null || obj[name]!.Type == JTokenType.Null || obj[name]!.Type == type;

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
