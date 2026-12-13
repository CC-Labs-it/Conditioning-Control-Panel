using System.Collections.Generic;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>Preview bug 30: Takeover opened HypnoTube 132494 and 132500 in a tester's Lockdown and both ran out
/// the 60 s load window. The shipped pools dropped them in October (ccp-bugs #1457), but the tester's saved
/// 31-link pool for Circe's Lock still listed them, so a saved pool is pruned at startup.</summary>
public sealed class RetiredVideoLinkPruneTests
{
    private const string Dead1 = "https://hypnotube.com/video/car-cleaning-cuck-audio-132494.html";
    private const string Dead2 = "https://hypnotube.com/video/cuckold-sph-you-sleep-on-the-floor-132500.html";
    private const string Live = "https://hypnotube.com/video/shs-plapping-to-bbc-132537.html";

    [Fact]
    public void A_saved_pool_loses_its_retired_links_and_keeps_the_rest()
    {
        var byMod = new Dictionary<string, Dictionary<string, string>>
        {
            ["builtin-locked"] = new() { ["Car Cleaning Cuck Audio"] = Dead1, ["Cuckold SPH"] = Dead2, ["SHS Plapping To BBC"] = Live },
        };

        Assert.Equal(2, ModService.PruneRetiredVideoLinks(byMod));

        Assert.Equal(new Dictionary<string, string> { ["SHS Plapping To BBC"] = Live }, byMod["builtin-locked"]);
    }

    [Fact]
    public void A_pool_of_only_retired_links_falls_back_to_the_shipped_pool_and_an_emptied_pool_stays_empty()
    {
        var byMod = new Dictionary<string, Dictionary<string, string>>
        {
            ["builtin-locked"] = new() { ["a"] = Dead1, ["b"] = Dead2 },
            ["builtin-bambisleep"] = new(),
        };

        Assert.Equal(2, ModService.PruneRetiredVideoLinks(byMod));

        Assert.False(byMod.ContainsKey("builtin-locked"));
        Assert.True(byMod.ContainsKey("builtin-bambisleep"));
        Assert.Empty(byMod["builtin-bambisleep"]);
        Assert.Equal(0, ModService.PruneRetiredVideoLinks(null));
    }

    [Theory]
    [InlineData(Dead1, true)]
    [InlineData("https://www.hypnotube.com/video/cuckold-sph-you-sleep-on-the-floor-132500.html", true)]
    [InlineData("https://hypnotube.com/video/anything-127460.html/", true)]
    [InlineData(Live, false)]
    [InlineData("https://example.com/video/car-cleaning-cuck-audio-132494.html", false)]
    [InlineData("https://hypnotube.com/video/car-cleaning-cuck-audio-1324940.html", false)]
    [InlineData("not a url", false)]
    [InlineData(null, false)]
    public void Only_hypnotube_pages_with_a_retired_id_count_as_retired(string? url, bool retired)
        => Assert.Equal(retired, HypnotubeDefaultLinks.IsRetiredVideoUrl(url));
}
