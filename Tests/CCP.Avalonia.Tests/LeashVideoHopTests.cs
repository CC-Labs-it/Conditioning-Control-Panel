using System;
using ConditioningControlPanel.Avalonia.Views.Controls.Leash;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>ccp-bugs #1891: a HypnoTube video sent as a leash task stayed black because the task window cancelled the
/// site's redirect to the full address and its age gate. Those two hops are let through for the same video only.</summary>
public sealed class LeashVideoHopTests
{
    private const string Task = "https://hypnotube.com/video/video-80971.html";   // FriendsLandingRules.HtUrl's short form

    [Theory]
    [InlineData("https://hypnotube.com/video/bambi-tiktok-eager-slut-80971.html")]
    [InlineData("https://www.hypnotube.com/video/bambi-tiktok-eager-slut-80971.html")]
    [InlineData("https://hypnotube.com/video/80971/")]
    [InlineData("https://hypnotube.com/age-gate?return=%2Fvideo%2Fvideo-80971.html")]
    [InlineData("https://www.hypnotube.com/age-gate/")]
    public void TheSitesOwnHopsToTheSameVideoAreAllowed(string target) =>
        Assert.True(LeashPageRule.HypnoTubeHop(Task, new Uri(target)), target);

    [Theory]
    [InlineData("https://hypnotube.com/video/another-video-12345.html")]          // another video id
    [InlineData("https://hypnotube.com/videos/")]                                // a listing, no id
    [InlineData("https://hypnotube.com/")]
    [InlineData("https://example.com/video/bambi-80971.html")]                   // another host
    [InlineData("https://hypnotube.com.evil.example/video/x-80971.html")]        // a look-alike host
    [InlineData("https://evil.example/age-gate")]
    [InlineData("https://evilhypnotube.com/video/x-80971.html")]
    [InlineData("https://cdn.hypnotube.com/video/x-80971.html")]                 // a subdomain is not the site page
    [InlineData("http://hypnotube.com/video/x-80971.html")]                      // http
    [InlineData("http://hypnotube.com/age-gate")]
    [InlineData("https://hypnotube.com:8443/video/x-80971.html")]                // another port
    [InlineData("https://hypnotube.com@evil.example/video/x-80971.html")]        // user info hiding the host
    [InlineData("https://hypnotube.com/age-gate-other")]
    public void EverythingElseIsRefused(string target) =>
        Assert.False(LeashPageRule.HypnoTubeHop(Task, new Uri(target)), target);

    [Fact]
    public void OnlyAHypnoTubeVideoTaskGetsTheHops()
    {
        var hop = new Uri("https://hypnotube.com/age-gate?return=%2F");
        Assert.False(LeashPageRule.HypnoTubeHop(null, hop));
        Assert.False(LeashPageRule.HypnoTubeHop("file:///C:/data/leash_video/index.html", hop));   // a local file task
        Assert.False(LeashPageRule.HypnoTubeHop("https://hypnotube.com/videos/", hop));            // a page with no video id
        Assert.False(LeashPageRule.HypnoTubeHop("https://example.com/video/x-80971.html", new Uri("https://hypnotube.com/video/x-80971.html")));
        Assert.False(LeashPageRule.HypnoTubeHop(Task, null));
    }
}
