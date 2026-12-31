// Moved from Tests/ConditioningControlPanel.Tests (lane zvr, 2026-12-11) with the VR services it tests: it runs on Linux too.
using System;
using System.Linq;
using ConditioningControlPanel.Services.Vr;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Core.Tests.Vr;

/// <summary>
/// The VR remote's pure half (owner 2026-12-10, C:/wt-vr-kit/ccp/BRIEF.md): the intent body the web
/// lane's route takes (C:/wt-vr-kit/ccp/API.md), the refusal table, the heartbeat, the pairing code and the
/// nudge's frequency. No network: every rule here is a function of its arguments.
/// </summary>
public class VrRemoteTests
{
    // ---------------------------------------------------------------- the intent body

    [Fact]
    public void A_drift_carries_no_track_and_always_carries_gentle()
    {
        var o = VrIntent.Drift("bimbo", gentle: true).ToJson();
        Assert.Equal("drift", (string?)o["mode"]);
        Assert.Null(o["track"]);
        Assert.Null(o["show"]);
        Assert.Null(o["difficulty"]);
        Assert.Equal("bimbo", (string?)o["niche"]);
        Assert.True((bool)o["gentle"]!);

        Assert.False((bool)VrIntent.Drift(null, gentle: false).ToJson()["gentle"]!);
    }

    [Fact]
    public void A_session_names_its_track_and_show_and_never_a_difficulty()
    {
        var o = VrIntent.Session("107110", "deeper", "trance", false, "A Title").ToJson();
        Assert.Equal("session", (string?)o["mode"]);
        Assert.Equal("107110", (string?)o["track"]);
        Assert.Equal("deeper", (string?)o["show"]);
        Assert.Null(o["difficulty"]);
        Assert.Equal("A Title", (string?)o["title"]);
        Assert.Equal("plain", (string?)VrIntent.Session("1", "nonsense", null, false).ToJson()["show"]);
    }

    [Fact]
    public void A_level_names_its_difficulty_and_never_a_show()
    {
        var o = VrIntent.PlayLevel("9815", "hard", null, true).ToJson();
        Assert.Equal("play", (string?)o["mode"]);
        Assert.Equal("hard", (string?)o["difficulty"]);
        Assert.Null(o["show"]);
        Assert.Null(o["niche"]);
        Assert.Equal("medium", (string?)VrIntent.PlayLevel("9815", "impossible", null, true).ToJson()["difficulty"]);
    }

    [Theory]
    [InlineData("107110", true)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("12a", false)]
    [InlineData("1234567890123", false)]
    public void Only_a_numeric_HypnoTube_id_is_a_track(string? id, bool ok)
    {
        Assert.Equal(ok, VrIntent.IsTrackId(id));
        Assert.Equal(ok, VrIntent.Session(id ?? "", null, null, false).IsValid);
        Assert.True(VrIntent.Drift(null, false).IsValid);
    }

    [Fact]
    public void A_title_is_cleaned_to_the_routes_limits()
    {
        Assert.Null(VrIntent.CleanTitle("   "));
        Assert.Equal("ab", VrIntent.CleanTitle("a\u0007b"));
        Assert.Equal(120, VrIntent.CleanTitle(new string('x', 300))!.Length);
        Assert.Null(VrIntent.Drift(null, false).ToJson()["title"]);
    }

    [Fact]
    public void An_unknown_niche_is_left_to_the_headset()
    {
        Assert.Null(VrIntent.Drift("not-a-niche", false).ToJson()["niche"]);
        Assert.Equal(7, VrWire.Niches.Count);
        Assert.Equal("trance", VrWire.Niches[0]);
    }

    [Theory]
    [InlineData("builtin-bambisleep", "bimbo")]
    [InlineData("builtin-sissyhypno", "sissy")]
    [InlineData("drone-mode", "drone")]
    [InlineData("ccp-default", "trance")]
    [InlineData(null, "trance")]
    public void The_niche_follows_the_mod_until_the_player_picks(string? mod, string niche)
        => Assert.Equal(niche, VrWire.NicheForMod(mod));

    // ---------------------------------------------------------------- pairing

    [Theory]
    [InlineData("abcd-2345", "ABCD2345")]
    [InlineData(" AbCd 2345 ", "ABCD2345")]
    [InlineData("ABCD234", null)]          // seven symbols
    [InlineData("ABCD23450", null)]        // nine
    [InlineData("ABCD2341", null)]         // 1 is not in the alphabet
    [InlineData("ABCDO345", null)]         // nor is O
    [InlineData("", null)]
    public void The_code_is_forgiven_case_spaces_and_dashes_but_not_its_alphabet(string typed, string? expected)
        => Assert.Equal(expected, VrWire.NormalizeCode(typed));

    // ---------------------------------------------------------------- the refusal table

    [Theory]
    [InlineData(200, "{\"ok\":true,\"id\":\"x\",\"headset\":\"idle\"}", VrOutcome.Ok)]
    [InlineData(400, "{\"error\":\"wrong_code\"}", VrOutcome.WrongCode)]
    [InlineData(400, "{\"error\":\"no_vr\",\"field\":\"track\"}", VrOutcome.NoVr)]
    [InlineData(400, "{\"error\":\"invalid_request\",\"field\":\"mode\"}", VrOutcome.BadRequest)]
    [InlineData(401, "{\"error\":\"invalid_ccp_token\"}", VrOutcome.SignedOut)]
    [InlineData(403, "{\"error\":\"not_prime\",\"verdict\":\"tier\"}", VrOutcome.NotPrime)]
    [InlineData(503, "{\"error\":\"not_prime\",\"verdict\":\"unknown\"}", VrOutcome.Closed)]
    [InlineData(502, "{\"error\":\"upstream_error\"}", VrOutcome.Network)]
    [InlineData(500, "<html>oops</html>", VrOutcome.Network)]
    public void Every_answer_in_the_contract_has_one_outcome(int status, string body, VrOutcome expected)
        => Assert.Equal(expected, VrRemoteClient.Classify(status, body).Outcome);

    [Fact]
    public void A_rate_limit_reads_its_retry_after()
    {
        var r = VrRemoteClient.Classify(429, "{\"error\":\"rate_limited\",\"retry_after\":42}");
        Assert.Equal(VrOutcome.RateLimited, r.Outcome);
        Assert.Equal(42, r.RetryAfterSeconds);
    }

    // ---------------------------------------------------------------- the headset and the index

    [Fact]
    public void The_heartbeat_answer_parses_and_missing_fields_read_as_not_seen()
    {
        var h = VrHeadset.Parse(JObject.Parse(
            "{\"paired\":true,\"state\":\"inside\",\"where\":\"play\",\"seenAt\":\"2026-12-10T10:00:00Z\"}"));
        Assert.True(h.Paired);
        Assert.Equal(VrHeadsetState.Inside, h.State);
        Assert.Equal(VrMode.Play, h.Where);
        Assert.NotNull(h.SeenAt);

        var doors = VrHeadset.Parse(JObject.Parse("{\"paired\":true,\"state\":\"idle\",\"where\":\"doors\",\"seenAt\":null}"));
        Assert.Null(doors.Where);
        Assert.Equal(VrHeadset.Unknown, VrHeadset.Parse(null));
        Assert.Equal(VrHeadset.Unknown, VrHeadset.Parse(new JObject()));
    }

    [Fact]
    public void A_catalogue_entry_vr_field_reads_null_when_it_offers_nothing()
    {
        Assert.Null(VrCaps.Parse(null));
        Assert.Null(VrCaps.Parse(JValue.CreateNull()));
        Assert.Null(VrCaps.Parse(JObject.Parse("{\"session\":false,\"show\":false,\"play\":false}")));
        Assert.Equal(new VrCaps(true, false, false), VrCaps.Parse(JObject.Parse("{\"session\":true,\"show\":false,\"play\":false}")));
    }

    // ---------------------------------------------------------------- the nudge

    private static VrNudgeRules.Inputs Base(bool paired = false, int shown = 0, DateTime? last = null) =>
        new(HasVr: true, NudgeOn: true, ShowRunning: false, Lockdown: false, Paired: paired,
            ShownCount: shown, LastShownUtc: last, NowUtc: new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc));

    [Fact]
    public void A_paired_headset_sees_the_action_on_every_vr_video()
    {
        var i = Base(paired: true, shown: 99, last: new DateTime(2026, 12, 10, 11, 59, 0, DateTimeKind.Utc));
        Assert.True(VrNudgeRules.MayOffer(i));
        Assert.False(VrNudgeRules.CountsAgainstAllowance(paired: true));
    }

    [Fact]
    public void No_headset_sees_it_at_most_once_a_week_and_three_times_in_all()
    {
        var now = Base().NowUtc;
        Assert.True(VrNudgeRules.MayOffer(Base()));
        Assert.False(VrNudgeRules.MayOffer(Base(shown: 1, last: now.AddDays(-6))));
        Assert.True(VrNudgeRules.MayOffer(Base(shown: 1, last: now.AddDays(-7))));
        Assert.True(VrNudgeRules.MayOffer(Base(shown: 2, last: now.AddDays(-30))));
        Assert.False(VrNudgeRules.MayOffer(Base(shown: 3, last: now.AddDays(-300))));
        Assert.True(VrNudgeRules.CountsAgainstAllowance(paired: false));
    }

    [Fact]
    public void Never_without_vr_never_switched_off_never_during_the_show_or_lockdown()
    {
        Assert.False(VrNudgeRules.MayOffer(Base(paired: true) with { HasVr = false }));
        Assert.False(VrNudgeRules.MayOffer(Base(paired: true) with { NudgeOn = false }));
        Assert.False(VrNudgeRules.MayOffer(Base(paired: true) with { ShowRunning = true }));
        Assert.False(VrNudgeRules.MayOffer(Base(paired: true) with { Lockdown = true }));
    }

    [Fact]
    public void One_click_sends_only_with_a_paired_prime_headset_and_no_lockdown()
    {
        Assert.Equal(VrNudgeRules.ClickResult.SendNow, VrNudgeRules.OnClick(paired: true, prime: true, lockdown: false));
        Assert.Equal(VrNudgeRules.ClickResult.OpenPage, VrNudgeRules.OnClick(paired: false, prime: true, lockdown: false));
        Assert.Equal(VrNudgeRules.ClickResult.OpenPage, VrNudgeRules.OnClick(paired: true, prime: false, lockdown: false));
        Assert.Equal(VrNudgeRules.ClickResult.OpenPage, VrNudgeRules.OnClick(paired: true, prime: true, lockdown: true));
    }
}
