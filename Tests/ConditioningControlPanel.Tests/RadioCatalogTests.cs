using System.Linq;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Content;
using ConditioningControlPanel.Services.Radio;
using Xunit;

namespace ConditioningControlPanel.Tests;

/// <summary>CC Labs Radio rules (handoff-1201/WINTER-BRIEF.md lane 2): mod pick, catalogue parsing, merge, order.</summary>
public class RadioCatalogTests
{
    [Theory]
    [InlineData(BuiltInMods.BambiSleepId, "bimbo")]
    [InlineData(BuiltInMods.SissyHypnoId, "sissy")]
    [InlineData(BuiltInMods.DronificationId, "drone")]
    [InlineData(BuiltInMods.LockedId, "chastity")]
    [InlineData(BuiltInMods.InfectionControlId, "infection")]
    [InlineData(BuiltInMods.CCPDefaultId, "mix")]
    [InlineData(null, "mix")]
    public void The_mod_picks_its_playlist(string? mod, string expected) =>
        Assert.Equal(expected, RadioCatalog.AutoFor(mod));

    [Fact]
    public void Shipped_list_keeps_only_tracks_whose_file_is_installed()
    {
        const string js = "window.FUZZ_TRACKS = [{\"id\":\"a\",\"title\":\"A\",\"station\":\"drone\",\"duration\":100.5},"
                        + "{\"id\":\"b\",\"title\":\"B\",\"station\":\"sissy\",\"duration\":90}];\n";
        var list = RadioCatalog.ParseTracksJs(js, "X:/audio", p => p.EndsWith("a.mp3"));
        var t = Assert.Single(list);
        Assert.Equal("a", t.Id);
        Assert.Equal("drone", t.Playlist);
        Assert.NotNull(t.LocalPath);
        Assert.Empty(RadioCatalog.ParseTracksJs(null, "X:/audio"));
        Assert.Empty(RadioCatalog.ParseTracksJs("not js", "X:/audio"));
    }

    [Fact]
    public void Manifest_keeps_good_rows_and_reads_the_season_block()
    {
        var sha = new string('a', 64);
        var json = "{\"winter\":{\"on\":false,\"from\":\"2026-12-01\",\"to\":\"2027-01-06\"},\"tracks\":["
            + "{\"id\":\"snow-day\",\"title\":\"Snow Day\",\"playlist\":\"winter\",\"duration\":120,\"url\":\"" + MediaHost.RadioSongs + "snow-day.mp3\",\"sha256\":\"" + sha + "\"},"
            + "{\"id\":\"bad\",\"playlist\":\"nope\",\"url\":\"https://x/bad.mp3\"},"
            + "{\"id\":\"http\",\"playlist\":\"goon\",\"url\":\"http://x/http.mp3\"},"
            + "{\"id\":\"../evil\",\"playlist\":\"goon\",\"url\":\"https://x/e.mp3\"}]}";
        var (tracks, winter) = RadioCatalog.ParseManifest(json);
        var t = Assert.Single(tracks);
        Assert.Equal("snow-day", t.Id);
        Assert.NotNull(winter);
        Assert.False(winter!.On);
        Assert.Equal(new System.DateTime(2026, 12, 1), winter.From);
        Assert.Empty(RadioCatalog.ParseManifest("{broken").Tracks);
    }

    [Fact]
    public void A_shipped_track_is_never_replaced_by_a_manifest_row()
    {
        var shipped = new[] { new RadioTrack("a", "A", "drone", 1, "C:/a.mp3", null, null) };
        var remote = new[] { new RadioTrack("a", "A2", "drone", 1, null, "https://x/a.mp3", null), new RadioTrack("b", "B", "goon", 1, null, "https://x/b.mp3", null) };
        var all = RadioCatalog.Merge(shipped, remote);
        Assert.Equal(new[] { "a", "b" }, all.Select(t => t.Id));
        Assert.Equal("C:/a.mp3", all[0].LocalPath);
    }

    [Fact]
    public void Winter_leads_the_list_in_season_and_stays_out_of_the_mix()
    {
        Assert.Equal(RadioCatalog.Winter, RadioCatalog.Order(true, null)[0]);
        Assert.DoesNotContain(RadioCatalog.Winter, RadioCatalog.Order(false, "mix"));
        Assert.Contains(RadioCatalog.Winter, RadioCatalog.Order(false, RadioCatalog.Winter));
        var all = new[] { new RadioTrack("a", "A", "drone", 1, null, null, null), new RadioTrack("w", "W", "winter", 1, null, null, null) };
        Assert.Equal(new[] { "a" }, RadioCatalog.ListFor(all, RadioCatalog.Mix).Select(t => t.Id));
    }

    [Fact]
    public void Next_wraps_and_starts_at_the_top_for_a_stranger()
    {
        var list = new[] { new RadioTrack("a", "A", "drone", 1, null, null, null), new RadioTrack("b", "B", "drone", 1, null, null, null) };
        Assert.Equal("b", RadioCatalog.NextIn(list, "a")!.Id);
        Assert.Equal("a", RadioCatalog.NextIn(list, "b")!.Id);
        Assert.Equal("a", RadioCatalog.NextIn(list, "zzz")!.Id);
        Assert.Null(RadioCatalog.NextIn(System.Array.Empty<RadioTrack>(), "a"));
    }
}
