using System;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Services.BackRoom;
using ConditioningControlPanel.Services.Friends;
using ConditioningControlPanel.Services.Prizes;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
namespace ConditioningControlPanel.Services.Sparkles.Claims;
public sealed record SparklesClaimOutcome(SparklesReceipt? Receipt, string? Reason, bool Adopted = false)
{
    public bool Ok => Receipt != null;
    public static SparklesClaimOutcome Refused(string reason) => new(null, reason);
}
public sealed class SparklesClaimService
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(8);
    public const int MaxAttempts = 24;
    private readonly Func<long> _nowMs;
    private static readonly long RetryWindowMs = (long)TimeSpan.FromMinutes(9.5).TotalMilliseconds;
    public static readonly TimeSpan MinRetryWait = TimeSpan.FromMilliseconds(500);
    public static readonly TimeSpan MaxRetryWait = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan DefaultRetryWait = TimeSpan.FromMilliseconds(1500);
    private static readonly HttpClient SharedHttp = new(new global::ConditioningControlPanel.Services.AccountTransport()) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
    private readonly HttpClient _http;
    private readonly Func<(string UnifiedId, string Token)?> _identity;
    private readonly string _baseUrl;
    private readonly Action<string, int>? _adoptSp;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    public SparklesClaimService(HttpClient? http = null, Func<(string UnifiedId, string Token)?>? identity = null,
        string? baseUrl = null, Action<string, int>? adoptSp = null, Func<TimeSpan, CancellationToken, Task>? delay = null, Func<long>? nowMs = null)
    {
        _nowMs = nowMs ?? (() => ServerClock.UtcNow.ToUnixTimeMilliseconds());
        _http = http ?? SharedHttp;
        _identity = identity ?? BackRoomApi.AppIdentity;
        _baseUrl = baseUrl ?? BackRoomApi.BaseUrl;
        _adoptSp = adoptSp;
        _delay = delay ?? ((t, c) => Task.Delay(t, c));
    }
    public static bool ShouldAdopt(SparklesReceipt? r) =>
        r != null && !r.Shadow && r.Credited > 0 && r.Sp is int sp && sp >= 0;
    public static bool DecideWallet(bool sameAccount, SparklesReceipt? r, int localSp, out int next)
    {
        next = localSp;
        if (!ShouldAdopt(r)) return false;
        return V2WalletAdoption.Decide(sameAccount, fromBuy: false, r!.Sp!.Value, localSp, out next);
    }
    public static TimeSpan RetryWait(JObject? reply)
    {
        var ms = reply?["retryAfterMs"] is JValue { Type: JTokenType.Integer or JTokenType.Float } v ? v.Value<double>() : -1;
        // #3853: an untrusted retryAfterMs (NaN, infinity, past TimeSpan range) never throws.
        var wait = double.IsFinite(ms) && ms > 0 ? TimeSpan.FromMilliseconds(Math.Min(ms, MaxRetryWait.TotalMilliseconds)) : DefaultRetryWait;
        return wait < MinRetryWait ? MinRetryWait : wait > MaxRetryWait ? MaxRetryWait : wait;
    }
    public async Task<SparklesClaimOutcome> ClaimAsync(SparklesClaim claim, CancellationToken ct = default)
    {
        if (claim == null || !claim.IsWellFormed) return SparklesClaimOutcome.Refused("invalid");
        (string UnifiedId, string Token)? id;
        try { id = _identity(); } catch { id = null; }
        if (id == null) return SparklesClaimOutcome.Refused("signin");
        var sentFor = id.Value.UnifiedId;
        var body = claim.ToJson(sentFor).ToString(Formatting.None);
        var last = "unreachable";
        var deadline = Math.Min(claim.EndedAt, _nowMs()) + RetryWindowMs;
        for (var attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            if (ct.IsCancellationRequested || _nowMs() >= deadline) break;
            if (attempt > 1)
            {
                try { if (_identity() != id) break; }
                catch { break; }
            }
            var (status, reply) = await SendAsync(body, id.Value.Token, ct).ConfigureAwait(false);
            if (status == 401) return SparklesClaimOutcome.Refused("signin");
            if (reply != null && reply["ok"]?.Type == JTokenType.Boolean && (bool)reply["ok"]! && SparklesReceipt.Parse(reply) is { } receipt)
            {
                var adopted = false;
                if (_adoptSp != null && ShouldAdopt(receipt))
                {
                    try { _adoptSp(sentFor, receipt.Sp!.Value); adopted = true; }
                    catch (Exception ex) { Serilog.Log.Debug("Sparkles: adopt sp failed: {E}", ex.Message); }
                }
                return new SparklesClaimOutcome(receipt, null, adopted);
            }
            TimeSpan wait;
            if (status == 429 || status >= 500)
            {
                last = "unreachable";
                wait = RetryWait(reply);
            }
            else if (reply != null && reply["pending"]?.Type == JTokenType.Boolean && (bool)reply["pending"]!)
            {
                last = "pending";
                wait = RetryWait(reply);
            }
            else if (reply != null)
            {
                var reason = reply.Value<string?>("reason");
                if (reason is not ("busy" or "too_fast" or "too fast" or "rate_limited")) return SparklesClaimOutcome.Refused(string.IsNullOrEmpty(reason) ? "bad" : reason!);
                last = "busy";
                wait = DefaultRetryWait;
            }
            else
            {
                last = "unreachable";
                wait = DefaultRetryWait;
            }
            var minimum = TimeSpan.FromSeconds(Math.Min(30, 1.5 * Math.Pow(2, attempt - 1)));
            if (wait < minimum) wait = minimum;
            if (attempt == MaxAttempts || _nowMs() + wait.TotalMilliseconds >= deadline) break;
            try { await _delay(wait, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
        return SparklesClaimOutcome.Refused(last);
    }
    private async Task<(int Status, JObject? Reply)> SendAsync(string body, string token, CancellationToken ct)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(Timeout);
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, $"{_baseUrl}/v2/sparkles/claim")
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
            req.Headers.Add("X-Auth-Token", token);
            using var res = await _http.SendAsync(req, budget.Token).ConfigureAwait(false);
            var text = await res.Content.ReadAsStringAsync(budget.Token).ConfigureAwait(false);
            var status = (int)res.StatusCode;
            return (status, FriendsApi.Read(status, text));
        }
        catch (OperationCanceledException) { return (0, null); }
        catch (Exception ex)
        {
            Serilog.Log.Debug("Sparkles claim failed: {E}", ex.Message);
            return (0, null);
        }
    }
}
