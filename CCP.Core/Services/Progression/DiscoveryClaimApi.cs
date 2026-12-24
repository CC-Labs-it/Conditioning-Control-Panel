using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Services.BackRoom;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ConditioningControlPanel.Services;

/// <summary>What the server answered to a claim. <see cref="Claimed"/> is every step this account was ever paid for.</summary>
public sealed record DiscoveryClaimReply(IReadOnlyList<int> Claimed, IReadOnlyDictionary<int, int> Credits, int? Sparkles, string? Reason)
{
    public bool Ok => Reason == null;
    public static DiscoveryClaimReply Refused(string reason) => new([], new Dictionary<int, int>(), null, reason);
}

/// <summary>
/// <c>POST /v2/user/discoveries/claim</c>: the server pays each finished tutorial step once per account and decides
/// the amounts (handoff-1223/752/DISCOVERY-SPARKLES-CONTRACT.md). An empty list only reads the state. Never throws.
/// </summary>
public sealed class DiscoveryClaimApi
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(8);
    private static readonly HttpClient SharedHttp = new(new AccountTransport()) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
    private readonly HttpClient _http;
    private readonly Func<(string UnifiedId, string Token)?> _identity;
    private readonly string _baseUrl;
    private readonly TimeSpan _retry;

    public DiscoveryClaimApi(HttpClient? http = null, Func<(string UnifiedId, string Token)?>? identity = null, string? baseUrl = null, TimeSpan? retry = null)
    {
        _http = http ?? SharedHttp;
        _identity = identity ?? BackRoomApi.AppIdentity;
        _baseUrl = baseUrl ?? BackRoomApi.BaseUrl;
        _retry = retry ?? TimeSpan.FromMilliseconds(1200);
    }

    public string? Account { get { try { return _identity()?.UnifiedId; } catch { return null; } } }

    public static DiscoveryClaimReply Parse(JObject? reply)
    {
        if (reply == null) return DiscoveryClaimReply.Refused("unreachable");
        if (reply["ok"] is not JValue { Type: JTokenType.Boolean } ok || !(bool)ok)
            return DiscoveryClaimReply.Refused(reply["reason"] is JValue { Type: JTokenType.String } r ? (string)r! : "bad");
        if (reply["claimed"] is not JArray claimed || Whole(reply["sparkles"]) is not int sparkles || sparkles < 0)
            return DiscoveryClaimReply.Refused("bad");
        var credits = new Dictionary<int, int>();
        foreach (var row in (reply["credits"] as JArray ?? []).OfType<JObject>())
            if (Whole(row["slot"]) is int slot and >= 0 and < 30 && Whole(row["credited"]) is int amount and > 0) credits[slot] = amount;
        return new([.. claimed.Select(Whole).OfType<int>().Where(x => x is >= 0 and < 30).Distinct()], credits, sparkles, null);
    }

    private static int? Whole(JToken? t) => t is JValue { Type: JTokenType.Integer } v && v.Value is long n && n is >= int.MinValue and <= int.MaxValue ? (int)n : null;

    /// <summary>Signed out: does the server pay at all? The route says "disabled" before it looks at who asks, so
    /// nothing about the player is sent. Null when there was no clear answer, and offline mode never asks.</summary>
    public async Task<bool?> OpenAsync(CancellationToken ct = default)
    {
        if (CoreSettings.Current.OfflineMode) return null;
        var reply = await SendAsync(null, [], ct).ConfigureAwait(false);
        return reply.Reason switch { "signin" => true, "disabled" => false, _ => null };
    }

    /// <summary>One retry on a busy lock or a lost reply: the same steps can never be paid twice.</summary>
    public async Task<DiscoveryClaimReply> ClaimAsync(string account, IReadOnlyCollection<int> slots, CancellationToken ct = default)
    {
        var answer = DiscoveryClaimReply.Refused("unreachable");
        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (attempt > 0) await Task.Delay(_retry, CancellationToken.None).ConfigureAwait(false);
            (string UnifiedId, string Token)? id;
            try { id = _identity(); } catch { id = null; }
            if (id is not { } who || who.UnifiedId != account) return DiscoveryClaimReply.Refused("signin");
            answer = await SendAsync(who, slots, ct).ConfigureAwait(false);
            if (answer.Reason is not ("busy" or "unreachable")) return answer;
        }
        return answer;
    }

    private async Task<DiscoveryClaimReply> SendAsync((string UnifiedId, string Token)? id, IReadOnlyCollection<int> slots, CancellationToken ct)
    {
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(Timeout);
            using var request = new HttpRequestMessage(HttpMethod.Post, _baseUrl + "/v2/user/discoveries/claim");
            if (id is { } who) request.Headers.TryAddWithoutValidation("X-Auth-Token", who.Token);
            request.Content = new StringContent(id is { } me ? JsonConvert.SerializeObject(new { unified_id = me.UnifiedId, slots }) : "{\"slots\":[]}", Encoding.UTF8, "application/json");
            using var response = await _http.SendAsync(request, limit.Token).ConfigureAwait(false);
            int status = (int)response.StatusCode;
            // An older server does not know the route: the same as switched off.
            if (status is 404 or 405) return DiscoveryClaimReply.Refused("disabled");
            if (status is 401 or 403) return DiscoveryClaimReply.Refused("token");
            if (status == 409) return DiscoveryClaimReply.Refused("merged");
            if (status >= 500) return DiscoveryClaimReply.Refused("unreachable");
            return Parse(JObject.Parse(await response.Content.ReadAsStringAsync(limit.Token).ConfigureAwait(false)));
        }
        catch (JsonException) { return DiscoveryClaimReply.Refused("bad"); }
        catch (Exception ex)
        {
            Serilog.Log.Debug("Discovery claim: {E}", ex.Message);
            return DiscoveryClaimReply.Refused("unreachable");
        }
    }
}
