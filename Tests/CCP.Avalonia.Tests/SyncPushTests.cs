using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Newtonsoft.Json.Linq;
using Avalonia;
using Avalonia.Headless;
using CCP.Avalonia.Testing;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Unit 7c: the Avalonia push (Core SyncPush through AccountSeed) against a fake handler - it never reaches a real
/// server. Part of AccountSeedTests: the same statics (CoreAccount, CoreSettings.Current, AccountSeed.Sync).
/// </summary>
public sealed partial class AccountSeedTests
{
    private static readonly string[] Allowed = { "unified_id", "xp", "level", "descent_epoch", "descent_auto", "achievements", "total_conditioning_minutes", "reset_daily_quest", "reset_weekly_quest", "install_date" };

    /// <summary>Records every request with its body; profile GET answers <see cref="Profile"/> (500 when null).</summary>
    private sealed class SyncWire : HttpMessageHandler
    {
        public readonly List<(string Path, JObject? Body)> Seen = new();
        public string? Profile;
        public HttpStatusCode ProfileStatus = HttpStatusCode.OK;
        public HttpStatusCode SyncStatus = HttpStatusCode.OK;
        public HttpStatusCode HeartbeatStatus = HttpStatusCode.OK;
        public string SyncReply = "{\"success\":true}";
        public bool ThrowSync;
        public bool TimeoutSync;
        public TaskCompletionSource<HttpStatusCode>? RestoreHold;
        public readonly TaskCompletionSource RestoreSeen = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Action? RemoteStopped;
        public TaskCompletionSource? RemoteStopHold;
        public TaskCompletionSource? HeartbeatHold;
        public TaskCompletionSource? HeartbeatStarted;
        public TaskCompletionSource? ReadHold;
        public readonly TaskCompletionSource ReadSeen = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource? Hold;   // a sync answer that waits until released
        public readonly TaskCompletionSource SyncSeen = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly Queue<(HttpStatusCode, string)> Next = new();   // one-shot sync answers, then SyncStatus
        // A snapshot under the lock: the heartbeat LoadProfile starts can still be adding while a test reads.
        public IEnumerable<JObject> Syncs { get { lock (Seen) return Seen.Where(r => r.Path == "POST /v2/user/sync").Select(r => r.Body!).ToList(); } }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            var body = r.Content == null ? null : JObject.Parse(await r.Content.ReadAsStringAsync(ct));
            var path = $"{r.Method} {r.RequestUri!.AbsolutePath}";
            lock (Seen) Seen.Add((path, body));
            if (path == "POST /v2/auth/restore-session" && RestoreHold is { } restore)
            {
                RestoreSeen.TrySetResult();
                return new(await restore.Task.WaitAsync(ct))
                    { Content = new StringContent("""{"auth_token":"stale","error":"legacy_user_reauth_required"}""") };
            }
            if (path == "POST /v2/remote/start") return new(HttpStatusCode.OK) { Content = new StringContent("""{"code":"ABC123"}""") };
            if (path == "POST /v2/remote/stop")
            {
                RemoteStopped?.Invoke();
                if (RemoteStopHold is { } stop) await stop.Task.WaitAsync(ct);
            }
            if (path == "GET /v2/user/profile")
            {
                ReadSeen.TrySetResult();
                if (ReadHold is { } readHold) await readHold.Task;
                return Profile == null ? new(HttpStatusCode.InternalServerError) { Content = new StringContent("{}") }
                    : new(ProfileStatus) { Content = new StringContent(Profile) };
            }
            if (path == "POST /v2/user/heartbeat" && HeartbeatHold is { } heartbeatHold)
            {
                HeartbeatStarted?.TrySetResult();
                await heartbeatHold.Task;
                return new(HttpStatusCode.OK) { Content = new StringContent("{\"effective_tier\":2}") };
            }
            if (path == "POST /v2/user/heartbeat")
                return new(HeartbeatStatus) { Content = new StringContent("{}") };
            if (path == "POST /v2/user/sync")
            {
                SyncSeen.TrySetResult();
                if (ThrowSync) throw new HttpRequestException("sync failed");
                var (status, reply) = Next.Count > 0 ? Next.Dequeue() : (SyncStatus, SyncReply);
                if (Hold is { } hold) await hold.Task;
                if (TimeoutSync) throw new TaskCanceledException("Synthetic timeout", new TimeoutException());
                return new(status) { Content = new StringContent(reply) };
            }
            return new(HttpStatusCode.OK) { Content = new StringContent("{}") };
        }
    }

    private static readonly DateTime T0 = new(2026, 8, 15, 12, 0, 0, DateTimeKind.Utc);

    /// <summary>Signs account <paramref name="id"/> in over a fresh default install and wires the push to the fake.</summary>
    private (SyncWire Wire, SyncPush Sync, List<string> Local) SignIn(string id, string? profile, SyncWire? wire = null)
    {
        var s = CoreSettings.Current;
        wire ??= new SyncWire();
        wire.Profile = profile;
        var local = new List<string>();
        var sync = AccountSeed.NewSync(() => local, () => true, wire);   // as App seeds it: NewSync carries the wardrobe sanitizer and PrizeOwnership.Feed
        var now = T0;
        sync.UtcNow = () => now;
        AccountSeed.Sync = sync;
        AccountSeed.NewV2 = () => new V2AuthService(() => s, wire);
        (s.UnifiedId, s.AuthToken, s.OfflineMode, s.CurrentSeason) = (id, "tok", false, "2026-08");
        CoreAccount.UnifiedUserId = id;
        return (wire, sync, local);
    }

    private static string L40Profile(string id, params string[] achievements) =>
        new JObject { ["user"] = new JObject { ["unified_id"] = id, ["level"] = 40, ["xp"] = L40Xp,
            ["current_season"] = "2026-08", ["achievements"] = new JArray(achievements) } }.ToString();

    private static int L40Xp => (int)XpCurve.CumulativeXpToReachLevel(40, ProfileAdopt.Epoch(CoreSettings.Current)) + 250;

    private void WithFreshInstall(Func<Task> body) => Fresh(body).GetAwaiter().GetResult();

    private async Task Fresh(Func<Task> body)
    {
        var oldSettings = CoreSettings.ServiceProvider;
        var oldPost = CoreDispatch.PostProvider;
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        var s = CoreSettings.Current;
        var saved = Touched.ToDictionary(n => n, n => Get(s, n));
        var (oldToken, oldNew, oldOffline) = (s.AuthToken, AccountSeed.NewV2, s.OfflineMode);
        try
        {
            Assert.True(AccountSeed.Seed(Make, p => new DiscordAccount(() => p, () => new AppSettings())));
            ProgressionClear.Apply(s, clearMigration: true);
            s.DescentMigrationCompleted = false;
            // A 401 runs auth recovery; empty settings make it fail offline instead of calling the live server.
            AuthRecovery.ResetForTest();
            AuthRecovery.SettingsForTest = () => new AppSettings();
            await body();
        }
        finally
        {
            AuthRecovery.ResetForTest();
            AccountSeed.Sync?.Reset();
            AccountSeed.Sync = null;
            foreach (var n in Touched) Set(s, n, saved[n]);
            (s.AuthToken, AccountSeed.NewV2, s.OfflineMode) = (oldToken, oldNew, oldOffline);
            CoreAccount.UnifiedUserId = null;
            AccountSeed.LastKnownUnifiedId = null;
            CoreSettings.ServiceProvider = oldSettings;
            CoreDispatch.PostProvider = oldPost;
        }
    }

    [Theory]
    [InlineData(400, "{}", true)]
    [InlineData(409, "{}", true)]
    [InlineData(0, "{}", true)]
    [InlineData(500, "{}", false)]
    [InlineData(429, "{}", false)]
    [InlineData(200, "not json", true)]
    [InlineData(200, "{}", true)]
    public void SyncSettlesDeferredStreakOnlyOnDefinitiveReplies(int status, string reply, bool settled) => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        WithFreshInstall(async () =>
        {
            var dir = System.IO.Directory.CreateTempSubdirectory("ccp-sync-streak-").FullName;
            var property = typeof(global::ConditioningControlPanel.Avalonia.App).GetProperty("Achievements", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
            var old = property.GetValue(null);
            try
            {
                var (wire, sync, _) = SignIn("u1", null);
                sync.MarkLoaded(null);
                var engine = new AchievementEngine(new AchievementStore(System.IO.Path.Combine(dir, "achievements.json")));
                property.SetValue(null, engine);
                engine.Progress.ConsecutiveDays = 5;
                engine.Progress.LastLaunchDate = DateTime.Today.AddDays(-3);
                engine.Progress.PendingStreakBreak = true;
                wire.SyncStatus = (HttpStatusCode)status;
                wire.ThrowSync = status == 0;
                wire.SyncReply = reply;
                await sync.PushAsync("streak test");
                global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                Assert.Equal(!settled, engine.Progress.PendingStreakBreak);
            }
            finally
            {
                property.SetValue(null, old);
                LoginStreakHead.ClearProfile();
                System.IO.Directory.Delete(dir, true);
            }
        });
    });

    private sealed class RefreshLog : Serilog.Core.ILogEventSink
    {
        internal readonly System.Collections.Concurrent.ConcurrentQueue<string> Lines = new();
        public void Emit(Serilog.Events.LogEvent evt) => Lines.Enqueue(evt.RenderMessage());
    }

    [Fact]
    public void Leaderboard_only_reports_a_confirmed_upload_after_timeout_and_backoff() => WithFreshInstall(async () =>
    {
        var (wire, sync, _) = SignIn("first", null);
        sync.MarkLoaded(null);
        var previous = Serilog.Log.Logger;
        var sink = new RefreshLog();
        using var logger = new Serilog.LoggerConfiguration().WriteTo.Sink(sink).CreateLogger();
        try
        {
            Serilog.Log.Logger = logger;
            wire.TimeoutSync = true;
            await LeaderboardTabView.SyncBeforeRefresh();
            wire.TimeoutSync = false;
            await LeaderboardTabView.SyncBeforeRefresh();
            Assert.Single(wire.Syncs);
            Assert.Single(sink.Lines, l => l.Contains("Profile sync timed out"));
            Assert.Equal(2, sink.Lines.Count(l => l.Contains("without a confirmed profile upload")));
            Assert.DoesNotContain("Profile sync completed", sink.Lines);
            sync.UtcNow = () => T0.AddMinutes(20);
            await LeaderboardTabView.SyncBeforeRefresh();
            Assert.Equal(2, wire.Syncs.Count());
            Assert.Single(sink.Lines, l => l == "Profile sync completed");
        }
        finally { Serilog.Log.Logger = previous; }
    });

    [Fact]
    public void Timeout_from_a_previous_session_never_backs_off_the_next_upload() => WithFreshInstall(async () =>
    {
        var (wire, sync, _) = SignIn("first", null);
        sync.MarkLoaded(null);
        wire.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        wire.TimeoutSync = true;
        var upload = sync.PushAsync("old");
        await wire.SyncSeen.Task.WaitAsync(TimeSpan.FromSeconds(5));
        sync.Reset();
        (CoreSettings.Current.UnifiedId, CoreSettings.Current.AuthToken) = ("second", "replacement");
        CoreAccount.UnifiedUserId = "second";
        sync.MarkLoaded(null);
        wire.Hold.SetResult();
        Assert.False(await upload);
        Assert.Equal(0, sync.ConsecutiveSyncFailures);
        wire.TimeoutSync = false;
        Assert.True(await sync.PushAsync("new"));
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Logout_stops_remote_with_the_original_identity_before_clearing_it(bool replaceLogin) => WithFreshInstall(async () =>
    {
        var (wire, _, _) = SignIn("first", null);
        var previous = RemoteControlTabView.Relay;
        using var relay = new RemoteRelay(() => CoreSettings.Current.AuthToken, () => CoreAccount.UnifiedUserId,
            "9.9.9", (_, _) => null, _ => { }, wire) { AutoPoll = false };
        RemoteControlTabView.Relay = new Lazy<RemoteRelay>(() => relay);
        var atStop = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        wire.RemoteStopped = () => atStop.TrySetResult(CoreAccount.UnifiedUserId);
        wire.RemoteStopHold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            Assert.NotNull(await RemoteControlTabView.Relay.Value.StartAsync("light"));
            var logout = AccountSeed.Logout();
            Assert.Equal("first", await atStop.Task.WaitAsync(TimeSpan.FromSeconds(5)));
            if (replaceLogin) CoreAccount.UnifiedUserId = CoreSettings.Current.UnifiedId = "second";
            wire.RemoteStopHold.TrySetResult();
            await logout;
            Assert.False(relay.IsActive);
            Assert.Equal(replaceLogin ? "second" : null, CoreAccount.UnifiedUserId);
        }
        finally { wire.RemoteStopHold.TrySetResult(); RemoteControlTabView.Relay = previous; }
    });

    [Theory]
    [InlineData(200, "user")]
    [InlineData(401, "user")]
    [InlineData(404, "user")]
    [InlineData(200, "token")]
    [InlineData(401, "token")]
    [InlineData(404, "token")]
    [InlineData(200, "session")]
    [InlineData(401, "session")]
    [InlineData(404, "session")]
    public void A_late_restore_never_replaces_or_clears_a_new_login(int status, string change) => WithFreshInstall(async () =>
    {
        var (wire, sync, _) = SignIn("first", L40Profile("first"));
        wire.RestoreHold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var restoring = AccountSeed.ValidateRestoredSessionAsync();
        await wire.RestoreSeen.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var settings = CoreSettings.Current;
        if (change == "session") sync.Reset();
        if (change == "user") CoreAccount.UnifiedUserId = settings.UnifiedId = "second";
        if (change == "token") settings.AuthToken = "replacement";
        settings.MergedSignInPending = true;
        wire.RestoreHold.SetResult((HttpStatusCode)status);
        await restoring;
        Assert.Equal(change == "user" ? "second" : "first", settings.UnifiedId);
        Assert.Equal(settings.UnifiedId, CoreAccount.UnifiedUserId);
        Assert.Equal(change == "token" ? "replacement" : "tok", settings.AuthToken);
        Assert.True(settings.MergedSignInPending);
        Assert.False(sync.Loaded);
        Assert.False(wire.ReadSeen.Task.IsCompleted);
    });

    [Fact]
    public void Restore_cannot_mutate_replaced_settings_even_with_the_same_identity() => WithFreshInstall(async () =>
    {
        var (wire, sync, _) = SignIn("first", null);
        var original = CoreSettings.Current;
        var provider = CoreSettings.ServiceProvider;
        var replacement = new SettingsService();
        replacement.Current.UnifiedId = "first";
        wire.RestoreHold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var restoring = AccountSeed.ValidateRestoredSessionAsync();
        await wire.RestoreSeen.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            CoreSettings.ServiceProvider = () => replacement;
            wire.RestoreHold.SetResult(HttpStatusCode.OK);
            await restoring;
            Assert.Equal("tok", original.AuthToken);
            Assert.False(sync.Loaded);
            Assert.False(wire.ReadSeen.Task.IsCompleted);
        }
        finally { CoreSettings.ServiceProvider = provider; }
    });

    [Fact]
    public void A_current_profile_merge_still_reaches_recovery() => DelayedProfileMerge("unchanged", true);

    [Theory]
    [InlineData("account")]
    [InlineData("token")]
    [InlineData("session")]
    [InlineData("settings")]
    public void A_stale_profile_merge_cannot_start_recovery(string change) => DelayedProfileMerge(change, false);

    private void DelayedProfileMerge(string change, bool expected) => WithFreshInstall(async () =>
    {
        var (wire, sync, _) = SignIn("first", """{"error":"merged","canonical_unified_id":"u_canon123"}""");
        var oldRecovery = V2AuthService.MergedRecovery;
        var oldSettings = CoreSettings.ServiceProvider;
        var handled = false;
        wire.ProfileStatus = HttpStatusCode.Conflict;
        wire.ReadHold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        V2AuthService.MergedRecovery = (_, _) => Task.FromResult(handled = true);
        try
        {
            var loading = AccountSeed.LoadProfileAsync();
            await wire.ReadSeen.Task.WaitAsync(TimeSpan.FromSeconds(5));
            if (change == "account") CoreAccount.UnifiedUserId = CoreSettings.Current.UnifiedId = "second";
            if (change == "token") CoreSettings.Current.AuthToken = "replacement";
            if (change == "session") sync.Reset();
            if (change == "settings")
            {
                var other = new SettingsService();
                other.Current.UnifiedId = "first";
                CoreSettings.ServiceProvider = () => other;
            }
            wire.ReadHold.TrySetResult();
            Assert.False(await loading);
            Assert.Equal(expected, handled);
        }
        finally
        {
            wire.ReadHold.TrySetResult();
            V2AuthService.MergedRecovery = oldRecovery;
            CoreSettings.ServiceProvider = oldSettings;
        }
    });

    [Fact]
    public void A_profile_requested_during_restore_never_applies_after_token_replacement() => WithFreshInstall(async () =>
    {
        var (wire, sync, _) = SignIn("first", L40Profile("first"));
        wire.ReadHold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var restoring = AccountSeed.ValidateRestoredSessionAsync();
        await wire.ReadSeen.Task.WaitAsync(TimeSpan.FromSeconds(5));
        CoreSettings.Current.AuthToken = "replacement";
        wire.ReadHold.SetResult();
        await restoring;
        Assert.False(sync.Loaded);
        Assert.Empty(wire.Syncs);
        Assert.Equal(1, CoreSettings.Current.PlayerLevel);
    });

    [Fact]
    public void Restored_profile_retries_a_transient_read_before_sync_and_recovers_prime() => WithFreshInstall(async () =>
    {
        var (wire, sync, _) = SignIn("first", null);
        var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnLoaded() { if (sync.Loaded) loaded.TrySetResult(); }
        AccountSeed.ProfileLoaded += OnLoaded;
        try
        {
            await AccountSeed.ValidateRestoredSessionAsync();
            Assert.False(sync.Loaded);
            Assert.Empty(wire.Syncs);
            var profile = JObject.Parse(L40Profile("first"));
            profile["user"]!["effective_tier"] = 2;
            wire.Profile = profile.ToString();
            await loaded.Task.WaitAsync(TimeSpan.FromSeconds(15));
            Assert.True(sync.HeartbeatRunning);
            Assert.Equal(2, CoreSettings.Current.PatreonTier);
            Assert.True(CoreAccount.HasLabAccess);
            Assert.True(TierGate.HasPremium);
            Assert.Single(wire.Syncs);
        }
        finally { AccountSeed.ProfileLoaded -= OnLoaded; }
    });

    [Fact]
    public void Push_401_runs_auth_recovery() => WithFreshInstall(async () =>
    {
        var (wire, sync, _) = SignIn("first", null);
        AuthRecovery.ResetForTest();
        AuthRecovery.HandlerForTest = wire;
        int recovered = 0;
        AuthRecovery.Recovered = () => recovered++;
        try
        {
            wire.SyncStatus = HttpStatusCode.Unauthorized;
            sync.MarkLoaded(null);
            Assert.False(await sync.PushAsync("test"));
            Assert.Equal(1, recovered);
        }
        finally { AuthRecovery.ResetForTest(); AuthRecovery.Recovered = null; }
    });

    [Fact]
    public void Failed_heartbeat_401_stops_timer() => WithFreshInstall(async () =>
    {
        var (wire, sync, _) = SignIn("first", null);
        AuthRecovery.ResetForTest();
        AuthRecovery.HandlerForTest = wire;
        AuthRecovery.SettingsForTest = () => new AppSettings();
        wire.HeartbeatStatus = HttpStatusCode.Unauthorized;
        try
        {
            // The timer's immediate tick is the 401 under test; wait for it so no tick outlives the test's recovery stubs.
            sync.StartHeartbeat();
            for (var i = 0; i < 500 && sync.HeartbeatRunning; i++) await Task.Delay(10);
            Assert.False(await sync.HeartbeatAsync());
            Assert.False(sync.HeartbeatRunning);
        }
        finally { sync.StopHeartbeat(); AuthRecovery.ResetForTest(); }
    });

    [Fact]
    public void Heartbeat_response_keeps_the_identity_used_for_the_request() => WithFreshInstall(async () =>
    {
        var (wire, sync, _) = SignIn("first", null);
        wire.HeartbeatHold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        wire.HeartbeatStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        string? id = null, token = null, body = null;
        sync.HeartbeatIdentityBody = (i, t, b) => (id, token, body) = (i, t, b);
        var pending = sync.HeartbeatAsync();
        await wire.HeartbeatStarted.Task;
        (CoreSettings.Current.UnifiedId, CoreSettings.Current.AuthToken) = ("second", "new-token");
        wire.HeartbeatHold.SetResult();
        Assert.True(await pending);
        Assert.Equal("first", id);
        Assert.Equal("tok", token);
        Assert.Equal(2, EntitlementTierRule.ParseHeartbeatTier(body!));
    });

    // WPF sync body: the outgoing loadout is clamped to known cosmetics; the local loadout keeps
    // unknown ids (restack b232, #3859).
    [Fact]
    public void ProductionSyncFactorySanitizesTheOutgoingLoadout() => WithFreshInstall(async () =>
    {
        var settings = CoreSettings.Current;
        var original = settings.ProfileCosmetics;
        try
        {
            settings.ProfileCosmetics = new ProfileCosmetics
            {
                AvatarDeco = "bambi_silk_bow",
                Charms = { "bambi_plush_bunny", "not_a_real_charm" }
            };
            var (wire, _, _) = SignIn("u1", L40Profile("u1"));
            Assert.True(await AccountSeed.LoadProfileAsync());
            var cosmetics = Assert.IsType<JObject>(Assert.Single(wire.Syncs)["cosmetics"]);
            Assert.Equal("bambi_silk_bow", (string?)cosmetics["avatar_deco"]);
            Assert.Equal(new[] { "bambi_plush_bunny" }, cosmetics["charms"]!.Values<string>());
            Assert.Contains("not_a_real_charm", settings.ProfileCosmetics.Charms);
        }
        finally { settings.ProfileCosmetics = original; }
    });

    [Fact]
    public void ProfileRead_DiscardedAfterIdentityChanges() => WithFreshInstall(async () =>
    {
        var (wire, sync, _) = SignIn("u1", L40Profile("u1"));
        var hold = wire.ReadHold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var notifications = 0;
        void OnLoaded() => notifications++;
        AccountSeed.ProfileLoaded += OnLoaded;
        try
        {
            var loading = AccountSeed.LoadProfileAsync();
            await wire.ReadSeen.Task.WaitAsync(TimeSpan.FromSeconds(15));
            CoreSettings.Current.UnifiedId = "u2";
            CoreAccount.UnifiedUserId = "u2";
            hold.SetResult();
            Assert.False(await loading);
            Assert.Equal(1, CoreSettings.Current.PlayerLevel);
            Assert.False(sync.Loaded);
            Assert.Empty(wire.Syncs);
            Assert.Equal(0, notifications);
        }
        finally { hold.TrySetResult(); AccountSeed.ProfileLoaded -= OnLoaded; }
    });

    [Fact]
    public void NoPush_BeforeASuccessfulLoad_NorAfterLogout_UntilTheNextLoad() => WithFreshInstall(async () =>
    {
        var (wire, sync, _) = SignIn("u1", profile: null);
        Assert.False(await sync.PushAsync("level-up"));           // signed in, never loaded
        Assert.False(await AccountSeed.LoadProfileAsync());       // the load fails (500)
        Assert.False(await sync.PushAsync("level-up"));
        Assert.Empty(wire.Syncs);

        wire.Profile = L40Profile("u1");
        Assert.True(await AccountSeed.LoadProfileAsync());
        Assert.Single(wire.Syncs);                                // the push after the read

        await AccountSeed.Logout();
        Assert.Equal(2, wire.Syncs.Count());                      // row B243: the last push, cooldown or not
        var s = CoreSettings.Current;                             // signed straight back in, same push, not loaded yet
        (s.UnifiedId, s.AuthToken) = ("u1", "tok");
        CoreAccount.UnifiedUserId = "u1";
        sync.UtcNow = () => T0.AddMinutes(5);
        Assert.False(await sync.PushAsync("level-up"));
        Assert.Equal(2, wire.Syncs.Count());
    });

    [Fact]
    public void FreshLinuxInstall_AfterLoad_SendsOnlyKnownFields_NeverLowerThanTheServer() => WithFreshInstall(async () =>
    {
        var (wire, _, local) = SignIn("u1", L40Profile("u1", "first_steps", "night_owl"));
        local.Add("linux_only");
        Assert.True(await AccountSeed.LoadProfileAsync());

        var body = Assert.Single(wire.Syncs);
        Assert.All(body.Properties(), p => Assert.Contains(p.Name, Allowed));
        foreach (var k in new[] { "stats", "allow_discord_dm", "public_share_avatar", "web_xp_claim_ack",
                     "force_streak_override", "force_skills_reset", "cosmetics" })
            Assert.Null(body[k]);
        Assert.Equal(JTokenType.Null, body["install_date"]!.Type); // WPF sends an explicit null on a blank install date
        Assert.False(body.Value<bool>("reset_daily_quest"));
        Assert.False(body.Value<bool>("reset_weekly_quest"));
        Assert.Equal(CoreSettings.Current.TotalConditioningMinutes, body.Value<double>("total_conditioning_minutes"));
        Assert.Equal("u1", (string?)body["unified_id"]);
        Assert.True((int)body["xp"]! >= L40Xp, $"xp {body["xp"]} < {L40Xp}");
        Assert.Equal(40, (int)body["level"]!);
        Assert.Equal(1, (int)body["descent_epoch"]!);
        Assert.Superset(new HashSet<string> { "first_steps", "night_owl", "linux_only" },
            body["achievements"]!.Values<string>().ToHashSet()!);
    });

    [Fact]
    public void CompanionAndTimePushOnlyAfterReadAndDisarmOnLogout() => WithFreshInstall(async () =>
    {
        var (wire, sync, _) = SignIn("u1", L40Profile("u1"));
        var s = CoreSettings.Current;
        s.TotalConditioningMinutes = 0;
        s.CompanionProgressData = new Dictionary<int, CompanionProgress>();
        wire.SyncReply = """{"success":true,"total_conditioning_minutes":15,"companion_progress":{"0":{"Level":3,"TotalXPEarned":90}}}""";
        Assert.True(await AccountSeed.LoadProfileAsync());
        Assert.Null(wire.Syncs.Last()["companion_progress"]);
        Assert.Null(wire.Syncs.Last()["total_conditioning_minutes"]);
        s.CompanionProgressData[0].TotalXPEarned = 100;
        s.TotalConditioningMinutes = 16;
        sync.UtcNow = () => T0.AddSeconds(31);
        Assert.True(await sync.PushAsync("progress"));
        var sent = wire.Syncs.Last();
        Assert.Equal(16, (double)sent["total_conditioning_minutes"]!);
        Assert.Equal(100, (double)sent["companion_progress"]!["0"]!["TotalXPEarned"]!);
        await AccountSeed.Logout();
        (s.UnifiedId, s.AuthToken) = ("u1", "tok");
        CoreAccount.UnifiedUserId = "u1";
        wire.SyncReply = """{"success":true}""";
        sync.UtcNow = () => T0.AddSeconds(62);
        Assert.True(await AccountSeed.LoadProfileAsync());
        Assert.Null(wire.Syncs.Last()["companion_progress"]);
        Assert.Null(wire.Syncs.Last()["total_conditioning_minutes"]);
    });

    [Fact]
    public void ProfileLoadAndSyncRebaselineMinutesBeforeTheNextPush() => WithFreshInstall(async () =>
    {
        var profile = JObject.Parse(L40Profile("u1"));
        profile["user"]!["total_conditioning_minutes"] = 60;
        var (wire, sync, _) = SignIn("u1", profile.ToString());
        wire.SyncReply = "{\"success\":true,\"total_conditioning_minutes\":75}";
        var s = CoreSettings.Current;
        s.TotalConditioningMinutes = 25;
        var lifts = new List<double>();
        void OnLift(AppSettings lifted) { if (ReferenceEquals(lifted, s)) lifts.Add(lifted.TotalConditioningMinutes); }
        ProfileAdopt.ConditioningMinutesLifted += OnLift;
        try
        {
            Assert.True(await AccountSeed.LoadProfileAsync());
            Assert.Equal(60, Assert.Single(wire.Syncs).Value<double>("total_conditioning_minutes"));
            Assert.Equal(75, s.TotalConditioningMinutes);
            sync.UtcNow = () => T0.AddMinutes(16);
            Assert.True(await sync.PushAsync("after conditioning merge"));
            Assert.Equal(75, wire.Syncs.Last().Value<double>("total_conditioning_minutes"));
            Assert.Equal(new double[] { 60, 75 }, lifts);
        }
        finally { ProfileAdopt.ConditioningMinutesLifted -= OnLift; }
    });

    [Fact]
    public void LevelReset_TheNextBodyCarriesTheResetLevel() => WithFreshInstall(async () =>
    {
        var (wire, sync, _) = SignIn("u1", L40Profile("u1"));
        wire.SyncReply = """{"success":true,"level_reset":true,"user":{"level":1,"xp":0,"current_season":"2026-08","highest_level_ever":1}}""";
        Assert.True(await AccountSeed.LoadProfileAsync());
        Assert.Equal(1, CoreSettings.Current.PlayerLevel);

        wire.SyncReply = "{\"success\":true}";
        sync.UtcNow = () => T0.AddSeconds(31);
        Assert.True(await sync.PushAsync("level-up"));
        var next = wire.Syncs.Last();
        Assert.Equal(1, (int)next["level"]!);
        Assert.True((int)next["xp"]! < 100);
    });

    [Fact]
    public void RateLimited_NoPushWithinTheCooldown() => WithFreshInstall(async () =>
    {
        var (wire, sync, _) = SignIn("u1", L40Profile("u1"));
        wire.SyncStatus = (HttpStatusCode)429;
        Assert.True(await AccountSeed.LoadProfileAsync());
        Assert.Single(wire.Syncs);

        wire.SyncStatus = HttpStatusCode.OK;
        sync.UtcNow = () => T0.AddSeconds(10);
        Assert.False(await sync.PushAsync("level-up"));
        Assert.Single(wire.Syncs);
        sync.UtcNow = () => T0.AddSeconds(31);
        Assert.True(await sync.PushAsync("level-up"));
        Assert.Equal(2, wire.Syncs.Count());
    });

    [Fact]
    public void Heartbeat_SendsWpfsFourFields() => WithFreshInstall(async () =>
    {
        var (wire, sync, _) = SignIn("u1", profile: null);
        var previous = ActivityIdleTracker.Current;
        ActivityIdleTracker.Current = null;   // no tracker yet reads as active, as WPF's null App.ActivityTracker
        try { Assert.True(await sync.HeartbeatAsync()); }
        finally { ActivityIdleTracker.Current = previous; }
        JObject body;
        lock (wire.Seen) body = wire.Seen.Single(r => r.Path == "POST /v2/user/heartbeat").Body!;
        Assert.Equal(new[] { "unified_id", "is_active", "in_session", "app_version" }, body.Properties().Select(p => p.Name));
        Assert.Equal("u1", (string?)body["unified_id"]);
        Assert.True((bool)body["is_active"]!);
        Assert.True((bool)body["in_session"]!);                  // the SessionRunner seam says running
        Assert.Equal(CoreReleaseContent.AppVersion, (string?)body["app_version"]);
    });

    [Fact]
    public void Logout_ClearsProgression_AndTheNextAccountDoesNotInheritXp() => WithFreshInstall(async () =>
    {
        var (wire, _, _) = SignIn("u1", L40Profile("u1"));
        Assert.True(await AccountSeed.LoadProfileAsync());
        Assert.Equal(40, CoreSettings.Current.PlayerLevel);

        await AccountSeed.Logout();
        Assert.Equal(1, CoreSettings.Current.PlayerLevel);
        Assert.Equal(0, CoreSettings.Current.PlayerXP);
        Assert.Equal(0, CoreSettings.Current.LastConfirmedServerXp);

        var second = """{"user":{"unified_id":"u2","level":2,"xp":900,"current_season":"2026-08"}}""";
        SignIn("u2", second, wire);
        Assert.True(await AccountSeed.LoadProfileAsync());
        var body = wire.Syncs.Last();
        Assert.Equal("u2", (string?)body["unified_id"]);
        Assert.Equal(900, (int)body["xp"]!);
        Assert.Equal(2, (int)body["level"]!);
    });

    [Fact]
    public void SigningInAsADifferentAccount_ClearsTheLastOnesProgression_BeforeTheFirstPush() => WithFreshInstall(async () =>
    {
        var s = CoreSettings.Current;
        var (wire, _, _) = SignIn("uA", profile: null);
        (s.PlayerLevel, s.PlayerXP, s.HighestLevelEver) = (40, 500, 40);   // account A's progression, still in settings
        wire.Profile = """{"user":{"unified_id":"uB","level":2,"xp":900,"current_season":"2026-08","achievements":["b_only"]}}""";
        await AvaloniaTestDispatcher.RunAsync(async () =>
        {
            if (global::Avalonia.Application.Current is null)
                global::Avalonia.AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                    .UseSkia().UseHeadless(new global::Avalonia.Headless.AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            var dialog = new global::ConditioningControlPanel.Avalonia.Views.Dialogs.LoginDialog();
            dialog.Succeed(new V2AuthService.V2User { UnifiedId = "uB", Level = 2, Xp = 900 }, "tok", null, false);
            await dialog.ProfileLoad;
        });
        var body = Assert.Single(wire.Syncs);
        Assert.Equal("uB", (string?)body["unified_id"]);
        Assert.Equal(900, (int)body["xp"]!);
        Assert.Equal(2, (int)body["level"]!);
        Assert.Equal(new[] { "b_only" }, body["achievements"]!.Values<string>());
    });

    [Fact]
    public void Logout_WaitsForAnInFlightPush_ThenClears() => WithFreshInstall(async () =>
    {
        var (wire, sync, _) = SignIn("u1", L40Profile("u1"));
        Assert.True(await AccountSeed.LoadProfileAsync());
        wire.Hold = new TaskCompletionSource();
        sync.UtcNow = () => T0.AddSeconds(31);
        var push = sync.PushAsync("level-up");
        var logout = AccountSeed.Logout();
        await Task.Delay(300);
        Assert.False(logout.IsCompleted);                        // waiting on the push, not skipping it
        wire.Hold.SetResult();
        Assert.True(await push);
        await logout;
        Assert.Equal((1, 0.0), (CoreSettings.Current.PlayerLevel, CoreSettings.Current.PlayerXP));
    });

    [Fact]
    public void AResponseArrivingAfterTheAccountChanged_IsNotApplied() => WithFreshInstall(async () =>
    {
        var (wire, sync, _) = SignIn("u1", L40Profile("u1"));
        Assert.True(await AccountSeed.LoadProfileAsync());
        var s = CoreSettings.Current;
        wire.Hold = new TaskCompletionSource();
        wire.SyncReply = """{"success":true,"user":{"level":90,"xp":9000000,"current_season":"2026-08"}}""";
        sync.UtcNow = () => T0.AddSeconds(31);
        var push = sync.PushAsync("level-up");
        sync.Reset();                                             // a logout that did not wait (the 5 s bound ran out)
        ProgressionClear.Apply(s, clearMigration: true);
        (s.UnifiedId, s.CurrentSeason) = ("u2", "2026-08");
        wire.Hold.SetResult();
        Assert.False(await push);
        Assert.Equal(1, s.PlayerLevel);
    });

    [Fact]
    public void AProfileWithoutAchievements_SendsNoAchievementsKey() => WithFreshInstall(async () =>
    {
        var (wire, _, local) = SignIn("u1", """{"user":{"unified_id":"u1","level":2,"xp":900,"current_season":"2026-08"}}""");
        local.Add("linux_only");
        Assert.True(await AccountSeed.LoadProfileAsync());
        Assert.Null(Assert.Single(wire.Syncs)["achievements"]);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReadProgressNotification_PrecedesThePushOnlyWhenProgressChanged(bool changed) => WithFreshInstall(async () =>
    {
        // WPF ProfileSyncService RaiseProfileLoadedIfProgressionChanged("read-before-write"): a read that
        // moved level or XP repaints before the push answers, even when that push then fails.
        var profile = changed ? L40Profile("u1")
            : """{"user":{"unified_id":"u1","level":1,"xp":0,"current_season":"2026-08"}}""";
        var (wire, _, _) = SignIn("u1", profile);
        wire.SyncStatus = (HttpStatusCode)429;
        var hold = wire.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var notifications = 0;
        void OnLoaded() => notifications++;
        AccountSeed.ProfileLoaded += OnLoaded;
        try
        {
            var loading = AccountSeed.LoadProfileAsync();
            await wire.SyncSeen.Task.WaitAsync(TimeSpan.FromSeconds(15));
            Assert.Equal(changed ? 1 : 0, notifications);
            hold.SetResult();
            Assert.True(await loading);
            Assert.Equal(changed ? 2 : 1, notifications); // plus the load's own notification
        }
        finally
        {
            hold.TrySetResult();
            AccountSeed.ProfileLoaded -= OnLoaded;
        }
    });

    [Fact]
    public void AFailedSync_BacksOff_UntilTheDelayOrANewToken() => WithFreshInstall(async () =>
    {
        // release/6.11.5 (WPF ProfileSyncService.NoteSyncFailureForBackoff): a refused sync no longer
        // leaves the door open for every trigger; 30 s first, reopened at once by a new token.
        var (wire, sync, _) = SignIn("u1", L40Profile("u1"));
        wire.SyncStatus = HttpStatusCode.InternalServerError;
        Assert.True(await AccountSeed.LoadProfileAsync());
        Assert.Single(wire.Syncs);
        wire.SyncStatus = HttpStatusCode.OK;
        sync.UtcNow = () => T0.AddSeconds(10);
        Assert.False(await sync.PushAsync("level-up"));
        Assert.Single(wire.Syncs);
        CoreSettings.Current.AuthToken = "tok-2";
        Assert.True(await sync.PushAsync("level-up"));
        Assert.Equal(2, wire.Syncs.Count());
    });

    [Fact]
    public void AClockSkewRefusal_LearnsTheServerClock_AndResignsOnce() => WithFreshInstall(async () =>
    {
        var (wire, sync, _) = SignIn("u1", L40Profile("u1"));
        var server = DateTimeOffset.UtcNow.AddHours(1);
        wire.Next.Enqueue((HttpStatusCode.Forbidden,
            $"{{\"reason\":\"clock_skew\",\"server_time\":{server.ToUnixTimeMilliseconds()}}}"));
        try
        {
            Assert.True(await AccountSeed.LoadProfileAsync());
            Assert.Equal(2, wire.Syncs.Count());
            Assert.InRange(ServerClock.Offset.TotalMinutes, 59, 61);
        }
        finally { ServerClock.ResetForTests(); }
    });

    [Fact]
    public void AnUnhandled409_CoolsDown() => WithFreshInstall(async () =>
    {
        var (wire, sync, _) = SignIn("u1", L40Profile("u1"));
        wire.SyncStatus = HttpStatusCode.Conflict;
        Assert.True(await AccountSeed.LoadProfileAsync());
        sync.UtcNow = () => T0.AddSeconds(10);
        Assert.False(await sync.PushAsync("level-up"));
        Assert.Single(wire.Syncs);
    });

    [Fact]
    public void ProgressionBank_DropsPassiveSourcesOnlyWhileIdle() => WithFreshInstall(() =>
    {
        // WPF ProgressionService.AddXP:69-78 with ActivityTracker's 180 s threshold.
        var s = CoreSettings.Current;
        CoreAccount.UnifiedUserId = "u1";
        var previous = ActivityIdleTracker.Current;
        int? idle = 180;
        var tracker = ActivityIdleTracker.Current = new ActivityIdleTracker(() => idle);
        try
        {
            tracker.Tick();
            foreach (var src in new[] { "Flash", "Subliminal", "BouncingText" }) ProgressionBank.Add(50, src);
            Assert.Equal(0, s.PlayerXP);
            ProgressionBank.Add(50, "Session");
            Assert.Equal(50, s.PlayerXP);
            idle = 0; tracker.Tick();
            ProgressionBank.Add(50, "Flash");
            Assert.Equal(100, s.PlayerXP);
        }
        finally { ActivityIdleTracker.Current = previous; }
        return Task.CompletedTask;
    });

    [Fact]
    public void Heartbeat_IsActiveFollowsTheIdleTracker() => WithFreshInstall(async () =>
    {
        // WPF ProfileSyncService.cs:639: is_active = App.ActivityTracker?.IsIdle != true.
        var (wire, sync, _) = SignIn("u1", null);
        var previous = ActivityIdleTracker.Current;
        int? idle = 0;
        var tracker = ActivityIdleTracker.Current = new ActivityIdleTracker(() => idle);
        try
        {
            tracker.Tick();
            Assert.True(await sync.HeartbeatAsync());
            idle = 180; tracker.Tick();
            Assert.True(await sync.HeartbeatAsync());
            List<JObject> beats;
            lock (wire.Seen) beats = wire.Seen.Where(r => r.Path == "POST /v2/user/heartbeat").Select(r => r.Body!).ToList();
            Assert.Equal(new[] { true, false }, beats.Select(b => (bool)b["is_active"]!));
            Assert.All(beats, b => Assert.True((bool)b["in_session"]!));   // the session flag is untouched by idle
            Assert.All(beats, b => Assert.Equal("u1", (string?)b["unified_id"]));
        }
        finally { ActivityIdleTracker.Current = previous; }
    });

    [Fact]
    public void ProgressionBank_GatesOnLogin_LevelsUp_AndRaisesLevelUp() => WithFreshInstall(() =>
    {
        var s = CoreSettings.Current;
        var levels = new List<int>();
        void OnLevel(int l) => levels.Add(l);
        ProgressionBank.LevelUp += OnLevel;
        try
        {
            ProgressionBank.Add(5000, "Session");                // signed out: nothing banked
            Assert.Equal((1, 0.0), (s.PlayerLevel, s.PlayerXP));

            CoreAccount.UnifiedUserId = "u1";
            var cost = XpCurve.GetXPForLevel(1, ProfileAdopt.Epoch(s)) + XpCurve.GetXPForLevel(2, ProfileAdopt.Epoch(s));
            ProgressionBank.Add(cost + 5, "Session");
            Assert.Equal(3, s.PlayerLevel);
            Assert.Equal(5, s.PlayerXP, 3);
            Assert.Equal(3, s.HighestLevelEver);
            Assert.Equal(new[] { 2, 3 }, levels);
        }
        finally { ProgressionBank.LevelUp -= OnLevel; }
        return Task.CompletedTask;
    });

    [Fact]
    public void LevelUp_ThroughProgressionBank_UnlocksTheLevelMilestone_ViaTheAppSeed() => WithFreshInstall(() =>
    {
        var s = CoreSettings.Current;
        var dir = System.IO.Directory.CreateTempSubdirectory("ccp-ach-seed-").FullName;
        var engine = new AchievementEngine(new AchievementStore(System.IO.Path.Combine(dir, "achievements.json")));
        s.PlayerLevel = 9;
        var popups = 0;
        engine.Unlocked += (_, _) => popups++;
        var hook = ConditioningControlPanel.Avalonia.App.SeedLevelAchievements(engine);
        try
        {
            Assert.False(engine.Progress.IsUnlocked("plastic_initiation"));   // retroactive check at 9: nothing
            CoreAccount.UnifiedUserId = "u1";
            ProgressionBank.Add(XpCurve.GetXPForLevel(9, ProfileAdopt.Epoch(s)) + 1, "Session");
            Assert.Equal(10, s.PlayerLevel);
            Assert.True(engine.Progress.IsUnlocked("plastic_initiation"));
            Assert.Equal(1, popups);                                           // a real level-up celebrates
        }
        finally { ProgressionBank.LevelUp -= hook; System.IO.Directory.Delete(dir, recursive: true); }
        return Task.CompletedTask;
    });
}
