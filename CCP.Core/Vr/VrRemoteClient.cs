// Moved to CCP.Core on the port line (lane zvr, 2026-12-11) from ConditioningControlPanel/Services/Vr: both heads
// share it. App.* locators became Core seams (Serilog Log, CoreSettings, CorePaths, CoreAccount, LockdownService.Current).
using System;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Serilog;

namespace ConditioningControlPanel.Services.Vr
{
    /// <summary>How a VR remote call ended, in the words the page needs to say something useful.</summary>
    public enum VrOutcome
    {
        Ok,
        SignedOut,    // no account here, or its token was refused: sign in again
        NotPrime,     // 403 not_prime, verdict tier
        Closed,       // 503: the Prime check could not be read, VR is briefly closed
        RateLimited,
        WrongCode,    // pairing: wrong, expired or used (one answer for the three, on purpose)
        NoVr,         // the track has no VR for that mode
        BadRequest,   // a bad field or a broken sign-in state: logged, never shown as a cause
        Network,      // no answer, a timeout or a server error: try again later
        Lockdown,     // refused on this PC before any call
    }

    public readonly record struct VrResult(VrOutcome Outcome, JObject? Body = null, int RetryAfterSeconds = 0)
    {
        public bool Ok => Outcome == VrOutcome.Ok;
    }

    /// <summary>
    /// The desktop half of the VR remote (C:/wt-vr-kit/ccp/API.md). Signs every call with the
    /// credential cclabs-web already accepts from this app (X-CCP-Auth-Token plus X-CCP-Unified-Id,
    /// checked against ccp-server), so there is no second sign-in. Never logs the token, the code or
    /// the body; counts and outcomes only.
    /// </summary>
    public sealed class VrRemoteClient
    {
        private static readonly HttpClient Http = Build();

        private static HttpClient Build()
        {
            var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            http.DefaultRequestHeaders.Add("X-Client-Version", CoreReleaseContent.AppVersion);
            http.DefaultRequestHeaders.UserAgent.ParseAdd($"ConditioningControlPanel/{CoreReleaseContent.AppVersion}");
            return http;
        }

        /// <summary>The account's credential, or null when nobody is signed in. Settable for tests.</summary>
        public Func<(string Token, string UnifiedId)?> Credential { get; set; } = DefaultCredential;

        private static (string, string)? DefaultCredential()
        {
            var token = CoreSettings.HasProvider ? CoreSettings.Current.AuthToken : null;
            var uid = CoreAccount.UnifiedUserId;
            if (string.IsNullOrEmpty(token) || string.IsNullOrEmpty(uid)) return null;
            return (token!, uid!);
        }

        public bool HasCredential
        {
            get { try { return Credential() != null; } catch { return false; } }
        }

        public Task<VrResult> SendIntentAsync(VrIntent intent, CancellationToken ct = default) =>
            intent.IsValid
                ? CallAsync(HttpMethod.Post, "/api/vr/intent", intent.ToJson(), ct)
                : Task.FromResult(new VrResult(VrOutcome.BadRequest));

        public Task<VrResult> StopAsync(string reason, CancellationToken ct = default) =>
            CallAsync(HttpMethod.Post, "/api/vr/stop", new JObject { ["reason"] = reason }, ct);

        public Task<VrResult> HeadsetAsync(CancellationToken ct = default) =>
            CallAsync(HttpMethod.Get, "/api/vr/headset", null, ct);

        public Task<VrResult> ClaimAsync(string code, CancellationToken ct = default) =>
            CallAsync(HttpMethod.Post, "/api/vr/claim", new JObject { ["code"] = code }, ct);

        /// <summary>Signs this account's headset out (BRIEF-SIMPLE): POST /api/vr/unpair with an empty body; 200
        /// <c>{ "ok": true }</c>, and the headset's next poll is refused, so its page asks for a new code.</summary>
        public Task<VrResult> UnpairAsync(CancellationToken ct = default) =>
            CallAsync(HttpMethod.Post, "/api/vr/unpair", new JObject(), ct);

        /// <summary>The home bridge's address for the headset (BRIEF-VRFIRST): POST /api/vr/bridge with
        /// <c>{ "bridge": { "url", "token" } }</c> while it runs and <c>{ "bridge": null }</c> when it stops. The
        /// credential is read before the first await, so a sign-out can still post its null.</summary>
        public Task<VrResult> PostBridgeAsync(VrBridgeLink? link, CancellationToken ct = default) =>
            CallAsync(HttpMethod.Post, "/api/vr/bridge", BridgeBody(link), ct);

        /// <summary>Pure: the body of POST /api/vr/bridge (the same field rules as the intent's "bridge").</summary>
        public static JObject BridgeBody(VrBridgeLink? link) => new()
        {
            ["bridge"] = link == null ? JValue.CreateNull() : new JObject { ["url"] = link.Url.AbsoluteUri, ["token"] = link.Token },
        };

        /// <summary>Tests only: answers a signed call instead of the network (method, path, body).</summary>
        internal Func<HttpMethod, string, JObject?, Task<VrResult>>? Transport { get; set; }

        private async Task<VrResult> CallAsync(HttpMethod method, string path, JObject? body, CancellationToken ct)
        {
            (string Token, string UnifiedId)? cred;
            try { cred = Credential(); } catch { cred = null; }
            if (cred == null) return new VrResult(VrOutcome.SignedOut);
            if (Transport is { } transport) return await transport(method, path, body).ConfigureAwait(false);

            try
            {
                using var req = new HttpRequestMessage(method, VrWire.BaseUrl + path);
                req.Headers.Add("X-CCP-Auth-Token", cred.Value.Token);
                req.Headers.Add("X-CCP-Unified-Id", cred.Value.UnifiedId);
                if (body != null)
                    req.Content = new StringContent(body.ToString(Formatting.None), Encoding.UTF8, "application/json");

                using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
                var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                var result = Classify((int)resp.StatusCode, text);
                if (!result.Ok)
                    Log.Information("[VR] {Path} answered {Status} ({Outcome})", path, (int)resp.StatusCode, result.Outcome);
                return result;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                Log.Information("[VR] {Path} failed: {Kind}", path, ex.GetType().Name);
                return new VrResult(VrOutcome.Network);
            }
        }

        /// <summary>The refusal table of API.md, as one pure function.</summary>
        public static VrResult Classify(int status, string? text)
        {
            JObject? o = null;
            try { if (!string.IsNullOrWhiteSpace(text)) o = JToken.Parse(text!) as JObject; }
            catch (JsonException) { o = null; }
            var error = o?["error"]?.ToString() ?? "";

            if (status >= 200 && status < 300) return new VrResult(VrOutcome.Ok, o);
            switch (status)
            {
                case 400:
                    if (error == "wrong_code") return new VrResult(VrOutcome.WrongCode, o);
                    if (error == "no_vr") return new VrResult(VrOutcome.NoVr, o);
                    return new VrResult(VrOutcome.BadRequest, o);
                case 401:
                    return new VrResult(VrOutcome.SignedOut, o);
                case 403:
                    return new VrResult(error == "not_prime" ? VrOutcome.NotPrime : VrOutcome.BadRequest, o);
                case 429:
                    var after = o?["retry_after"]?.Type == JTokenType.Integer ? o["retry_after"]!.Value<int>() : 30;
                    return new VrResult(VrOutcome.RateLimited, o, Math.Clamp(after, 1, 3600));
                case 503:
                    return new VrResult(VrOutcome.Closed, o);
                default:
                    return new VrResult(VrOutcome.Network, o);
            }
        }
    }
}
