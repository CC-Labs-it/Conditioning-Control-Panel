using System.Collections.Generic;
using System.IO;
using System.Linq;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Vr;
using Xunit;

namespace ConditioningControlPanel.Tests;

/// <summary>
/// The catalogue half of the VR remote: an entry's own "vr" field, the intent a one-click send
/// builds from it, and the wiring that keeps "See it in VR" on the same toast as the lookup.
/// </summary>
public class VrNudgeWiringTests
{
    private static CatalogueEntry Entry(string title, VrCaps? vr) =>
        new("id-" + title, title, "", "maker", null, new List<string>(), null, 0,
            "https://hypnotube.com/video/107110", null, "") { Vr = vr };

    [Fact]
    public void An_entry_with_its_own_vr_field_wins_over_the_index()
    {
        var entries = new List<CatalogueEntry>
        {
            Entry("No VR", null),
            Entry("With VR", new VrCaps(Session: true, Show: false, Play: true)),
        };
        var row = MainWindow.VrEntryFor("107110", entries);
        Assert.NotNull(row);
        Assert.Equal("107110", row!.Ht);
        Assert.Equal("With VR", row.Title);
        Assert.True(row.Caps.Play);
    }

    [Fact]
    public void No_video_id_or_no_vr_anywhere_offers_nothing()
    {
        Assert.Null(MainWindow.VrEntryFor(null, new List<CatalogueEntry> { Entry("x", new VrCaps(true, true, true)) }));
        Assert.Null(MainWindow.VrEntryFor("107110", new List<CatalogueEntry> { Entry("x", null) }));
    }

    [Fact]
    public void A_video_is_queued_as_a_plain_session_whatever_shows_it_has()
    {
        var noShow = new VrIndexEntry("9815", new VrCaps(Session: true, Show: false, Play: false), "Nine");
        Assert.Equal(VrWire.ShowPlain, VrService.QueueIntentFor(noShow)!.Show);
        Assert.Equal(VrMode.Session, VrService.BestIntentFor(noShow)!.Mode);
        var withShow = new VrIndexEntry("107110", new VrCaps(Session: true, Show: true, Play: true), "All");
        Assert.Equal(VrWire.ShowPlain, VrService.QueueIntentFor(withShow)!.Show);
        Assert.Equal(VrMode.Session, VrService.QueueIntentFor(withShow)!.Mode);
    }

    [Fact]
    public void Play_is_the_level_at_medium_and_watch_the_session_with_the_deeper_show_when_the_video_has_one()
    {
        var all = new VrIndexEntry("107110", new VrCaps(Session: true, Show: true, Play: true), "All");
        var play = VrService.PlayIntentFor(all)!;
        Assert.Equal(VrMode.Play, play.Mode);
        Assert.Equal(VrWire.Medium, play.Difficulty);
        Assert.Equal("All", play.Title);
        var watch = VrService.WatchIntentFor(all)!;
        Assert.Equal(VrMode.Session, watch.Mode);
        Assert.Equal(VrWire.ShowDeeper, watch.Show);

        var noShow = new VrIndexEntry("9815", new VrCaps(Session: true, Show: false, Play: false), "Nine");
        Assert.Equal(VrWire.ShowPlain, VrService.WatchIntentFor(noShow)!.Show);
        Assert.Null(VrService.PlayIntentFor(noShow));

        var levelOnly = new VrIndexEntry("42488", new VrCaps(Session: false, Show: false, Play: true), "Seven");
        Assert.Null(VrService.WatchIntentFor(levelOnly));
        Assert.Null(VrService.PlayIntentFor(null));
    }

    [Fact]
    public void A_level_only_track_is_sent_as_a_level_with_gentle_on_the_wire()
    {
        var levelOnly = new VrIndexEntry("42488", new VrCaps(Session: false, Show: false, Play: true), "Seven");
        var intent = VrService.BestIntentFor(levelOnly)!;
        Assert.Equal(VrMode.Play, intent.Mode);
        Assert.Contains("\"gentle\"", intent.ToJson().ToString());
        Assert.Contains("\"title\"", intent.ToJson().ToString());
    }

    [Fact]
    public void The_toast_carries_vr_as_its_quiet_second_action_and_never_a_toast_of_its_own()
    {
        var src = File.ReadAllText(Path.Combine(RepoRoot(), "ConditioningControlPanel", "MainWindow", "MainWindow.DeeperTab.cs"));
        Assert.Contains("vrLabel, vrAction);", src);
        var nudge = File.ReadAllText(Path.Combine(RepoRoot(), "ConditioningControlPanel", "MainWindow", "MainWindow.Vr.Nudge.cs"));
        Assert.DoesNotContain("Notifications?.Show", nudge);
        Assert.DoesNotContain("PlayOneShot", nudge);
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(System.AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "ConditioningControlPanel", "MainWindow")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }
}
