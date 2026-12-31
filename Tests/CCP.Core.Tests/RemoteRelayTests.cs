using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Models;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>Core RemoteRelay against a fake relay: no network. Rules from WPF RemoteControlService.</summary>
[Collection(SessionStatics.Name)]
public sealed class RemoteRelayTests
{
    [Fact]
    public async Task SessionStartedIsRaisedOnlyAfterSuccessfulStart()
    {
        var f = new FakeRelay();
        using var r = Relay(f);
        var started = typeof(RemoteRelay).GetEvent("SessionStarted");
        Assert.NotNull(started);
        var calls = 0;
        EventHandler handler = (_, _) => { Assert.True(r.IsActive); calls++; };
        started!.AddEventHandler(r, handler);
        f.Answer = _ => Json(HttpStatusCode.Forbidden, "{}");
        Assert.Null(await r.StartAsync("full"));
        Assert.Equal(0, calls);
        f.Answer = _ => Json(HttpStatusCode.OK, "{\"code\":\"ABC123\"}");
        Assert.Equal("ABC123", await r.StartAsync("full"));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task Status_advertises_only_available_signal_and_brain_drain_capabilities()
    {
        var saved = CoreEngine.StartBrainDrain;
        try
        {
            var f = new FakeRelay();
            using var r = Relay(f);
            await r.StartAsync("full");
            foreach (var available in new[] { false, true })
            {
                CoreEngine.StartBrainDrain = available ? () => { } : null;
                await r.PushStatusNowAsync();
                var caps = f.Seen.Last(x => x.Path == "/v2/remote/status").Body["caps"]!.ToObject<string[]>()!;
                Assert.Equal(available ? new[] { "haptic_pattern", "haptic_level", "signal", "screen", "brain_drain" }
                                       : new[] { "haptic_pattern", "haptic_level", "signal", "screen" }, caps);
            }
        }
        finally { CoreEngine.StartBrainDrain = saved; }
    }

    /// <summary>Row B142: another controller takes over between two polls. The wearer hears about it and the clock
    /// starts again, without the connect event that restarts overlays.</summary>
    [Fact]
    public async Task AnotherControllerTakingOverIsAnnouncedWithoutAConnect()
    {
        var f = new FakeRelay();
        using var r = Relay(f);
        await r.StartAsync("full");
        int swaps = 0, connects = 0;
        r.ControllerSwapped += (_, _) => { Assert.Equal("Second", r.ControllerName); swaps++; };
        r.ControllerConnectedChanged += (_, _) => connects++;
        async Task Say(string name) { Poll(f, "{\"controller_connected\":true,\"controller_name\":\"" + name + "\"}"); await r.PollOnceAsync(); }
        await Say("First");
        await Say("First");
        Assert.Equal((0, 1), (swaps, connects));
        await Say("Second");
        Assert.Equal((1, 1), (swaps, connects));
        await Say("");
        await Say("Second");
        Assert.Equal(1, connects);
        Assert.Equal(1, swaps);
    }

    // WPF RemoteControlService.cs:1476/:1488 dispatch; :980 panic/session end stop and re-arm on the saved
    // switch; :1159 a leave only cancels pulses; :1020/:1179 every card closes; :964/:1154 over the wearer's own
    // run neither touches autonomy nor the cards; :921 the status lists a running autonomy.
    [Fact]
    public async Task Remote_autonomy_and_lock_card_route_to_the_head_and_each_teardown_does_what_WPF_does()
    {
        var s = CoreSettings.Current;
        var saved = (RemoteCommands.AutonomyCommand, RemoteCommands.CancelAutonomyPulses, CoreLockCard.ShowHandler,
            CoreLockCard.CloseAllHandler, s.AutonomyModeEnabled, s.StrictLockEnabled, s.PanicKeyEnabled,
            RemoteCommands.AutonomyRunning, s.AudioOnlySession, s.TotalSessions, s.FlashEnabled, s.LockCardEnabled);
        var log = new List<string>();
        try
        {
            (RemoteCommands.AutonomyCommand, CoreLockCard.ShowHandler) = (null, null);
            foreach (var a in new[] { "start_autonomy", "stop_autonomy", "trigger_lock_card" })
                Assert.Equal(RemoteCommands.NotOnThisBuild, RemoteCommands.Execute(a, null));

            RemoteCommands.AutonomyCommand = on => { log.Add(on ? "start" : "stop"); return true; };
            RemoteCommands.CancelAutonomyPulses = () => log.Add("pulses");
            CoreLockCard.ShowHandler = test => log.Add(test ? "test card" : "card");
            CoreLockCard.CloseAllHandler = () => log.Add("close");
            Assert.Null(RemoteCommands.Execute("start_autonomy", null));
            Assert.Null(RemoteCommands.Execute("stop_autonomy", null));
            Assert.Null(RemoteCommands.Execute("trigger_lock_card", null));
            Assert.Equal(new[] { "start", "stop", "card" }, log);

            log.Clear();
            RemoteCommands.StopEffects(false);   // the controller left: autonomy keeps running
            Assert.Equal(new[] { "pulses", "close" }, log);

            s.AutonomyModeEnabled = true;
            log.Clear();
            Assert.Null(RemoteCommands.Execute("trigger_panic", null));
            Assert.Equal(new[] { "pulses", "stop", "start", "close" }, log);
            s.AutonomyModeEnabled = false;
            log.Clear();
            Assert.Null(RemoteCommands.Execute("trigger_panic", null));
            Assert.Equal(new[] { "pulses", "stop", "close" }, log);
            // A head that seeds the panic stop ends Takeover there instead of re-arming it (owner 2026-12-02).
            s.AutonomyModeEnabled = true;
            log.Clear();
            RemoteCommands.AutonomyPanicStop = () => log.Add("panic stop");
            try { Assert.Null(RemoteCommands.Execute("trigger_panic", null)); }
            finally { RemoteCommands.AutonomyPanicStop = null; }
            Assert.Equal(new[] { "panic stop", "close" }, log);

            s.AutonomyModeEnabled = true;
            var f = new FakeRelay();
            using var r = Relay(f);
            await r.StartAsync("full");
            foreach (var on in new[] { true, false })
            {
                RemoteCommands.AutonomyRunning = () => on;
                await r.PushStatusNowAsync();
                var services = f.Seen.Last(x => x.Path == "/v2/remote/status").Body["active_services"]!.ToObject<string[]>()!;
                Assert.Equal(on, services.Contains("autonomy"));
            }
            log.Clear();
            f.Answer = _ => Json(HttpStatusCode.NotFound, "{}");
            await r.PollOnceAsync();   // the session ended
            Assert.False(r.IsActive);
            Assert.Equal(new[] { "pulses", "stop", "start" }, log);

            // The wearer's own run (WPF LeavesLocalRun, ReleaseRemoteHoldings :1125): a leave and a session end
            // leave its services, autonomy and cards alone. Flash off: armed, but never ticks.
            (s.AudioOnlySession, s.FlashEnabled, s.LockCardEnabled) = (true, false, true);
            CoreEngine.Start();
            CoreFlash.Start();
            LockCardScheduler.Instance.Start();
            log.Clear();
            RemoteCommands.StopEffects(false);
            var f2 = new FakeRelay();
            using var r2 = Relay(f2);
            await r2.StartAsync("full");
            f2.Answer = _ => Json(HttpStatusCode.NotFound, "{}");
            await r2.PollOnceAsync();
            Assert.False(r2.IsActive);
            Assert.Empty(log);
            Assert.True(CoreFlash.IsRunning);
            Assert.True(LockCardScheduler.Instance.IsRunning);
            Assert.Null(RemoteCommands.Execute("trigger_panic", null));   // panic still tears it all down
            Assert.Equal(new[] { "pulses", "stop", "start", "close" }, log);

            RemoteCommands.AutonomyCommand = _ => false;   // the shell refused: switch, consent or entitlement
            Assert.Equal(RemoteCommands.AutonomyOff, RemoteCommands.Execute("start_autonomy", null));
        }
        finally
        {
            CoreEngine.Stop();
            CoreFlash.Stop();
            LockCardScheduler.Instance.Stop();
            ConditioningControlPanel.Services.Remote.RemoteWearer.Drop();
            (RemoteCommands.AutonomyCommand, RemoteCommands.CancelAutonomyPulses, CoreLockCard.ShowHandler,
                CoreLockCard.CloseAllHandler, s.AutonomyModeEnabled, s.StrictLockEnabled, s.PanicKeyEnabled,
                RemoteCommands.AutonomyRunning, s.AudioOnlySession, s.TotalSessions, s.FlashEnabled, s.LockCardEnabled) = saved;
        }
    }

    [Fact]
    public async Task StartingTwicePreservesTheOriginalSessionAndExitPostsOnce()
    {
        var f = new FakeRelay();
        using var r = Relay(f);
        f.Hold = true;
        var first = r.StartAsync("light");
        Assert.Same(first, r.StartAsync("light"));
        f.Ready.TrySetResult();
        var code = await first;
        Assert.NotNull(code);
        Assert.Equal(code, await r.StartAsync("full"));
        Assert.Equal("light", r.Tier);
        Assert.Single(f.Seen.Where(x => x.Path == "/v2/remote/start"));
        await Task.WhenAll(r.NotifyExitOnce(), r.NotifyExitOnce());
        Assert.Single(f.Seen.Where(x => x.Path == "/v2/remote/stop"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Stopping_releases_a_stalled_poll_so_the_next_controller_is_seen(bool ignoreCancellation)
    {
        var f = new FakeRelay { IgnoreCancellation = ignoreCancellation };
        using var r = Relay(f);
        Assert.NotNull(await r.StartAsync("light"));
        f.Hold = true;
        var stalled = r.PollOnceAsync();
        f.Hold = false;
        try
        {
            Assert.False(stalled.IsCompleted);
            await r.StopAsync();
            if (!ignoreCancellation) await stalled.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.NotNull(await r.StartAsync("light"));
            Poll(f, """{"controller_connected":true}""");
            await r.PollOnceAsync();
            Assert.True(r.ControllerConnected);
        }
        finally
        {
            f.Ready.TrySetResult();
            await stalled.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    [Fact]
    public async Task A_late_rate_limit_cannot_suppress_status_for_a_replacement_session()
    {
        var f = new FakeRelay();
        using var r = Relay(f);
        Assert.NotNull(await r.StartAsync("light"));
        var normal = f.Answer;
        f.Answer = path => path == "/v2/remote/status" ? Json(HttpStatusCode.TooManyRequests, "{}") : normal(path);
        f.IgnoreCancellation = f.Hold = true;
        var pending = r.PushStatusNowAsync();
        f.Hold = false;
        try
        {
            Assert.False(pending.IsCompleted);
            await r.StopAsync();
            Assert.NotNull(await r.StartAsync("light"));
            f.Ready.TrySetResult();
            await pending;
            f.Answer = normal;
            await r.PushStatusNowAsync();
            Assert.Equal(2, f.Seen.Count(x => x.Path == "/v2/remote/status"));
        }
        finally { f.Ready.TrySetResult(); }
    }

    [Fact]
    public async Task Changing_accounts_during_a_poll_drops_commands_and_ends_only_the_old_local_session()
    {
        var uid = "first";
        var f = new FakeRelay();
        using var relay = new RemoteRelay(() => "tok", () => uid, "9.9.9",
            (action, _) => { _ran.Add(action); return null; }, force => _stops.Add(force), f) { AutoPoll = false };
        Assert.NotNull(await relay.StartAsync("light"));
        Poll(f, """{"controller_connected":true,"commands":[{"id":"one","action":"start_flash"}]}""");
        f.Hold = true;
        var pending = relay.PollOnceAsync();
        uid = "second";
        f.Ready.TrySetResult();
        await pending;
        Assert.False(relay.IsActive);
        Assert.False(relay.ControllerConnected);
        Assert.Empty(_ran);
        Assert.Single(_stops);
        Assert.Equal(new[] { "/v2/remote/start", "/v2/remote/poll" }, f.Seen.Select(x => x.Path));
    }

    [Theory]
    [InlineData("poll")]
    [InlineData("status")]
    [InlineData("signal")]
    [InlineData("emote")]
    [InlineData("directory")]
    [InlineData("exit")]
    [InlineData("stop")]
    public async Task A_relay_never_sends_for_the_account_that_replaced_its_owner(string operation)
    {
        var uid = "first";
        var f = new FakeRelay();
        using var relay = new RemoteRelay(() => "tok", () => uid, "9.9.9", (_, _) => null, _ => { }, f) { AutoPoll = false };
        Assert.NotNull(await relay.StartAsync("light"));
        uid = "second";
        Assert.Null(await relay.StartAsync("full"));
        switch (operation)
        {
            case "poll": await relay.PollOnceAsync(); break;
            case "status": await relay.PushStatusNowAsync(); break;
            case "signal": Assert.False(await relay.SendSignalAsync("more")); break;
            case "emote": Assert.False((await relay.SendEmoteAsync("test", "", "preset")).ok); break;
            case "directory": Assert.False(await relay.OptInToDirectoryAsync(null, "")); break;
            case "exit": await relay.NotifyExitOnce(); break;
            case "stop": await relay.StopAsync(); break;
        }
        await relay.StopAsync();
        Assert.False(relay.IsActive);
        Assert.Equal("/v2/remote/start", Assert.Single(f.Seen).Path);
    }

    [Fact]
    public async Task An_account_change_during_UI_dispatch_drops_even_a_stop_command_and_its_notification()
    {
        var saved = CoreDispatch.InvokeProvider;
        var uid = "first";
        var f = new FakeRelay();
        using var relay = new RemoteRelay(() => "tok", () => uid, "9.9.9",
            (action, _) => { _ran.Add(action); return null; }, _ => { }, f) { AutoPoll = false };
        var notifications = 0;
        relay.CommandReceived += (_, _) => notifications++;
        try
        {
            Assert.NotNull(await relay.StartAsync("light"));
            Poll(f, """{"controller_connected":true,"commands":[{"id":"one","action":"stop_flash"}]}""");
            CoreDispatch.InvokeProvider = (fn, _) =>
            {
                CoreDispatch.InvokeProvider = saved;
                uid = "second";
                return (true, fn());
            };
            await relay.PollOnceAsync();
            Assert.False(relay.IsActive);
            Assert.Empty(_ran);
            Assert.Equal(0, notifications);
            Assert.Equal(new[] { "/v2/remote/start", "/v2/remote/poll" }, f.Seen.Select(x => x.Path));
        }
        finally { CoreDispatch.InvokeProvider = saved; }
    }

    [Fact]
    public async Task ExpiredPollCannotCloseAReplacementSession()
    {
        var f = new FakeRelay();
        using var r = Relay(f);
        var normal = f.Answer;
        f.Answer = path => path == "/v2/remote/poll" ? Json(HttpStatusCode.NotFound, "{}") : normal(path);
        await r.StartAsync("full");
        f.Hold = true;
        var poll = r.PollOnceAsync();
        f.Hold = false;
        await r.StopAsync();
        Assert.NotNull(await r.StartAsync("light"));
        f.Ready.TrySetResult();
        await poll;
        Assert.True(r.IsActive);
        Assert.Equal("light", r.Tier);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RestartWaitsForPostedWearerCleanupEvenAfterServerExpiry(bool expired)
    {
        var saved = (CoreDispatch.InvokeProvider, CoreDispatch.PostProvider);
        var f = new FakeRelay();
        using var r = Relay(f);
        var normal = f.Answer;
        f.Answer = path => path == "/v2/remote/poll" ? Json(HttpStatusCode.NotFound, "{}") : normal(path);
        Assert.NotNull(await r.StartAsync("full"));
        var posted = new List<Action>();
        Func<object?>? lateInvoke = null;
        try
        {
            CoreDispatch.InvokeProvider = (fn, _) => { lateInvoke = fn; return (false, null); };
            CoreDispatch.PostProvider = posted.Add;
            if (expired) await r.PollOnceAsync();
            else await r.StopAsync();
            Assert.False(r.IsActive);
            var restart = r.StartAsync("light");
            Assert.False(restart.IsCompleted);
            Assert.Single(f.Seen.Where(x => x.Path == "/v2/remote/start"));
            Assert.Equal(expired ? 0 : 1, f.Seen.Count(x => x.Path == "/v2/remote/stop"));
            (CoreDispatch.InvokeProvider, CoreDispatch.PostProvider) = saved;
            Assert.Single(posted)();
            Assert.NotNull(await restart);
            lateInvoke!();
            Assert.Single(_stops);
            Assert.True(r.IsActive);
            Assert.Equal("light", r.Tier);
        }
        finally { (CoreDispatch.InvokeProvider, CoreDispatch.PostProvider) = saved; }
    }

    [Fact]
    public async Task CancelledFullStartCannotOpenFeedsOrBecomeTheNextLightSession()
    {
        var f = new FakeRelay { Hold = true };
        using var r = Relay(f);
        var started = new List<string?>();
        r.SessionStarted += (_, _) => started.Add(r.Tier);
        var pending = r.StartAsync("full");
        var stop = r.StopAsync();
        var light = r.StartAsync("light");
        Assert.False(r.IsActive);
        f.Ready.TrySetResult();
        Assert.Null(await pending);
        await stop;
        Assert.NotNull(await light);
        Assert.Equal("light", Assert.Single(started));
        Assert.Equal(new[] { "/v2/remote/start", "/v2/remote/stop", "/v2/remote/start" }, f.Seen.Select(x => x.Path));
    }

    [Fact]
    public async Task SlowRelayStopCannotKeepTheSessionActiveOrOvertakeARestart()
    {
        var f = new FakeRelay();
        using var r = Relay(f);
        Assert.NotNull(await r.StartAsync("light"));
        f.Hold = true;
        var stop = r.StopAsync();
        Assert.False(r.IsActive);
        var restart = r.StartAsync("full");
        Assert.False(restart.IsCompleted);
        f.Ready.TrySetResult();
        await stop;
        Assert.NotNull(await restart);
        Assert.Equal("full", r.Tier);
    }

    private sealed class FakeRelay : HttpMessageHandler
    {
        public bool Hold;
        public bool IgnoreCancellation;
        public readonly TaskCompletionSource Ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly List<(string Path, JObject Body)> Seen = new();
        public Func<string, HttpResponseMessage> Answer = path => path switch
        {
            "/v2/remote/start" => Json(HttpStatusCode.OK, "{\"code\":\"ABC123\"}"),
            _ => Json(HttpStatusCode.OK, "{}"),
        };

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Seen.Add((r.RequestUri!.AbsolutePath, JObject.Parse(await r.Content!.ReadAsStringAsync(ct))));
            if (Hold) await Ready.Task.WaitAsync(IgnoreCancellation ? CancellationToken.None : ct);
            return Answer(r.RequestUri.AbsolutePath);
        }
    }

    private static HttpResponseMessage Json(HttpStatusCode s, string body) => new(s) { Content = new StringContent(body) };

    private readonly List<string> _ran = new();
    private readonly List<bool> _stops = new();

    // RemoteWearer is one static session per app: a test that started a relay and never ended it must not
    // hand a stale snapshot to the next one.
    // Row C84: the assembly's sandbox profile folder is named and never created (RoadmapTestProfile), and the real app
    // creates the profile folder at startup. Without the folder the hand-back record cannot reach disk, and a
    // controller's Strict Lock is then refused (row B146), so each test that lets one land needs the folder first.
    public RemoteRelayTests()
    {
        Directory.CreateDirectory(ConditioningControlPanel.Services.Remote.RemoteWearer.Dir());
        ConditioningControlPanel.Services.Remote.RemoteWearer.Drop();
    }

    [Theory]
    [InlineData(true, false, 1)]
    [InlineData(false, true, 1)]
    [InlineData(false, false, 0)]
    public async Task Remote_browser_video_stops_on_session_end_or_opted_in_disconnect_during_local_run(
        bool endSession, bool stopOnDisconnect, int expectedStops)
    {
        var oldSettings = CoreSettings.ServiceProvider;
        var oldStop = RemoteCommands.StopBrowserVideo;
        var dir = Directory.CreateTempSubdirectory("ccp-remote-video-").FullName;
        var settings = new SettingsService(Path.Combine(dir, "settings.json"));
        settings.Current.AudioOnlySession = true;
        settings.Current.StopEffectsOnRemoteDisconnect = stopOnDisconnect;
        CoreSettings.ServiceProvider = () => settings;
        var stops = 0;
        RemoteCommands.StopBrowserVideo = () => stops++;
        try
        {
            var f = new FakeRelay();
            using var r = new RemoteRelay(() => "tok", () => "uid-1", "9.9.9",
                RemoteCommands.Execute, RemoteCommands.StopEffects, f) { AutoPoll = false };
            CoreEngine.Start(systemInitiated: true);
            Assert.NotNull(await r.StartAsync("full"));
            Poll(f, """{"controller_connected":true}""");
            await r.PollOnceAsync();
            Assert.True(r.ControllerConnected);

            if (endSession) await r.StopAsync();
            else
            {
                Poll(f, """{"controller_connected":false}""");
                await r.PollOnceAsync();
            }

            Assert.False(r.ControllerConnected);
            Assert.Equal(!endSession, r.IsActive);
            Assert.True(CoreEngine.IsRunning);
            Assert.Equal(expectedStops, stops);
        }
        finally
        {
            RemoteCommands.StopBrowserVideo = oldStop;
            CoreEngine.Stop();
            RemoteCommands.ReleaseOverlayStop();
            ConditioningControlPanel.Services.Remote.RemoteWearer.Drop();
            CoreSettings.ServiceProvider = oldSettings;
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    // WPF RemoteEndRule.cs:26-27, EndSessionNow :344: a leash cut over the wearer's own run still cancels the
    // pulses, closes every card (:1020) and stops autonomy, re-armed on the saved switch (:980-985).
    [Fact]
    public async Task Leash_cut_over_a_local_run_closes_cards_and_resets_autonomy()
    {
        var s = CoreSettings.Current;
        var saved = (RemoteCommands.AutonomyCommand, RemoteCommands.CancelAutonomyPulses, CoreLockCard.CloseAllHandler,
            s.AutonomyModeEnabled, s.StrictLockEnabled, s.PanicKeyEnabled, s.AudioOnlySession, s.TotalSessions);
        var log = new List<string>();
        try
        {
            RemoteCommands.AutonomyCommand = on => { log.Add(on ? "start" : "stop"); return true; };
            RemoteCommands.CancelAutonomyPulses = () => log.Add("pulses");
            CoreLockCard.CloseAllHandler = () => log.Add("close");
            (s.AutonomyModeEnabled, s.AudioOnlySession) = (true, true);
            var f = new FakeRelay();
            using var r = new RemoteRelay(() => "tok", () => "uid-1", "9.9.9", RemoteCommands.Execute, RemoteCommands.StopEffects, f) { AutoPoll = false };
            await r.StartAsync("full");
            CoreEngine.Start();
            log.Clear();
            r.EndSessionNow();
            Assert.False(r.IsActive);
            Assert.True(CoreEngine.IsRunning);   // the wearer's engine stays, as WPF
            Assert.Equal(new[] { "pulses", "close", "pulses", "stop", "start" }, log);
        }
        finally
        {
            CoreEngine.Stop();
            ConditioningControlPanel.Services.Remote.RemoteWearer.Drop();
            (RemoteCommands.AutonomyCommand, RemoteCommands.CancelAutonomyPulses, CoreLockCard.CloseAllHandler,
                s.AutonomyModeEnabled, s.StrictLockEnabled, s.PanicKeyEnabled, s.AudioOnlySession, s.TotalSessions) = saved;
        }
    }

    private RemoteRelay Relay(FakeRelay f) => new(() => "tok", () => "uid-1", "9.9.9",
        (a, _) => { _ran.Add(a); return null; }, force => _stops.Add(force), f) { AutoPoll = false };

    private static void Poll(FakeRelay f, string json) =>
        f.Answer = path => path == "/v2/remote/poll" ? Json(HttpStatusCode.OK, json) : Json(HttpStatusCode.OK, "{}");

    [Fact]
    public async Task Stop_signal_forces_local_teardown_even_when_post_fails_and_emote_was_recent()
    {
        var (old, prevLd) = (CoreSettings.ServiceProvider, LockdownService.Current);
        var settings = new SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        LockdownService.Current = null;
        try
        {
            settings.Current.PanicKeyEnabled = true;
            var f = new FakeRelay();
            using var r = Relay(f);
            await r.StartAsync("light");
            Assert.True((await r.SendEmoteAsync("hi", "", "custom")).ok);
            f.Answer = _ => throw new HttpRequestException("offline");
            Assert.False(await r.SendSignalAsync("stop"));
            Assert.Contains(true, _stops);
            var body = f.Seen.Last().Body;
            Assert.Equal("signal", (string?)body["kind"]);
            Assert.Equal("stop", (string?)body["text"]);
        }
        finally { (CoreSettings.ServiceProvider, LockdownService.Current) = (old, prevLd); }
    }

    // Safety (RemoteHudRules.LocalPanicAllowed, VoicePanicReach.PanicKeyRuns): the wearer's Stop is never more
    // permissive than the panic key. Under Lockdown or with the key off it stops the remote's effects only:
    // the session and engine survive and Circe's safety hold stays shut. The signal still goes out.
    [Theory]
    [InlineData(true, true)]    // Lockdown on, panic key on
    [InlineData(false, false)]  // panic key off
    [InlineData(true, false)]
    public async Task Stop_signal_under_Lockdown_or_panic_off_stops_only_the_remote_effects(bool lockdown, bool panicKey)
    {
        var (old, prevLd, oldStopSession, oldRefresh, oldChaster) = (CoreSettings.ServiceProvider, LockdownService.Current,
            RemoteCommands.StopSession, RemoteCommands.RefreshOverlays, ConditioningControlPanel.Services.Safety.PanicChasterHold.Service);
        var (sessionStops, holds) = (0, 0);
        var settings = new SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        var s = settings.Current;
        (s.LockdownForceStrictLock, s.LockdownDisablePanicKey, s.LockdownTripwiresEnabled) = (false, false, false);
        var ld = LockdownService.Current = new LockdownService();
        RemoteCommands.StopSession = () => sessionStops++;
        RemoteCommands.RefreshOverlays = () => { };
        ConditioningControlPanel.Services.Safety.PanicChasterHold.Service = () => { holds++; return null; };
        try
        {
            if (lockdown) ld.Activate(TimeSpan.FromMinutes(30));
            s.PanicKeyEnabled = panicKey;
            Assert.Equal(lockdown, ld.IsActive);
            CoreEngine.Start();
            var f = new FakeRelay();
            using var r = new RemoteRelay(() => "tok", () => "uid-1", "9.9.9", RemoteCommands.Execute, RemoteCommands.StopEffects, f) { AutoPoll = false };
            s.SpiralEnabled = false; await r.StartAsync("light");
            s.StrictLockEnabled = false; Assert.Null(RemoteCommands.Execute("enable_strict_lock", null)); Assert.Null(RemoteCommands.Execute("show_spiral", null));
            CoreFlash.Start(); Assert.True(CoreFlash.IsRunning);
            Assert.True(await r.SendSignalAsync("stop"));
            Assert.True(CoreFlash.IsRunning);
            Assert.False(s.StrictLockEnabled); Assert.False(s.SpiralEnabled);
            Assert.Equal("stop", (string?)f.Seen.Last().Body["text"]);
            Assert.Equal(0, sessionStops);
            Assert.True(CoreEngine.IsRunning);
            Assert.Equal(0, holds);
            Assert.Equal(lockdown, ld.IsActive);
        }
        finally
        {
            ld.Deactivate();
            ld.Dispose();
            CoreEngine.Stop();
            ConditioningControlPanel.Services.Safety.PanicAftermath.EndQuiet();
            ConditioningControlPanel.Services.Remote.RemoteWearer.Drop();
            RemoteCommands.ReleaseOverlayStop();
            (CoreSettings.ServiceProvider, LockdownService.Current, RemoteCommands.StopSession, RemoteCommands.RefreshOverlays,
                ConditioningControlPanel.Services.Safety.PanicChasterHold.Service) = (old, prevLd, oldStopSession, oldRefresh, oldChaster);
        }
    }

    // Row C83 e (rows C67 b and C83): the wearer's Stop with the panic key off goes through the shared hand-back and
    // release. A spiral subscriber that throws there still gives the member's Strict Lock back, turns the panic key back
    // on, repaints the overlays after the throw, and the signal still goes out. The dispatch stand-ins act as the app's:
    // a throw out of Invoke reads as "not completed" and a posted step runs later (run here at once). Row C87: the
    // throw is logged inside the step, so nothing is posted again and each part ran exactly once.
    [Fact]
    public async Task Stop_signal_with_a_throwing_hand_back_still_releases_repaints_and_signals()
    {
        var (old, prevLd, oldRefresh, oldInvoke, oldPost, oldSync) = (CoreSettings.ServiceProvider, LockdownService.Current,
            RemoteCommands.RefreshOverlays, CoreDispatch.InvokeProvider, CoreDispatch.PostProvider, LockdownService.PanicKeyUiSync);
        var settings = new SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        LockdownService.Current = null;
        var s = settings.Current;
        bool thrown = false;
        int repaintsAfterThrow = 0, throws = 0, releases = 0;
        System.ComponentModel.PropertyChangedEventHandler throwOnSpiral = (_, e) =>
        {
            if (e.PropertyName == nameof(AppSettings.SpiralEnabled)) { thrown = true; throws++; throw new InvalidOperationException("stand-in subscriber"); }
        };
        var posted = new List<Action>();
        RemoteCommands.RefreshOverlays = () => { };
        try
        {
            (s.PanicKeyEnabled, s.StrictLockEnabled, s.SpiralEnabled) = (false, false, false);
            var f = new FakeRelay();
            using var r = new RemoteRelay(() => "tok", () => "uid-1", "9.9.9", RemoteCommands.Execute, RemoteCommands.StopEffects, f) { AutoPoll = false };
            await r.StartAsync("light");
            Assert.Null(RemoteCommands.Execute("enable_strict_lock", null));
            Assert.Null(RemoteCommands.Execute("show_spiral", null));
            Assert.True(s.StrictLockEnabled && s.SpiralEnabled);
            RemoteCommands.RefreshOverlays = () => { if (thrown) repaintsAfterThrow++; };
            LockdownService.PanicKeyUiSync = () => releases++;
            CoreDispatch.InvokeProvider = (fn, _) => (true, fn());
            CoreDispatch.PostProvider = a => { posted.Add(a); a(); };
            s.PropertyChanged += throwOnSpiral;
            var generation = RemoteCommands.PanicGeneration;
            Assert.True(await r.SendSignalAsync("stop"));
            s.PropertyChanged -= throwOnSpiral;
            Assert.True(thrown);
            Assert.False(s.StrictLockEnabled);
            Assert.True(s.PanicKeyEnabled);
            Assert.False(s.SpiralEnabled);
            Assert.Equal(1, repaintsAfterThrow);
            Assert.Equal("stop", (string?)f.Seen.Last().Body["text"]);
            Assert.Empty(posted);
            Assert.Equal(1, throws);
            Assert.Equal(1, releases);
            Assert.Equal(generation + 1, RemoteCommands.PanicGeneration);   // the remote haptics stopped once
            Assert.Equal(1, f.Seen.Count(x => x.Path == "/v2/remote/emote" && (string?)x.Body["text"] == "stop"));
        }
        finally
        {
            s.PropertyChanged -= throwOnSpiral;
            ConditioningControlPanel.Services.Remote.RemoteWearer.Drop();
            (CoreSettings.ServiceProvider, LockdownService.Current, RemoteCommands.RefreshOverlays, CoreDispatch.InvokeProvider,
                CoreDispatch.PostProvider, LockdownService.PanicKeyUiSync) = (old, prevLd, oldRefresh, oldInvoke, oldPost, oldSync);
        }
    }

    // Row C87: the wearer's Stop with the panic key on runs the forced stop of the effects. A forced stop that throws is
    // logged inside the step: it runs once, nothing is posted again, and the signal still goes out.
    [Fact]
    public async Task Stop_signal_with_a_throwing_forced_stop_runs_it_once_and_signals()
    {
        var (old, prevLd, oldInvoke, oldPost) = (CoreSettings.ServiceProvider, LockdownService.Current,
            CoreDispatch.InvokeProvider, CoreDispatch.PostProvider);
        var settings = new SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        LockdownService.Current = null;
        var forced = new List<bool>();
        var posted = new List<Action>();
        try
        {
            settings.Current.PanicKeyEnabled = true;
            var f = new FakeRelay();
            using var r = new RemoteRelay(() => "tok", () => "uid-1", "9.9.9", (_, _) => null,
                (bool force, bool _, bool _) => { forced.Add(force); throw new InvalidOperationException("stand-in stop"); }, f) { AutoPoll = false };
            await r.StartAsync("light");
            CoreDispatch.InvokeProvider = (fn, _) => (true, fn());
            CoreDispatch.PostProvider = a => { posted.Add(a); a(); };
            Assert.True(await r.SendSignalAsync("stop"));
            Assert.Equal(new[] { true }, forced);
            Assert.Empty(posted);
            Assert.Equal(1, f.Seen.Count(x => x.Path == "/v2/remote/emote" && (string?)x.Body["text"] == "stop"));
        }
        finally
        {
            ConditioningControlPanel.Services.Remote.RemoteWearer.Drop();
            (CoreSettings.ServiceProvider, LockdownService.Current, CoreDispatch.InvokeProvider, CoreDispatch.PostProvider)
                = (old, prevLd, oldInvoke, oldPost);
        }
    }

    // Row C93: the forced stop of the effects ends in the hand-back of the member's own values. A call before it that
    // throws once (here the session read, the first of them) no longer skips it: the member's Strict Lock, spiral and
    // panic key come back, the record lets the controller's Strict Lock go, the release ran once, and the error still
    // travels on. Two routes: the wearer's Stop with the panic key allowed (the step runs once, nothing is posted again,
    // the signal goes out) and the controller's panic command (the status says "error", as before).
    [Theory]
    [InlineData(false)]   // the wearer's Stop
    [InlineData(true)]    // the controller's trigger_panic
    public async Task Forced_stop_that_throws_before_its_hand_back_still_hands_the_members_values_back(bool controllerPanic)
    {
        var (old, prevLd, oldRefresh, oldInvoke, oldPost, oldSync, oldSession, oldStopSession, oldChaster) = (CoreSettings.ServiceProvider,
            LockdownService.Current, RemoteCommands.RefreshOverlays, CoreDispatch.InvokeProvider, CoreDispatch.PostProvider,
            LockdownService.PanicKeyUiSync, RemoteCommands.IsSessionRemoteStarted, RemoteCommands.StopSession,
            ConditioningControlPanel.Services.Safety.PanicChasterHold.Service);
        var settings = new SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        LockdownService.Current = null;
        var s = settings.Current;
        int sessionReads = 0, releases = 0;
        var posted = new List<Action>();
        RemoteCommands.RefreshOverlays = () => { };
        RemoteCommands.StopSession = () => { };
        ConditioningControlPanel.Services.Safety.PanicChasterHold.Service = () => null;
        try
        {
            (s.PanicKeyEnabled, s.StrictLockEnabled, s.SpiralEnabled) = (true, false, false);
            var f = new FakeRelay();
            using var r = new RemoteRelay(() => "tok", () => "uid-1", "9.9.9", RemoteCommands.Execute, RemoteCommands.StopEffects, f) { AutoPoll = false };
            await r.StartAsync("full");
            Assert.Null(RemoteCommands.Execute("enable_strict_lock", null));
            Assert.Null(RemoteCommands.Execute("show_spiral", null));
            Assert.True(s.StrictLockEnabled && s.SpiralEnabled);
            Assert.True(ConditioningControlPanel.Services.Remote.RemoteWearer.ControllerStrictLock());
            RemoteCommands.IsSessionRemoteStarted = () =>
            {
                if (sessionReads++ == 0) throw new InvalidOperationException("stand-in session read");
                return false;
            };
            LockdownService.PanicKeyUiSync = () => releases++;
            CoreDispatch.InvokeProvider = (fn, _) => (true, fn());
            CoreDispatch.PostProvider = a => { posted.Add(a); a(); };
            if (controllerPanic)
            {
                Poll(f, Cmd("1", "trigger_panic"));
                await r.PollOnceAsync();
                var status = f.Seen.Last(x => x.Path == "/v2/remote/status").Body["last_executed"]!;
                Assert.Equal("fail", (string?)status["status"]);
                Assert.Equal("error", (string?)status["reason"]);
            }
            else
            {
                Assert.True(await r.SendSignalAsync("stop"));
                Assert.Empty(posted);
                Assert.Equal(1, f.Seen.Count(x => x.Path == "/v2/remote/emote" && (string?)x.Body["text"] == "stop"));
            }
            Assert.Equal(1, sessionReads);   // the forced stop ran once
            Assert.False(s.StrictLockEnabled);
            Assert.False(s.SpiralEnabled);
            Assert.True(s.PanicKeyEnabled);
            Assert.Null(ConditioningControlPanel.Services.Remote.RemoteWearer.ControllerStrictLock());
            Assert.Equal(1, releases);
        }
        finally
        {
            ConditioningControlPanel.Services.Safety.PanicAftermath.EndQuiet();
            ConditioningControlPanel.Services.Remote.RemoteWearer.Drop();
            RemoteCommands.ReleaseOverlayStop();
            (CoreSettings.ServiceProvider, LockdownService.Current, RemoteCommands.RefreshOverlays, CoreDispatch.InvokeProvider,
                CoreDispatch.PostProvider, LockdownService.PanicKeyUiSync, RemoteCommands.IsSessionRemoteStarted, RemoteCommands.StopSession,
                ConditioningControlPanel.Services.Safety.PanicChasterHold.Service)
                = (old, prevLd, oldRefresh, oldInvoke, oldPost, oldSync, oldSession, oldStopSession, oldChaster);
        }
    }

    // Row C116: a GUARD of the forced stop, not proof of a fix (it passed before any fix of the rows around it). A toy that
    // plays is stopped through the real stop method, and the panic counter moves exactly once, on both routes: the wearer's
    // Stop with the panic key on and the controller's trigger_panic. The hand-back's spiral subscriber throws once (its
    // value has landed), so it also keeps the member's Strict Lock, spiral and panic key coming back when the hand-back
    // throws, and the controller's panic answering "fail" when the throw comes from the hand-back. Its text is row C107's, at
    // 3024d2d71a. Row C127: since row C119 the forced branch stops the toy twice (a first stop without the counter, then the
    // counted one), so it fails when both are deleted, or when the toy stop is moved after the hand-back (the toy is read at
    // the moment the hand-back's subscriber fires). On the controller's route the panic key is off before the panic, so the
    // hand-back must turn it on; the wearer's Stop takes the forced stop only with the key on, so there it can only stay on.
    // The panic counters are put back at the end.
    [Theory]
    [InlineData(false)]   // the wearer's Stop
    [InlineData(true)]    // the controller's trigger_panic
    public async Task Forced_stop_guard_a_playing_toy_stops_and_the_panic_counter_moves_once_on_both_routes(bool controllerPanic)
    {
        var (old, prevLd, oldRefresh, oldInvoke, oldPost, oldSync, oldStopSession, oldChaster, oldHaptics) = (CoreSettings.ServiceProvider,
            LockdownService.Current, RemoteCommands.RefreshOverlays, CoreDispatch.InvokeProvider, CoreDispatch.PostProvider,
            LockdownService.PanicKeyUiSync, RemoteCommands.StopSession,
            ConditioningControlPanel.Services.Safety.PanicChasterHold.Service, RemoteCommands.RemoteHaptics);
        var counters = ReadPanicCounters();
        var settings = new SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        LockdownService.Current = null;
        var s = settings.Current;
        int throws = 0, releases = 0;
        bool? playingAtHandBack = null;
        var posted = new List<Action>();
        RemoteCommands.RefreshOverlays = () => { };
        RemoteCommands.StopSession = () => { };
        ConditioningControlPanel.Services.Safety.PanicChasterHold.Service = () => null;
        var levels = new List<double>();
        RemoteCommands.RemoteHaptics = new ConditioningControlPanel.Services.Remote.CoreRemoteHapticDriver(() => RemoteCommands.EasyFactor, new PopQuizSchedulerTests.FakeClock())
        { Sink = steps => { levels.Add(steps[0].Pulse.Intensity); return null; } };
        System.ComponentModel.PropertyChangedEventHandler throwOnSpiral = (_, e) =>
        {
            if (e.PropertyName != nameof(AppSettings.SpiralEnabled)) return;
            playingAtHandBack ??= RemoteCommands.RemoteHaptics.IsPlaying;   // row C127: the toy at the hand-back's first write
            if (throws++ == 0) throw new InvalidOperationException("stand-in subscriber");
        };
        try
        {
            (s.PanicKeyEnabled, s.StrictLockEnabled, s.SpiralEnabled) = (true, false, false);
            var f = new FakeRelay();
            using var r = new RemoteRelay(() => "tok", () => "uid-1", "9.9.9", RemoteCommands.Execute, RemoteCommands.StopEffects, f) { AutoPoll = false };
            await r.StartAsync("full");
            Assert.Null(RemoteCommands.Execute("enable_strict_lock", null));
            Assert.Null(RemoteCommands.Execute("show_spiral", null));
            Poll(f, Cmd("1", "haptic_level", "{\"level\":80,\"ms\":3000}"));
            await r.PollOnceAsync();
            Assert.True(RemoteCommands.RemoteHaptics.IsPlaying);
            Assert.True(s.StrictLockEnabled && s.SpiralEnabled);
            var generation = RemoteCommands.PanicGeneration;
            LockdownService.PanicKeyUiSync = () => releases++;
            CoreDispatch.InvokeProvider = (fn, _) => (true, fn());
            CoreDispatch.PostProvider = a => { posted.Add(a); a(); };
            s.PropertyChanged += throwOnSpiral;
            if (controllerPanic)
            {
                s.PanicKeyEnabled = false;   // row C127: a controller's panic runs with the key off, and the hand-back turns it on
                Poll(f, Cmd("2", "trigger_panic"));
                await r.PollOnceAsync();
                var status = f.Seen.Last(x => x.Path == "/v2/remote/status").Body["last_executed"]!;
                Assert.Equal("fail", (string?)status["status"]);
                Assert.Equal("error", (string?)status["reason"]);
            }
            else
            {
                Assert.True(await r.SendSignalAsync("stop"));
                Assert.Empty(posted);
                Assert.Equal(1, f.Seen.Count(x => x.Path == "/v2/remote/emote" && (string?)x.Body["text"] == "stop"));
            }
            Assert.False(playingAtHandBack ?? true);   // row C127: the toy had stopped when the hand-back began (null: never fired)
            Assert.Equal(1, throws);   // the throw came in the hand-back, after the toy stop
            Assert.False(RemoteCommands.RemoteHaptics.IsPlaying);
            Assert.Equal(generation + 1, RemoteCommands.PanicGeneration);
            Assert.False(s.StrictLockEnabled);
            Assert.False(s.SpiralEnabled);
            Assert.True(s.PanicKeyEnabled);   // controller's route: turned back on; wearer's route: on throughout (see above)
            Assert.Equal(1, releases);
        }
        finally
        {
            s.PropertyChanged -= throwOnSpiral;
            RemoteCommands.RemoteHaptics.Stop();
            ConditioningControlPanel.Services.Safety.PanicAftermath.EndQuiet();
            ConditioningControlPanel.Services.Remote.RemoteWearer.Drop();
            RemoteCommands.ReleaseOverlayStop();
            RestorePanicCounters(counters);
            (CoreSettings.ServiceProvider, LockdownService.Current, RemoteCommands.RefreshOverlays, CoreDispatch.InvokeProvider,
                CoreDispatch.PostProvider, LockdownService.PanicKeyUiSync, RemoteCommands.StopSession,
                ConditioningControlPanel.Services.Safety.PanicChasterHold.Service, RemoteCommands.RemoteHaptics)
                = (old, prevLd, oldRefresh, oldInvoke, oldPost, oldSync, oldStopSession, oldChaster, oldHaptics);
        }
    }

    // Row C119: the panic counters a forced stop moves (the relay's panic generation and the post-panic count), read before
    // a test and put back after it, so a later test starts from the same numbers. Reflection: neither has a setter.
    private static (int Generation, long Panics) ReadPanicCounters() =>
        (RemoteCommands.PanicGeneration, ConditioningControlPanel.Services.Safety.PanicAftermath.PanicCount);

    private static void RestorePanicCounters((int Generation, long Panics) saved)
    {
        const System.Reflection.BindingFlags Static = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
        typeof(RemoteCommands).GetField("_panicGeneration", Static)!.SetValue(null, saved.Generation);
        typeof(ConditioningControlPanel.Services.Safety.PanicAftermath).GetField("_panics", Static)!.SetValue(null, saved.Panics);
    }

    // Row C119: the forced stop's AI follow-up cancel has its own guard. A pending AI command whose cancel callback throws
    // (put in the table the panic's cancel walks, the only way to make that cancel throw) no longer ends the stop there:
    // the playing toy stops, the session, engine, overlay and card stops run, the panic counter moves once, and the error
    // still travels on, so the controller's panic answers "fail". At 49cb008699 that throw ended the stop before the toy.
    [Theory]
    [InlineData(false)]   // the wearer's Stop with the panic key on
    [InlineData(true)]    // the controller's trigger_panic
    public async Task Forced_stop_whose_AI_cancel_throws_still_stops_the_toy_and_every_stop_after_it(bool controllerPanic)
    {
        var (old, prevLd, oldRefresh, oldInvoke, oldPost, oldSync, oldStopSession, oldChaster, oldHaptics) = (CoreSettings.ServiceProvider,
            LockdownService.Current, RemoteCommands.RefreshOverlays, CoreDispatch.InvokeProvider, CoreDispatch.PostProvider,
            LockdownService.PanicKeyUiSync, RemoteCommands.StopSession,
            ConditioningControlPanel.Services.Safety.PanicChasterHold.Service, RemoteCommands.RemoteHaptics);
        var (oldSession, oldStopped, oldClose) = (RemoteCommands.IsSessionRemoteStarted, CoreEngine.StoppedHook, CoreLockCard.CloseAllHandler);
        var counters = ReadPanicCounters();
        var settings = new SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        LockdownService.Current = null;
        var s = settings.Current;
        int sessionStops = 0, engineStops = 0, cardCloses = 0;
        var posted = new List<Action>();
        RemoteCommands.RefreshOverlays = () => { };
        RemoteCommands.StopSession = () => sessionStops++;
        RemoteCommands.IsSessionRemoteStarted = null;
        CoreEngine.StoppedHook = () => engineStops++;
        CoreLockCard.CloseAllHandler = () => cardCloses++;
        ConditioningControlPanel.Services.Safety.PanicChasterHold.Service = () => null;
        RemoteCommands.RemoteHaptics = new ConditioningControlPanel.Services.Remote.CoreRemoteHapticDriver(() => RemoteCommands.EasyFactor, new PopQuizSchedulerTests.FakeClock())
        { Sink = _ => null };
        var pending = (System.Collections.Concurrent.ConcurrentDictionary<string, CancellationTokenSource>)typeof(ConditioningControlPanel.Services.Commands.AiCommandService)
            .GetField("TokenCancellationSources", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!;
        var probe = new CancellationTokenSource();
        probe.Token.Register(() => throw new InvalidOperationException("stand-in AI cancel"));
        try
        {
            (s.PanicKeyEnabled, s.StrictLockEnabled) = (true, false);
            var f = new FakeRelay();
            using var r = new RemoteRelay(() => "tok", () => "uid-1", "9.9.9", RemoteCommands.Execute, RemoteCommands.StopEffects, f) { AutoPoll = false };
            await r.StartAsync("full");
            Poll(f, Cmd("1", "haptic_level", "{\"level\":80,\"ms\":3000}"));
            await r.PollOnceAsync();
            Assert.True(RemoteCommands.RemoteHaptics.IsPlaying);
            var generation = RemoteCommands.PanicGeneration;
            var overlayStops = RemoteCommands.OverlayStopGeneration;
            pending["#c119-probe"] = probe;
            CoreDispatch.InvokeProvider = (fn, _) => (true, fn());
            CoreDispatch.PostProvider = a => { posted.Add(a); a(); };
            if (controllerPanic)
            {
                Poll(f, Cmd("2", "trigger_panic"));
                await r.PollOnceAsync();
                var status = f.Seen.Last(x => x.Path == "/v2/remote/status").Body["last_executed"]!;
                Assert.Equal("fail", (string?)status["status"]);
                Assert.Equal("error", (string?)status["reason"]);
            }
            else
            {
                Assert.True(await r.SendSignalAsync("stop"));
                Assert.Empty(posted);
            }
            Assert.False(pending.ContainsKey("#c119-probe"));   // the cancel reached the probe, so its callback threw
            Assert.False(RemoteCommands.RemoteHaptics.IsPlaying);
            Assert.Equal(1, sessionStops);
            Assert.Equal(1, engineStops);
            Assert.True(RemoteCommands.OverlayStopGeneration > overlayStops);
            Assert.True(cardCloses >= 1);
            Assert.Equal(generation + 1, RemoteCommands.PanicGeneration);
        }
        finally
        {
            pending.TryRemove("#c119-probe", out _);
            RemoteCommands.RemoteHaptics.Stop();
            ConditioningControlPanel.Services.Safety.PanicAftermath.EndQuiet();
            ConditioningControlPanel.Services.Remote.RemoteWearer.Drop();
            RemoteCommands.ReleaseOverlayStop();
            RestorePanicCounters(counters);
            (CoreSettings.ServiceProvider, LockdownService.Current, RemoteCommands.RefreshOverlays, CoreDispatch.InvokeProvider,
                CoreDispatch.PostProvider, LockdownService.PanicKeyUiSync, RemoteCommands.StopSession,
                ConditioningControlPanel.Services.Safety.PanicChasterHold.Service, RemoteCommands.RemoteHaptics)
                = (old, prevLd, oldRefresh, oldInvoke, oldPost, oldSync, oldStopSession, oldChaster, oldHaptics);
            (RemoteCommands.IsSessionRemoteStarted, CoreEngine.StoppedHook, CoreLockCard.CloseAllHandler) = (oldSession, oldStopped, oldClose);
        }
    }

    // Row C119: a throw before the counted toy stop of the forced branch (here the session read, the first call after the
    // new toy stop) no longer leaves the toy playing: the toy stops anyway, and the panic counter moves exactly once, in the
    // finally, where at 49cb008699 it never moved. Both routes; the error still travels on as before.
    [Theory]
    [InlineData(false)]   // the wearer's Stop with the panic key on
    [InlineData(true)]    // the controller's trigger_panic
    public async Task Forced_stop_that_throws_before_its_counted_toy_stop_still_stops_the_toy_and_moves_the_counter_once(bool controllerPanic)
    {
        var (old, prevLd, oldRefresh, oldInvoke, oldPost, oldSession, oldStopSession, oldChaster, oldHaptics) = (CoreSettings.ServiceProvider,
            LockdownService.Current, RemoteCommands.RefreshOverlays, CoreDispatch.InvokeProvider, CoreDispatch.PostProvider,
            RemoteCommands.IsSessionRemoteStarted, RemoteCommands.StopSession,
            ConditioningControlPanel.Services.Safety.PanicChasterHold.Service, RemoteCommands.RemoteHaptics);
        var counters = ReadPanicCounters();
        var settings = new SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        LockdownService.Current = null;
        var s = settings.Current;
        int sessionReads = 0, sessionStops = 0;
        RemoteCommands.RefreshOverlays = () => { };
        RemoteCommands.StopSession = () => sessionStops++;
        ConditioningControlPanel.Services.Safety.PanicChasterHold.Service = () => null;
        RemoteCommands.RemoteHaptics = new ConditioningControlPanel.Services.Remote.CoreRemoteHapticDriver(() => RemoteCommands.EasyFactor, new PopQuizSchedulerTests.FakeClock())
        { Sink = _ => null };
        try
        {
            (s.PanicKeyEnabled, s.StrictLockEnabled) = (true, false);
            var f = new FakeRelay();
            using var r = new RemoteRelay(() => "tok", () => "uid-1", "9.9.9", RemoteCommands.Execute, RemoteCommands.StopEffects, f) { AutoPoll = false };
            await r.StartAsync("full");
            Poll(f, Cmd("1", "haptic_level", "{\"level\":80,\"ms\":3000}"));
            await r.PollOnceAsync();
            Assert.True(RemoteCommands.RemoteHaptics.IsPlaying);
            var generation = RemoteCommands.PanicGeneration;
            RemoteCommands.IsSessionRemoteStarted = () =>
            {
                if (sessionReads++ == 0) throw new InvalidOperationException("stand-in session read");
                return false;
            };
            CoreDispatch.InvokeProvider = (fn, _) => (true, fn());
            CoreDispatch.PostProvider = a => a();
            if (controllerPanic)
            {
                Poll(f, Cmd("2", "trigger_panic"));
                await r.PollOnceAsync();
                var status = f.Seen.Last(x => x.Path == "/v2/remote/status").Body["last_executed"]!;
                Assert.Equal("fail", (string?)status["status"]);
            }
            else Assert.True(await r.SendSignalAsync("stop"));
            Assert.Equal(1, sessionReads);
            Assert.Equal(1, sessionStops);
            Assert.False(RemoteCommands.RemoteHaptics.IsPlaying);
            Assert.Equal(generation + 1, RemoteCommands.PanicGeneration);
        }
        finally
        {
            RemoteCommands.RemoteHaptics.Stop();
            ConditioningControlPanel.Services.Safety.PanicAftermath.EndQuiet();
            ConditioningControlPanel.Services.Remote.RemoteWearer.Drop();
            RemoteCommands.ReleaseOverlayStop();
            RestorePanicCounters(counters);
            (CoreSettings.ServiceProvider, LockdownService.Current, RemoteCommands.RefreshOverlays, CoreDispatch.InvokeProvider,
                CoreDispatch.PostProvider, RemoteCommands.IsSessionRemoteStarted, RemoteCommands.StopSession,
                ConditioningControlPanel.Services.Safety.PanicChasterHold.Service, RemoteCommands.RemoteHaptics)
                = (old, prevLd, oldRefresh, oldInvoke, oldPost, oldSession, oldStopSession, oldChaster, oldHaptics);
        }
    }

    // WPF RemoteControlService.V2.cs:87 ApplyEasy: a showing spiral and a controller-set pink halve, the remote
    // haptic replays at half, a later ask is eased, the floor is 0.25; session end hands the wearer's own back.
    [Fact]
    public void Easy_signal_eases_overlays_and_haptics_until_the_session_ends()
    {
        var old = (CoreSettings.ServiceProvider, RemoteCommands.RefreshOverlays, RemoteCommands.RemoteHaptics);
        var settings = new SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        RemoteCommands.RefreshOverlays = () => { };
        var levels = new List<double>();
        RemoteCommands.RemoteHaptics = new ConditioningControlPanel.Services.Remote.CoreRemoteHapticDriver(() => RemoteCommands.EasyFactor, new PopQuizSchedulerTests.FakeClock())
        { Sink = steps => { levels.Add(steps[0].Pulse.Intensity); return null; } };
        RemoteCommands.ResetEasy();
        try
        {
            var s = settings.Current;
            (s.SpiralEnabled, s.SpiralOpacity, s.PinkFilterEnabled, s.PinkFilterOpacity) = (true, 60, false, 10);
            var f = new FakeRelay();
            using var r = new RemoteRelay(() => "tok", () => "uid-1", "9.9.9", RemoteCommands.Execute,
                _ => ConditioningControlPanel.Services.Remote.RemoteWearer.HandBackAllButStrict(), f) { AutoPoll = false };
            r.StartAsync("full").Wait();
            Poll(f, Cmd("1", "set_pink_opacity", "{\"value\":40}")); r.PollOnceAsync().Wait();
            Poll(f, Cmd("2", "haptic_level", "{\"level\":80,\"ms\":3000}")); r.PollOnceAsync().Wait();
            var full = levels.Last();
            Assert.Equal(40, s.PinkFilterOpacity);

            Assert.True(r.SendSignalAsync("easy").Result);
            Assert.Equal("easy", (string?)f.Seen.Last().Body["text"]);
            Assert.Equal(0.5, RemoteCommands.EasyFactor);
            Assert.Equal((30, 20), (s.SpiralOpacity, s.PinkFilterOpacity));
            Assert.Equal(full / 2, levels.Last(), 3);
            r.SendSignalAsync("easy").Wait();
            r.SendSignalAsync("easy").Wait();
            Assert.Equal(0.25, RemoteCommands.EasyFactor);
            Poll(f, Cmd("3", "set_spiral_opacity", "{\"value\":80}")); r.PollOnceAsync().Wait();
            Assert.Equal(20, s.SpiralOpacity);

            r.StopAsync().Wait();
            Assert.Equal(1.0, RemoteCommands.EasyFactor);
            Assert.Equal((60, 10), (s.SpiralOpacity, s.PinkFilterOpacity));
        }
        finally
        {
            RemoteCommands.RemoteHaptics.Stop();
            RemoteCommands.ResetEasy();
            ConditioningControlPanel.Services.Remote.RemoteWearer.Drop();
            RemoteCommands.StopOverlays(); RemoteCommands.ReleaseOverlayStop();
            (CoreSettings.ServiceProvider, RemoteCommands.RefreshOverlays, RemoteCommands.RemoteHaptics) = old;
        }
    }

    // Row C94: Easy whose overlay write throws once (a spiral opacity subscriber) still replays the remote haptic at the
    // eased level and raises the changed event. Easy is applied once (x0.5, never x0.25) and nothing is posted again.
    [Fact]
    public void Easy_signal_with_a_throwing_overlay_write_still_eases_the_toy_once()
    {
        var old = (CoreSettings.ServiceProvider, RemoteCommands.RefreshOverlays, RemoteCommands.RemoteHaptics,
            CoreDispatch.InvokeProvider, CoreDispatch.PostProvider);
        var settings = new SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        RemoteCommands.RefreshOverlays = () => { };
        var levels = new List<double>();
        RemoteCommands.RemoteHaptics = new ConditioningControlPanel.Services.Remote.CoreRemoteHapticDriver(() => RemoteCommands.EasyFactor, new PopQuizSchedulerTests.FakeClock())
        { Sink = steps => { levels.Add(steps[0].Pulse.Intensity); return null; } };
        RemoteCommands.ResetEasy();
        var s = settings.Current;
        int throws = 0, eased = 0;
        var posted = new List<Action>();
        System.ComponentModel.PropertyChangedEventHandler throwOnSpiral = (_, e) =>
        {
            if (e.PropertyName == nameof(AppSettings.SpiralOpacity) && throws++ == 0) throw new InvalidOperationException("stand-in subscriber");
        };
        EventHandler onEased = (_, _) => eased++;
        try
        {
            (s.SpiralEnabled, s.SpiralOpacity, s.PinkFilterEnabled, s.PinkFilterOpacity) = (true, 60, false, 10);
            var f = new FakeRelay();
            using var r = new RemoteRelay(() => "tok", () => "uid-1", "9.9.9", RemoteCommands.Execute,
                _ => ConditioningControlPanel.Services.Remote.RemoteWearer.HandBackAllButStrict(), f) { AutoPoll = false };
            r.StartAsync("full").Wait();
            Poll(f, Cmd("1", "haptic_level", "{\"level\":80,\"ms\":3000}")); r.PollOnceAsync().Wait();
            var full = levels.Last();
            CoreDispatch.InvokeProvider = (fn, _) => (true, fn());
            CoreDispatch.PostProvider = a => { posted.Add(a); a(); };
            s.PropertyChanged += throwOnSpiral;
            RemoteCommands.EasyChanged += onEased;

            Assert.True(r.SendSignalAsync("easy").Result);
            Assert.Equal(1, throws);
            Assert.Empty(posted);
            Assert.Equal(0.5, RemoteCommands.EasyFactor);
            Assert.Equal(full / 2, levels.Last(), 3);
            Assert.Equal(1, eased);
            Assert.Equal("easy", (string?)f.Seen.Last().Body["text"]);
        }
        finally
        {
            s.PropertyChanged -= throwOnSpiral;
            RemoteCommands.EasyChanged -= onEased;
            RemoteCommands.RemoteHaptics.Stop();
            RemoteCommands.ResetEasy();
            ConditioningControlPanel.Services.Remote.RemoteWearer.Drop();
            RemoteCommands.StopOverlays(); RemoteCommands.ReleaseOverlayStop();
            (CoreSettings.ServiceProvider, RemoteCommands.RefreshOverlays, RemoteCommands.RemoteHaptics,
                CoreDispatch.InvokeProvider, CoreDispatch.PostProvider) = old;
        }
    }

    // Row C104: Easy whose spiral or pink opacity write throws once (a settings subscriber; the value has landed) still eases
    // the other overlay and repaints once; the toy replays at half and the changed event goes out once. Easy is applied
    // once (x0.5) and nothing is posted again. Row C112: the save was asked for, the subscriber's error reached the relay's
    // guard (its log line), and at the session's end the member's own spiral and pink come back.
    [Theory]
    [InlineData(nameof(AppSettings.SpiralOpacity))]
    [InlineData(nameof(AppSettings.PinkFilterOpacity))]
    public void Easy_signal_with_a_throwing_overlay_write_still_eases_and_repaints_both_overlays(string throwsOn)
    {
        var old = (CoreSettings.ServiceProvider, RemoteCommands.RefreshOverlays, RemoteCommands.RemoteHaptics,
            CoreDispatch.InvokeProvider, CoreDispatch.PostProvider);
        var oldLogger = Serilog.Log.Logger;
        var log = new CapturedLog();
        var settings = new SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        var repaints = 0;
        RemoteCommands.RefreshOverlays = () => repaints++;
        var levels = new List<double>();
        RemoteCommands.RemoteHaptics = new ConditioningControlPanel.Services.Remote.CoreRemoteHapticDriver(() => RemoteCommands.EasyFactor, new PopQuizSchedulerTests.FakeClock())
        { Sink = steps => { levels.Add(steps[0].Pulse.Intensity); return null; } };
        RemoteCommands.ResetEasy();
        var s = settings.Current;
        int throws = 0, eased = 0;
        var posted = new List<Action>();
        System.ComponentModel.PropertyChangedEventHandler throwOnce = (_, e) =>
        {
            if (e.PropertyName == throwsOn && throws++ == 0) throw new InvalidOperationException("stand-in subscriber");
        };
        EventHandler onEased = (_, _) => eased++;
        try
        {
            (s.SpiralEnabled, s.SpiralOpacity, s.PinkFilterEnabled, s.PinkFilterOpacity) = (true, 60, false, 10);
            var f = new FakeRelay();
            using var r = new RemoteRelay(() => "tok", () => "uid-1", "9.9.9", RemoteCommands.Execute,
                _ => ConditioningControlPanel.Services.Remote.RemoteWearer.HandBackAllButStrict(), f) { AutoPoll = false };
            r.StartAsync("full").Wait();
            Poll(f, Cmd("1", "set_pink_opacity", "{\"value\":40}")); r.PollOnceAsync().Wait();
            Poll(f, Cmd("2", "haptic_level", "{\"level\":80,\"ms\":3000}")); r.PollOnceAsync().Wait();
            var full = levels.Last();
            Assert.Equal(40, s.PinkFilterOpacity);
            CoreDispatch.InvokeProvider = (fn, _) => (true, fn());
            CoreDispatch.PostProvider = a => { posted.Add(a); a(); };
            repaints = 0;
            s.PropertyChanged += throwOnce;
            RemoteCommands.EasyChanged += onEased;
            // The saves asked for while the session started and the controller set pink have run their debounce.
            Assert.True(SpinWait.SpinUntil(() => !settings.HasPendingSave, TimeSpan.FromSeconds(5)));
            // Row C118: from here a save waits for ever, so the check below never depends on the 500 ms debounce or a stalled runner.
            settings.SaveDebounceDueTimeMilliseconds = Timeout.Infinite;
            Serilog.Log.Logger = new Serilog.LoggerConfiguration().MinimumLevel.Verbose().WriteTo.Sink(log).CreateLogger();

            Assert.True(r.SendSignalAsync("easy").Result);
            Serilog.Log.Logger = oldLogger;
            Assert.Equal(1, throws);
            Assert.Empty(posted);
            Assert.Equal(0.5, RemoteCommands.EasyFactor);
            Assert.Equal((30, 20), (s.SpiralOpacity, s.PinkFilterOpacity));
            Assert.Equal(1, repaints);
            Assert.Equal(full / 2, levels.Last(), 3);
            Assert.Equal(1, eased);
            Assert.Equal("easy", (string?)f.Seen.Last().Body["text"]);
            Assert.True(settings.HasPendingSave);   // Easy asked for the save
            Assert.Contains(log.Events, e => e.MessageTemplate.Text == "[RemoteControl] wearer {Kind} step failed"
                && e.Exception?.Message == "stand-in subscriber");

            r.StopAsync().Wait();
            Assert.Equal((60, 10), (s.SpiralOpacity, s.PinkFilterOpacity));   // the member's own values at the session's end
        }
        finally
        {
            Serilog.Log.Logger = oldLogger;
            s.PropertyChanged -= throwOnce;
            RemoteCommands.EasyChanged -= onEased;
            RemoteCommands.RemoteHaptics.Stop();
            RemoteCommands.ResetEasy();
            ConditioningControlPanel.Services.Remote.RemoteWearer.Drop();
            RemoteCommands.StopOverlays(); RemoteCommands.ReleaseOverlayStop();
            (CoreSettings.ServiceProvider, RemoteCommands.RefreshOverlays, RemoteCommands.RemoteHaptics,
                CoreDispatch.InvokeProvider, CoreDispatch.PostProvider) = old;
        }
    }

    // Row C111: Easy whose toy rescale throws once (the remote haptic's sink, the stand-in) still raises the changed event
    // once, and the rescale's error reaches the caller after it, the same object. Easy is applied once (x0.5).
    [Fact]
    public void Easy_whose_toy_rescale_throws_still_raises_the_changed_event_and_the_error_reaches_the_caller()
    {
        var old = (CoreSettings.ServiceProvider, RemoteCommands.RefreshOverlays, RemoteCommands.RemoteHaptics);
        var settings = new SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        RemoteCommands.RefreshOverlays = () => { };
        var armed = false;
        var throws = 0;
        var boom = new InvalidOperationException("stand-in rescale");
        RemoteCommands.RemoteHaptics = new ConditioningControlPanel.Services.Remote.CoreRemoteHapticDriver(() => RemoteCommands.EasyFactor, new PopQuizSchedulerTests.FakeClock())
        { Sink = _ => { if (armed && throws++ == 0) throw boom; return null; } };
        RemoteCommands.ResetEasy();
        var eased = 0;
        EventHandler onEased = (_, _) => eased++;
        try
        {
            var s = settings.Current;
            (s.SpiralEnabled, s.PinkFilterEnabled) = (false, false);
            Assert.Null(RemoteCommands.Execute("haptic_level", JObject.Parse("{\"level\":80,\"ms\":3000}")));
            Assert.True(RemoteCommands.RemoteHaptics.IsPlaying);
            armed = true;
            RemoteCommands.EasyChanged += onEased;

            var thrown = Assert.Throws<InvalidOperationException>(() => RemoteCommands.ApplyEasy());
            Assert.Same(boom, thrown);
            Assert.Equal(1, throws);
            Assert.Equal(1, eased);
            Assert.Equal(0.5, RemoteCommands.EasyFactor);
        }
        finally
        {
            RemoteCommands.EasyChanged -= onEased;
            RemoteCommands.RemoteHaptics.Stop();
            RemoteCommands.ResetEasy();
            (CoreSettings.ServiceProvider, RemoteCommands.RefreshOverlays, RemoteCommands.RemoteHaptics) = old;
        }
    }

    // Row C112: the log lines written while it is the logger, to see an error reach the relay's guard.
    private sealed class CapturedLog : Serilog.Core.ILogEventSink
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<Serilog.Events.LogEvent> _events = new();
        public IReadOnlyCollection<Serilog.Events.LogEvent> Events => _events.ToArray();
        public void Emit(Serilog.Events.LogEvent logEvent) => _events.Enqueue(logEvent);
    }

    // Row C96: a clock whose timer throws once on Dispose when armed, so the remote toy's Stop throws once, after its
    // player stopped and its pulses were cancelled (the stand-in for a stop that throws). Row C118: Disposes counts every
    // dispose, so a toy stop that reaches the timer is seen (a throw leaves the timer in place, so the next stop disposes it
    // again); ThrowsLeft lets one arming throw on more than one stop in a row.
    private sealed class ThrowOnceOnStopClock : TimeProvider
    {
        public bool Armed;
        public int ThrowsLeft = 1;
        public int Throws;
        public int Disposes;
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) => new StopTimer(this);
        private sealed class StopTimer(ThrowOnceOnStopClock clock) : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;
            public void Dispose()
            {
                clock.Disposes++;
                if (!clock.Armed) return;
                if (--clock.ThrowsLeft <= 0) clock.Armed = false;
                clock.Throws++;
                throw new InvalidOperationException("stand-in toy stop");
            }
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }

    // Row C96: a session end over the member's own run stops the remote toy first; a throw from that stop no longer skips
    // the hand-back, so the controller's spiral goes back to the member's own (before, the record was dropped after it).
    [Fact]
    public async Task Session_end_over_a_local_run_hands_the_visuals_back_when_the_toy_stop_throws()
    {
        var old = (CoreSettings.ServiceProvider, RemoteCommands.RefreshOverlays, RemoteCommands.RemoteHaptics,
            CoreDispatch.InvokeProvider, CoreDispatch.PostProvider, RemoteCommands.IsSessionRemoteStarted);
        var settings = new SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        RemoteCommands.RefreshOverlays = () => { };
        (CoreDispatch.InvokeProvider, CoreDispatch.PostProvider, RemoteCommands.IsSessionRemoteStarted) = (null, null, null);
        var clock = new ThrowOnceOnStopClock();
        RemoteCommands.RemoteHaptics = new ConditioningControlPanel.Services.Remote.CoreRemoteHapticDriver(() => RemoteCommands.EasyFactor, clock)
        { Sink = _ => null };
        var s = settings.Current;
        try
        {
            (s.AudioOnlySession, s.SpiralEnabled) = (true, false);
            var f = new FakeRelay();
            using var r = new RemoteRelay(() => "tok", () => "uid-1", "9.9.9", RemoteCommands.Execute, RemoteCommands.StopEffects, f) { AutoPoll = false };
            await r.StartAsync("full");
            Assert.Null(RemoteCommands.Execute("show_spiral", null));
            Poll(f, Cmd("1", "haptic_level", "{\"level\":80,\"ms\":3000}"));
            await r.PollOnceAsync();
            CoreEngine.Start();
            Assert.True(RemoteCommands.LeavesLocalRun(false));
            Assert.True(RemoteCommands.RemoteHaptics.IsPlaying);
            Assert.True(s.SpiralEnabled);

            clock.Armed = true;
            await r.StopAsync();
            Assert.Equal(1, clock.Throws);
            Assert.False(r.IsActive);
            Assert.False(RemoteCommands.RemoteHaptics.IsPlaying);
            Assert.False(s.SpiralEnabled);
            Assert.True(CoreEngine.IsRunning);   // the member's own run stays
        }
        finally
        {
            CoreEngine.Stop();
            RemoteCommands.ReleaseOverlayStop();
            ConditioningControlPanel.Services.Remote.RemoteWearer.Drop();
            (CoreSettings.ServiceProvider, RemoteCommands.RefreshOverlays, RemoteCommands.RemoteHaptics,
                CoreDispatch.InvokeProvider, CoreDispatch.PostProvider, RemoteCommands.IsSessionRemoteStarted) = old;
        }
    }

    // Row C114: a session end with no run of the member's own takes the unforced stop; a throw from its toy stop no longer
    // skips the rest of that stop: the controller's browser video stops and the open cards close, and the toy is stopped.
    [Fact]
    public async Task Session_end_without_a_local_run_goes_on_with_its_stop_when_the_toy_stop_throws()
    {
        var old = (CoreSettings.ServiceProvider, RemoteCommands.RefreshOverlays, RemoteCommands.RemoteHaptics,
            CoreDispatch.InvokeProvider, CoreDispatch.PostProvider, RemoteCommands.IsSessionRemoteStarted,
            RemoteCommands.StopBrowserVideo, CoreLockCard.CloseAllHandler);
        var settings = new SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        RemoteCommands.RefreshOverlays = () => { };
        (CoreDispatch.InvokeProvider, CoreDispatch.PostProvider, RemoteCommands.IsSessionRemoteStarted) = (null, null, null);
        int videoStops = 0, cardCloses = 0;
        RemoteCommands.StopBrowserVideo = () => videoStops++;
        CoreLockCard.CloseAllHandler = () => cardCloses++;
        var clock = new ThrowOnceOnStopClock();
        RemoteCommands.RemoteHaptics = new ConditioningControlPanel.Services.Remote.CoreRemoteHapticDriver(() => RemoteCommands.EasyFactor, clock)
        { Sink = _ => null };
        try
        {
            var f = new FakeRelay();
            using var r = new RemoteRelay(() => "tok", () => "uid-1", "9.9.9", RemoteCommands.Execute, RemoteCommands.StopEffects, f) { AutoPoll = false };
            await r.StartAsync("full");
            Poll(f, Cmd("1", "haptic_level", "{\"level\":80,\"ms\":3000}"));
            await r.PollOnceAsync();
            Assert.False(CoreEngine.IsRunning);
            Assert.False(RemoteCommands.LeavesLocalRun(false));
            Assert.True(RemoteCommands.RemoteHaptics.IsPlaying);

            clock.Armed = true;
            await r.StopAsync();
            Assert.Equal(1, clock.Throws);
            Assert.False(r.IsActive);
            Assert.False(RemoteCommands.RemoteHaptics.IsPlaying);
            Assert.Equal(1, videoStops);
            Assert.Equal(1, cardCloses);
        }
        finally
        {
            RemoteCommands.ReleaseOverlayStop();
            ConditioningControlPanel.Services.Remote.RemoteWearer.Drop();
            (CoreSettings.ServiceProvider, RemoteCommands.RefreshOverlays, RemoteCommands.RemoteHaptics,
                CoreDispatch.InvokeProvider, CoreDispatch.PostProvider, RemoteCommands.IsSessionRemoteStarted,
                RemoteCommands.StopBrowserVideo, CoreLockCard.CloseAllHandler) = old;
        }
    }

    // Row C96: a controller leaving stops the remote toy first; a throw from that stop no longer skips the release of the
    // member's Strict Lock and panic key in the same pass. Row C112: on the app's own path, a dispatcher whose Invoke
    // reports a throw as not done (as the Avalonia head's does). Row C115: the leave no longer throws, so nothing is posted;
    // the pass itself stops the toy a second time after the release (row C118's dispose counter: two disposes).
    [Fact]
    public async Task Controller_leave_releases_the_strict_lock_when_the_toy_stop_throws()
    {
        var old = (CoreSettings.ServiceProvider, RemoteCommands.RefreshOverlays, RemoteCommands.RemoteHaptics,
            CoreDispatch.InvokeProvider, CoreDispatch.PostProvider, LockdownService.Current);
        var settings = new SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        RemoteCommands.RefreshOverlays = () => { };
        (CoreDispatch.InvokeProvider, CoreDispatch.PostProvider, LockdownService.Current) = (null, null, null);
        var posted = new List<Action>();
        var clock = new ThrowOnceOnStopClock();
        RemoteCommands.RemoteHaptics = new ConditioningControlPanel.Services.Remote.CoreRemoteHapticDriver(() => RemoteCommands.EasyFactor, clock)
        { Sink = _ => null };
        var s = settings.Current;
        try
        {
            (s.StrictLockEnabled, s.PanicKeyEnabled, s.StopEffectsOnRemoteDisconnect) = (false, true, false);
            var f = new FakeRelay();
            using var r = new RemoteRelay(() => "tok", () => "uid-1", "9.9.9", RemoteCommands.Execute, RemoteCommands.StopEffects, f) { AutoPoll = false };
            await r.StartAsync("full");
            Poll(f, Cmd("1", "haptic_level", "{\"level\":80,\"ms\":3000}"));
            await r.PollOnceAsync();
            Assert.True(r.ControllerConnected);
            Assert.Null(RemoteCommands.Execute("enable_strict_lock", null));
            Assert.True(s.StrictLockEnabled);
            Assert.True(RemoteCommands.RemoteHaptics.IsPlaying);
            s.PanicKeyEnabled = false;   // row C118: the release must turn it back on, so the assert below says something

            clock.Armed = true;
            CoreDispatch.InvokeProvider = (fn, _) => (true, fn());   // a throw leaves the provider: CoreDispatch reads not done
            CoreDispatch.PostProvider = posted.Add;                   // captured: nothing may be posted
            var disposesBeforeLeave = clock.Disposes;
            Poll(f, "{\"controller_connected\":false}");
            await r.PollOnceAsync();
            Assert.Equal(1, clock.Throws);
            Assert.Equal(disposesBeforeLeave + 2, clock.Disposes);   // rows C115, C118: the pass stops the toy a second time
            Assert.False(r.ControllerConnected);
            Assert.False(RemoteCommands.RemoteHaptics.IsPlaying);
            Assert.False(s.StrictLockEnabled);
            Assert.True(s.PanicKeyEnabled);
            Assert.Empty(posted);   // row C115: the leave no longer throws, so the dispatcher posts nothing
        }
        finally
        {
            RemoteCommands.ReleaseOverlayStop();
            ConditioningControlPanel.Services.Remote.RemoteWearer.Drop();
            (CoreSettings.ServiceProvider, RemoteCommands.RefreshOverlays, RemoteCommands.RemoteHaptics,
                CoreDispatch.InvokeProvider, CoreDispatch.PostProvider, LockdownService.Current) = old;
        }
    }

    // A throwing release subscriber cannot abort a posted leave or skip opted-in effects.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Posted_leave_finishes_effects_when_release_throws(bool stopThrows)
    {
        var old = (CoreSettings.ServiceProvider, RemoteCommands.RefreshOverlays, RemoteCommands.RemoteHaptics,
            CoreDispatch.InvokeProvider, CoreDispatch.PostProvider, LockdownService.Current);
        var settings = new SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        RemoteCommands.RefreshOverlays = () => { };
        (CoreDispatch.InvokeProvider, CoreDispatch.PostProvider, LockdownService.Current) = (null, null, null);
        var posted = new List<Action>();
        var clock = new ThrowOnceOnStopClock();
        RemoteCommands.RemoteHaptics = new ConditioningControlPanel.Services.Remote.CoreRemoteHapticDriver(() => RemoteCommands.EasyFactor, clock)
        { Sink = _ => null };
        var s = settings.Current;
        var panicThrows = 0;
        System.ComponentModel.PropertyChangedEventHandler throwOnPanicKey = (_, e) =>
        {
            if (e.PropertyName == nameof(AppSettings.PanicKeyEnabled) && panicThrows++ == 0) throw new InvalidOperationException("stand-in release");
        };
        try
        {
            (s.StrictLockEnabled, s.PanicKeyEnabled, s.StopEffectsOnRemoteDisconnect) = (false, true, true);
            int effects = 0;
            var f = new FakeRelay();
            using var r = new RemoteRelay(() => "tok", () => "uid-1", "9.9.9", RemoteCommands.Execute, (_, _, _) => effects++, f) { AutoPoll = false };
            await r.StartAsync("full");
            Poll(f, Cmd("1", "haptic_level", "{\"level\":80,\"ms\":3000}"));
            await r.PollOnceAsync();
            Assert.True(r.ControllerConnected);
            Assert.True(RemoteCommands.RemoteHaptics.IsPlaying);
            s.PanicKeyEnabled = false;   // the release turns it back on, and its subscriber throws then
            s.PropertyChanged += throwOnPanicKey;

            clock.Armed = stopThrows;
            CoreDispatch.InvokeProvider = (_, _) => (false, null);   // the invoke answers not done without running the pass
            CoreDispatch.PostProvider = posted.Add;
            Poll(f, "{\"controller_connected\":false}");
            await r.PollOnceAsync();
            Assert.False(r.ControllerConnected);
            var pass = Assert.Single(posted);
            var disposesBeforePass = clock.Disposes;
            pass();
            Assert.Equal(stopThrows ? 1 : 0, clock.Throws);
            Assert.Equal(1, panicThrows);
            Assert.Equal(stopThrows ? 2 : 1, effects);
            Assert.Equal(disposesBeforePass + effects, clock.Disposes);
            Assert.False(RemoteCommands.RemoteHaptics.IsPlaying);
            Assert.True(s.PanicKeyEnabled);
        }
        finally
        {
            s.PropertyChanged -= throwOnPanicKey;
            RemoteCommands.ReleaseOverlayStop();
            ConditioningControlPanel.Services.Remote.RemoteWearer.Drop();
            (CoreSettings.ServiceProvider, RemoteCommands.RefreshOverlays, RemoteCommands.RemoteHaptics,
                CoreDispatch.InvokeProvider, CoreDispatch.PostProvider, LockdownService.Current) = old;
        }
    }

    // Row C127: the leave's no-dispatcher route (both providers null, as in tests and headless runs), which row C115 changed:
    // a leave whose first toy stop throws no longer throws out of the poll, so in that same poll the pass stops the toy a
    // second time (two disposes), the changed event goes out once, and a haptic_stop the controller sent with its leave
    // still runs and the status names it. At 74a1fb0f43 the leave's throw ended the poll before all three.
    [Fact]
    public async Task Controller_leave_with_no_dispatcher_whose_toy_stop_throws_repeats_it_and_still_runs_the_polls_stop()
    {
        var old = (CoreSettings.ServiceProvider, RemoteCommands.RefreshOverlays, RemoteCommands.RemoteHaptics,
            CoreDispatch.InvokeProvider, CoreDispatch.PostProvider, LockdownService.Current);
        var settings = new SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        RemoteCommands.RefreshOverlays = () => { };
        (CoreDispatch.InvokeProvider, CoreDispatch.PostProvider, LockdownService.Current) = (null, null, null);
        var clock = new ThrowOnceOnStopClock();
        RemoteCommands.RemoteHaptics = new ConditioningControlPanel.Services.Remote.CoreRemoteHapticDriver(() => RemoteCommands.EasyFactor, clock)
        { Sink = _ => null };
        var s = settings.Current;
        try
        {
            (s.StrictLockEnabled, s.PanicKeyEnabled, s.StopEffectsOnRemoteDisconnect) = (false, true, false);
            var f = new FakeRelay();
            using var r = new RemoteRelay(() => "tok", () => "uid-1", "9.9.9", RemoteCommands.Execute, RemoteCommands.StopEffects, f) { AutoPoll = false };
            await r.StartAsync("full");
            Poll(f, Cmd("1", "haptic_level", "{\"level\":80,\"ms\":3000}"));
            await r.PollOnceAsync();
            Assert.True(r.ControllerConnected);
            Assert.True(RemoteCommands.RemoteHaptics.IsPlaying);
            var changedEvents = 0;
            r.ControllerConnectedChanged += (_, _) => changedEvents++;

            clock.Armed = true;
            var disposesBeforeLeave = clock.Disposes;
            Poll(f, "{\"controller_connected\":false,\"commands\":[{\"id\":\"2\",\"action\":\"haptic_stop\",\"params\":{}}]}");
            await r.PollOnceAsync();
            Assert.Equal(1, clock.Throws);
            Assert.Equal(disposesBeforeLeave + 2, clock.Disposes);   // the leave's toy stop and its repeat
            Assert.Equal(1, changedEvents);
            Assert.False(r.ControllerConnected);
            var status = f.Seen.Last(x => x.Path == "/v2/remote/status").Body["last_executed"]!;
            Assert.Equal("2", (string?)status["id"]);
            Assert.Equal("haptic_stop", (string?)status["action"]);
            Assert.Equal("ok", (string?)status["status"]);
            Assert.False(RemoteCommands.RemoteHaptics.IsPlaying);
        }
        finally
        {
            RemoteCommands.ReleaseOverlayStop();
            ConditioningControlPanel.Services.Remote.RemoteWearer.Drop();
            (CoreSettings.ServiceProvider, RemoteCommands.RefreshOverlays, RemoteCommands.RemoteHaptics,
                CoreDispatch.InvokeProvider, CoreDispatch.PostProvider, LockdownService.Current) = old;
        }
    }

    // Row C127: the leave's posted route, which row C115 changed: the dispatcher's invoke answers not done without running
    // the pass, so the pass is posted; run from the post, a pass whose first toy stop throws no longer throws, stops the
    // toy a second time and gives the member's panic key back. At 74a1fb0f43 the posted pass rethrew the toy stop's error.
    [Fact]
    public async Task Controller_leave_posted_whose_toy_stop_throws_runs_without_a_throw_and_repeats_the_stop()
    {
        var old = (CoreSettings.ServiceProvider, RemoteCommands.RefreshOverlays, RemoteCommands.RemoteHaptics,
            CoreDispatch.InvokeProvider, CoreDispatch.PostProvider, LockdownService.Current);
        var settings = new SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        RemoteCommands.RefreshOverlays = () => { };
        (CoreDispatch.InvokeProvider, CoreDispatch.PostProvider, LockdownService.Current) = (null, null, null);
        var posted = new List<Action>();
        var clock = new ThrowOnceOnStopClock();
        RemoteCommands.RemoteHaptics = new ConditioningControlPanel.Services.Remote.CoreRemoteHapticDriver(() => RemoteCommands.EasyFactor, clock)
        { Sink = _ => null };
        var s = settings.Current;
        try
        {
            (s.StrictLockEnabled, s.PanicKeyEnabled, s.StopEffectsOnRemoteDisconnect) = (false, true, false);
            var f = new FakeRelay();
            using var r = new RemoteRelay(() => "tok", () => "uid-1", "9.9.9", RemoteCommands.Execute, RemoteCommands.StopEffects, f) { AutoPoll = false };
            await r.StartAsync("full");
            Poll(f, Cmd("1", "haptic_level", "{\"level\":80,\"ms\":3000}"));
            await r.PollOnceAsync();
            Assert.True(r.ControllerConnected);
            Assert.True(RemoteCommands.RemoteHaptics.IsPlaying);
            s.PanicKeyEnabled = false;   // the release must turn it back on

            clock.Armed = true;
            CoreDispatch.InvokeProvider = (_, _) => (false, null);   // not done, and the pass did not run
            CoreDispatch.PostProvider = posted.Add;
            Poll(f, "{\"controller_connected\":false}");
            await r.PollOnceAsync();
            var pass = Assert.Single(posted);
            Assert.True(RemoteCommands.RemoteHaptics.IsPlaying);   // nothing ran before the post
            var disposesBeforePass = clock.Disposes;
            Assert.Null(Record.Exception(pass));
            Assert.Equal(1, clock.Throws);
            Assert.Equal(disposesBeforePass + 2, clock.Disposes);   // the pass's toy stop and its repeat
            Assert.False(RemoteCommands.RemoteHaptics.IsPlaying);
            Assert.True(s.PanicKeyEnabled);
        }
        finally
        {
            RemoteCommands.ReleaseOverlayStop();
            ConditioningControlPanel.Services.Remote.RemoteWearer.Drop();
            (CoreSettings.ServiceProvider, RemoteCommands.RefreshOverlays, RemoteCommands.RemoteHaptics,
                CoreDispatch.InvokeProvider, CoreDispatch.PostProvider, LockdownService.Current) = old;
        }
    }

    // Row C118: the unforced stop's guard (row C114) on the leave's route, with the member's "stop effects on disconnect"
    // switch on and no run of their own. Both toy stops of the leave's pass throw (the leave's own, then the effects stop's),
    // and the effects stop still goes on in that pass: the controller's browser video stops and the open cards close, the
    // toy is stopped, the member's Strict Lock is theirs again and the panic key is on. Row C115: nothing is posted.
    [Fact]
    public async Task Controller_leave_with_stop_effects_on_goes_on_with_its_effects_stop_when_that_toy_stop_throws()
    {
        var old = (CoreSettings.ServiceProvider, RemoteCommands.RefreshOverlays, RemoteCommands.RemoteHaptics,
            CoreDispatch.InvokeProvider, CoreDispatch.PostProvider, LockdownService.Current, RemoteCommands.IsSessionRemoteStarted,
            RemoteCommands.StopBrowserVideo, CoreLockCard.CloseAllHandler);
        var settings = new SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        RemoteCommands.RefreshOverlays = () => { };
        (CoreDispatch.InvokeProvider, CoreDispatch.PostProvider, LockdownService.Current, RemoteCommands.IsSessionRemoteStarted)
            = (null, null, null, null);
        int videoStops = 0, cardCloses = 0;
        RemoteCommands.StopBrowserVideo = () => videoStops++;
        CoreLockCard.CloseAllHandler = () => cardCloses++;
        var posted = new List<Action>();
        var clock = new ThrowOnceOnStopClock();
        RemoteCommands.RemoteHaptics = new ConditioningControlPanel.Services.Remote.CoreRemoteHapticDriver(() => RemoteCommands.EasyFactor, clock)
        { Sink = _ => null };
        var s = settings.Current;
        try
        {
            (s.StrictLockEnabled, s.PanicKeyEnabled, s.StopEffectsOnRemoteDisconnect) = (false, true, true);
            var f = new FakeRelay();
            using var r = new RemoteRelay(() => "tok", () => "uid-1", "9.9.9", RemoteCommands.Execute, RemoteCommands.StopEffects, f) { AutoPoll = false };
            await r.StartAsync("full");
            Poll(f, Cmd("1", "haptic_level", "{\"level\":80,\"ms\":3000}"));
            await r.PollOnceAsync();
            Assert.True(r.ControllerConnected);
            Assert.Null(RemoteCommands.Execute("enable_strict_lock", null));
            Assert.False(CoreEngine.IsRunning);
            Assert.True(RemoteCommands.RemoteHaptics.IsPlaying);
            s.PanicKeyEnabled = false;

            (clock.Armed, clock.ThrowsLeft) = (true, 2);
            CoreDispatch.InvokeProvider = (fn, _) => (true, fn());
            CoreDispatch.PostProvider = posted.Add;
            Poll(f, "{\"controller_connected\":false}");
            await r.PollOnceAsync();
            Assert.Equal(2, clock.Throws);   // the leave's toy stop and the effects stop's toy stop
            Assert.False(r.ControllerConnected);
            Assert.False(RemoteCommands.RemoteHaptics.IsPlaying);
            // Row C115: the pass repeats the toy stop and the effects stop itself (the first toy stop threw), so two of each;
            // without the guard the first effects stop ends at its toy stop and only the repeat reaches these.
            Assert.Equal(2, videoStops);
            Assert.Equal(2, cardCloses);
            Assert.False(s.StrictLockEnabled);
            Assert.True(s.PanicKeyEnabled);
            Assert.Empty(posted);
        }
        finally
        {
            RemoteCommands.ReleaseOverlayStop();
            ConditioningControlPanel.Services.Remote.RemoteWearer.Drop();
            (CoreSettings.ServiceProvider, RemoteCommands.RefreshOverlays, RemoteCommands.RemoteHaptics,
                CoreDispatch.InvokeProvider, CoreDispatch.PostProvider, LockdownService.Current, RemoteCommands.IsSessionRemoteStarted,
                RemoteCommands.StopBrowserVideo, CoreLockCard.CloseAllHandler) = old;
        }
    }

    [Fact]
    public async Task More_signal_posts_without_stopping_and_rejects_unknown_kinds()
    {
        var f = new FakeRelay();
        using var r = Relay(f);
        await r.StartAsync("light");
        Assert.False(await r.SendSignalAsync("unknown"));
        Assert.True(await r.SendSignalAsync(" MORE "));
        Assert.Empty(_stops);
        Assert.Equal("more", (string?)f.Seen.Last().Body["text"]);
        Assert.Equal("signal", (string?)f.Seen.Last().Body["kind"]);
    }

    [Fact]
    public async Task StatusReportsActiveOverlaysAndMindWipe()
    {
        var oldSettings = CoreSettings.ServiceProvider;
        var oldMindWipe = CoreMindWipe.IsRunningProvider;
        var settings = new SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        var mindWipeRunning = true;
        CoreMindWipe.IsRunningProvider = () => mindWipeRunning;
        settings.Current.PinkFilterEnabled = true;
        settings.Current.SpiralEnabled = true;
        var fake = new FakeRelay();
        using var relay = Relay(fake);
        try
        {
            await relay.StartAsync("free");
            Poll(fake, "{\"controller_connected\":true}");
            await relay.PollOnceAsync();
            var active = fake.Seen.Last(x => x.Path == "/v2/remote/status").Body["active_services"]!.Values<string>().ToArray();
            Assert.Contains("pink_filter", active);
            Assert.Contains("spiral", active);
            Assert.Contains("mind_wipe", active);
            settings.Current.PinkFilterEnabled = false;
            settings.Current.SpiralEnabled = false;
            mindWipeRunning = false;
            var later = DateTime.UtcNow.AddSeconds(16);
            relay.Now = () => later;
            await relay.PollOnceAsync();
            active = fake.Seen.Last(x => x.Path == "/v2/remote/status").Body["active_services"]!.Values<string>().ToArray();
            Assert.DoesNotContain("pink_filter", active);
            Assert.DoesNotContain("spiral", active);
            Assert.DoesNotContain("mind_wipe", active);
        }
        finally
        {
            await relay.StopAsync();
            CoreSettings.ServiceProvider = oldSettings;
            CoreMindWipe.IsRunningProvider = oldMindWipe;
        }
    }

    [Theory]
    [InlineData("show_pink_filter", true, true)]
    [InlineData("stop_pink_filter", true, false)]
    [InlineData("show_spiral", false, true)]
    [InlineData("stop_spiral", false, false)]
    public void Overlay_commands_set_the_saved_switch(string verb, bool pink, bool enabled)
    {
        var old = CoreSettings.ServiceProvider;
        var oldRefresh = RemoteCommands.RefreshOverlays;
        RemoteCommands.RefreshOverlays = () => { };
        var settings = new SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        try
        {
            settings.Current.PinkFilterEnabled = settings.Current.SpiralEnabled = !enabled;
            Assert.Null(RemoteCommands.Execute(verb, null));
            Assert.Equal(enabled, pink ? settings.Current.PinkFilterEnabled : settings.Current.SpiralEnabled);
        }
        finally { RemoteCommands.StopOverlays(); RemoteCommands.ReleaseOverlayStop(); RemoteCommands.RefreshOverlays = oldRefresh; CoreSettings.ServiceProvider = old; }
    }

    [Theory]
    [InlineData("set_pink_opacity", -1, 0)]
    [InlineData("set_pink_opacity", 90, 50)]
    [InlineData("set_spiral_opacity", 190, 100)]
    [InlineData("set_spiral_opacity", 42, 42)]
    public void Overlay_opacity_uses_Wpf_bounds(string verb, int value, int expected)
    {
        var old = CoreSettings.ServiceProvider;
        var oldRefresh = RemoteCommands.RefreshOverlays;
        RemoteCommands.RefreshOverlays = () => { };
        var settings = new SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        try
        {
            Assert.Null(RemoteCommands.Execute(verb, JObject.FromObject(new { value })));
            Assert.Equal(expected, verb == "set_pink_opacity" ? settings.Current.PinkFilterOpacity : settings.Current.SpiralOpacity);
        }
        finally { RemoteCommands.StopOverlays(); RemoteCommands.ReleaseOverlayStop(); RemoteCommands.RefreshOverlays = oldRefresh; CoreSettings.ServiceProvider = old; }
    }

    [Fact]
    public void Remote_mind_wipe_uses_local_clips_and_settings_and_stops_on_disconnect()
    {
        var oldSettings = CoreSettings.ServiceProvider;
        var oldStart = CoreMindWipe.StartProvider;
        var oldTrigger = CoreMindWipe.TriggerOnceProvider;
        var oldStop = CoreMindWipe.StopProvider;
        var oldCount = CoreMindWipe.ClipCountProvider;
        var settings = new SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        var started = new List<(double, double)>();
        var triggered = 0; var stopped = 0; var clips = 0;
        CoreMindWipe.StartProvider = (f, v) => started.Add((f, v));
        CoreMindWipe.TriggerOnceProvider = () => triggered++;
        CoreMindWipe.StopProvider = () => stopped++;
        CoreMindWipe.ClipCountProvider = () => clips;
        try
        {
            settings.Current.MindWipeFrequency = 9; settings.Current.MindWipeVolume = 37;
            Assert.Null(RemoteCommands.Execute("trigger_mind_wipe", null));
            Assert.Equal(0, triggered); // WPF: an empty pool is a no-op
            clips = 1;
            Assert.Null(RemoteCommands.Execute("trigger_mind_wipe", null));
            Assert.Equal(1, triggered);
            Assert.Null(RemoteCommands.Execute("start_mind_wipe", null));
            Assert.Equal(new[] { (9.0, 0.37) }, started);
            Assert.Null(RemoteCommands.Execute("stop_mind_wipe", null));
            Assert.Equal(1, stopped);
            RemoteCommands.StopEffects(force: false);
            Assert.Equal(2, stopped);
        }
        finally
        {
            CoreMindWipe.StartProvider = oldStart; CoreMindWipe.TriggerOnceProvider = oldTrigger;
            CoreMindWipe.StopProvider = oldStop; CoreMindWipe.ClipCountProvider = oldCount;
            CoreSettings.ServiceProvider = oldSettings; RemoteCommands.ReleaseOverlayStop();
        }
    }

    [Fact]
    public void Overlay_commands_refresh_without_starting_engine_and_remote_cleanup_restores_switches()
    {
        var old = CoreSettings.ServiceProvider;
        var oldRefresh = RemoteCommands.RefreshOverlays;
        var settings = new SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        var states = new List<bool>();
        var renderedPink = false;
        RemoteCommands.RefreshOverlays = () => { states.Add(RemoteCommands.OverlayRunning); renderedPink = settings.Current.PinkFilterEnabled; };
        try
        {
            Assert.False(CoreEngine.IsRunning);
            settings.Current.PinkFilterEnabled = settings.Current.SpiralEnabled = false;
            ConditioningControlPanel.Services.Remote.RemoteWearer.Take();
            settings.Current.PinkFilterOpacity = 17;
            Assert.Null(RemoteCommands.Execute("set_pink_opacity", null));
            Assert.Empty(states);
            Assert.Equal(17, settings.Current.PinkFilterOpacity);
            Assert.Null(RemoteCommands.Execute("set_pink_opacity", new JObject()));
            Assert.Equal(25, settings.Current.PinkFilterOpacity);
            Assert.Null(RemoteCommands.Execute("show_pink_filter", null));
            Assert.False(CoreEngine.IsRunning);
            CoreEngine.Stop(); // panic/Stop reaches remote-only overlays too
            Assert.False(states[^1]);
            Assert.True(RemoteCommands.OverlaysStopped);
            Assert.True(settings.Current.PinkFilterEnabled);
            Assert.Null(RemoteCommands.Execute("show_spiral", null));
            Assert.True(states[^1]);
            Assert.False(RemoteCommands.OverlaysStopped);
            RemoteCommands.StopEffects(force: false); // opted-in disconnect, no local run
            Assert.False(states[^1]);
            Assert.False(settings.Current.SpiralEnabled || settings.Current.PinkFilterEnabled); // WPF wearer restoration
            Assert.False(renderedPink);
        }
        finally
        {
            ConditioningControlPanel.Services.Remote.RemoteWearer.Drop();
            RemoteCommands.StopOverlays(); RemoteCommands.ReleaseOverlayStop();
            RemoteCommands.RefreshOverlays = oldRefresh; CoreSettings.ServiceProvider = old;
        }
    }

    [Fact]
    public void Remote_cleanup_over_a_local_run_and_panic_keep_wearer_values()
    {
        var old = CoreSettings.ServiceProvider;
        var oldRefresh = RemoteCommands.RefreshOverlays;
        var (oldStopSession, sessionStops) = (RemoteCommands.StopSession, 0);
        var settings = new SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        RemoteCommands.RefreshOverlays = () => { };
        try
        {
            CoreEngine.Start();
            settings.Current.PinkFilterEnabled = true;
            ConditioningControlPanel.Services.Remote.RemoteWearer.Take();
            Assert.Null(RemoteCommands.Execute("set_pink_opacity", JObject.FromObject(new { value = 30 })));
            RemoteCommands.StopSession = () => sessionStops++;
            RemoteCommands.StopEffects(force: false); // user unticks Remote Control mid-run (WPF LeavesLocalRun, #1405)
            Assert.False(RemoteCommands.OverlaysStopped);
            Assert.True(settings.Current.PinkFilterEnabled);
            Assert.Equal(0, sessionStops);   // the subject's own session is not the remote's to end
            RemoteCommands.StopEffects(force: true); // trigger_panic takes the run and the remote switches down
            Assert.False(CoreEngine.IsRunning);
            Assert.Equal(1, sessionStops);   // WPF StopSessionFromRemote
            Assert.True(settings.Current.PinkFilterEnabled); // base wearer restoration wins
        }
        finally
        {
            RemoteCommands.StopSession = oldStopSession;
            ConditioningControlPanel.Services.Remote.RemoteWearer.Drop();
            CoreEngine.Stop(); RemoteCommands.ReleaseOverlayStop();
            RemoteCommands.RefreshOverlays = oldRefresh; CoreSettings.ServiceProvider = old;
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Throwing_overlay_refresh_cannot_prevent_safety_handback(bool force, bool wearerStrict)
    {
        var oldSettings = CoreSettings.ServiceProvider;
        var oldRefresh = RemoteCommands.RefreshOverlays;
        var settings = new SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        RemoteCommands.RefreshOverlays = () => { };
        try
        {
            CoreEngine.Start();
            var s = settings.Current;
            s.StrictLockEnabled = wearerStrict;
            s.PanicKeyEnabled = true;
            s.PinkFilterEnabled = true;
            ConditioningControlPanel.Services.Remote.RemoteWearer.Take();
            Assert.Null(RemoteCommands.Execute("enable_strict_lock", null));
            Assert.Null(RemoteCommands.Execute("stop_pink_filter", null));
            s.PanicKeyEnabled = false; // a stale disabled panic key must also follow the release rule
            bool? strictAtRefresh = null, panicAtRefresh = null;
            RemoteCommands.RefreshOverlays = () =>
            {
                if (!s.PinkFilterEnabled) return; // the earlier Stop pass has not restored visuals yet
                strictAtRefresh = s.StrictLockEnabled;
                panicAtRefresh = s.PanicKeyEnabled;
                throw new InvalidOperationException("overlay window failed to show");
            };
            var error = Record.Exception(() => RemoteCommands.StopEffects(force));
            Assert.Equal((bool?)wearerStrict, strictAtRefresh); // WPF safety release precedes refresh
            Assert.Equal((bool?)true, panicAtRefresh);
            Assert.Null(error);
            ConditioningControlPanel.Services.Remote.RemoteWearer.Drop(); // session-end cleanup
            Assert.Equal(wearerStrict, s.StrictLockEnabled);
            Assert.True(s.PanicKeyEnabled);
        }
        finally
        {
            RemoteCommands.RefreshOverlays = () => { };
            ConditioningControlPanel.Services.Remote.RemoteWearer.Drop();
            CoreEngine.Stop(); RemoteCommands.ReleaseOverlayStop();
            RemoteCommands.RefreshOverlays = oldRefresh;
            CoreSettings.ServiceProvider = oldSettings;
        }
    }

    [Fact]
    public async Task Status_publishes_available_sessions_and_live_progress()
    {
        var f = new FakeRelay();
        using var r = Relay(f);
        var custom = new Session { Id = "custom-test", Name = "Custom test", Icon = "C", DurationMinutes = 3, Difficulty = SessionDifficulty.Hard, IsAvailable = true, Source = SessionSource.Custom, Phases = { new SessionPhase { Name = "First" } } };
        var unavailable = new Session { Id = "unavailable-test", IsAvailable = false };
        var runner = new SessionRunner(new SessionLogService());
        r.SessionsProvider = () => Session.GetAllSessions().Concat(new[] { custom, unavailable });
        r.SessionRunnerProvider = () => runner;
        await r.StartAsync("light");
        try
        {
            await r.PushStatusNowAsync();
            var idle = f.Seen.Last(x => x.Path == "/v2/remote/status").Body;
            var list = (JArray)idle["available_sessions"]!;
            Assert.Contains(list, x => (string?)x["id"] == custom.Id && (string?)x["name"] == custom.GetModeAwareName() && (string?)x["icon"] == "C" && (int?)x["duration_minutes"] == 3 && (string?)x["difficulty"] == "Hard");
            Assert.Contains(list, x => Session.GetAllSessions().Any(s => s.IsAvailable && s.Id == (string?)x["id"]));
            Assert.DoesNotContain(list, x => (string?)x["id"] == unavailable.Id || Session.GetAllSessions().Any(s => !s.IsAvailable && s.Id == (string?)x["id"]));
            Assert.Equal(JTokenType.Null, idle["session_info"]!.Type);
            runner.Start(custom);
            await r.PushStatusNowAsync();
            var running = f.Seen.Last(x => x.Path == "/v2/remote/status").Body["session_info"]!;
            Assert.Equal(custom.GetModeAwareName(), (string?)running["name"]);
            Assert.Equal("C", (string?)running["icon"]);
            Assert.Equal(180, (int?)running["total_seconds"]);
            Assert.False((bool)running["is_paused"]!);
            Assert.Equal(custom.GetModeAwarePhaseName(custom.Phases[0]), (string?)running["current_phase"]);
            runner.Pause();
            runner._pausedElapsed = TimeSpan.FromSeconds(17);
            await r.PushStatusNowAsync();
            var paused = f.Seen.Last(x => x.Path == "/v2/remote/status").Body["session_info"]!;
            Assert.True((bool)paused["is_paused"]!);
            Assert.Equal(17, (int?)paused["elapsed_seconds"]);
        }
        finally { runner.Stop(); CoreEngine.Stop(); CoreSession.IsSessionRunningProvider = null; }
    }

    [Fact]
    public async Task Status_advertises_only_features_available_on_this_head()
    {
        var f = new FakeRelay();
        using var r = Relay(f);
        await r.StartAsync("full");
        Poll(f, "{\"controller_connected\":true}");
        await r.PollOnceAsync();
        var caps = f.Seen.Last(s => s.Path == "/v2/remote/status").Body["caps"];
        Assert.Equal(CoreEngine.StartBrainDrain != null
            ? new[] { "haptic_pattern", "haptic_level", "signal", "screen", "brain_drain" }
            : new[] { "haptic_pattern", "haptic_level", "signal", "screen" }, caps!.Values<string>().ToArray());
    }

    // WPF RemoteControlService.Screen.cs:71-317 and RemoteControlService.cs:671,728-742: the status carries the
    // live preview (media counts, Easy, the event feed with the controller's own word) and goes again within a
    // second when the preview moved, not only on the 5 s heartbeat. A note after the session ended is dropped.
    [Fact]
    public async Task Status_carries_the_live_preview_and_pushes_again_when_it_moves()
    {
        var assets = Directory.CreateTempSubdirectory("remote-screen-").FullName;
        var saved = (CorePaths.EffectiveAssetsProvider, CoreSubliminal.CustomShowProvider, CoreSettings.ServiceProvider);
        var settings = new SettingsService();
        try
        {
            CoreSettings.ServiceProvider = () => settings;
            Directory.CreateDirectory(Path.Combine(assets, "images", "sub"));
            Directory.CreateDirectory(Path.Combine(assets, "videos"));
            foreach (var name in new[] { "images/a.png", "images/sub/b.jpg", "images/notes.txt", "videos/c.mp4" })
                File.WriteAllText(Path.Combine(assets, name), "x");
            CorePaths.EffectiveAssetsProvider = () => assets;
            ConditioningControlPanel.Services.Remote.RemoteScreenFeed.ResetCounts();
            CoreSubliminal.CustomShowProvider = _ => ConditioningControlPanel.Services.Remote.RemoteScreenFeed.Word();   // the head draws it
            var f = new FakeRelay();
            using var r = Relay(f);
            var now = DateTime.UtcNow;
            r.Now = () => now;
            await r.StartAsync("full");
            Poll(f, "{\"controller_connected\":true}");
            await r.PollOnceAsync();   // the join pushes
            await ConditioningControlPanel.Services.Remote.RemoteScreenFeed.LastCount;
            int Pushes() => f.Seen.Count(x => x.Path == "/v2/remote/status");
            var pushes = Pushes();

            Assert.Null(RemoteCommands.Execute("trigger_custom_subliminal", JObject.Parse("{\"text\":\" good girl \"}")));
            ConditioningControlPanel.Services.Remote.RemoteScreenFeed.Word();   // a pool word later never carries text
            ConditioningControlPanel.Services.Remote.RemoteScreenFeed.Flash(online: true);
            ConditioningControlPanel.Services.Remote.RemoteScreenFeed.Note("pop");
            ConditioningControlPanel.Services.Remote.RemoteScreenFeed.CountEnded(right: false);   // BubbleCountScheduler.OnComplete
            await r.PollOnceAsync();
            Assert.Equal(pushes, Pushes());   // under the 1 s gap
            now = now.AddSeconds(1.5);
            await r.PollOnceAsync();
            Assert.Equal(pushes + 1, Pushes());   // the preview moved; the 5 s heartbeat is not due
            var screen = (JObject)f.Seen.Last(x => x.Path == "/v2/remote/status").Body["screen"]!;
            Assert.Equal(2, (int)screen["media"]!["pictures"]!);
            Assert.Equal(1, (int)screen["media"]!["videos"]!);
            Assert.Equal(1.0, (double)screen["easy"]!);
            var ev = screen["ev"]!.Select(e => e["k"] + ":" + (e["text"] ?? e["src"])).ToArray();
            Assert.Equal(new[] { "word:good girl", "word:", "flash:online", "pop:", "count:" }, ev);
            Assert.False((bool)screen["count"]!["right"]!);

            now = now.AddSeconds(1.5);
            await r.PollOnceAsync();
            Assert.Equal(pushes + 1, Pushes());   // nothing moved

            await r.StopAsync();
            ConditioningControlPanel.Services.Remote.RemoteScreenFeed.Note("pop");
            Assert.DoesNotContain(ConditioningControlPanel.Services.Remote.RemoteScreenFeed.Read().Events, e => e.Kind == "pop");
        }
        finally
        {
            (CorePaths.EffectiveAssetsProvider, CoreSubliminal.CustomShowProvider, CoreSettings.ServiceProvider) = saved;
            ConditioningControlPanel.Services.Remote.RemoteScreenFeed.ResetCounts();
            Directory.Delete(assets, true);
        }
    }

    // WPF RemoteControlService.cs:928-929: a running bouncing text shows as the bounce_text indicator.
    [Fact]
    public async Task Status_lists_bounce_text_while_it_runs()
    {
        var saved = CoreBouncingText.IsRunningProvider;
        try
        {
            CoreBouncingText.IsRunningProvider = () => true;
            var f = new FakeRelay();
            using var r = Relay(f);
            await r.StartAsync("full");
            await r.PushStatusNowAsync();
            var active = f.Seen.Last(x => x.Path == "/v2/remote/status").Body["active_services"]!.Values<string>().ToArray();
            Assert.Contains("bounce_text", active);
        }
        finally { CoreBouncingText.IsRunningProvider = saved; }
    }

    // WPF RemoteControlService.cs:922: "session" is App.IsSessionRunning (a preset, program, remote or leash
    // session), never the bare engine a plain Start runs.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Status_lists_session_only_while_a_session_runs(bool sessionRunning)
    {
        var saved = CoreSession.IsSessionRunningProvider;
        try
        {
            CoreSession.IsSessionRunningProvider = () => sessionRunning;
            var f = new FakeRelay();
            using var r = Relay(f);
            await r.StartAsync("full");
            await r.PushStatusNowAsync();
            var active = f.Seen.Last(x => x.Path == "/v2/remote/status").Body["active_services"]!.Values<string>().ToArray();
            Assert.Equal(sessionRunning, active.Contains("session"));
        }
        finally { CoreSession.IsSessionRunningProvider = saved; }
    }

    [Fact]
    public void A_sandbox_never_reaches_the_real_relay()
    {
        Assert.Null(RemoteRelay.ResolveBaseUrl(null, sandboxed: true));
        Assert.Null(RemoteRelay.ResolveBaseUrl("https://codebambi-proxy.vercel.app", sandboxed: true));
        Assert.Equal("http://127.0.0.1:9999", RemoteRelay.ResolveBaseUrl("http://127.0.0.1:9999/", sandboxed: true));
        Assert.Equal("https://codebambi-proxy.vercel.app", RemoteRelay.ResolveBaseUrl(null, sandboxed: false));
    }

    [Fact]
    public async Task Start_pairs_with_a_pin_and_the_url_carries_it_in_the_fragment()
    {
        var f = new FakeRelay();
        using var r = Relay(f);
        Assert.Equal("ABC123", await r.StartAsync("light"));
        var body = f.Seen.Single().Body;
        Assert.Equal("uid-1", (string?)body["unified_id"]);
        Assert.Equal("light", (string?)body["tier"]);
        Assert.Matches("^[0-9]{4}$", (string?)body["connect_pin"]);
        Assert.Equal(r.ConnectPin, (string?)body["connect_pin"]);
        Assert.Equal($"https://cclabs.app/remote/#code=ABC123&pin={r.ConnectPin}", RemoteRelay.PairingUrl("ABC123", r.ConnectPin));
    }

    [Fact]
    public async Task Commands_run_but_panic_can_never_be_switched_off_and_the_controller_is_told()
    {
        var f = new FakeRelay();
        using var r = Relay(f);
        await r.StartAsync("full");
        var received = new List<string>();
        r.CommandReceived += (_, a) => received.Add(a);
        Poll(f, "{\"controller_connected\":true,\"commands\":[{\"id\":\"1\",\"action\":\"start_flash\"},{\"id\":\"2\",\"action\":\"disable_panic\"}]}");
        await r.PollOnceAsync();

        Assert.True(r.ControllerConnected);
        Assert.Equal(new[] { "start_flash" }, _ran);
        Assert.Equal(new[] { "start_flash" }, received);
        var status = f.Seen.Last(s => s.Path == "/v2/remote/status").Body["last_executed"]!;
        Assert.Equal("disable_panic", (string?)status["action"]);
        Assert.Equal("fail", (string?)status["status"]);
        Assert.Equal("the panic key stays on", (string?)status["reason"]);   // WPF 719ed9ca5
    }

    // WPF RemoteControlService.cs:1235: a refusal is also sent to the controller as a custom emote.
    [Theory]
    [InlineData("disable_panic", "ignored", "Not allowed: the panic key stays on")]
    [InlineData("resume_session", "panic", "Not allowed: panic")]
    [InlineData("trigger_haptic", "no_device", "Can't open that: no_device")]
    [InlineData("haptic_pattern", "no pattern", "Not played: no pattern")]
    [InlineData("haptic_level", "bad level", "Not played: bad level")]
    [InlineData("play_hypnotube", "browser unavailable", "Can't open that: browser unavailable")]
    public async Task Refused_commands_send_an_emote(string action, string reason, string expected)
    {
        var f = new FakeRelay();
        using var r = new RemoteRelay(() => "tok", () => "uid-1", "9.9.9", (_, _) => reason, _ => { }, f) { AutoPoll = false };
        r.ResumeSession = _ => reason;
        await r.StartAsync("full");
        Poll(f, Cmd("1", action, "{\"url\":\"https://hypnotube.com/video/video-123.html\"}"));
        await r.PollOnceAsync();
        var emote = Assert.Single(f.Seen.Where(x => x.Path == "/v2/remote/emote")).Body;
        Assert.Equal(expected, (string?)emote["text"]);
        Assert.Equal("🚫", (string?)emote["icon"]);
        Assert.Equal("custom", (string?)emote["kind"]);
        Assert.Equal("uid-1", (string?)emote["unified_id"]);
    }

    [Fact]
    public async Task Missing_device_warning_is_once_per_connection()
    {
        var f = new FakeRelay();
        using var r = new RemoteRelay(() => "tok", () => "uid-1", "9.9.9", (_, _) => "no_device", _ => { }, f) { AutoPoll = false };
        await r.StartAsync("full");
        foreach (var response in new[] { Cmd("1", "trigger_haptic"), Cmd("2", "trigger_haptic"),
            "{\"controller_connected\":false}", Cmd("3", "trigger_haptic") })
        {
            Poll(f, response);
            await r.PollOnceAsync();
        }
        Assert.Equal(2, f.Seen.Count(x => x.Path == "/v2/remote/emote"));
    }

    [Fact]
    public async Task Refusal_emote_is_limited_to_60_characters()
    {
        var f = new FakeRelay();
        using var r = new RemoteRelay(() => "tok", () => "uid-1", "9.9.9", (_, _) => new string('x', 100), _ => { }, f) { AutoPoll = false };
        await r.StartAsync("full");
        Poll(f, Cmd("1", "play_hypnotube", "{\"url\":\"https://hypnotube.com/video/video-123.html\"}"));
        await r.PollOnceAsync();
        var emote = Assert.Single(f.Seen.Where(x => x.Path == "/v2/remote/emote")).Body;
        Assert.Equal(("Can't open that: " + new string('x', 100)).Substring(0, 60), (string?)emote["text"]);
    }

    [Theory]
    [InlineData("resume_session")]
    [InlineData("haptic_pattern")]
    [InlineData("haptic_level")]
    public async Task Panic_during_dispatch_drops_the_refusal_emote(string action)
    {
        var previous = CoreDispatch.InvokeProvider;
        try
        {
            var f = new FakeRelay();
            using var r = Relay(f);
            await r.StartAsync("full");
            CoreDispatch.InvokeProvider = (fn, _) => { RemoteCommands.StopHaptics(); return (true, "panic"); };
            Poll(f, Cmd("1", action));
            await r.PollOnceAsync();
            Assert.DoesNotContain(f.Seen, x => x.Path == "/v2/remote/emote");
        }
        finally { CoreDispatch.InvokeProvider = previous; }
    }

    [Fact]
    public async Task Resume_routes_to_head_and_reports_panic()
    {
        var f = new FakeRelay();
        using var r = Relay(f);
        string? refusal = "panic";
        var calls = 0;
        r.ResumeSession = _ => { calls++; return refusal; };
        await r.StartAsync("full");
        Poll(f, "{\"controller_connected\":true,\"commands\":[{\"id\":\"1\",\"action\":\"resume_session\"}]}");
        await r.PollOnceAsync();
        var status = f.Seen.Last(s => s.Path == "/v2/remote/status").Body["last_executed"]!;
        Assert.Equal("fail", (string?)status["status"]);
        Assert.Equal("panic", (string?)status["reason"]);
        Assert.Equal(1, calls);
        Assert.Empty(_ran);
        refusal = null;
        Poll(f, "{\"controller_connected\":true,\"commands\":[{\"id\":\"2\",\"action\":\"resume_session\"}]}");
        await r.PollOnceAsync();
        status = f.Seen.Last(s => s.Path == "/v2/remote/status").Body["last_executed"]!;
        Assert.Equal("ok", (string?)status["status"]);
        Assert.Equal(2, calls);
    }

    [Fact]
    public void Lockdown_refuses_only_enable_strict_lock()
    {
        Assert.Null(RemoteCommandGate.Screen("enable_strict_lock", lockdownActive: false));
        Assert.Equal("not during Lockdown", RemoteCommandGate.Screen("enable_strict_lock", lockdownActive: true));
        foreach (var a in new[] { "disable_strict_lock", "enable_panic", "stop_session", "pause_session", "trigger_panic", "start_flash" })
            Assert.Null(RemoteCommandGate.Screen(a, lockdownActive: true));
        Assert.NotNull(RemoteCommandGate.Screen("disable_panic", lockdownActive: false));
        Assert.NotNull(RemoteCommandGate.Screen("disable_panic", lockdownActive: true));
    }

    // WPF ExecuteCommand's LeashRemoteRule door (owner 2026-09-26) and RemoteHoldings.RefusesStrictOff
    // (owner 2026-10-22), on the head that runs through RemoteCommandGate.
    [Fact]
    public void A_leash_refuses_strict_on_and_a_lockdowns_forced_lock_refuses_strict_off()
    {
        Assert.Equal("not while on a leash", RemoteCommandGate.Screen("enable_strict_lock", false, leashed: true));
        Assert.Equal("the panic key stays on", RemoteCommandGate.Screen("disable_panic", false, leashed: true));
        foreach (var a in new[] { "disable_strict_lock", "trigger_panic", "start_flash", "enable_panic" })
            Assert.Null(RemoteCommandGate.Screen(a, false, leashed: true));
        Assert.Equal("the Lockdown holds the strict lock",
            RemoteCommandGate.Screen("disable_strict_lock", lockdownActive: true, lockdownForcedStrict: true));
        Assert.Null(RemoteCommandGate.Screen("disable_strict_lock", lockdownActive: true, lockdownForcedStrict: false));
        Assert.Null(RemoteCommandGate.Screen("disable_strict_lock", lockdownActive: false, lockdownForcedStrict: true));
    }

    [Fact]
    public async Task A_leashed_account_never_runs_enable_strict_lock_from_any_session()
    {
        var leashed = ConditioningControlPanel.Services.Leash.LeashGuard.IsLeashed;
        try
        {
            ConditioningControlPanel.Services.Leash.LeashGuard.IsLeashed = () => true;
            var f = new FakeRelay();
            using var r = Relay(f);
            await r.StartAsync("full");
            Poll(f, "{\"controller_connected\":true,\"commands\":[{\"id\":\"1\",\"action\":\"enable_strict_lock\"},{\"id\":\"2\",\"action\":\"start_flash\"}]}");
            await r.PollOnceAsync();
            Assert.Equal(new[] { "start_flash" }, _ran);
            Assert.Equal("Can't open that: not while on a leash", (string?)f.Seen.Single(x => x.Path == "/v2/remote/emote").Body["text"]);
            var status = f.Seen.Last(s => s.Path == "/v2/remote/status").Body["last_executed"]!;
            Assert.Equal("start_flash", (string?)status["action"]);
        }
        finally { ConditioningControlPanel.Services.Leash.LeashGuard.IsLeashed = leashed; }
    }

    // Owner, 2026-10-22 (main 4adc4c476, 2a712d9da): a controller's panic during a Lockdown that forced
    // strict lock and switched the panic key off leaves both as Lockdown holds them; its own end restores.
    // Restraint-reducing verbs still run and never touch the timer.
    [Fact]
    public void Restraint_reducing_verbs_run_under_Lockdown_keep_its_timer_and_it_still_restores_on_end()
    {
        var s = CoreSettings.Current;
        var saved = (s.StrictLockEnabled, s.PanicKeyEnabled, s.LockdownForceStrictLock, s.LockdownDisablePanicKey);
        var prev = LockdownService.Current;
        var ld = LockdownService.Current = new LockdownService();
        try
        {
            (s.StrictLockEnabled, s.PanicKeyEnabled, s.LockdownForceStrictLock, s.LockdownDisablePanicKey) = (false, true, true, true);
            ld.Activate(TimeSpan.FromMinutes(30));
            Assert.True(s.StrictLockEnabled);
            Assert.False(s.PanicKeyEnabled);
            Assert.True(ld.ForcedStrictLock && ld.DisabledPanicKey);
            Assert.Null(RemoteCommands.Execute("trigger_panic", null));
            Assert.False(s.PanicKeyEnabled);      // the Lockdown holds it off
            Assert.True(s.StrictLockEnabled);     // the Lockdown forced it
            Assert.Null(RemoteCommands.Execute("enable_panic", null));
            Assert.True(s.PanicKeyEnabled);
            Assert.True(ld.IsActive);             // the timer was not ended
            Assert.Equal(0, ld.RestartCount);     // nor restarted
            s.PanicKeyEnabled = false;            // whatever the controller left behind...
            ld.Deactivate();
            Assert.True(s.PanicKeyEnabled);       // ...Lockdown restores the pre-lockdown values
            Assert.False(s.StrictLockEnabled);
        }
        finally
        {
            ld.Deactivate();
            ld.Dispose();
            LockdownService.Current = prev;
            (s.StrictLockEnabled, s.PanicKeyEnabled, s.LockdownForceStrictLock, s.LockdownDisablePanicKey) = saved;
        }
    }

    [Fact]
    public async Task Rate_limit_backs_off_and_an_expired_session_ends_and_stops_remote_effects()
    {
        var f = new FakeRelay();
        using var r = Relay(f);
        var now = new DateTime(2026, 10, 30, 12, 0, 0, DateTimeKind.Utc);
        r.Now = () => now;
        await r.StartAsync("light");
        f.Answer = _ => Json((HttpStatusCode)429, "{}");
        await r.PollOnceAsync();
        await r.PollOnceAsync();
        Assert.Equal(20, r.PollInterval);
        Assert.Null(r.LastEndedUtc);

        var ended = 0;
        r.SessionEnded += (_, _) => ended++;
        f.Answer = _ => Json(HttpStatusCode.NotFound, "{}");
        await r.PollOnceAsync();
        Assert.False(r.IsActive);
        Assert.Null(r.SessionCode);
        Assert.Equal(1, ended);
        Assert.Equal(now, r.LastEndedUtc);   // WPF LastEndedUtc: Circe's remote grace starts here
        now = now.AddMinutes(1);
        await r.StopAsync();
        Assert.Equal(now.AddMinutes(-1), r.LastEndedUtc); // idle cleanup does not restart grace
        Assert.Equal(new[] { false }, _stops);   // the subject's own run survives (#878)
    }

    [Fact]
    public async Task An_idle_controller_is_dropped_after_two_minutes_and_does_not_bounce_back_while_idle()
    {
        var f = new FakeRelay();
        using var r = Relay(f);
        var now = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        r.Now = () => now;
        await r.StartAsync("light");
        Poll(f, "{\"controller_connected\":true,\"controller_idle\":true}");
        await r.PollOnceAsync();
        Assert.True(r.ControllerConnected);
        now = now.AddSeconds(119);
        await r.PollOnceAsync();
        Assert.True(r.ControllerConnected);
        now = now.AddSeconds(2);
        await r.PollOnceAsync();
        Assert.False(r.ControllerConnected);
        await r.PollOnceAsync();
        Assert.False(r.ControllerConnected);
        Poll(f, "{\"controller_connected\":true,\"controller_idle\":false}");
        await r.PollOnceAsync();
        Assert.True(r.ControllerConnected);
    }

    // Owner, 2026-10-22: a controller's panic restores the panic key but never switches off a strict lock
    // the wearer set themselves (main used to write it off); one the controller set goes.
    [Fact]
    public void Panic_stop_restores_the_panic_key_and_only_the_controllers_strict_lock_goes()
    {
        var s = CoreSettings.Current;
        var (strict, panic) = (s.StrictLockEnabled, s.PanicKeyEnabled);
        try
        {
            (s.StrictLockEnabled, s.PanicKeyEnabled) = (true, false);
            Assert.Null(RemoteCommands.Execute("trigger_panic", null));
            Assert.True(s.StrictLockEnabled);
            Assert.True(s.PanicKeyEnabled);
            Assert.Equal(ConditioningControlPanel.Localization.Loc.Get("remote_invalid_hypnotube_url"), RemoteCommands.Execute("play_hypnotube", null));   // WPF :1422

            s.StrictLockEnabled = false;
            ConditioningControlPanel.Services.Remote.RemoteWearer.Take();
            Assert.Null(RemoteCommands.Execute("enable_strict_lock", null));
            Assert.True(s.StrictLockEnabled);
            Assert.Null(RemoteCommands.Execute("trigger_panic", null));
            Assert.False(s.StrictLockEnabled);
        }
        finally
        {
            ConditioningControlPanel.Services.Remote.RemoteWearer.Drop();
            (s.StrictLockEnabled, s.PanicKeyEnabled) = (strict, panic);
        }
    }

    // Owner, 2026-10-22: the controller leaving during a Lockdown that switched the panic key off leaves it
    // off; a strict lock the controller set before the Lockdown was never in Lockdown's record (row B145: the record
    // holds the wearer's own from the start), so the Lockdown's end puts the wearer's own back (row C44: renamed).
    [Fact]
    public async Task Controller_leave_mid_lockdown_never_rearms_panic_and_puts_the_wearers_own_strict_lock_back()
    {
        var s = CoreSettings.Current;
        var saved = (s.StrictLockEnabled, s.PanicKeyEnabled, s.LockdownForceStrictLock, s.LockdownDisablePanicKey, s.StopEffectsOnRemoteDisconnect);
        var prev = LockdownService.Current;
        var ld = LockdownService.Current = new LockdownService();
        try
        {
            (s.StrictLockEnabled, s.PanicKeyEnabled, s.LockdownForceStrictLock, s.LockdownDisablePanicKey, s.StopEffectsOnRemoteDisconnect) =
                (false, true, true, true, false);
            var f = new FakeRelay();
            using var r = new RemoteRelay(() => "tok", () => "uid-1", "9.9.9", RemoteCommands.Execute, RemoteCommands.StopEffects, f) { AutoPoll = false };
            await r.StartAsync("full");
            Poll(f, "{\"controller_connected\":true,\"commands\":[{\"id\":\"1\",\"action\":\"enable_strict_lock\"}]}");
            await r.PollOnceAsync();
            Assert.True(s.StrictLockEnabled);
            ld.Activate(TimeSpan.FromMinutes(30));
            Assert.False(ld.RecordedStrictLock);    // row B145: the wearer's own from the start, never the controller's (ordering 1)
            Assert.False(s.PanicKeyEnabled);

            Poll(f, "{\"controller_connected\":false}");
            await r.PollOnceAsync();
            Assert.False(s.PanicKeyEnabled);        // the Lockdown holds it off
            Assert.True(s.StrictLockEnabled);       // the Lockdown forced it
            Assert.False(ld.RecordedStrictLock);    // ...and will put the wearer's own back

            await r.StopAsync();                    // the session end asks the same rule
            Assert.False(s.PanicKeyEnabled);
            ld.Deactivate();
            Assert.True(s.PanicKeyEnabled);
            Assert.False(s.StrictLockEnabled);
        }
        finally
        {
            ld.Deactivate();
            ld.Dispose();
            LockdownService.Current = prev;
            ConditioningControlPanel.Services.Remote.RemoteWearer.Drop();
            (s.StrictLockEnabled, s.PanicKeyEnabled, s.LockdownForceStrictLock, s.LockdownDisablePanicKey, s.StopEffectsOnRemoteDisconnect) = saved;
        }
    }

    // WPF ReleaseHoldingsForExit (RemoteControlService.V2.cs:261, main bafe52cfc): exit hands back the controller's
    // strict lock before the final save, keeps the wearer's own, and refuses a command fetched before exit.
    [Fact]
    public async Task Exit_releases_the_controllers_strict_lock_keeps_the_wearers_and_refuses_late_commands()
    {
        var s = CoreSettings.Current;
        var saved = (s.StrictLockEnabled, s.PanicKeyEnabled);
        var savedInvoke = CoreDispatch.InvokeProvider;
        try
        {
            (s.StrictLockEnabled, s.PanicKeyEnabled) = (false, false);
            var f = new FakeRelay();
            using var r = new RemoteRelay(() => "tok", () => "uid-1", "9.9.9", RemoteCommands.Execute, _ => { }, f) { AutoPoll = false };
            await r.StartAsync("full");
            Assert.Null(RemoteCommands.Execute("enable_strict_lock", null));
            r.ReleaseHoldingsForExit();
            r.ReleaseHoldingsForExit();   // idempotent
            Assert.False(s.StrictLockEnabled);
            Assert.True(s.PanicKeyEnabled);

            s.StrictLockEnabled = true;   // the wearer's own
            ConditioningControlPanel.Services.Remote.RemoteWearer.Take();
            r.ReleaseHoldingsForExit();
            Assert.True(s.StrictLockEnabled);

            // A command fetched before exit whose UI dispatch lands after it is refused.
            s.StrictLockEnabled = false;
            Func<object?>? parked = null;
            CoreDispatch.InvokeProvider = (fn, _) => { parked ??= fn; return (false, null); };
            Poll(f, "{\"controller_connected\":true,\"commands\":[{\"id\":\"3\",\"action\":\"enable_strict_lock\"}]}");
            await r.PollOnceAsync();
            r.ReleaseHoldingsForExit();
            Assert.Equal("the controller left", parked!());
            Assert.False(s.StrictLockEnabled);
        }
        finally
        {
            ConditioningControlPanel.Services.Remote.RemoteWearer.Drop();
            (s.StrictLockEnabled, s.PanicKeyEnabled) = saved;
            CoreDispatch.InvokeProvider = savedInvoke;
        }
    }

    // Row C81: at exit both the hand-back (a spiral subscriber) and the safety release (a Strict Lock subscriber) throw.
    // The hand-back's error goes on, as at every other hand-back site; the member's Strict Lock and panic key are back,
    // the record is kept (no drop), and exit repaints no overlay, as before.
    [Fact]
    public async Task Exit_where_hand_back_and_release_both_throw_passes_on_the_hand_backs_error()
    {
        var s = CoreSettings.Current;
        var saved = (s.StrictLockEnabled, s.PanicKeyEnabled, s.SpiralEnabled);
        var oldRefresh = RemoteCommands.RefreshOverlays;
        int repaints = 0;
        System.ComponentModel.PropertyChangedEventHandler throwing = (_, e) =>
        {
            if (e.PropertyName == nameof(AppSettings.SpiralEnabled)) throw new InvalidOperationException("hand-back");
            if (e.PropertyName == nameof(AppSettings.StrictLockEnabled)) throw new InvalidOperationException("release");
        };
        try
        {
            (s.StrictLockEnabled, s.PanicKeyEnabled, s.SpiralEnabled) = (false, true, false);
            RemoteCommands.RefreshOverlays = () => { };
            using var r = new RemoteRelay(() => "tok", () => "uid-1", "9.9.9", RemoteCommands.Execute, _ => { }, new FakeRelay()) { AutoPoll = false };
            await r.StartAsync("full");
            Assert.Null(RemoteCommands.Execute("enable_strict_lock", null));
            Assert.Null(RemoteCommands.Execute("show_spiral", null));
            Assert.True(s.StrictLockEnabled && s.SpiralEnabled);
            RemoteCommands.RefreshOverlays = () => repaints++;
            s.PropertyChanged += throwing;
            var error = Assert.Throws<InvalidOperationException>(() => r.ReleaseHoldingsForExit());
            Assert.Equal("hand-back", error.Message);
            s.PropertyChanged -= throwing;
            Assert.False(s.StrictLockEnabled);
            Assert.True(s.PanicKeyEnabled);
            Assert.False(s.SpiralEnabled);
            Assert.True(ConditioningControlPanel.Services.Remote.RemoteWearer.Holding);   // the record stays for the next launch
            Assert.Equal(0, repaints);
        }
        finally
        {
            s.PropertyChanged -= throwing;
            RemoteCommands.RefreshOverlays = oldRefresh;
            ConditioningControlPanel.Services.Remote.RemoteWearer.Drop();
            (s.StrictLockEnabled, s.PanicKeyEnabled, s.SpiralEnabled) = saved;
        }
    }

    // The exit release keeps the Lockdown rule: its forced strict lock stays on, its disabled panic key stays off.
    [Fact]
    public async Task Exit_mid_lockdown_keeps_the_forced_strict_lock_and_the_panic_key_off()
    {
        var s = CoreSettings.Current;
        var saved = (s.StrictLockEnabled, s.PanicKeyEnabled, s.LockdownForceStrictLock, s.LockdownDisablePanicKey);
        var prev = LockdownService.Current;
        var ld = LockdownService.Current = new LockdownService();
        try
        {
            (s.StrictLockEnabled, s.PanicKeyEnabled, s.LockdownForceStrictLock, s.LockdownDisablePanicKey) = (false, true, true, true);
            using var r = new RemoteRelay(() => "tok", () => "uid-1", "9.9.9", RemoteCommands.Execute, _ => { }, new FakeRelay()) { AutoPoll = false };
            await r.StartAsync("full");
            Assert.Null(RemoteCommands.Execute("enable_strict_lock", null));
            ld.Activate(TimeSpan.FromMinutes(30));
            r.ReleaseHoldingsForExit();
            Assert.True(s.StrictLockEnabled);       // the Lockdown forced it
            Assert.False(s.PanicKeyEnabled);       // the Lockdown holds it off
            Assert.False(ld.RecordedStrictLock);   // ...and will put the wearer's own back
        }
        finally
        {
            ld.Deactivate();
            ld.Dispose();
            LockdownService.Current = prev;
            ConditioningControlPanel.Services.Remote.RemoteWearer.Drop();
            (s.StrictLockEnabled, s.PanicKeyEnabled, s.LockdownForceStrictLock, s.LockdownDisablePanicKey) = saved;
        }
    }

    // A crash mid-session: the recovery file hands the controller's strict lock back at the next launch.
    [Fact]
    public void A_crash_mid_session_heals_the_controllers_strict_lock_at_launch()
    {
        // A real settings service: the heal now saves at once before the file goes (B43), and keeps the file
        // when there is nothing to save to.
        var oldProvider = CoreSettings.ServiceProvider;
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        var s = CoreSettings.Current;
        var strict = s.StrictLockEnabled;
        var dir = ConditioningControlPanel.Services.Remote.RemoteWearer.Dir;
        var tmp = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ccp-remote-wearer-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(tmp);
        try
        {
            ConditioningControlPanel.Services.Remote.RemoteWearer.Dir = () => tmp;
            s.StrictLockEnabled = false;
            ConditioningControlPanel.Services.Remote.RemoteWearer.Take();
            Assert.Null(RemoteCommands.Execute("enable_strict_lock", null));
            Assert.True(System.IO.File.Exists(System.IO.Path.Combine(tmp, ConditioningControlPanel.Services.Remote.RemoteHoldings.FileName)));
            // the app dies here; the next launch:
            Assert.Equal(1, ConditioningControlPanel.Services.Remote.RemoteWearer.HealOnLaunch());
            Assert.False(s.StrictLockEnabled);
            Assert.False(System.IO.File.Exists(System.IO.Path.Combine(tmp, ConditioningControlPanel.Services.Remote.RemoteHoldings.FileName)));
        }
        finally
        {
            ConditioningControlPanel.Services.Remote.RemoteWearer.Drop();
            ConditioningControlPanel.Services.Remote.RemoteWearer.Dir = dir;
            s.StrictLockEnabled = strict;
            CoreSettings.ServiceProvider = oldProvider;
            System.IO.Directory.Delete(tmp, true);
        }
    }
    // main 71cfc4185 (ccp-bugs #1340): the controller leaving hands back the panic key and the strict
    // lock IT switched on; a strict lock the subject set stays.
    [Fact]
    public async Task Controller_leave_releases_the_controllers_strict_lock_and_the_panic_key_only()
    {
        var s = CoreSettings.Current;
        var saved = (s.StrictLockEnabled, s.PanicKeyEnabled, s.StopEffectsOnRemoteDisconnect);
        try
        {
            (s.StrictLockEnabled, s.PanicKeyEnabled, s.StopEffectsOnRemoteDisconnect) = (false, false, false);
            var f = new FakeRelay();
            using var r = new RemoteRelay(() => "tok", () => "uid-1", "9.9.9", RemoteCommands.Execute, _ => { }, f) { AutoPoll = false };
            await r.StartAsync("full");
            Poll(f, "{\"controller_connected\":true,\"commands\":[{\"id\":\"1\",\"action\":\"enable_strict_lock\"}]}");
            await r.PollOnceAsync();
            Assert.True(s.StrictLockEnabled);
            Poll(f, "{\"controller_connected\":false}");
            await r.PollOnceAsync();
            Assert.False(s.StrictLockEnabled);
            Assert.True(s.PanicKeyEnabled);

            s.StrictLockEnabled = true;   // the subject's own
            Poll(f, "{\"controller_connected\":true,\"commands\":[{\"id\":\"2\",\"action\":\"enable_strict_lock\"}]}");
            await r.PollOnceAsync();
            Poll(f, "{\"controller_connected\":false}");
            await r.PollOnceAsync();
            Assert.True(s.StrictLockEnabled);
        }
        finally { (s.StrictLockEnabled, s.PanicKeyEnabled, s.StopEffectsOnRemoteDisconnect) = saved; }
    }

    // main 7b22ece8c (ccp-bugs #1065): no toy -> refused, never a silent "ok".
    [Fact]
    public void Trigger_haptic_with_no_toy_is_refused()
    {
        var prev = CoreHaptics.Service;
        try
        {
            CoreHaptics.Service = null;
            Assert.Equal("no_device", RemoteCommands.Execute("trigger_haptic", null));
        }
        finally { CoreHaptics.Service = prev; }
    }

    private const string Loop = "{\"levels\":[50,80],\"step_ms\":100,\"loop\":true}";

    /// <summary>A stepped-clock driver in place of the static one (P08), restored after (P02).</summary>
    private static void WithSteppedHaptics(Action<PopQuizSchedulerTests.FakeClock, List<int>> body)
    {
        var prev = RemoteCommands.RemoteHaptics;
        var clock = new PopQuizSchedulerTests.FakeClock();
        var sent = new List<int>();
        RemoteCommands.RemoteHaptics = new ConditioningControlPanel.Services.Remote.CoreRemoteHapticDriver(() => 1.0, clock)
        { Sink = steps => { sent.Add(steps.Count); return null; } };
        try { body(clock, sent); }
        finally { RemoteCommands.RemoteHaptics.Stop(); RemoteCommands.RemoteHaptics = prev; }
    }

    private static string Cmd(string id, string action, string p = "{}") =>
        "{\"controller_connected\":true,\"commands\":[{\"id\":\"" + id + "\",\"action\":\"" + action + "\",\"params\":" + p + "}]}";

    // main 719ed9ca5: a looping pattern keeps playing until haptic_stop, a leaving controller, or panic
    // ends it; after panic the loop never comes back (HapticMixer.PanicStop only mutes 400 ms).
    [Fact]
    public void Remote_haptics_play_and_every_stop_path_ends_them() => WithSteppedHaptics((clock, sent) =>
    {
        var f = new FakeRelay();
        using var r = new RemoteRelay(() => "tok", () => "uid-1", "9.9.9", RemoteCommands.Execute, _ => { }, f) { AutoPoll = false };
        r.StartAsync("full").Wait();
        var d = RemoteCommands.RemoteHaptics;
        void Playing(string id) { Poll(f, Cmd(id, "haptic_pattern", Loop)); r.PollOnceAsync().Wait(); Assert.True(d.IsPlaying); clock.Advance(TimeSpan.FromSeconds(2)); Assert.True(sent.Count > 1); }
        void Silent() { Assert.False(d.IsPlaying); var n = sent.Count; clock.Advance(TimeSpan.FromSeconds(5)); Assert.Equal(n, sent.Count); }

        Playing("1");
        Poll(f, Cmd("2", "haptic_stop")); r.PollOnceAsync().Wait();
        Silent();

        Playing("3");
        Poll(f, "{\"controller_connected\":false}"); r.PollOnceAsync().Wait();
        Silent();

        Playing("4");
        RemoteCommands.StopHaptics();   // every panic path on both heads
        Silent();

        Assert.Equal("no pattern", RemoteCommands.Execute("haptic_pattern", new JObject()));
    });

    // Review M1 (row B22): the server does not empty the queue when the controller leaves, so a looping pattern
    // and "show spiral" sent just before a disconnect arrive in the same poll as the leave. Nothing in that poll
    // runs; a normal connected poll still runs its commands.
    [Fact]
    public void Commands_that_arrive_with_the_leave_never_run() => WithSteppedHaptics((clock, sent) =>
    {
        var f = new FakeRelay();
        var ran = new List<string>();
        using var r = new RemoteRelay(() => "tok", () => "uid-1", "9.9.9",
            (a, p) => { ran.Add(a); return RemoteCommands.Execute(a, p); }, _ => { }, f) { AutoPoll = false };
        r.StartAsync("full").Wait();
        Poll(f, "{\"controller_connected\":true}"); r.PollOnceAsync().Wait();
        Assert.True(r.ControllerConnected);

        Poll(f, "{\"controller_connected\":false,\"commands\":[{\"id\":\"1\",\"action\":\"haptic_pattern\",\"params\":" + Loop
            + "},{\"id\":\"2\",\"action\":\"show_spiral\"}]}");
        r.PollOnceAsync().Wait();
        Assert.False(r.ControllerConnected);
        Assert.Empty(ran);
        Assert.False(RemoteCommands.RemoteHaptics.IsPlaying);
        var n = sent.Count;
        clock.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(n, sent.Count);

        // A poll that still says nobody is connected runs nothing either.
        Poll(f, Cmd("3", "haptic_pattern", Loop).Replace("\"controller_connected\":true", "\"controller_connected\":false"));
        r.PollOnceAsync().Wait();
        Assert.Empty(ran);
        Assert.False(RemoteCommands.RemoteHaptics.IsPlaying);

        // A controller that comes back and sends a command is served as before.
        Poll(f, Cmd("4", "haptic_pattern", Loop)); r.PollOnceAsync().Wait();
        Assert.Equal(new[] { "haptic_pattern" }, ran);
        Assert.True(RemoteCommands.RemoteHaptics.IsPlaying);
    });

    // Row C1: the server does not empty the queue at a leave, so a controller who presses "Stop everything" and
    // leaves within one poll sends the stop together with the leave. The stops in that poll run; a start beside
    // them does not.
    [Fact]
    public async Task A_stop_that_arrives_with_the_leave_still_runs_and_nothing_else_does()
    {
        var f = new FakeRelay();
        using var r = Relay(f);
        await r.StartAsync("full");
        Poll(f, "{\"controller_connected\":true}");
        await r.PollOnceAsync();
        Assert.True(r.ControllerConnected);

        Poll(f, "{\"controller_connected\":false,\"commands\":[{\"id\":\"1\",\"action\":\"trigger_panic\"},"
            + "{\"id\":\"2\",\"action\":\"start_flash\"},{\"id\":\"3\",\"action\":\"haptic_stop\"},{\"id\":\"4\",\"action\":\"show_spiral\"}]}");
        await r.PollOnceAsync();
        Assert.False(r.ControllerConnected);
        Assert.Equal(new[] { "trigger_panic", "haptic_stop" }, _ran);
    }

    // Row C1: a stop that lands late on the UI runs although a panic or a leave moved the generation since its
    // poll; a start in the same place is still refused.
    [Fact]
    public void A_stop_in_flight_outlives_a_panic_or_a_leave_and_a_start_does_not() => WithSteppedHaptics((clock, sent) =>
    {
        var saved = CoreDispatch.InvokeProvider;
        Func<object?>? parked = null;
        try
        {
            var f = new FakeRelay();
            using var r = Relay(f);
            r.StartAsync("full").Wait();
            Poll(f, "{\"controller_connected\":true}"); r.PollOnceAsync().Wait();
            CoreDispatch.InvokeProvider = (fn, _) => { if (parked == null) { parked = fn; return (false, null); } return (true, fn()); };

            Poll(f, Cmd("1", "start_flash")); r.PollOnceAsync().Wait();
            RemoteCommands.StopHaptics();   // a panic
            Assert.Equal("stopped by panic", parked!());

            parked = null;
            Poll(f, Cmd("2", "haptic_stop")); r.PollOnceAsync().Wait();
            RemoteCommands.StopHaptics();
            Assert.Null(parked!());

            parked = null;
            Poll(f, Cmd("3", "trigger_panic")); r.PollOnceAsync().Wait();
            Poll(f, "{\"controller_connected\":false}"); r.PollOnceAsync().Wait();
            Assert.Null(parked!());
            Assert.Equal(new[] { "haptic_stop", "trigger_panic" }, _ran);
        }
        finally { CoreDispatch.InvokeProvider = saved; }
    });

    // Row C14: a stop still waiting on the UI when the session ends (or the app exits) never runs after the hand-back:
    // stop_brain_drain saves the switch, and with the wearer's record gone nothing would hand the member's own back.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_stop_waiting_on_the_ui_never_runs_after_the_session_end(bool exit) => WithSteppedHaptics((clock, sent) =>
    {
        var oldSettings = CoreSettings.ServiceProvider;
        var savedHooks = (CoreDispatch.InvokeProvider, CoreEngine.StartBrainDrain, CoreEngine.StopBrainDrain);
        var dir = Directory.CreateTempSubdirectory("ccp-remote-c14-").FullName;
        var settings = new SettingsService(Path.Combine(dir, "settings.json"));
        CoreSettings.ServiceProvider = () => settings;
        Func<object?>? parked = null;
        var drainStops = 0;
        try
        {
            settings.Current.BrainDrainEnabled = true;   // the member's own switch
            (CoreEngine.StartBrainDrain, CoreEngine.StopBrainDrain) = (() => { }, () => drainStops++);
            var f = new FakeRelay();
            using var r = new RemoteRelay(() => "tok", () => "uid-1", "9.9.9", RemoteCommands.Execute, _ => { }, f) { AutoPoll = false };
            r.StartAsync("full").Wait();
            Poll(f, "{\"controller_connected\":true}"); r.PollOnceAsync().Wait();
            CoreDispatch.InvokeProvider = (fn, _) => { if (parked == null) { parked = fn; return (false, null); } return (true, fn()); };

            Poll(f, Cmd("1", "stop_brain_drain")); r.PollOnceAsync().Wait();
            Assert.NotNull(parked);
            if (exit) r.ReleaseHoldingsForExit(); else r.StopAsync().Wait();

            Assert.NotNull(parked!());   // refused
            Assert.True(settings.Current.BrainDrainEnabled);
            Assert.Equal(0, drainStops);
        }
        finally
        {
            (CoreDispatch.InvokeProvider, CoreEngine.StartBrainDrain, CoreEngine.StopBrainDrain) = savedHooks;
            ConditioningControlPanel.Services.Remote.RemoteWearer.Drop();
            CoreSettings.ServiceProvider = oldSettings;
            try { Directory.Delete(dir, true); } catch { }
        }
    });

    // Row C39: the poll notes the leave, panic and session generations BEFORE its request goes out, so a panic or
    // the exit while the request is in flight makes what it fetched stale. A panic still lets a stop through (row
    // C1); after the exit nothing runs, stops included (row C14).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_poll_in_flight_across_a_panic_or_the_exit_runs_nothing_it_fetched_but_a_panics_stop(bool exit) => WithSteppedHaptics((clock, sent) =>
    {
        var f = new FakeRelay();
        using var r = Relay(f);
        r.StartAsync("full").Wait();
        Poll(f, "{\"controller_connected\":true}"); r.PollOnceAsync().Wait();

        var held = "{\"controller_connected\":true,\"commands\":[{\"id\":\"1\",\"action\":\"start_flash\"},"
            + "{\"id\":\"2\",\"action\":\"haptic_stop\"}]}";
        f.Answer = path =>
        {
            if (path != "/v2/remote/poll") return Json(HttpStatusCode.OK, "{}");
            if (exit) r.ReleaseHoldingsForExit(); else RemoteCommands.StopHaptics();   // lands while the request is out
            return Json(HttpStatusCode.OK, held);
        };
        r.PollOnceAsync().Wait();

        Assert.DoesNotContain("start_flash", _ran);
        if (exit) Assert.Empty(_ran);
        else Assert.Equal(new[] { "haptic_stop" }, _ran);
    });

    // Row C1: the stop-class list holds only verbs that stop, lower, release or restore.
    [Fact]
    public void Only_stopping_verbs_are_stop_class()
    {
        foreach (var a in new[] { "trigger_panic", "haptic_stop", "stop_wallpaper", "unduck_audio", "stop_video", "stop_session", "pause_session" })
            Assert.True(RemoteCommandGate.OnlyStops(a), a);
        foreach (var a in new[] { "start_flash", "show_spiral", "stop_spiral", "stop_pink_filter", "haptic_pattern", "haptic_level",
                     "trigger_haptic", "duck_audio", "start_session", "resume_session", "enable_strict_lock", "disable_strict_lock",
                     "enable_panic", "disable_panic", "trigger_wallpaper", "", null })
            Assert.False(RemoteCommandGate.OnlyStops(a), a);
    }

    // Review Y8 (row B27): the wearer's own network drops, so the controller can no longer reach a looping pattern.
    // Three failed polls in a row stop the remote toys, once; a later good poll carries on as before.
    [Theory]
    [InlineData(true)]    // no network: the request throws
    [InlineData(false)]   // the relay answers with a server error
    public void Three_failed_polls_in_a_row_stop_the_remote_toys(bool throws) => WithSteppedHaptics((clock, sent) =>
    {
        var f = new FakeRelay();
        using var r = new RemoteRelay(() => "tok", () => "uid-1", "9.9.9", RemoteCommands.Execute, _ => { }, f) { AutoPoll = false };
        r.StartAsync("full").Wait();
        var d = RemoteCommands.RemoteHaptics;
        Poll(f, Cmd("1", "haptic_pattern", Loop)); r.PollOnceAsync().Wait();
        Assert.True(d.IsPlaying);

        f.Answer = _ => throws ? throw new HttpRequestException("no network") : Json(HttpStatusCode.InternalServerError, "{}");
        r.PollOnceAsync().Wait();
        r.PollOnceAsync().Wait();
        Assert.True(d.IsPlaying);                  // two failures: a blip, the pattern plays on
        r.PollOnceAsync().Wait();
        Assert.False(d.IsPlaying);                 // the third: stopped
        var n = sent.Count;
        clock.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(n, sent.Count);
        r.PollOnceAsync().Wait();
        Assert.True(r.IsActive);                   // the session itself stays

        Poll(f, Cmd("2", "haptic_pattern", Loop)); r.PollOnceAsync().Wait();
        Assert.True(d.IsPlaying);                  // the network is back: the controller is served as before
        Assert.True(r.ControllerConnected);
    });

    // Row C7: a throw while the status push is built (its UI call) after a good poll is not a failed poll, so it
    // never brings the toy stop forward; failed poll requests still count, three in a row stop the toys.
    [Fact]
    public void A_status_push_that_throws_is_not_a_failed_poll() => WithSteppedHaptics((clock, sent) =>
    {
        var f = new FakeRelay();
        using var r = new RemoteRelay(() => "tok", () => "uid-1", "9.9.9", RemoteCommands.Execute, _ => { }, f) { AutoPoll = false };
        r.StartAsync("full").Wait();
        r.SessionsProvider = () => throw new InvalidOperationException("the status's UI call failed");
        var d = RemoteCommands.RemoteHaptics;
        Poll(f, Cmd("1", "haptic_pattern", Loop)); r.PollOnceAsync().Wait();   // a good poll; its status push throws
        Assert.True(d.IsPlaying);

        f.Answer = _ => Json(HttpStatusCode.InternalServerError, "{}");
        r.PollOnceAsync().Wait();
        r.PollOnceAsync().Wait();
        Assert.True(d.IsPlaying);                  // two failed polls: the throw before them did not count as a third
        r.PollOnceAsync().Wait();
        Assert.False(d.IsPlaying);                 // the third failed poll: stopped
    });

    // Row B22: the leave generation is noted before the controller state is applied, so a command of the poll
    // that carries the leave and lands late on the UI is refused as "the controller left".
    [Fact]
    public async Task The_leave_generation_is_read_before_the_leave_of_the_same_poll()
    {
        var f = new FakeRelay();
        using var r = Relay(f);
        var now = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        r.Now = () => now;
        await r.StartAsync("full");
        Poll(f, "{\"controller_connected\":true,\"controller_idle\":true}");
        await r.PollOnceAsync();
        Assert.True(r.ControllerConnected);
        now = now.AddSeconds(121);   // the idle drop lands in this poll, beside a command
        Poll(f, "{\"controller_connected\":true,\"controller_idle\":true,\"commands\":[{\"id\":\"1\",\"action\":\"start_flash\"}]}");
        await r.PollOnceAsync();
        Assert.False(r.ControllerConnected);
        Assert.Empty(_ran);
    }

    // Safety review P1/P2: a command fetched before a panic or a leave never runs after it, however
    // late its UI dispatch lands; a late enable_strict_lock that did land before the leave is released.
    [Fact]
    public void A_command_in_flight_never_outlives_a_panic_or_a_leave() => WithSteppedHaptics((clock, sent) =>
    {
        var s = CoreSettings.Current;
        var saved = (s.StrictLockEnabled, s.PanicKeyEnabled, CoreDispatch.InvokeProvider);
        Func<object?>? parked = null;
        try
        {
            (s.StrictLockEnabled, s.PanicKeyEnabled) = (false, true);
            var f = new FakeRelay();
            using var r = new RemoteRelay(() => "tok", () => "uid-1", "9.9.9", RemoteCommands.Execute, _ => { }, f) { AutoPoll = false };
            r.StartAsync("full").Wait();
            Poll(f, "{\"controller_connected\":true}"); r.PollOnceAsync().Wait();
            // The UI thread is busy: the first dispatch times out. Avalonia cancels it then; here it is parked and
            // run by hand, to prove the generation check refuses it even if it did land late. The rest run at once.
            CoreDispatch.InvokeProvider = (fn, _) => { if (parked == null) { parked = fn; return (false, null); } return (true, fn()); };

            Poll(f, Cmd("1", "haptic_level", "{\"level\":60,\"ms\":3000}")); r.PollOnceAsync().Wait();
            RemoteCommands.StopHaptics();
            Assert.Equal("stopped by panic", parked!());
            Assert.False(RemoteCommands.RemoteHaptics.IsPlaying);

            parked = null;
            Poll(f, Cmd("2", "haptic_pattern", Loop)); r.PollOnceAsync().Wait();
            Poll(f, "{\"controller_connected\":false}"); r.PollOnceAsync().Wait();
            Assert.Equal("the controller left", parked!());
            Assert.False(RemoteCommands.RemoteHaptics.IsPlaying);

            Poll(f, "{\"controller_connected\":true}"); r.PollOnceAsync().Wait();
            parked = null;
            Poll(f, Cmd("3", "enable_strict_lock")); r.PollOnceAsync().Wait();
            Assert.Null(parked!());          // lands late, still before the leave
            Assert.True(s.StrictLockEnabled);
            Poll(f, "{\"controller_connected\":false}"); r.PollOnceAsync().Wait();
            Assert.False(s.StrictLockEnabled);
        }
        finally { (s.StrictLockEnabled, s.PanicKeyEnabled, CoreDispatch.InvokeProvider) = saved; }
    });

    // Safety review P2: Avalonia cancels an Invoke that times out, so after a UI stall the leave cleanup is
    // posted instead: the loop stops, the controller's strict lock goes, the panic key comes back.
    [Fact]
    public void A_leave_during_a_ui_stall_still_releases_everything() => WithSteppedHaptics((clock, sent) =>
    {
        var s = CoreSettings.Current;
        var saved = (s.StrictLockEnabled, s.PanicKeyEnabled, CoreDispatch.InvokeProvider, CoreDispatch.PostProvider);
        try
        {
            (s.StrictLockEnabled, s.PanicKeyEnabled) = (false, true);
            var f = new FakeRelay();
            using var r = new RemoteRelay(() => "tok", () => "uid-1", "9.9.9", RemoteCommands.Execute, _ => { }, f) { AutoPoll = false };
            r.StartAsync("full").Wait();
            Poll(f, "{\"controller_connected\":true}"); r.PollOnceAsync().Wait();
            Poll(f, Cmd("1", "enable_strict_lock")); r.PollOnceAsync().Wait();
            Poll(f, Cmd("2", "haptic_pattern", Loop)); r.PollOnceAsync().Wait();
            s.PanicKeyEnabled = false;
            Assert.True(s.StrictLockEnabled && RemoteCommands.RemoteHaptics.IsPlaying);

            var posted = new List<Action>();
            CoreDispatch.InvokeProvider = (_, _) => (false, null);   // the UI is stalled: Avalonia cancels the call
            CoreDispatch.PostProvider = posted.Add;
            Poll(f, "{\"controller_connected\":false}"); r.PollOnceAsync().Wait();
            Assert.True(RemoteCommands.RemoteHaptics.IsPlaying);       // nothing ran on the stalled UI yet
            foreach (var a in posted.ToArray()) a();                  // the UI drains
            Assert.False(RemoteCommands.RemoteHaptics.IsPlaying);
            Assert.False(s.StrictLockEnabled);
            Assert.True(s.PanicKeyEnabled);
        }
        finally { (s.StrictLockEnabled, s.PanicKeyEnabled, CoreDispatch.InvokeProvider, CoreDispatch.PostProvider) = saved; }
    });

    // Audit #1937: ending the session stops the controller's effects on the UI thread (they close
    // windows), and still stops them, posted, when a stalled UI cancels the Invoke.
    [Fact]
    public async Task Ending_the_session_stops_effects_on_the_ui_thread()
    {
        var saved = (CoreDispatch.InvokeProvider, CoreDispatch.PostProvider);
        try
        {
            var onUi = false;
            var stoppedOnUi = new List<bool>();
            CoreDispatch.InvokeProvider = (fn, _) => { onUi = true; try { return (true, fn()); } finally { onUi = false; } };
            var f = new FakeRelay();
            using (var r = new RemoteRelay(() => "tok", () => "uid-1", "9.9.9", (_, _) => null, _ => stoppedOnUi.Add(onUi), f) { AutoPoll = false })
            {
                await r.StartAsync("full");
                await r.StopAsync();
            }
            Assert.Equal(new[] { true }, stoppedOnUi);

            var posted = new List<Action>();
            CoreDispatch.InvokeProvider = (_, _) => (false, null);
            CoreDispatch.PostProvider = posted.Add;
            stoppedOnUi.Clear();
            using (var r = new RemoteRelay(() => "tok", () => "uid-1", "9.9.9", (_, _) => null, _ => stoppedOnUi.Add(onUi), f) { AutoPoll = false })
            {
                await r.StartAsync("full");
                await r.StopAsync();
                Assert.Empty(stoppedOnUi);
                foreach (var a in posted.ToArray()) a();
                Assert.Single(stoppedOnUi);
            }
        }
        finally { (CoreDispatch.InvokeProvider, CoreDispatch.PostProvider) = saved; }
    }

    // WPF RemoteControlService.EndSessionNow (leash cut): the session ends HERE at once, the relay is told after.
    [Fact]
    public async Task End_session_now_ends_locally_before_the_relay_is_told()
    {
        var f = new FakeRelay();
        RemoteRelay? relay = null;
        var stopSent = new TaskCompletionSource<(bool ActiveThen, int StopsThen, JObject Body)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var start = f.Answer;
        f.Answer = path =>
        {
            if (path == "/v2/remote/stop") stopSent.TrySetResult((relay!.IsActive, _stops.Count, f.Seen[^1].Body));
            return start(path);
        };
        using var r = relay = Relay(f);
        await r.StartAsync("full");

        r.EndSessionNow();

        Assert.False(r.IsActive);
        var sent = await stopSent.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(sent.ActiveThen);           // ended here before the request went out
        Assert.Equal(1, sent.StopsThen);
        Assert.Equal("uid-1", (string?)sent.Body["unified_id"]);
        r.EndSessionNow();                       // safe with no session
        Assert.Single(_stops);
    }

    // main d39969827: 1 s polls while a connected controller is busy; a 429 still backs off from 5 s.
    [Fact]
    public async Task Hot_cadence_while_the_controller_is_busy()
    {
        var f = new FakeRelay();
        using var r = Relay(f);
        var now = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        r.Now = () => now;
        await r.StartAsync("light");
        Poll(f, "{\"controller_connected\":true,\"commands\":[{\"id\":\"1\",\"action\":\"start_flash\"}]}");
        await r.PollOnceAsync();
        Assert.Equal(RemoteRelay.HotPollSeconds, r.PollInterval);
        f.Answer = _ => Json((HttpStatusCode)429, "{}");
        await r.PollOnceAsync();
        Assert.Equal(10, r.PollInterval);
        Poll(f, "{\"controller_connected\":true}");
        now = now.AddSeconds(61);
        await r.PollOnceAsync();
        Assert.Equal(RemoteRelay.PollIntervalSeconds, r.PollInterval);
    }

    [Fact]
    public async Task More_signal_bypasses_emote_debounce_and_reports_failure()
    {
        var f = new FakeRelay();
        using var r = Relay(f);
        Assert.False(await r.SendSignalAsync("more"));
        await r.StartAsync("light");
        Assert.True((await r.SendEmoteAsync("hello", "", "custom")).ok);
        Assert.True(await r.SendSignalAsync("more"));
        var body = f.Seen.Last(s => s.Path == "/v2/remote/emote").Body;
        Assert.Equal("uid-1", (string?)body["unified_id"]);
        Assert.Equal("more", (string?)body["text"]);
        Assert.Equal("", (string?)body["icon"]);
        Assert.Equal("signal", (string?)body["kind"]);
        f.Answer = _ => Json(HttpStatusCode.ServiceUnavailable, "{}");
        Assert.False(await r.SendSignalAsync("more"));
        await r.StopAsync();
    }

    [Fact]
    public async Task Emotes_post_trimmed_debounce_double_clicks_and_report_the_rate_limit()
    {
        var f = new FakeRelay();
        using var r = Relay(f);
        var now = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        r.Now = () => now;
        Assert.Equal((false, "session not active", (int?)null), await r.SendEmoteAsync("hi", "", "custom"));
        await r.StartAsync("light");

        Assert.True((await r.SendEmoteAsync("  " + new string('x', 70) + " ", "123456789", "preset")).ok);
        var body = f.Seen.Last(s => s.Path == "/v2/remote/emote").Body;
        Assert.Equal(60, body["text"]!.ToString().Length);
        Assert.Equal("12345678", body["icon"]!.ToString());
        Assert.Equal("uid-1", body["unified_id"]!.ToString());

        now = now.AddMilliseconds(100);   // a double click: swallowed, nothing posted
        var posts = f.Seen.Count;
        Assert.Equal("debounced", (await r.SendEmoteAsync("again", "", "custom")).error);
        Assert.Equal(posts, f.Seen.Count);

        now = now.AddMilliseconds(RemoteRelay.EmoteDebounceMs);
        f.Answer = _ => Json((HttpStatusCode)429, "{\"retry_after_seconds\":7}");
        Assert.Equal((false, "rate_limited", (int?)7), await r.SendEmoteAsync("again", "", "custom"));
    }
    [Fact]
    public void Custom_subliminal_uses_the_silent_custom_surface_and_blank_input_is_a_noop()
    {
        var old = (CoreSubliminal.ShowProvider, CoreSubliminal.CustomShowProvider);
        var spoken = new List<string>();
        var custom = new List<string>();
        CoreSubliminal.ShowProvider = spoken.Add;
        CoreSubliminal.CustomShowProvider = custom.Add;
        try
        {
            Assert.Null(RemoteCommands.Execute("trigger_custom_subliminal", new JObject { ["text"] = "<b>Relax</b>" }));
            Assert.Equal(new[] { "<b>Relax</b>" }, custom);   // the head sanitizes before haptic/card
            Assert.Empty(spoken);                          // never a linked whisper or 20 XP
            Assert.Null(RemoteCommands.Execute("trigger_custom_subliminal", new JObject { ["text"] = "  " }));
            Assert.Single(custom);
            CoreSubliminal.CustomShowProvider = null;
            Assert.Equal(RemoteCommands.NotOnThisBuild,
                RemoteCommands.Execute("trigger_custom_subliminal", new JObject { ["text"] = "Relax" }));
            Assert.Empty(spoken);                          // never fall back to an audible phrase
        }
        finally { (CoreSubliminal.ShowProvider, CoreSubliminal.CustomShowProvider) = old; }
    }

    // WPF RemoteControlService.cs:1145-1171, 1191-1195: a controller leave stops Brain Drain
    // when opted in, but a remote-started session and its engine continue.
    [Theory]
    [InlineData(true, true, false, false)]
    [InlineData(true, true, false, true)]
    [InlineData(true, false, true, false)]
    [InlineData(false, true, true, false)]
    public async Task Controller_leave_stops_session_owned_brain_drain_only_for_opted_in_remote_run(bool remote, bool stopOnDisconnect, bool remainsPlaying, bool remoteStoppedFirst)
    {
        var oldProvider = CoreSettings.ServiceProvider;
        var old = (CoreSession.IsSessionRunningProvider, CoreSession.IsSessionPausedProvider,
            CoreEngine.StartBrainDrain, CoreEngine.StopBrainDrain, RemoteCommands.IsSessionRemoteStarted, RemoteCommands.StopSession);
        var dir = Directory.CreateTempSubdirectory("ccp-remote-brain-");
        var settings = new SettingsService(Path.Combine(dir.FullName, "settings.json"));
        var playing = false;
        SessionRunner? runner = null;
        try
        {
            CoreSettings.ServiceProvider = () => settings;
            settings.Current.StopEffectsOnRemoteDisconnect = stopOnDisconnect;
            CoreEngine.StartBrainDrain = () => playing = true;
            CoreEngine.StopBrainDrain = () => playing = false;
            runner = new SessionRunner(new SessionLogService());
            var session = new Session { Id = "remote-brain", DurationMinutes = 30 };
            session.Settings.BrainDrainEnabled = true;
            runner.Start(session);
            RemoteCommands.IsSessionRemoteStarted = () => remote && ReferenceEquals(runner.CurrentSession, session);
            RemoteCommands.StopSession = () => runner.Stop();
            Assert.True(playing);
            var f = new FakeRelay();
            using var r = new RemoteRelay(() => "tok", () => "uid-1", "9.9.9", RemoteCommands.Execute, RemoteCommands.StopEffects, f) { AutoPoll = false };
            await r.StartAsync("full");
            Poll(f, "{\"controller_connected\":true}"); await r.PollOnceAsync();
            if (remoteStoppedFirst)
            {
                Poll(f, Cmd("1", "stop_brain_drain")); await r.PollOnceAsync();
                Assert.False(playing);
            }
            Poll(f, "{\"controller_connected\":false}"); await r.PollOnceAsync();
            Assert.True(settings.Current.BrainDrainEnabled); // the saved session setting is handed back
            Assert.Equal(remainsPlaying, playing);
            Assert.True(runner.IsRunning);
            Assert.Same(session, runner.CurrentSession);
            Assert.True(CoreEngine.IsRunning);
        }
        finally
        {
            try { runner?.Stop(); CoreEngine.Stop(); ConditioningControlPanel.Services.Remote.RemoteWearer.Drop(); }
            finally
            {
                (CoreSession.IsSessionRunningProvider, CoreSession.IsSessionPausedProvider,
                    CoreEngine.StartBrainDrain, CoreEngine.StopBrainDrain, RemoteCommands.IsSessionRemoteStarted, RemoteCommands.StopSession) = old;
                settings.SealForReset();
                CoreSettings.ServiceProvider = oldProvider;
                dir.Delete(recursive: true);
            }
        }
    }

    [Theory]
    [InlineData("end", false)]
    [InlineData("panic", false)]
    [InlineData("disconnect", false)]
    [InlineData("end", true)]
    public async Task Melt_verbs_restore_the_wearers_setting_and_player(string end, bool own)
    {
        var s = CoreSettings.Current;
        var saved = (s.BrainDrainEnabled, s.StopEffectsOnRemoteDisconnect, CoreEngine.StartBrainDrain, CoreEngine.StopBrainDrain);
        var starts = 0; var stops = 0;
        try
        {
            s.BrainDrainEnabled = own; s.StopEffectsOnRemoteDisconnect = true;
            CoreEngine.StartBrainDrain = () => starts++;
            CoreEngine.StopBrainDrain = () => stops++;
            var f = new FakeRelay();
            using var r = new RemoteRelay(() => "tok", () => "uid-1", "9.9.9", RemoteCommands.Execute, RemoteCommands.StopEffects, f) { AutoPoll = false };
            await r.StartAsync("full");
            Poll(f, Cmd("1", "start_brain_drain")); await r.PollOnceAsync();
            Assert.True(s.BrainDrainEnabled); Assert.Equal(1, starts);
            if (end == "end") await r.StopAsync();
            else if (end == "panic") RemoteCommands.StopEffects(true);
            else { Poll(f, "{\"controller_connected\":false}"); await r.PollOnceAsync(); }
            Assert.Equal(own, s.BrainDrainEnabled);
            if (!own) Assert.True(stops > 0);
        }
        finally
        {
            ConditioningControlPanel.Services.Remote.RemoteWearer.Drop();
            (s.BrainDrainEnabled, s.StopEffectsOnRemoteDisconnect, CoreEngine.StartBrainDrain, CoreEngine.StopBrainDrain) = saved;
        }
    }

    [Fact]
    public void Melt_stop_verb_turns_the_setting_and_player_off()
    {
        var s = CoreSettings.Current;
        var saved = (s.BrainDrainEnabled, CoreEngine.StopBrainDrain);
        var stops = 0;
        try
        {
            s.BrainDrainEnabled = true; CoreEngine.StopBrainDrain = () => stops++;
            Assert.Null(RemoteCommands.Execute("stop_brain_drain", null));
            Assert.False(s.BrainDrainEnabled); Assert.Equal(1, stops);
        }
        finally { (s.BrainDrainEnabled, CoreEngine.StopBrainDrain) = saved; }
    }

    [Fact]
    public async Task Melt_stop_hands_the_wearers_on_value_and_player_back_at_end()
    {
        var s = CoreSettings.Current;
        var saved = (s.BrainDrainEnabled, s.AudioOnlySession, CoreEngine.StartBrainDrain, CoreEngine.StopBrainDrain);
        var starts = 0; var stops = 0;
        try
        {
            s.BrainDrainEnabled = true; s.AudioOnlySession = false;
            CoreEngine.StartBrainDrain = () => starts++; CoreEngine.StopBrainDrain = () => stops++;
            CoreEngine.Start(); starts = 0;
            var f = new FakeRelay();
            using var r = new RemoteRelay(() => "tok", () => "uid-1", "9.9.9", RemoteCommands.Execute, RemoteCommands.StopEffects, f) { AutoPoll = false };
            await r.StartAsync("full");
            Poll(f, Cmd("1", "stop_brain_drain")); await r.PollOnceAsync();
            Assert.False(s.BrainDrainEnabled); Assert.Equal(1, stops);
            await r.StopAsync();
            Assert.True(s.BrainDrainEnabled); Assert.Equal(1, starts);
        }
        finally
        {
            CoreEngine.Stop();
            ConditioningControlPanel.Services.Remote.RemoteWearer.Drop();
            (s.BrainDrainEnabled, s.AudioOnlySession, CoreEngine.StartBrainDrain, CoreEngine.StopBrainDrain) = saved;
        }
    }

    [Fact]
    public async Task Melt_panic_restores_enabled_setting_without_restarting_player()
    {
        var s = CoreSettings.Current;
        var saved = (s.BrainDrainEnabled, CoreEngine.StartBrainDrain, CoreEngine.StopBrainDrain);
        var playing = false; var starts = 0;
        try
        {
            s.BrainDrainEnabled = true;
            CoreEngine.StartBrainDrain = () => { starts++; playing = true; };
            CoreEngine.StopBrainDrain = () => playing = false;
            var f = new FakeRelay();
            using var r = new RemoteRelay(() => "tok", () => "uid-1", "9.9.9", RemoteCommands.Execute, RemoteCommands.StopEffects, f) { AutoPoll = false };
            await r.StartAsync("full");
            Poll(f, Cmd("1", "stop_brain_drain")); await r.PollOnceAsync();
            RemoteCommands.StopEffects(true);
            Assert.True(s.BrainDrainEnabled);
            Assert.False(playing); Assert.Equal(0, starts);
        }
        finally
        {
            ConditioningControlPanel.Services.Remote.RemoteWearer.Drop();
            (s.BrainDrainEnabled, CoreEngine.StartBrainDrain, CoreEngine.StopBrainDrain) = saved;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Melt_session_end_stops_idle_player_but_preserves_wearers_running_engine(bool running)
    {
        var s = CoreSettings.Current;
        var saved = (s.BrainDrainEnabled, s.AudioOnlySession, CoreEngine.StartBrainDrain, CoreEngine.StopBrainDrain);
        var playing = false;
        try
        {
            s.BrainDrainEnabled = true; s.AudioOnlySession = false;
            CoreEngine.StartBrainDrain = () => playing = true;
            CoreEngine.StopBrainDrain = () => playing = false;
            if (running) CoreEngine.Start();
            var f = new FakeRelay();
            using var r = new RemoteRelay(() => "tok", () => "uid-1", "9.9.9", RemoteCommands.Execute, RemoteCommands.StopEffects, f) { AutoPoll = false };
            await r.StartAsync("full");
            Poll(f, Cmd("1", "start_brain_drain")); await r.PollOnceAsync();
            Assert.True(playing);
            await r.StopAsync();
            Assert.True(s.BrainDrainEnabled);
            Assert.Equal(running, playing);
            Assert.Equal(running, CoreEngine.IsRunning);
        }
        finally
        {
            CoreEngine.Stop();
            ConditioningControlPanel.Services.Remote.RemoteWearer.Drop();
            (s.BrainDrainEnabled, s.AudioOnlySession, CoreEngine.StartBrainDrain, CoreEngine.StopBrainDrain) = saved;
        }
    }

}
