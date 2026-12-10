using System;
using System.Linq;
using ConditioningControlPanel.Services.Safety;
using ConditioningControlPanel.Services.Vr;
using Xunit;

namespace ConditioningControlPanel.Tests;

/// <summary>
/// The VR remote's index (which catalogue videos have VR, cached a day) and its safety half: the
/// panic registry's "vr" surface, when a stop is worth a call, and Gentle Visuals in every intent.
/// In the GameSurfaces collection because other classes there swap the registry.
/// </summary>
[Collection(GameSurfacesCollection.Name)]
public class VrIndexSafetyTests
{
    [Fact]
    public void The_index_keeps_only_tracks_with_a_vr_mode()
    {
        var rows = VrIndexService.Parse(
            "[{\"ht\":\"107110\",\"session\":true,\"show\":true,\"play\":true}," +
            "{\"ht\":\"9815\",\"session\":false,\"show\":false,\"play\":true,\"title\":\"Nine\"}," +
            "{\"ht\":\"1\",\"session\":false,\"show\":false,\"play\":false}," +
            "{\"ht\":\"abc\",\"session\":true}]");
        Assert.Equal(new[] { "107110", "9815" }, rows.Select(r => r.Ht));
        Assert.Equal("Nine", rows[1].Title);
        Assert.Empty(VrIndexService.Parse("not json"));
    }

    [Fact]
    public void The_index_finds_a_video_by_its_page_address_and_keeps_learnt_titles()
    {
        var index = new VrIndexService(cachePath: null);
        index.Apply(new[] { new VrIndexEntry("107110", new VrCaps(true, true, true), "Kept") }, DateTime.UtcNow);
        Assert.True(index.HasVr("https://hypnotube.com/video/some-slug-107110.html"));
        Assert.False(index.HasVr("https://hypnotube.com/video/other-5.html"));
        Assert.False(index.HasVr("https://example.com/video/107110"));

        index.Apply(new[] { new VrIndexEntry("107110", new VrCaps(true, false, true)) }, DateTime.UtcNow);
        Assert.Equal("Kept", index.Find("107110")!.Title);
        Assert.False(index.IsStale(DateTime.UtcNow));
        Assert.True(index.IsStale(DateTime.UtcNow + VrIndexService.MaxAge));
    }

    // ---------------------------------------------------------------- safety

    [Fact]
    public void A_stop_is_sent_whenever_a_headset_could_be_about()
    {
        Assert.False(VrService.ShouldSendStop(false, VrHeadset.Unknown));
        Assert.True(VrService.ShouldSendStop(true, VrHeadset.Unknown));
        Assert.True(VrService.ShouldSendStop(false, VrHeadset.Unknown with { Paired = true }));
        Assert.True(VrService.ShouldSendStop(false, VrHeadset.Unknown with { State = VrHeadsetState.Idle }));
    }

    [Fact]
    public void The_panic_registry_knows_the_headset()
        => Assert.Contains("vr", GameSurfaces.Ids());

    [Fact]
    public void Gentle_visuals_ride_in_every_intent_the_page_builds()
    {
        // The three builders the page and the toast use all read the live switch; with no settings
        // loaded it reads off, and the field is still present (API.md: gentle is required).
        foreach (var intent in new[] { VrService.DriftIntent(), VrService.SessionIntent("1"), VrService.PlayIntent("1") })
            Assert.NotNull(intent.ToJson()["gentle"]);
    }
}
