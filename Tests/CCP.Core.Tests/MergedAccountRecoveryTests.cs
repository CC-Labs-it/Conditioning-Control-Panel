using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using ConditioningControlPanel.Services.Packs;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>
/// Split-accounts contract D, the pure halves: the wire shape of a merged-account refusal
/// (409 {"error":"merged","canonical_unified_id":"u_..."}) and the loop guard that decides
/// whether the desktop swaps to the canonical. The swap itself is <see cref="MergedSwapRunTests"/>.
/// </summary>
public class MergedAccountRecoveryTests
{
    private const string Canonical = "u_mfk3q9x1a2b3c4d5e6f7";
    private const string Tombstone = "u_mfk1abcd112233445566";

    // ---------------------------------------------------------------- parsing

    [Fact]
    public void ParsesAMergedRefusal()
    {
        var body = "{\"error\":\"merged\",\"canonical_unified_id\":\"" + Canonical + "\"}";

        Assert.True(MergedAccountResponse.TryParse(409, body, out var id));
        Assert.Equal(Canonical, id);
    }

    [Theory]
    [InlineData(200)]
    [InlineData(401)]
    [InlineData(404)]
    [InlineData(500)]
    public void OnlyA409Counts(int status)
    {
        var body = "{\"error\":\"merged\",\"canonical_unified_id\":\"" + Canonical + "\"}";

        Assert.False(MergedAccountResponse.TryParse(status, body, out var id));
        Assert.Null(id);
    }

    [Theory]
    [InlineData("{\"error\":\"merge_required\",\"canonical_unified_id\":\"u_mfk3q9x1a2b3c4d5e6f7\"}")]  // a different 409
    [InlineData("{\"error\":\"supabase_id_mismatch\"}")]
    [InlineData("{\"error\":\"merged\"}")]                                                            // no canonical
    [InlineData("{\"error\":\"merged\",\"canonical_unified_id\":null}")]
    [InlineData("{\"error\":\"merged\",\"canonical_unified_id\":42}")]
    [InlineData("{\"error\":[\"merged\"],\"canonical_unified_id\":\"u_mfk3q9x1a2b3c4d5e6f7\"}")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("<html>gateway</html>")]
    [InlineData("{not json")]
    public void OtherConflictsAndBadBodiesAreNotMerged(string body)
    {
        Assert.False(MergedAccountResponse.TryParse(409, body, out var id));
        Assert.Null(id);
    }

    [Fact]
    public void NullBodyIsNotMerged()
    {
        Assert.False(MergedAccountResponse.TryParse(409, null, out _));
    }

    [Theory]
    [InlineData("u_mfk3q9x1a2b3c4d5e6f7", true)]
    [InlineData("u_abc123", true)]
    [InlineData("u_", false)]
    [InlineData("u_abc", false)]                     // too short to be a minted id
    [InlineData("mfk3q9x1a2b3c4d5e6f7", false)]      // no prefix
    [InlineData("U_MFK3Q9X1A2B3C4D5E6F7", false)]    // the server mints lower-case only
    [InlineData("u_mfk3q9x1-a2b3c4d5e6f7", false)]   // punctuation
    [InlineData("u_mfk3q9x1 a2b3", false)]
    [InlineData("u_mfk3q9x1\"},{\"x\":\"", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void UnifiedIdShapeIsConservative(string? id, bool valid)
    {
        Assert.Equal(valid, MergedAccountResponse.IsValidUnifiedId(id));
    }

    [Fact]
    public void AnOversizedCanonicalIsRefused()
    {
        var huge = "u_" + new string('a', 65);
        var body = "{\"error\":\"merged\",\"canonical_unified_id\":\"" + huge + "\"}";

        Assert.False(MergedAccountResponse.TryParse(409, body, out _));
    }

    // ---------------------------------------------------------------- decision + loop guard

    [Fact]
    public void SwapsOnAFreshCanonical()
    {
        var policy = new MergedSwapPolicy();

        Assert.Equal(MergedSwapDecision.Swap, policy.Decide(Tombstone, Canonical));
    }

    [Fact]
    public void NeverSwapsToTheIdAlreadyHeld()
    {
        var policy = new MergedSwapPolicy();

        Assert.Equal(MergedSwapDecision.IgnoreSameId, policy.Decide(Canonical, Canonical));
        Assert.Equal(0, policy.SwapCount);
    }

    [Fact]
    public void SwapsWhenNothingIsHeldYet()
    {
        var policy = new MergedSwapPolicy();

        Assert.Equal(MergedSwapDecision.Swap, policy.Decide(null, Canonical));
        Assert.Equal(MergedSwapDecision.Swap, policy.Decide("", Canonical));
    }

    [Fact]
    public void RefusesAMalformedCanonical()
    {
        var policy = new MergedSwapPolicy();

        Assert.Equal(MergedSwapDecision.IgnoreInvalidId, policy.Decide(Tombstone, null));
        Assert.Equal(MergedSwapDecision.IgnoreInvalidId, policy.Decide(Tombstone, "nope"));
    }

    [Fact]
    public void OneSwapPerCanonicalPerSession()
    {
        var policy = new MergedSwapPolicy();

        Assert.Equal(MergedSwapDecision.Swap, policy.Decide(Tombstone, Canonical));
        Assert.True(policy.MarkSwapped(Canonical));

        // A late 409 from a timer that still carried the old id: ignored, not re-run.
        Assert.Equal(MergedSwapDecision.IgnoreAlreadySwapped, policy.Decide(Tombstone, Canonical));
        // And once the swap has landed the fast path answers same-id.
        Assert.Equal(MergedSwapDecision.IgnoreSameId, policy.Decide(Canonical, Canonical));
        Assert.Equal(1, policy.SwapCount);
    }

    [Fact]
    public void AChainedMergeIsFollowedOnceMore()
    {
        var policy = new MergedSwapPolicy();
        const string later = "u_mfk9zzzz998877665544";

        Assert.True(policy.MarkSwapped(Canonical));
        Assert.Equal(MergedSwapDecision.Swap, policy.Decide(Canonical, later));
        Assert.True(policy.MarkSwapped(later));
        Assert.Equal(MergedSwapDecision.IgnoreAlreadySwapped, policy.Decide(Canonical, later));
        Assert.Equal(2, policy.SwapCount);
    }

    [Fact]
    public void TheClaimIsSingleFlight()
    {
        var policy = new MergedSwapPolicy();

        Assert.True(policy.MarkSwapped(Canonical));
        Assert.False(policy.MarkSwapped(Canonical));
    }

    [Fact]
    public async Task ConcurrentClaimsYieldExactlyOneWinner()
    {
        var policy = new MergedSwapPolicy();
        using var start = new ManualResetEventSlim(false);

        var claims = Enumerable.Range(0, 32).Select(_ => Task.Run(() =>
        {
            start.Wait();
            return policy.MarkSwapped(Canonical);
        })).ToArray();

        start.Set();
        var results = await Task.WhenAll(claims);

        Assert.Equal(1, results.Count(won => won));
        Assert.Equal(1, policy.SwapCount);
    }

    [Fact]
    public void LiveHandlerIgnoresAResponseThatIsNotMerged()
    {
        // The static entry point must be a no-op for anything but a merged 409, so wiring it
        // into every door is free on the common path.
        Assert.False(MergedAccountRecovery.TryHandle(200, "{\"ok\":true}"));
        Assert.False(MergedAccountRecovery.TryHandle(409, "{\"error\":\"merge_required\"}"));
        Assert.False(MergedAccountRecovery.TryHandle(401, "{\"error\":\"merged\",\"canonical_unified_id\":\"" + Canonical + "\"}"));
    }
}

/// <summary>
/// The swap the live handler runs on a merged 409, through the head seams (WPF seeds them in
/// MergedAccountRecoveryHead): identity in, tombstone token out, once per canonical. The auth token
/// lives in CoreSecrets (process-wide), so this runs in that collection with an in-memory store.
/// </summary>
[Collection(CoreSecretsStatics.Name)]
public sealed class MergedSwapRunTests : IDisposable
{
    private readonly Func<string, string?>? _oldGet = CoreSecrets.RetrieveProvider;
    private readonly Action<string, string?>? _oldSet = CoreSecrets.StoreProvider;
    private readonly Dictionary<string, string?> _secrets = new();
    private readonly string? _accountId = CoreAccount.UnifiedUserId;
    private readonly AppSettings _settings = new();

    public MergedSwapRunTests()
    {
        CoreSecrets.RetrieveProvider = name => _secrets.TryGetValue(name, out var v) ? v : null;
        CoreSecrets.StoreProvider = (name, value) => _secrets[name] = value;
        CoreAccount.UnifiedUserId = _settings.UnifiedId = "u_tombstone1";
        _settings.AuthToken = "tok";
        ClearSeams();
        MergedAccountRecovery.SettingsForTest = () => _settings;
    }

    public void Dispose()
    {
        ClearSeams();
        CoreAccount.UnifiedUserId = _accountId;
        CoreSecrets.RetrieveProvider = _oldGet;
        CoreSecrets.StoreProvider = _oldSet;
    }

    private static void ClearSeams()
    {
        MergedAccountRecovery.ResetForTest();
        MergedAccountRecovery.StopSync = null;
        MergedAccountRecovery.StampQuests = null;
        MergedAccountRecovery.Reauthenticate = null;
        MergedAccountRecovery.ReloadProfile = null;
        MergedAccountRecovery.Finished = null;
    }

    private sealed class MergedWire : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.Conflict)
            { Content = new StringContent("{\"error\":\"merged\",\"canonical_unified_id\":\"u_canon123\"}") });
    }

    [Fact]
    public async Task PackDownloadMergedReplyReachesRecovery()
    {
        bool stopped = false;
        string? stamped = null, notice = null;
        MergedAccountRecovery.StopSync = () => stopped = true;
        MergedAccountRecovery.StampQuests = id => stamped = id;
        var store = new ContentPackStore(() => System.IO.Path.GetTempPath(), () => _settings, () => { });
        var service = new ContentPackService(store, new HttpClient(new MergedWire()), () => "http://127.0.0.1:9",
            () => _settings, () => { }, () => null, () => ("u_tombstone1", "tok"));
        service.AuthenticationRequired += (_, message) => notice = message;
        Assert.Null(await service.GetExternalPackDownloadUrlAsync("pack"));
        await MergedAccountRecovery.LastSwap;
        Assert.Equal("u_canon123", _settings.UnifiedId);
        Assert.True(stopped);
        Assert.Equal("u_canon123", stamped);
        Assert.Equal(ConditioningControlPanel.Localization.Loc.Get("account_merged_retry_hint"), notice);
    }

    [Fact]
    public async Task AMergedReplyAdoptsTheCanonicalOnceAndReSignsIn()
    {
        var steps = new List<string>();
        MergedAccountRecovery.StopSync = () => steps.Add("stop");
        MergedAccountRecovery.StampQuests = id => steps.Add("stamp " + id);
        MergedAccountRecovery.Reauthenticate = () =>
        {
            steps.Add("reauth token=" + (_settings.AuthToken ?? "none"));
            _settings.AuthToken = "canon-token";
            return Task.FromResult(true);
        };
        MergedAccountRecovery.ReloadProfile = () => { steps.Add("reload"); return Task.CompletedTask; };
        MergedAccountRecovery.Finished = (id, ok) => steps.Add($"finished {id} {ok}");
        const string body = "{\"error\":\"merged\",\"canonical_unified_id\":\"u_canon123\"}";

        Assert.True(MergedAccountRecovery.TryHandle(409, body));
        await MergedAccountRecovery.LastSwap;

        Assert.Equal("u_canon123", _settings.UnifiedId);
        Assert.Equal("u_canon123", CoreAccount.UnifiedUserId);
        Assert.Equal("canon-token", _settings.AuthToken);
        Assert.Equal(new[] { "stop", "stamp u_canon123", "reauth token=none", "reload", "finished u_canon123 True" }, steps);

        // Every other door answers the same 409 after the swap: handled, never swapped twice.
        Assert.True(MergedAccountRecovery.TryHandle(409, body));
        await MergedAccountRecovery.LastSwap;
        Assert.Equal(5, steps.Count);
    }

    [Fact]
    public async Task WithNoProviderTheSwapEndsSignedOutAndOffersTheSignIn()
    {
        (string Id, bool Reauthed)? finished = null;
        bool reloaded = false;
        MergedAccountRecovery.ReloadProfile = () => { reloaded = true; return Task.CompletedTask; };
        MergedAccountRecovery.Finished = (id, ok) => finished = (id, ok);

        Assert.True(MergedAccountRecovery.TryHandle(409, "{\"error\":\"merged\",\"canonical_unified_id\":\"u_canon456\"}"));
        await MergedAccountRecovery.LastSwap;

        Assert.Equal("u_canon456", _settings.UnifiedId);
        Assert.Null(_settings.AuthToken);
        Assert.False(reloaded);
        Assert.Equal(("u_canon456", false), finished);
    }

    [Fact]
    public async Task Swapping_accounts_while_stopping_sync_drops_the_old_claim_and_preserves_the_new_token()
    {
        const string body = """{"error":"merged","canonical_unified_id":"u_canon123"}""";
        MergedAccountRecovery.StopSync = () =>
        {
            CoreAccount.UnifiedUserId = _settings.UnifiedId = "u_newlogin";
            _settings.AuthToken = "replacement";
        };
        Assert.True(MergedAccountRecovery.TryHandle(409, body));
        await MergedAccountRecovery.LastSwap;
        Assert.Equal("u_newlogin", CoreAccount.UnifiedUserId);
        Assert.Equal("u_newlogin", _settings.UnifiedId);
        Assert.Equal("replacement", _settings.AuthToken);
        MergedAccountRecovery.StopSync = null;
        CoreAccount.UnifiedUserId = _settings.UnifiedId = "u_tombstone1";
        Assert.True(MergedAccountRecovery.TryHandle(409, body));
        await MergedAccountRecovery.LastSwap;
        Assert.Equal("u_canon123", _settings.UnifiedId);
    }

    [Fact]
    public async Task An_identity_observer_can_replace_a_login_without_losing_its_token()
    {
        void Replace(object? sender, EventArgs args)
        {
            if (CoreAccount.UnifiedUserId != "u_canon123") return;
            CoreAccount.UnifiedUserId = _settings.UnifiedId = "u_newlogin";
            _settings.AuthToken = "replacement";
        }
        CoreAccount.UnifiedIdentityChanged += Replace;
        try
        {
            Assert.True(MergedAccountRecovery.TryHandle(409, """{"error":"merged","canonical_unified_id":"u_canon123"}"""));
            await MergedAccountRecovery.LastSwap;
            Assert.Equal("u_newlogin", CoreAccount.UnifiedUserId);
            Assert.Equal("u_newlogin", _settings.UnifiedId);
            Assert.Equal("replacement", _settings.AuthToken);
        }
        finally { CoreAccount.UnifiedIdentityChanged -= Replace; }
    }

    [Fact]
    public async Task A_queued_merge_cannot_adopt_a_canonical_on_a_different_account()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        MergedAccountRecovery.Reauthenticate = () => { entered.TrySetResult(); return resume.Task; };
        var notices = 0;
        MergedAccountRecovery.Finished = (_, _) => notices++;
        Assert.True(MergedAccountRecovery.TryHandle(409, """{"error":"merged","canonical_unified_id":"u_canon123"}"""));
        var first = MergedAccountRecovery.LastSwap;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(MergedAccountRecovery.TryHandle(409, """{"error":"merged","canonical_unified_id":"u_canon456"}"""));
            CoreAccount.UnifiedUserId = _settings.UnifiedId = "u_newlogin";
            _settings.AuthToken = "replacement";
        }
        finally
        {
            resume.TrySetResult(true);
            await Task.WhenAll(first, MergedAccountRecovery.LastSwap);
        }
        Assert.Equal("u_newlogin", _settings.UnifiedId);
        Assert.Equal("u_newlogin", CoreAccount.UnifiedUserId);
        Assert.Equal("replacement", _settings.AuthToken);
        Assert.Equal(0, notices);
    }

    [Fact]
    public async Task AThrowingSeamNeverStopsTheIdentitySwap()
    {
        MergedAccountRecovery.StopSync = () => throw new InvalidOperationException("timer gone");
        MergedAccountRecovery.Reauthenticate = () => throw new InvalidOperationException("provider down");
        bool? reauthed = null;
        MergedAccountRecovery.Finished = (_, ok) => reauthed = ok;

        Assert.True(MergedAccountRecovery.TryHandle(409, "{\"error\":\"merged\",\"canonical_unified_id\":\"u_canon789\"}"));
        await MergedAccountRecovery.LastSwap;

        Assert.Equal("u_canon789", _settings.UnifiedId);
        Assert.Null(_settings.AuthToken);
        Assert.False(reauthed);
    }
    private sealed class MergedRelayHandler : System.Net.Http.HttpMessageHandler
    {
        protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.Conflict)
            { Content = new System.Net.Http.StringContent("{\"error\":\"merged\",\"canonical_unified_id\":\"u_canon123\"}") });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Relay_response_can_drive_the_existing_account_swap(bool reauth)
    {
        var oldHook = RemoteRelay.MergedRecovery;
        var finished = 0;
        RemoteRelay.MergedRecovery = response => MergedAccountRecovery.TryHandleAsync(response);
        MergedAccountRecovery.Reauthenticate = () =>
        {
            if (reauth) _settings.AuthToken = "canonical-token";
            return Task.FromResult(reauth);
        };
        MergedAccountRecovery.Finished = (_, ok) => { Assert.Equal(reauth, ok); finished++; };
        try
        {
            using var relay = new RemoteRelay(() => _settings.AuthToken, () => _settings.UnifiedId,
                "1", (_, _) => null, _ => { }, new MergedRelayHandler()) { AutoPoll = false };
            Assert.Null(await relay.StartAsync("light"));
            await MergedAccountRecovery.LastSwap;
            Assert.Equal(1, finished);
            Assert.Equal("u_canon123", CoreAccount.UnifiedUserId);
            Assert.Equal("u_canon123", _settings.UnifiedId);
            Assert.Equal(reauth ? "canonical-token" : null, _settings.AuthToken);
        }
        finally { RemoteRelay.MergedRecovery = oldHook; }
    }

}
