using System;
using System.IO;
using Xunit;

namespace ConditioningControlPanel.Tests;

/// <summary>
/// VR first wiring (BRIEF-VRFIRST): Open in VR opens the video's HypnoTube page at send time through the running bridge,
/// the playing card reads the bridge's counts, a video picked inside VR switches the app's own VR tab (never the
/// foreground), the dropped parts are gone from the page and from all ten language files, and every new word is in
/// all ten.
/// </summary>
public class VrSendWiringTests
{
    [Fact]
    public void Open_in_vr_reads_the_video_page_at_send_time_and_the_card_follows_the_bridge()
    {
        var root = RepoRoot();
        var send = File.ReadAllText(Path.Combine(root, "ConditioningControlPanel", "MainWindow", "MainWindow.Vr.Send.cs"));
        Assert.Contains("vr.Bridge.ResolveAheadAsync(videoId)", send);
        Assert.Contains("vr.Bridge?.Counts", send);
        Assert.Contains("_vrNow.Update(", send);
        var vr = File.ReadAllText(Path.Combine(root, "ConditioningControlPanel", "MainWindow", "MainWindow.Vr.cs"));
        Assert.Contains("PressVrSendAsync(intent)", vr);
        var bridge = File.ReadAllText(Path.Combine(root, "ConditioningControlPanel", "MainWindow", "MainWindow.Vr.Bridge.cs"));
        Assert.Contains("EndVrPlaying()", bridge);
        Assert.Contains("_vrNow.OnHeadsetPick(", bridge);
    }

    [Fact]
    public void A_pick_made_inside_vr_switches_the_apps_own_tab_and_never_takes_the_foreground()
    {
        var bridge = File.ReadAllText(Path.Combine(RepoRoot(), "ConditioningControlPanel", "MainWindow", "MainWindow.Vr.Bridge.cs"));
        var follow = bridge.Substring(bridge.IndexOf("private void FollowHeadsetPick()", StringComparison.Ordinal));
        follow = follow.Substring(0, follow.IndexOf("\n        }", StringComparison.Ordinal));
        Assert.Contains("ShowTab(VrTabKey)", follow);
        Assert.Contains("vr_toast_playing_fmt", follow);
        foreach (var banned in new[] { "Activate(", "SetForegroundWindow", "Topmost", "WindowState = WindowState.Normal", "Show()" })
            Assert.DoesNotContain(banned, follow);
    }

    [Fact]
    public void The_dropped_parts_are_gone_and_every_new_word_is_in_all_ten_language_files()
    {
        var root = RepoRoot();
        var xaml = File.ReadAllText(Path.Combine(root, "ConditioningControlPanel", "Views", "Tabs", "VrTabView.xaml"));
        foreach (var gone in new[] { "FirstCard", "SendCard", "BtnDrift", "BtnPair\"", "TxtBridgeSteps", "vr_page_sub", "vr_first_windows",
                     "VideoRows", "OptionsFold", "NichePills", "ChkGentle", "ChkNudge", "vr_descent", "vr_videos_head" })
            Assert.DoesNotContain(gone, xaml);

        var langs = Directory.GetFiles(Path.GetDirectoryName(SourceRoots.FindProductFile("Localization", "Languages", "en.json"))!, "*.json");
        Assert.Equal(10, langs.Length);
        var kept = new[]
        {
            "vr_pair_steps", "vr_pair_warning", "vr_ready", "vr_ready_off", "vr_btn_stop", "vr_line_waiting_off",
            "vr_line_waiting_on", "vr_line_connecting", "vr_line_playing", "vr_level_title", "vr_toast_playing_fmt",
            "vr_btn_sending", "vr_btn_sent", "vr_toast_open_page", "vr_drift_title", "vr_session_title", "vr_page_panel_caption",
            // The simple page (BRIEF-SIMPLE).
            "vr_btn_unpair", "vr_btn_play", "vr_btn_watch", "vr_unpair_ok", "vr_videos_empty",
        };
        var dropped = new[]
        {
            "vr_page_sub", "vr_btn_pair", "vr_bridge_steps", "vr_check_sending", "vr_next_open", "vr_note_page_open",
            "vr_hint_reach", "vr_press_already_sent", "vr_first_windows", "vr_first_go", "vr_drift_blurb",
            "vr_show_label", "vr_difficulty_label", "vr_headset_waiting", "vr_sent_fmt",
            // Gone with the simple page (BRIEF-SIMPLE): the catalogue rows, the Options fold and the Descent card.
            "vr_btn_open", "vr_videos_head", "vr_options_head", "vr_niche_label", "vr_niche_trance", "vr_niche_bimbo",
            "vr_niche_sissy", "vr_niche_drone", "vr_niche_goon", "vr_niche_chastity", "vr_niche_censored", "vr_gentle_label",
            "vr_nudge_label", "vr_descent_title", "vr_descent_blurb",
        };
        foreach (var lang in langs)
        {
            var text = File.ReadAllText(lang);
            foreach (var key in kept) Assert.Contains($"\"{key}\"", text);
            foreach (var key in dropped) Assert.DoesNotContain($"\"{key}\"", text);
        }
    }

    [Fact]
    public void Unpair_goes_to_the_website_and_ends_what_played_on_this_pc()
    {
        var root = RepoRoot();
        var vr = File.ReadAllText(Path.Combine(root, "ConditioningControlPanel", "MainWindow", "MainWindow.Vr.cs"));
        Assert.Contains("view.UnpairRequested += () => _ = UnpairHeadsetAsync();", vr);
        var unpair = vr.Substring(vr.IndexOf("private async Task UnpairHeadsetAsync()", StringComparison.Ordinal));
        unpair = unpair.Substring(0, unpair.IndexOf("\n        }", StringComparison.Ordinal));
        Assert.Contains("vr.UnpairAsync()", unpair);
        Assert.Contains("EndVrPlaying();", unpair);
        Assert.Contains("vr_unpair_ok", unpair);
        var client = File.ReadAllText(Path.Combine(root, "ConditioningControlPanel", "Services", "Vr", "VrRemoteClient.cs"));
        Assert.Contains("\"/api/vr/unpair\"", client);
    }

    private static string RepoRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "ConditioningControlPanel", "ConditioningControlPanel.csproj")))
            dir = Path.GetDirectoryName(dir);
        return dir ?? throw new InvalidOperationException("repo root not found");
    }
}
