// Moved from Tests/ConditioningControlPanel.Tests (lane zvr, 2026-12-11) with the VR services it tests: it runs on Linux too.
using System;
using ConditioningControlPanel.Services.Vr;
using Xunit;

namespace CCP.Core.Tests.Vr;

/// <summary>
/// VR first (BRIEF-VRFIRST): the VR page's ONE playing card, decided from a send queued on this PC, a video the headset
/// picked inside VR (a bridge resolve with no send behind it) and the heartbeat's <c>where</c>; and the status line.
/// </summary>
public class VrNowPlayingTests
{
    // The head's string table and Drift still (WPF Loc.Get and VrTabView.DriftPicture): keys stand in for words here.
    private static string Loc(string key) => key;
    private const string DriftStill = "features/vr.png";

    private static readonly DateTime T0 = new(2026, 12, 10, 21, 0, 0, DateTimeKind.Utc);

    private static VrHeadset Off => new(true, VrHeadsetState.None, null, null);
    private static VrHeadset Lobby => new(true, VrHeadsetState.Idle, null, T0);
    private static VrHeadset Inside(VrMode where) => new(true, VrHeadsetState.Inside, where, T0);
    private static VrHeadset Doors => new(true, VrHeadsetState.Inside, null, T0);

    private static VrBridgeCounts Bytes(long b, long hello = 1) => new(1, 0, hello, 0, 1, b > 0 ? 1 : 0, b);

    private static VrSendTracker Queued(DateTime at, VrHeadsetState state = VrHeadsetState.None)
    {
        var t = new VrSendTracker(VrIntent.Session("107110", "plain", "trance", false, "Bambi Slavedoll Induction"), at);
        t.OnAnswer(true, state, Bytes(0, hello: 0), at);
        return t;
    }

    [Fact]
    public void Nothing_plays_with_no_send_no_pick_and_the_headset_in_its_lobby_or_at_the_doors()
    {
        var now = new VrNowPlaying();
        Assert.Null(now.Update(null, Off, null, T0));
        Assert.Null(now.Update(null, Lobby, Bytes(0), T0));
        Assert.Null(now.Update(null, Doors, Bytes(0), T0));
    }

    [Fact]
    public void A_queued_video_waits_for_the_headset_then_connects_then_plays()
    {
        var now = new VrNowPlaying();
        var t = Queued(T0);
        var card = now.Update(t, Off, Bytes(0, 0), T0);
        Assert.Equal(new VrPlayingCard(VrMode.Session, "107110", "Bambi Slavedoll Induction", VrPlayLine.WaitingOff), card);
        Assert.True(card!.HasVideo);

        t.Observe(Lobby, Bytes(0, 0), T0.AddSeconds(4));
        Assert.Equal(VrPlayLine.WaitingOn, now.Update(t, Lobby, Bytes(0, 0), T0.AddSeconds(4))!.Line);

        t.Observe(Lobby, Bytes(0, 1), T0.AddSeconds(8));
        Assert.Equal(VrPlayLine.Connecting, now.Update(t, Lobby, Bytes(0, 1), T0.AddSeconds(8))!.Line);

        var flowing = Bytes(4_000_000);
        t.Observe(Inside(VrMode.Session), flowing, T0.AddSeconds(12));
        Assert.Equal(VrSendStep.Playing, t.Step);
        card = now.Update(t, Inside(VrMode.Session), flowing, T0.AddSeconds(12));
        Assert.Equal(VrPlayLine.Playing, card!.Line);
        Assert.Equal("107110", card.Track);
    }

    [Fact]
    public void A_playing_send_ends_once_the_headset_shows_no_sign_of_it_for_half_a_minute()
    {
        var now = new VrNowPlaying();
        var t = Queued(T0);
        t.Observe(Inside(VrMode.Session), Bytes(4_000_000), T0.AddSeconds(5));
        Assert.NotNull(now.Update(t, Inside(VrMode.Session), Bytes(4_000_000), T0.AddSeconds(5)));
        // Back at the doors, no more bytes: the card stays a moment, then goes.
        Assert.NotNull(now.Update(t, Doors, Bytes(4_000_000), T0.AddSeconds(20)));
        Assert.Null(now.Update(t, Doors, Bytes(4_000_000), T0.AddSeconds(5) + VrNowPlaying.EndAfter + TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public void A_video_picked_inside_vr_shows_at_once_before_the_heartbeat_agrees_and_plays_when_bytes_flow()
    {
        var now = new VrNowPlaying();
        now.OnHeadsetPick("9815", "Sissy Virus Installation", Bytes(0), T0);
        // The heartbeat still says the doors (it lags the resolve): the pick shows anyway, connecting.
        var card = now.Update(null, Doors, Bytes(0), T0.AddSeconds(1));
        Assert.Equal(new VrPlayingCard(VrMode.Session, "9815", "Sissy Virus Installation", VrPlayLine.Connecting), card);

        card = now.Update(null, Inside(VrMode.Play), Bytes(500_000), T0.AddSeconds(4));
        Assert.Equal(VrMode.Play, card!.Mode);
        Assert.Equal(VrPlayLine.Playing, card.Line);

        // Long after the grace, it keeps showing while the heartbeat says inside a level.
        Assert.NotNull(now.Update(null, Inside(VrMode.Play), Bytes(500_000), T0.AddMinutes(5)));
        Assert.Equal("9815", now.HeadsetTrack);
        // Then the headset goes back to the doors and the pick ends after half a minute.
        Assert.NotNull(now.Update(null, Doors, Bytes(500_000), T0.AddMinutes(5).AddSeconds(10)));
        Assert.Null(now.Update(null, Doors, Bytes(500_000), T0.AddMinutes(5) + VrNowPlaying.EndAfter + TimeSpan.FromSeconds(1)));
        Assert.Null(now.HeadsetTrack);
    }

    [Fact]
    public void Drift_in_the_headset_is_its_own_card_with_no_video()
    {
        var now = new VrNowPlaying();
        var card = now.Update(null, Inside(VrMode.Drift), null, T0);
        Assert.Equal(new VrPlayingCard(VrMode.Drift, null, null, VrPlayLine.Playing), card);
        Assert.False(card!.HasVideo);
    }

    [Fact]
    public void A_newer_pick_wins_a_send_still_on_its_way_beats_drift_and_drift_ends_an_old_pick()
    {
        var now = new VrNowPlaying();
        // A send from this PC while the headset sits in Drift: the headset switches to it next.
        var t = Queued(T0, VrHeadsetState.Inside);
        Assert.Equal("107110", now.Update(t, Inside(VrMode.Drift), Bytes(0, 0), T0)!.Track);

        // A pick inside VR, then Drift after the grace: Drift shows and the pick is gone.
        var later = new VrNowPlaying();
        later.OnHeadsetPick("9815", null, Bytes(0), T0);
        Assert.Equal(VrMode.Drift, later.Update(null, Inside(VrMode.Drift), Bytes(0), T0 + VrNowPlaying.PickGrace)!.Mode);
        Assert.Null(later.HeadsetTrack);
    }

    [Fact]
    public void A_session_or_level_the_heartbeat_names_with_no_video_known_here_still_shows()
    {
        var card = new VrNowPlaying().Update(null, Inside(VrMode.Play), null, T0);
        Assert.Equal(new VrPlayingCard(VrMode.Play, null, null, VrPlayLine.Playing), card);
        Assert.False(card!.HasVideo);
    }

    [Fact]
    public void Stop_ends_the_card_and_the_heartbeats_lag_is_not_read_as_playing()
    {
        var now = new VrNowPlaying();
        now.OnHeadsetPick("9815", null, Bytes(0), T0);
        now.Stop(T0.AddSeconds(40));
        Assert.Null(now.Update(null, Inside(VrMode.Session), Bytes(0), T0.AddSeconds(41)));
        Assert.Null(now.HeadsetTrack);
        // After the quiet moment the heartbeat is believed again.
        Assert.NotNull(now.Update(null, Inside(VrMode.Session), Bytes(0), T0.AddSeconds(40) + VrNowPlaying.StopQuiet));
    }

    [Fact]
    public void The_status_line_says_lockdown_first_then_a_bridge_problem_then_off_or_ready()
    {
        Assert.Equal(("vr_err_lockdown", true), VrPanelRules.StatusLine(Lobby, lockdown: true, prime: true, "vr_bridge_no_lan"));
        Assert.Equal(("vr_bridge_no_lan", true), VrPanelRules.StatusLine(Lobby, lockdown: false, prime: true, "vr_bridge_no_lan"));
        Assert.Equal(("vr_ready", false), VrPanelRules.StatusLine(Lobby, lockdown: false, prime: false, "vr_bridge_no_lan"));
        Assert.Equal(("vr_ready_off", false), VrPanelRules.StatusLine(Off, lockdown: false, prime: true, null));
        Assert.Equal(("vr_ready", false), VrPanelRules.StatusLine(Lobby, lockdown: false, prime: true, null));
    }

    [Fact]
    public void The_card_names_drift_a_known_video_by_its_catalogue_entry_and_an_unknown_one_by_its_kind()
    {
        static VrIndexEntry? Find(string? ht) => ht == "9815"
            ? new VrIndexEntry("9815", new VrCaps(true, false, true), "Sissy Virus Installation", "https://example.test/9815.jpg") : null;
        Assert.Equal(DriftStill, VrPanelRules.PlayingLook(new VrPlayingCard(VrMode.Drift, null, null, VrPlayLine.Playing), Find, Loc, DriftStill).Picture);
        var known = VrPanelRules.PlayingLook(new VrPlayingCard(VrMode.Session, "9815", null, VrPlayLine.Playing), Find, Loc, DriftStill);
        Assert.Equal(("Sissy Virus Installation", "https://example.test/9815.jpg"), known);
        Assert.Equal("Picked title", VrPanelRules.PlayingLook(new VrPlayingCard(VrMode.Session, "9815", "Picked title", VrPlayLine.Playing), Find, Loc, DriftStill).Title);
        Assert.Equal("HypnoTube 42", VrPanelRules.PlayingLook(new VrPlayingCard(VrMode.Play, "42", null, VrPlayLine.Playing), Find, Loc, DriftStill).Title);
        Assert.Null(VrPanelRules.PlayingLook(new VrPlayingCard(VrMode.Play, null, null, VrPlayLine.Playing), Find, Loc, DriftStill).Picture);
        Assert.Equal("vr_line_connecting", VrPanelRules.PlayLineKey(VrPlayLine.Connecting));
    }
}
