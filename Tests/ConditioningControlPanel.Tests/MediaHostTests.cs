using System;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Content;
using ConditioningControlPanel.Services.Radio;
using ConditioningControlPanel.Services.Tc;
using Newtonsoft.Json.Linq;
using Xunit;

namespace ConditioningControlPanel.Tests;

/// <summary>7.4.3: music that leaves the installer lives on the media host (Cloudflare R2), one base constant,
/// versioned paths; the radio manifest moved there from the GitHub tag; T&amp;C gets caps.media unless Offline Mode.</summary>
public class MediaHostTests
{
    [Fact]
    public void Every_address_hangs_off_the_one_https_base()
    {
        Assert.Equal("https://media.cclabs.app/", MediaHost.Base);
        foreach (var url in new[] { MediaHost.RadioManifest, MediaHost.RadioSongs, MediaHost.TcLofi, MediaHost.TcPodcast })
        {
            Assert.StartsWith(MediaHost.Base, url);
            Assert.True(Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps, url);
        }
    }

    [Fact]
    public void Folders_end_in_a_slash_and_name_a_version()
    {
        foreach (var dir in new[] { MediaHost.RadioSongs, MediaHost.TcLofi, MediaHost.TcPodcast })
        {
            Assert.EndsWith("/", dir);
            Assert.Matches(@"/(v|s)\d+/$", dir);
        }
    }

    [Fact]
    public void The_radio_manifest_comes_from_the_media_host_not_the_github_tag()
    {
        Assert.Equal(MediaHost.RadioManifest, RadioCatalog.ManifestUrl);
        Assert.DoesNotContain("github.com", RadioCatalog.ManifestUrl);
        Assert.EndsWith("/radio.json", RadioCatalog.ManifestUrl);
    }

    [Fact]
    public void A_manifest_row_on_the_media_host_keeps_its_sha256()
    {
        var json = "{\"tracks\":[{\"id\":\"under-the-tree\",\"title\":\"Under the Tree\",\"playlist\":\"winter\",\"duration\":150,"
                 + "\"url\":\"" + MediaHost.RadioSongs + "under-the-tree.mp3\",\"sha256\":\"" + new string('a', 64) + "\"}]}";
        var t = Assert.Single(RadioCatalog.ParseManifest(json).Tracks);
        Assert.Equal(MediaHost.RadioSongs + "under-the-tree.mp3", t.Url);
        Assert.Equal(new string('a', 64), t.Sha256);
    }

    [Fact]
    public void A_tc_row_listed_in_tracks_js_without_its_mp3_plays_once_from_the_manifest()
    {
        const string js = "window.FUZZ_TRACKS = [{\"id\":\"ten-to-one\",\"title\":\"Ten to One\",\"station\":\"trance\"},"
                        + "{\"id\":\"breathe-in\",\"title\":\"Breathe In\",\"station\":\"trance\"}];";
        var shipped = RadioCatalog.ParseTracksJs(js, "X:/audio", p => p.EndsWith("breathe-in.mp3"));
        var sha = new string('a', 64);
        var json = "{\"tracks\":[{\"id\":\"ten-to-one\",\"playlist\":\"trance\",\"url\":\"" + MediaHost.RadioSongs + "ten-to-one.mp3\",\"sha256\":\"" + sha + "\"},"
                 + "{\"id\":\"breathe-in\",\"playlist\":\"trance\",\"url\":\"" + MediaHost.RadioSongs + "breathe-in.mp3\",\"sha256\":\"" + sha + "\"}]}";
        var all = RadioCatalog.Merge(shipped, RadioCatalog.ParseManifest(json).Tracks);
        Assert.Equal(2, all.Count);
        Assert.NotNull(Assert.Single(all, t => t.Id == "breathe-in").LocalPath);
        Assert.NotNull(Assert.Single(all, t => t.Id == "ten-to-one").Url);
    }

    [Fact]
    public void Tc_gets_both_bases_online_and_an_empty_media_cap_offline()
    {
        var on = TcRemoteMediaRules.Cap(offlineMode: false);
        Assert.Equal(MediaHost.TcLofi, (string?)on["lofi"]);
        Assert.Equal(MediaHost.TcPodcast, (string?)on["podcast"]);
        var off = TcRemoteMediaRules.Cap(offlineMode: true);
        Assert.Empty(off.Properties());
    }

    [Fact]
    public void The_init_frame_carries_the_media_cap()
    {
        var online = (JObject)TcHostRules.InitFrame("en", MotionLevel.Full, false, null, TcRules.Caps("full", false))["caps"]!;
        Assert.Equal(MediaHost.TcLofi, (string?)online["media"]!["lofi"]);
        var offline = (JObject)TcHostRules.InitFrame("en", MotionLevel.Full, false, null, TcRules.Caps("full", false), offlineMode: true)["caps"]!;
        Assert.Equal(JTokenType.Object, offline["media"]!.Type);
        Assert.Empty(((JObject)offline["media"]!).Properties());
    }
}
