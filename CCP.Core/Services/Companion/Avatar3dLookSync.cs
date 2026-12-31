using System;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Services.BackRoom;
using ConditioningControlPanel.Services.Companion.Rain;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ConditioningControlPanel.Services.Companion
{
    /// <summary>The server's copy of her look in a <c>/v2/equip</c> reply. <see cref="Present"/> is false while the account
    /// never stored one; <see cref="Look"/> is the stored text (<see cref="Avatar3dLookRecord.ToStored"/>), "" = her start look.</summary>
    internal readonly record struct Avatar3dEquipCopy(bool Present, string Look, DateTime? UpdatedUtc);

    /// <summary>
    /// HER LOOK FOLLOWS THE ACCOUNT (owner picks 2026-12-10, BRIEF-SHOP-CUSTOM "done means": keep wearing it after signing
    /// in on another PC): the look record (<c>AppSettings.Avatar3dLook</c>) rides <c>GET /v2/equip</c> and
    /// <c>PUT /v2/equip {unified_id, family:"avatar3d", value}</c>, the CCP-Server family behind <c>SHOP_AV3D</c>, which
    /// clamps it against the account's grants. The rules are <see cref="RainLookSync"/>'s, the one sync this app already
    /// trusts: a save writes locally first and marks a push owed; at sign-in the sync pulls, a push still owed goes up
    /// first, otherwise a server copy newer than the last agreement is adopted; every failure is soft (the switch off
    /// answers <c>unavailable</c>, which keeps the local look and the owed flag for the next run).
    /// </summary>
    internal sealed class Avatar3dLookSync
    {
        public const string Family = "avatar3d";
        public const string Route = "/v2/equip";
        public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(12);

        private static readonly HttpClient SharedHttp = new(new global::ConditioningControlPanel.Services.AccountTransport()) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };

        internal sealed class Hooks
        {
            public required Func<(string UnifiedId, string Token)?> Identity { get; init; }
            /// <summary>The stored look, the push-owed flag and the last agreement, or null (no settings).</summary>
            public required Func<(string Look, bool PushOwed, DateTime? AgreedUtc)?> Local { get; init; }
            /// <summary>Both sides agree on <c>look</c> at <c>updatedAt</c>: clear the owed flag, stamp.</summary>
            public required Action<string, DateTime?> Agreed { get; init; }
            /// <summary>Take the server copy (clamp, store, tell an open room).</summary>
            public required Action<string, DateTime?> Adopt { get; init; }
            public Action<string>? Log { get; init; }
            public string BaseUrl { get; init; } = BackRoomApi.BaseUrl;
        }

        private readonly HttpClient _http;
        private readonly Hooks _h;
        private bool _running, _again;

        public Avatar3dLookSync(HttpClient? http, Hooks hooks)
        {
            _http = http ?? SharedHttp;
            _h = hooks ?? throw new ArgumentNullException(nameof(hooks));
        }

        /// <summary>The canonical stored form of a look ("" for none or not a record).</summary>
        internal static string Canon(string? stored) => Avatar3dLookRecord.Read(stored) is { } r ? Avatar3dLookRecord.ToStored(r) ?? "" : "";

        /// <summary>The part of a look the server keeps: the canonical form without her resting <c>mood</c>, which
        /// CCP-Server's equip family does not store (avfix-1215 fault 5: every saved mood came back "clamped", was
        /// adopted, and the open dressing room was sent a fresh init that put her back in her last kept outfit).</summary>
        internal static string ServerShape(string? stored)
        {
            if (Avatar3dLookRecord.Read(stored) is not { } r) return "";
            r.Remove("mood");
            return Avatar3dLookRecord.ToStored(r) ?? "";
        }

        /// <summary>The server's copy with this PC's resting mood on it (the server never carries one).</summary>
        internal static string KeepMood(string serverLook, string? localLook)
        {
            if (Avatar3dLookRecord.Read(serverLook) is not { } r || r["mood"] != null) return serverLook;
            if (Avatar3dLookRecord.Read(localLook)?["mood"] is not { } mood) return serverLook;
            r["mood"] = mood.DeepClone();
            return Avatar3dLookRecord.ToStored(r) ?? serverLook;
        }

        /// <summary>Her copy from a reply body, or null when the body is not an ok equip reply.</summary>
        internal static Avatar3dEquipCopy? ReadEquip(string? body)
        {
            if (string.IsNullOrWhiteSpace(body)) return null;
            JObject o;
            try
            {
                using var reader = new JsonTextReader(new System.IO.StringReader(body)) { DateParseHandling = DateParseHandling.None };
                if (JToken.ReadFrom(reader) is not JObject parsed) return null;
                o = parsed;
            }
            catch (JsonException) { return null; }
            if (o.Value<bool?>("ok") != true || o["equip"] is not JObject equip) return null;
            // No key at all is "no news" (the server leaves it out while SHOP_AV3D is off); only a null is "none saved".
            if (equip.Property(Family) == null) return null;
            var at = RainLookSync.ReadTime(equip["updatedAt"]);
            return equip[Family] is JObject rec && Avatar3dLookRecord.ToStored(rec) is { } stored
                ? new Avatar3dEquipCopy(true, stored, at)
                : new Avatar3dEquipCopy(false, "", at);
        }

        /// <summary>What one sync does (<see cref="RainLookSync.Decide"/>'s rules over her record).</summary>
        internal static RainSyncStep Decide(string? localLook, bool pushOwed, DateTime? agreedUtc, Avatar3dEquipCopy server)
        {
            var local = Canon(localLook);
            if (pushOwed) return RainSyncStep.Push;
            if (!server.Present)
            {
                if (local.Length == 0) return RainSyncStep.None;
                return agreedUtc != null && server.UpdatedUtc != null && server.UpdatedUtc > agreedUtc
                    ? RainSyncStep.Adopt
                    : RainSyncStep.Push;
            }
            if (string.Equals(ServerShape(server.Look), ServerShape(local), StringComparison.Ordinal)) return RainSyncStep.None;
            if (agreedUtc == null || server.UpdatedUtc == null || server.UpdatedUtc > agreedUtc) return RainSyncStep.Adopt;
            return RainSyncStep.Push;
        }

        /// <summary>The PUT body. Her start look ("") goes up as null, which the server stores as "none".</summary>
        internal static JObject PutBody(string unifiedId, string? look) => new()
        {
            ["unified_id"] = unifiedId,
            ["family"] = Family,
            ["value"] = Avatar3dLookRecord.Read(look) is { } rec ? rec : JValue.CreateNull(),
        };

        /// <summary>One sync, never throws. A call while one runs makes that run go round once more.</summary>
        public async Task SyncAsync(CancellationToken ct = default)
        {
            if (_running) { _again = true; return; }
            _running = true;
            try
            {
                do
                {
                    _again = false;
                    await OnceAsync(ct);
                } while (_again && !ct.IsCancellationRequested);
            }
            catch (Exception ex) { _h.Log?.Invoke("sync failed: " + ex.Message); }
            finally { _running = false; }
        }

        private async Task OnceAsync(CancellationToken ct)
        {
            var id = SafeIdentity();
            var local = _h.Local();
            if (id == null || local == null) return;
            if (local.Value.PushOwed) { await PushAsync(id.Value, local.Value.Look, ct); return; }

            var body = await SendAsync(HttpMethod.Get, id.Value, null, ct);
            if (body == null || SafeIdentity()?.UnifiedId != id.Value.UnifiedId) return;
            if (ReadEquip(body) is not { } server) { _h.Log?.Invoke("pull: reply without an equip block"); return; }

            local = _h.Local();
            if (local == null) return;
            switch (Decide(local.Value.Look, local.Value.PushOwed, local.Value.AgreedUtc, server))
            {
                case RainSyncStep.Push:
                    await PushAsync(id.Value, local.Value.Look, ct);
                    break;
                case RainSyncStep.Adopt:
                    _h.Log?.Invoke("pull: adopting the server's newer look");
                    _h.Adopt(KeepMood(server.Look, local.Value.Look), server.UpdatedUtc);
                    break;
                default:
                    if (server.Present) _h.Agreed(local.Value.Look, server.UpdatedUtc);
                    break;
            }
        }

        private async Task PushAsync((string UnifiedId, string Token) id, string look, CancellationToken ct)
        {
            var body = await SendAsync(HttpMethod.Put, id, PutBody(id.UnifiedId, look), ct);
            if (body == null || SafeIdentity()?.UnifiedId != id.UnifiedId) return;   // owed stays: next run
            if (ReadEquip(body) is not { } server) { _h.Log?.Invoke("push: reply without an equip block"); return; }
            var now = _h.Local();
            if (now == null) return;
            // Changed again while the PUT was out: that change owes its own push.
            if (!string.Equals(Canon(now.Value.Look), Canon(look), StringComparison.Ordinal)) { _again = true; return; }
            if (string.Equals(ServerShape(server.Look), ServerShape(look), StringComparison.Ordinal)) _h.Agreed(look, server.UpdatedUtc);
            else
            {
                _h.Log?.Invoke("push: the server clamped the look; adopting its copy");
                _h.Adopt(KeepMood(server.Look, look), server.UpdatedUtc);
            }
        }

        /// <summary>The reply body on a 2xx ok reply, else null (route missing, refused, switch off, offline, timed out).</summary>
        private async Task<string?> SendAsync(HttpMethod method, (string UnifiedId, string Token) id, JObject? body, CancellationToken ct)
        {
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
            budget.CancelAfter(Timeout);
            try
            {
                using var req = method == HttpMethod.Get
                    ? new HttpRequestMessage(HttpMethod.Get, $"{_h.BaseUrl}{Route}?unified_id={Uri.EscapeDataString(id.UnifiedId)}")
                    : new HttpRequestMessage(method, _h.BaseUrl + Route)
                    {
                        Content = new StringContent(body!.ToString(Formatting.None), Encoding.UTF8, "application/json"),
                    };
                req.Headers.Add("X-Auth-Token", id.Token);
                using var res = await _http.SendAsync(req, budget.Token);
                var text = await res.Content.ReadAsStringAsync(budget.Token);
                if (res.IsSuccessStatusCode) return text;
                _h.Log?.Invoke($"{method} {Route}: HTTP {(int)res.StatusCode}, keeping the local look");
                return null;
            }
            catch (Exception ex) when (ex is OperationCanceledException or HttpRequestException)
            {
                _h.Log?.Invoke($"{method} {Route}: {ex.GetType().Name}, keeping the local look");
                return null;
            }
        }

        private (string UnifiedId, string Token)? SafeIdentity()
        {
            try { return _h.Identity(); } catch { return null; }
        }
    }
}
