using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ProfileSlots = ConditioningControlPanel.Services.ProfileEquip.ProfileSlots;
using ConditioningControlPanel.Models;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed partial class AccountSeedTests
{
    private sealed class EquipWire : HttpMessageHandler
    {
        internal readonly List<(HttpMethod Method, string Path, string? Auth, JObject? Body)> Seen = new();
        internal Func<CancellationToken, Task<HttpResponseMessage>> Reply = _ => Task.FromResult(Response("{}"));
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            var body = req.Content == null ? null : JObject.Parse(await req.Content.ReadAsStringAsync(ct));
            Seen.Add((req.Method, req.RequestUri!.PathAndQuery, string.Join("", req.Headers.GetValues("X-Auth-Token")), body));
            return await Reply(ct);
        }
    }

    private static HttpResponseMessage Response(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body) };
    private const string AvatarReply = "{\"ok\":true,\"equip\":{\"profile\":{\"frame_id\":null,\"avatar_id\":\"avatar_bambi_2\"},\"updatedAt\":500}}";

    private async Task WithEquipWire(Func<EquipWire, Task> body)
    {
        var s = CoreSettings.Current;
        var old = (s.ProfileCosmetics, s.ProfileEquipAccount, s.ProfileEquipUpdatedMs, s.ProfileEquipPushOwed, s.UnifiedId, s.AuthToken, s.OfflineMode);
        var previousStudio = (s.ProfileStudioRevision, s.ProfileStudioPushOwed);
        var oldRoot = ProfileEquipSync.RecoveryRootForTests;
        var root = Directory.CreateTempSubdirectory("ccp-equip-");
        var http = ProfileEquipSync.Http;
        var wire = new EquipWire();
        using var client = new HttpClient(wire);
        try
        {
            ProfileEquipSync.ResetForTests();
            ProfileEquipSync.RecoveryRootForTests = root.FullName;
            ProfileEquipSync.PostForTests = a => a();
            ProfileEquipSync.Http = client;
            ProfileEquipSync.ReadyForTests = _ => true;
            (s.ProfileCosmetics, s.ProfileEquipAccount, s.ProfileEquipUpdatedMs, s.ProfileEquipPushOwed) = (new ProfileCosmetics(), null, 0, false);
            (s.ProfileStudioRevision, s.ProfileStudioPushOwed) = (0, false);
            (s.UnifiedId, s.AuthToken, s.OfflineMode) = ("acct a", "test-token", false);
            await body(wire);
        }
        finally
        {
            ProfileEquipSync.ResetForTests();
            ProfileEquipSync.RecoveryRootForTests = oldRoot;
            ProfileEquipSync.Http = http;
            (s.ProfileStudioRevision, s.ProfileStudioPushOwed) = previousStudio;
            (s.ProfileCosmetics, s.ProfileEquipAccount, s.ProfileEquipUpdatedMs, s.ProfileEquipPushOwed, s.UnifiedId, s.AuthToken, s.OfflineMode) = old;
            root.Delete(recursive: true);
        }
    }

    private static string StudioAnswer(string banner, long revision, bool conflict = false) => new JObject
        {
            ["ok"] = !conflict,
            ["reason"] = conflict ? "studio_stale" : null,
            ["equip"] = new JObject
            {
                ["profile"] = new JObject { ["frame_id"] = null, ["avatar_id"] = null },
                ["studio"] = new JObject { ["studio_revision"] = revision, ["banner_id"] = banner, ["frame_id"] = null,
                    ["avatar_id"] = null, ["charms"] = new JArray(), ["pinned_achievements"] = new JArray() },
            }
        }.ToString();

    private static void SaveStudioOffline(string banner)
    {
        var s = CoreSettings.Current;
        s.OfflineMode = true;
        ProfileEquipSync.SavedLook(s.ProfileCosmetics, new ProfileCosmetics { BannerId = banner });
        s.OfflineMode = false;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StudioBannerOnlySave_RetriesOfflineAndSettlesOnCommittedLook(bool conflict) => WithFreshInstall(() => WithEquipWire(async wire =>
    {
        var s = CoreSettings.Current;
        s.ProfileEquipAccount = s.UnifiedId;
        s.ProfileStudioRevision = 2;
        SaveStudioOffline("bambi_arcade");
        Assert.True(s.ProfileStudioPushOwed);
        Assert.True(s.ProfileEquipPushOwed);
        var banner = conflict ? "lock_vault" : "bambi_arcade";
        wire.Reply = _ => Task.FromResult(Response(StudioAnswer(banner, 3, conflict)));
        var warnings = 0;
        void Warn() => warnings++;
        ProfileEquipSync.StudioConflict += Warn;
        try { await ProfileEquipSync.PullOnceAsync(); }
        finally { ProfileEquipSync.StudioConflict -= Warn; }
        Assert.Equal(conflict ? 1 : 0, warnings);
        Assert.Equal(conflict ? "bambi_arcade" : null, ReadStudioDraft("acct a").Recovery?.BannerId);
        Assert.Null(ReadStudioDraft("other").Recovery);
        var put = Assert.Single(wire.Seen).Body!["value"]!;
        Assert.Equal(2, (long)put["studio_revision"]!);
        Assert.Equal("bambi_arcade", (string?)put["banner_id"]);
        Assert.Equal(banner, s.ProfileCosmetics.BannerId);
        Assert.Equal(3, s.ProfileStudioRevision);
        Assert.False(s.ProfileStudioPushOwed);
        Assert.False(s.ProfileEquipPushOwed);
    }));

    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, false)]
    [InlineData(2, true)]
    public void StudioIncompleteAck_KeepsPendingLookUntilNextLaunchOrNewEdit(int returnedRevision, bool newEdit) =>
        WithFreshInstall(() => WithEquipWire(async wire =>
    {
        var s = CoreSettings.Current;
        s.ProfileEquipAccount = s.UnifiedId;
        s.ProfileStudioRevision = 2;
        SaveStudioOffline("bambi_arcade");
        var stamp = s.ProfileEquipUpdatedMs;
        var answer = returnedRevision < 0 ? AvatarReply : StudioAnswer("lock_vault", returnedRevision);
        wire.Reply = _ => Task.FromResult(Response(answer));
        for (var i = 0; i < 3; i++) await ProfileEquipSync.PullOnceAsync();

        Assert.Single(wire.Seen);
        Assert.True(s.ProfileStudioPushOwed);
        Assert.True(s.ProfileEquipPushOwed);
        Assert.Equal(stamp, s.ProfileEquipUpdatedMs);
        Assert.Equal(2, s.ProfileStudioRevision);
        Assert.Equal("bambi_arcade", s.ProfileCosmetics.BannerId);
        Assert.Null(s.ProfileCosmetics.AvatarId);

        var expected = newEdit ? "lock_vault" : "bambi_arcade";
        if (newEdit) SaveStudioOffline(expected);
        else
        {
            ProfileEquipSync.ResetForTests();
            ProfileEquipSync.PostForTests = a => a();
            ProfileEquipSync.ReadyForTests = _ => true;
        }
        wire.Reply = _ => Task.FromResult(Response(StudioAnswer(expected, 3)));
        await ProfileEquipSync.PullOnceAsync();
        Assert.Equal(2, wire.Seen.Count);
        Assert.Equal(expected, (string?)wire.Seen.Last().Body!["value"]!["banner_id"]);
        Assert.Equal(3, s.ProfileStudioRevision);
        Assert.False(s.ProfileStudioPushOwed);
        Assert.False(s.ProfileEquipPushOwed);
    }));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StudioConflict_IgnoresLateAnswerAfterAccountSwitchOrAnotherEdit(bool switchAccount) =>
        WithFreshInstall(() => WithEquipWire(async wire =>
    {
        var s = CoreSettings.Current;
        SaveStudioOffline("bambi_arcade");
        var hold = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        wire.Reply = _ => hold.Task;
        var warnings = 0;
        void Warn() => warnings++;
        ProfileEquipSync.StudioConflict += Warn;
        try
        {
            var pending = ProfileEquipSync.PullOnceAsync();
            if (switchAccount) s.UnifiedId = "other";
            else SaveStudioOffline("lock_vault");
            hold.SetResult(Response(StudioAnswer("other_banner", 1, conflict: true)));
            await pending;
        }
        finally { ProfileEquipSync.StudioConflict -= Warn; }
        Assert.Single(wire.Seen);
        Assert.Equal(0, warnings);
        Assert.Null(ReadStudioDraft("other").Recovery);
        Assert.Null(ReadStudioDraft("acct a").Recovery);
        Assert.Equal(switchAccount ? "bambi_arcade" : "lock_vault", s.ProfileCosmetics.BannerId);
        Assert.True(s.ProfileStudioPushOwed);
        Assert.True(s.ProfileEquipPushOwed);
        Assert.Equal(0, s.ProfileStudioRevision);
    }));

    [Fact]
    public void EquipPendingClear_PutsBothSlotsAndSettlesOnServerAnswer() => WithFreshInstall(() => WithEquipWire(async wire =>
    {
        var s = CoreSettings.Current;
        s.ProfileCosmetics = new ProfileCosmetics { BannerId = "keep", AvatarId = "avatar_bambi_1" };
        ProfileEquipSync.Saved(ProfileSlots.Of(s.ProfileCosmetics), s.ProfileCosmetics);
        Assert.Empty(wire.Seen); // a banner-only save cannot stamp the shared equip clock
        s.OfflineMode = true;
        var before = ProfileSlots.Of(s.ProfileCosmetics);
        s.ProfileCosmetics = new ProfileCosmetics { BannerId = "keep" };
        ProfileEquipSync.Saved(before, s.ProfileCosmetics);
        Assert.True(s.ProfileEquipPushOwed);
        s.OfflineMode = false;
        wire.Reply = _ => Task.FromResult(Response(AvatarReply));
        await ProfileEquipSync.PullOnceAsync();
        var request = Assert.Single(wire.Seen);
        Assert.Equal(HttpMethod.Put, request.Method);
        Assert.Equal("/v2/equip", request.Path);
        Assert.Equal("test-token", request.Auth);
        Assert.Equal("acct a", (string?)request.Body!["unified_id"]);
        Assert.Equal("profile", (string?)request.Body["family"]);
        Assert.Equal(JTokenType.Null, request.Body["value"]!["frame_id"]!.Type);
        Assert.Equal(JTokenType.Null, request.Body["value"]!["avatar_id"]!.Type);
        Assert.Equal("avatar_bambi_2", s.ProfileCosmetics.AvatarId);
        Assert.Equal("keep", s.ProfileCosmetics.BannerId);
        Assert.False(s.ProfileEquipPushOwed);
        Assert.Equal(500, s.ProfileEquipUpdatedMs);
    }));

    [Fact]
    public void EquipGet_RefusalRetries_AndLateAccountCannotAdopt() => WithFreshInstall(() => WithEquipWire(async wire =>
    {
        var s = CoreSettings.Current;
        wire.Reply = _ => Task.FromResult(Response("{}", HttpStatusCode.ServiceUnavailable));
        await ProfileEquipSync.PullOnceAsync();
        Assert.Empty(s.ProfileCosmetics.AvatarId ?? "");
        wire.Reply = _ => Task.FromResult(Response(AvatarReply));
        await ProfileEquipSync.PullOnceAsync();
        Assert.Equal("avatar_bambi_2", s.ProfileCosmetics.AvatarId);
        Assert.StartsWith("/v2/equip?unified_id=acct%20a", wire.Seen[0].Path);
        Assert.Equal(2, wire.Seen.Count);
        await ProfileEquipSync.PullOnceAsync();
        Assert.Equal(2, wire.Seen.Count); // once per account per launch

        ProfileEquipSync.ResetForTests(); ProfileEquipSync.PostForTests = a => a(); ProfileEquipSync.ReadyForTests = _ => true;
        s.ProfileCosmetics = new ProfileCosmetics(); s.ProfileEquipAccount = null;
        var hold = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        wire.Reply = _ => hold.Task;
        var pull = ProfileEquipSync.PullOnceAsync();
        s.UnifiedId = "other";
        hold.SetResult(Response(AvatarReply));
        await pull;
        Assert.Null(s.ProfileCosmetics.AvatarId);

    }));
    [Fact]
    public void EquipFailureRetainsDebt_FirstRunPutPreservesEmptySlot() => WithFreshInstall(() => WithEquipWire(async wire =>
    {
        var s = CoreSettings.Current;
        s.ProfileCosmetics = new ProfileCosmetics { AvatarId = "avatar_bambi_1" };
        s.ProfileEquipAccount = s.UnifiedId;
        s.ProfileEquipUpdatedMs = 20;
        s.ProfileEquipPushOwed = true;
        wire.Reply = _ => Task.FromResult(Response("{}", HttpStatusCode.ServiceUnavailable));
        await ProfileEquipSync.PullOnceAsync();
        Assert.True(s.ProfileEquipPushOwed);
        Assert.Equal("avatar_bambi_1", s.ProfileCosmetics.AvatarId);
        Assert.Equal(20, s.ProfileEquipUpdatedMs);

        wire.Reply = _ => Task.FromResult(Response(AvatarReply));
        await ProfileEquipSync.PullOnceAsync();
        Assert.False(s.ProfileEquipPushOwed); // a failed PUT can retry on the next profile load
        Assert.Equal("avatar_bambi_2", s.ProfileCosmetics.AvatarId);

        ProfileEquipSync.ResetForTests(); ProfileEquipSync.PostForTests = a => a(); ProfileEquipSync.ReadyForTests = _ => true;
        s.ProfileCosmetics.AvatarId = "avatar_bambi_1";
        s.ProfileEquipAccount = null; s.ProfileEquipPushOwed = false; s.ProfileEquipUpdatedMs = 0;
        wire.Seen.Clear();
        wire.Reply = _ => Task.FromResult(Response(AvatarReply));
        await ProfileEquipSync.PullOnceAsync();
        Assert.Equal(2, wire.Seen.Count);
        Assert.Equal(HttpMethod.Get, wire.Seen[0].Method);
        Assert.Equal(HttpMethod.Put, wire.Seen[1].Method);
        var value = wire.Seen[1].Body!["value"]!;
        Assert.Null(value["frame_id"]);
        Assert.Equal("avatar_bambi_1", (string?)value["avatar_id"]);
        Assert.Equal("avatar_bambi_2", s.ProfileCosmetics.AvatarId);
    }));

    // WPF ProfileSyncService.cs:1949 + :2703: fill the full loadout before equip.
    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(5)] [InlineData(6)]
    public void FreshLogin_SyncAnswerFillsLoadout_EquipAndNextSyncKeepIt(int scenario) => WithFreshInstall(() => WithEquipWire(async equip =>
    {
        var s = CoreSettings.Current;
        var banner = ConditioningControlPanel.Services.CosmeticsPool.Banners[0].Id; var pin = Achievement.All.Keys.First();
        var (wire, sync, _) = SignIn("acct a", L40Profile("acct a"));
        var answer = new JObject { ["success"] = true, ["cosmetics"] = new JObject
            { ["banner_id"] = banner, ["accent"] = "#FF69B4", ["avatar_deco"] = "bambi_silk_bow", ["pinned_achievements"] = new JArray(pin) } }.ToString();
        if (scenario == 6)
        {
            var zero = JObject.Parse(answer);
            zero["studio_revision"] = 0;
            answer = zero.ToString();
        }
        wire.SyncReply = scenario == 2 ? "{\"success\":true}" : scenario == 3 ? "{\"success\":true,\"cosmetics\":5}" : scenario == 4 ? answer.Replace("true", "false") : answer;
        wire.SyncStatus = scenario == 1 ? HttpStatusCode.ServiceUnavailable : scenario == 5 ? (HttpStatusCode)429 : HttpStatusCode.OK;
        ProfileEquipSync.ReadyForTests = null;
        equip.Reply = _ => Task.FromResult(Response(AvatarReply));
        Task? pulled = null;
        sync.CosmeticsReady += () => pulled = ProfileEquipSync.PullOnceAsync();
        Assert.True(await AccountSeed.LoadProfileAsync());
        Assert.Null(Assert.Single(wire.Syncs)["cosmetics"]);
        if (scenario is not (0 or 6))
        {
            await ProfileEquipSync.PullOnceAsync();
            Assert.Empty(equip.Seen);
            Assert.True(s.ProfileCosmetics.IsEmpty);
            Assert.Null(pulled);
            wire.SyncStatus = HttpStatusCode.OK; wire.SyncReply = answer;
            sync.UtcNow = () => T0.AddMinutes(1);
            Assert.True(await sync.PushAsync("retry"));
            Assert.Null(wire.Syncs.Last()["cosmetics"]);
        }
        Assert.Equal(banner, s.ProfileCosmetics.BannerId);
        Assert.NotNull(pulled);
        await pulled!;
        Assert.Equal("avatar_bambi_2", s.ProfileCosmetics.AvatarId);
        s.UnifiedId = "other"; await ProfileEquipSync.PullOnceAsync(); Assert.Single(equip.Seen); s.UnifiedId = "acct a";

        sync.UtcNow = () => T0.AddMinutes(2);
        Assert.True(await sync.PushAsync("level-up"));
        var sent = wire.Syncs.Last()["cosmetics"]!;
        Assert.Equal(banner, (string?)sent["banner_id"]);
        Assert.Equal("#FF69B4", (string?)sent["accent"]);
        Assert.Equal("bambi_silk_bow", (string?)sent["avatar_deco"]); Assert.Equal(pin, (string?)sent["pinned_achievements"]![0]);
        Assert.Equal("avatar_bambi_2", (string?)sent["avatar_id"]);

        // An unequip still owed to /v2/equip: the echo is what was just taken off, so it is not adopted.
        s.ProfileCosmetics = new ProfileCosmetics();
        s.ProfileEquipPushOwed = true;
        sync.UtcNow = () => T0.AddMinutes(3);
        Assert.True(await sync.PushAsync("level-up"));
        Assert.True(s.ProfileCosmetics.IsEmpty);
    }));
}
