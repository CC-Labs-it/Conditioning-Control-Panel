using System;
using System.Linq;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Content;
using ConditioningControlPanel.Services.Radio;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>CC Labs Radio rules and media-host URL invariants (WPF MediaHostTests + RadioCatalogTests).</summary>
public sealed class RadioCatalogTests
{
    [Fact]
    public void MediaHost_addresses_hang_off_https_base_with_versioned_folders()
    {
        Assert.Equal("https://media.cclabs.app/", MediaHost.Base);
        foreach (var url in new[] { MediaHost.RadioManifest, MediaHost.RadioSongs, MediaHost.TcLofi, MediaHost.TcPodcast })
        {
            Assert.StartsWith(MediaHost.Base, url);
            Assert.True(Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps, url);
        }
        foreach (var dir in new[] { MediaHost.RadioSongs, MediaHost.TcLofi, MediaHost.TcPodcast })
        {
            Assert.EndsWith("/", dir);
            Assert.Matches(@"/(v|s)\d+/$", dir);
        }
        Assert.Equal(MediaHost.RadioManifest, RadioCatalog.ManifestUrl);
        Assert.DoesNotContain("github.com", RadioCatalog.ManifestUrl);
        Assert.EndsWith("/radio.json", RadioCatalog.ManifestUrl);
    }

    [Fact]
    public void Stations_and_playlist_recognition_match_spec()
    {
        Assert.Equal(new[] { "bimbo", "sissy", "drone", "trance", "infection", "chastity", "goon", "censored" }, RadioCatalog.Stations);
        Assert.True(RadioCatalog.IsKnownPlaylist(RadioCatalog.Mix));
        Assert.True(RadioCatalog.IsKnownPlaylist(RadioCatalog.Winter));
        foreach (var s in RadioCatalog.Stations) Assert.True(RadioCatalog.IsKnownPlaylist(s));
        Assert.False(RadioCatalog.IsKnownPlaylist(null));
        Assert.False(RadioCatalog.IsKnownPlaylist(""));
        Assert.False(RadioCatalog.IsKnownPlaylist("unknown"));
        Assert.False(RadioCatalog.IsKnownPlaylist("MIX"));
    }

    [Theory]
    [InlineData(BuiltInMods.BambiSleepId, "bimbo")]
    [InlineData(BuiltInMods.SissyHypnoId, "sissy")]
    [InlineData(BuiltInMods.DronificationId, "drone")]
    [InlineData(BuiltInMods.LockedId, "chastity")]
    [InlineData(BuiltInMods.InfectionControlId, "infection")]
    [InlineData(BuiltInMods.CCPDefaultId, "mix")]
    [InlineData("custom-mod", "mix")]
    [InlineData(null, "mix")]
    public void AutoFor_maps_built_in_mods_and_defaults_to_mix(string? mod, string expected) =>
        Assert.Equal(expected, RadioCatalog.AutoFor(mod));

    [Fact]
    public void Order_leads_with_winter_in_season_and_keeps_winter_only_when_current_off_season()
    {
        var inSeason = RadioCatalog.Order(seasonActive: true, current: null);
        Assert.Equal(RadioCatalog.Winter, inSeason[0]);
        Assert.Equal(RadioCatalog.Mix, inSeason[1]);
        Assert.Equal(RadioCatalog.Stations, inSeason.Skip(2));

        var offSeason = RadioCatalog.Order(seasonActive: false, current: RadioCatalog.Mix);
        Assert.Equal(RadioCatalog.Mix, offSeason[0]);
        Assert.DoesNotContain(RadioCatalog.Winter, offSeason);

        var offSeasonWinter = RadioCatalog.Order(seasonActive: false, current: RadioCatalog.Winter);
        Assert.Equal(RadioCatalog.Winter, offSeasonWinter[^1]);
        Assert.Equal(RadioCatalog.Mix, offSeasonWinter[0]);
    }

    [Fact]
    public void ParseTracksJs_keeps_only_existing_mp3s_and_never_throws()
    {
        const string js = "window.FUZZ_TRACKS = [{\"id\":\"a\",\"title\":\"A\",\"station\":\"drone\",\"duration\":100.5},"
                        + "{\"id\":\"b\",\"station\":\"sissy\",\"duration\":90}];\n";
        var list = RadioCatalog.ParseTracksJs(js, "/audio", p => p.EndsWith("a.mp3"));
        var t = Assert.Single(list);
        Assert.Equal("a", t.Id);
        Assert.Equal("A", t.Title);
        Assert.Equal("drone", t.Playlist);
        Assert.Equal(100.5, t.Duration);
        Assert.NotNull(t.LocalPath);
        Assert.Null(t.Url);

        var fallbackTitle = Assert.Single(RadioCatalog.ParseTracksJs(js, "/audio", p => p.EndsWith("b.mp3")));
        Assert.Equal("b", fallbackTitle.Title);

        Assert.Empty(RadioCatalog.ParseTracksJs(null, "/audio"));
        Assert.Empty(RadioCatalog.ParseTracksJs("not js", "/audio"));
        Assert.Empty(RadioCatalog.ParseTracksJs("[{broken", "/audio"));
    }

    [Fact]
    public void OnlyAnExplicitEmptyArrayCanWithdrawAllTracks()
    {
        Assert.True(RadioCatalog.CanReplaceManifest("""{"tracks":[]}"""));
        Assert.False(RadioCatalog.CanReplaceManifest("{}"));
        Assert.False(RadioCatalog.CanReplaceManifest("invalid"));
        Assert.False(RadioCatalog.CanReplaceManifest("""{"tracks":[{"id":"a","playlist":"winter","url":"https://media.cclabs.app/song.mp3"}]}"""));
        Assert.False(RadioCatalog.CanReplaceManifest("""{"tracks":[{"id":"a","playlist":"winter","url":"https://media.cclabs.app.example.org/song.mp3","sha256":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"}]}"""));
    }

    [Fact]
    public void ParseManifest_validates_rows_keeps_sha256_and_reads_winter_block()
    {
        var sha = new string('a', 64);
        var json = "{\"winter\":{\"on\":false,\"from\":\"2026-12-01\",\"to\":\"2027-01-06\"},\"tracks\":["
            + "{\"id\":\"under-the-tree\",\"title\":\"Under the Tree\",\"playlist\":\"winter\",\"duration\":150,\"url\":\"" + MediaHost.RadioSongs + "under-the-tree.mp3\",\"sha256\":\"" + sha + "\"},"
            + "{\"id\":\"mix-row\",\"playlist\":\"mix\",\"url\":\"https://x/m.mp3\"},"
            + "{\"id\":\"bad\",\"playlist\":\"nope\",\"url\":\"https://x/bad.mp3\"},"
            + "{\"id\":\"http\",\"playlist\":\"goon\",\"url\":\"http://x/http.mp3\"},"
            + "{\"id\":\"../evil\",\"playlist\":\"goon\",\"url\":\"https://x/e.mp3\"}]}";

        var (tracks, winter) = RadioCatalog.ParseManifest(json);
        var t = Assert.Single(tracks);
        Assert.Equal("under-the-tree", t.Id);
        Assert.Equal(MediaHost.RadioSongs + "under-the-tree.mp3", t.Url);
        Assert.Equal(sha, t.Sha256);
        Assert.NotNull(winter);
        Assert.False(winter!.On);
        Assert.Equal(new DateTime(2026, 12, 1), winter.From);
        Assert.Equal(new DateTime(2027, 1, 6), winter.To);

        var defaultOn = RadioCatalog.ParseManifest("{\"winter\":{\"from\":\"2026-12-15\"}}").Winter;
        Assert.NotNull(defaultOn);
        Assert.True(defaultOn!.On);
        Assert.Null(defaultOn.To);

        Assert.Empty(RadioCatalog.ParseManifest("{broken").Tracks);
        Assert.Empty(RadioCatalog.ParseManifest(null).Tracks);
    }

    [Fact]
    public void Merge_keeps_shipped_first_and_plays_unshipped_tc_rows_from_manifest()
    {
        const string js = "window.FUZZ_TRACKS = [{\"id\":\"ten-to-one\",\"title\":\"Ten to One\",\"station\":\"trance\"},"
                        + "{\"id\":\"breathe-in\",\"title\":\"Breathe In\",\"station\":\"trance\"}];";
        var shipped = RadioCatalog.ParseTracksJs(js, "/audio", p => p.EndsWith("breathe-in.mp3"));
        var json = "{\"tracks\":[{\"id\":\"ten-to-one\",\"playlist\":\"trance\",\"url\":\"" + MediaHost.RadioSongs + "ten-to-one.mp3\",\"sha256\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\"},"
                 + "{\"id\":\"breathe-in\",\"playlist\":\"trance\",\"url\":\"" + MediaHost.RadioSongs + "breathe-in.mp3\",\"sha256\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\"}]}";
        var all = RadioCatalog.Merge(shipped, RadioCatalog.ParseManifest(json).Tracks);
        Assert.Equal(new[] { "breathe-in", "ten-to-one" }, all.Select(t => t.Id));
        Assert.NotNull(all[0].LocalPath);
        Assert.Null(all[0].Url);
        Assert.Null(all[1].LocalPath);
        Assert.NotNull(all[1].Url);
    }

    [Fact]
    public void ListFor_NextIn_SafeId_and_FormatDuration_follow_rules()
    {
        var all = new[]
        {
            new RadioTrack("a", "A", "drone", 1, null, null, null),
            new RadioTrack("b", "B", "goon", 1, null, null, null),
            new RadioTrack("w", "W", RadioCatalog.Winter, 1, null, null, null),
        };
        Assert.Equal(new[] { "a", "b" }, RadioCatalog.ListFor(all, RadioCatalog.Mix).Select(t => t.Id));
        Assert.Equal(new[] { "w" }, RadioCatalog.ListFor(all, RadioCatalog.Winter).Select(t => t.Id));
        Assert.Equal(new[] { "a" }, RadioCatalog.ListFor(all, "drone").Select(t => t.Id));

        var drone = RadioCatalog.ListFor(all, RadioCatalog.Mix);
        Assert.Equal("b", RadioCatalog.NextIn(drone, "a")!.Id);
        Assert.Equal("a", RadioCatalog.NextIn(drone, "b")!.Id);
        Assert.Equal("a", RadioCatalog.NextIn(drone, "zzz")!.Id);
        Assert.Null(RadioCatalog.NextIn(Array.Empty<RadioTrack>(), "a"));

        Assert.True(RadioCatalog.SafeId("under-the-tree-01"));
        Assert.True(RadioCatalog.SafeId(new string('a', 80)));
        Assert.False(RadioCatalog.SafeId(""));
        Assert.False(RadioCatalog.SafeId(new string('a', 81)));
        Assert.False(RadioCatalog.SafeId("Upper"));
        Assert.False(RadioCatalog.SafeId("under_score"));
        Assert.False(RadioCatalog.SafeId("../evil"));

        Assert.Equal("", RadioCatalog.FormatDuration(0));
        Assert.Equal("", RadioCatalog.FormatDuration(-5));
        Assert.Equal("", RadioCatalog.FormatDuration(double.NaN));
        Assert.Equal("2:05", RadioCatalog.FormatDuration(125.4));
        Assert.Equal("1:00", RadioCatalog.FormatDuration(59.6));
    }
}
