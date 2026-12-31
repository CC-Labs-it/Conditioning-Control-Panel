// Moved from Tests/ConditioningControlPanel.Tests (lane zvr, 2026-12-11) with the VR services it tests: it runs on Linux too.
using System;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Services.Vr;
using Xunit;

namespace CCP.Core.Tests.Vr;

/// <summary>
/// A video queued from this PC (Open in VR, VR first, BRIEF-VRFIRST): its steps from the intent's answer, the heartbeat
/// and the bridge's counts; the repeat-press rule; the pressed button's label; the HypnoTube page read at send time and
/// held by the bridge.
/// </summary>
public class VrSendTrackerTests
{
    private static readonly DateTime T0 = new(2026, 12, 10, 20, 0, 0, DateTimeKind.Utc);

    private static VrIntent Play(string ht = "107110", string diff = "medium") => VrIntent.PlayLevel(ht, diff, "trance", false, "Bambi Slavedoll Induction");
    private static VrIntent Session(string ht = "107110") => VrIntent.Session(ht, "plain", "trance", false, "Bambi Slavedoll Induction");

    private static VrHeadset Hs(VrHeadsetState s, VrMode? where = null) => new(true, s, where, T0);

    private static VrBridgeCounts C(long tls = 0, long hello = 0, long accept = 0, long resolve = 0, long media = 0, long bytes = 0)
        => new(0, tls, hello, accept, resolve, media, bytes);

    // ---------------------------------------------------------------- the steps

    [Fact]
    public void A_level_moves_sent_page_connected_playing_from_the_heartbeat_and_the_bridge_counts()
    {
        var t = new VrSendTracker(Play(), T0);
        Assert.Equal(VrSendStep.Sending, t.Step);

        var baseline = C(hello: 5, resolve: 2, media: 3, bytes: 9_000_000);   // a bridge that served an earlier pick
        t.OnAnswer(true, VrHeadsetState.None, baseline, T0);
        Assert.Equal(VrSendStep.Sent, t.Step);

        // Old counts never move a step: only what happens after this send counts.
        Assert.False(t.Observe(Hs(VrHeadsetState.None), baseline, T0.AddSeconds(1)));
        Assert.True(t.Observe(Hs(VrHeadsetState.Idle), baseline, T0.AddSeconds(5)));
        Assert.Equal(VrSendStep.PageOpen, t.Step);
        Assert.True(t.Observe(Hs(VrHeadsetState.Idle), baseline with { Hellos = 6 }, T0.AddSeconds(9)));
        Assert.Equal(VrSendStep.Connected, t.Step);
        Assert.True(t.Observe(Hs(VrHeadsetState.Inside, VrMode.Play), baseline with { Hellos = 6, MediaRequests = 4, MediaBytes = 9_000_000 + 300_000 }, T0.AddSeconds(12)));
        Assert.Equal(VrSendStep.Playing, t.Step);
        Assert.False(t.Active(T0.AddSeconds(12)));
    }

    [Fact]
    public void The_bridge_can_move_ahead_of_the_heartbeat_and_a_big_media_stream_means_playing()
    {
        var t = new VrSendTracker(Session(), T0);
        t.OnAnswer(true, VrHeadsetState.None, C(), T0);
        t.Observe(Hs(VrHeadsetState.None), C(hello: 1), T0.AddSeconds(2));
        Assert.Equal(VrSendStep.Connected, t.Step);
        t.Observe(Hs(VrHeadsetState.None), C(hello: 1, media: 2, bytes: VrSendTracker.PlayingBytes), T0.AddSeconds(4));
        Assert.Equal(VrSendStep.Playing, t.Step);
    }

    [Fact]
    public void A_headset_already_in_its_lobby_starts_at_page_open()
    {
        var t = new VrSendTracker(Play(), T0);
        t.OnAnswer(true, VrHeadsetState.Idle, C(), T0);
        Assert.Equal(VrSendStep.PageOpen, t.Step);
    }

    [Fact]
    public void Drift_plays_only_when_the_heartbeat_says_drift()
    {
        var t = new VrSendTracker(VrIntent.Drift("trance", false), T0);
        t.OnAnswer(true, VrHeadsetState.None, null, T0);
        t.Observe(Hs(VrHeadsetState.Inside, VrMode.Session), null, T0.AddSeconds(5));
        Assert.Equal(VrSendStep.PageOpen, t.Step);
        t.Observe(Hs(VrHeadsetState.Inside, VrMode.Drift), null, T0.AddSeconds(7));
        Assert.Equal(VrSendStep.Playing, t.Step);
    }

    [Fact]
    public void A_send_nobody_picked_up_runs_out_after_the_intents_ten_minutes()
    {
        var t = new VrSendTracker(Play(), T0);
        t.OnAnswer(true, VrHeadsetState.None, C(), T0);
        Assert.True(t.Active(T0.AddMinutes(9)));
        Assert.False(t.Active(T0.AddMinutes(11)));
        Assert.True(t.Expired(T0.AddMinutes(11)));
    }

    // ---------------------------------------------------------------- the repeat-press rule

    [Fact]
    public void The_same_pick_pressed_again_while_on_its_way_or_waiting_sends_nothing()
    {
        Assert.Equal(VrPress.Send, VrSendTracker.OnPress(null, Play(), T0));

        var t = new VrSendTracker(Play(), T0);
        Assert.Equal(VrPress.AlreadySending, VrSendTracker.OnPress(t, Play(), T0.AddMilliseconds(200)));

        t.OnAnswer(true, VrHeadsetState.None, C(), T0);
        for (var i = 0; i < 9; i++)   // the owner pressed nine times
            Assert.Equal(VrPress.AlreadySent, VrSendTracker.OnPress(t, Play(), T0.AddSeconds(i)));

        t.Observe(Hs(VrHeadsetState.Idle), C(hello: 1), T0.AddSeconds(20));
        Assert.Equal(VrPress.AlreadySent, VrSendTracker.OnPress(t, Play(), T0.AddSeconds(21)));

        // Once it plays, a press sends it again (a deliberate restart); a run-out send is sent afresh too.
        t.Observe(Hs(VrHeadsetState.Inside, VrMode.Play), C(hello: 1, media: 1, bytes: 2 * VrSendTracker.PlayingBytes), T0.AddSeconds(25));
        Assert.Equal(VrPress.Send, VrSendTracker.OnPress(t, Play(), T0.AddSeconds(26)));
        var old = new VrSendTracker(Play(), T0);
        old.OnAnswer(true, VrHeadsetState.None, C(), T0);
        Assert.Equal(VrPress.Send, VrSendTracker.OnPress(old, Play(), T0.AddMinutes(11)));
    }

    [Fact]
    public void A_different_pick_replaces_the_send_at_once_or_right_after_the_one_in_flight()
    {
        var t = new VrSendTracker(Play(), T0);
        Assert.Equal(VrPress.ReplaceAfterFlight, VrSendTracker.OnPress(t, Session(), T0));
        Assert.Equal(VrPress.ReplaceAfterFlight, VrSendTracker.OnPress(t, Play(ht: "9815"), T0));

        t.OnAnswer(true, VrHeadsetState.None, C(), T0);
        Assert.Equal(VrPress.Send, VrSendTracker.OnPress(t, Session(), T0.AddSeconds(1)));

        var refused = new VrSendTracker(Play(), T0);
        refused.OnAnswer(false, VrHeadsetState.None, null, T0);
        Assert.Equal(VrPress.Send, VrSendTracker.OnPress(refused, Play(), T0.AddSeconds(1)));
    }

    [Fact]
    public void The_pressed_button_reads_sending_then_sent_until_the_pick_plays()
    {
        var t = new VrSendTracker(Play(), T0);
        Assert.Equal("vr_btn_sending", t.ButtonLabelKey(T0));
        t.OnAnswer(true, VrHeadsetState.None, C(), T0);
        Assert.Equal("vr_btn_sent", t.ButtonLabelKey(T0));
        t.Observe(Hs(VrHeadsetState.Inside, VrMode.Play), C(media: 1, bytes: 10), T0.AddSeconds(5));
        Assert.Null(t.ButtonLabelKey(T0.AddSeconds(5)));
    }

    // ---------------------------------------------------------------- the send-time read

    private sealed class CountingRun : IVrBridgeRun
    {
        public int Ahead;
        public string? LastId;
        public bool AheadAnswer = true;
        public Uri BaseUrl { get; } = new("https://192.168.1.20:47820/");
        public string Token { get; } = "tok-abcdefghijklmnopqrstuvwxyz0123456789";
        public VrBridgeCounts? Counts { get; set; } = new VrBridgeCounts(1, 0, 2, 0, 0, 0, 0);
        public Task<bool> ResolveAheadAsync(string videoId, CancellationToken ct)
        {
            Ahead++;
            LastId = videoId;
            return Task.FromResult(AheadAnswer);
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task The_host_reads_the_video_page_at_send_time_through_the_running_bridge_and_hands_on_its_counts()
    {
        var run = new CountingRun();
        var host = new VrBridgeHost(_ => Task.FromResult<IVrBridgeRun>(run));
        Assert.False(await host.ResolveAheadAsync("107110"));   // nothing runs yet: nothing is opened
        Assert.Equal(0, run.Ahead);
        Assert.Null(host.Counts);

        await host.EnsureStartedAsync();
        Assert.True(await host.ResolveAheadAsync("107110"));
        Assert.Equal("107110", run.LastId);
        Assert.Equal(2, host.Counts!.Value.Hellos);

        run.AheadAnswer = false;
        Assert.False(await host.ResolveAheadAsync("107110"));
    }
}
