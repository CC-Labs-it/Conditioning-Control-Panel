using System.Net;
using ConditioningControlPanel.Services.Haptics;
using Xunit;

namespace ConditioningControlPanel.Tests;

/// <summary>
/// Haptic audio sync downloads a URL a web page hands it. These pin who may hand one over, which
/// addresses the download may reach and how big it may be. No network.
/// </summary>
public class AudioSyncUrlRulesTests
{
    [Theory]
    [InlineData("https://hypnotube.com/video/some-title-123.html")]
    [InlineData("https://www.hypnotube.com/video/x.html")]
    [InlineData("https://HYPNOTUBE.COM/")]
    [InlineData("https://bambicloud.com/playlist/10091e87")]
    [InlineData("https://www.bambicloud.com/")]
    public void Allowed_sites_may_send(string source)
        => Assert.True(AudioSyncUrlRules.IsAllowedSender(source));

    [Theory]
    [InlineData("https://hypnotube.com.evil.net/video/x.html")]
    [InlineData("https://evilhypnotube.com/")]
    [InlineData("https://hypnotube.co/")]
    [InlineData("https://notbambicloud.com/")]
    [InlineData("http://hypnotube.com/video/x.html")]
    [InlineData("https://ads.exoclick.com/frame.html")]
    [InlineData("about:blank")]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("not a url")]
    public void Other_senders_are_refused(string? source)
        => Assert.False(AudioSyncUrlRules.IsAllowedSender(source));

    [Theory]
    [InlineData("https://cdn.hypnotube.com/videos/abc.mp4?token=1")]
    [InlineData("https://media-17.someothercdn.net/v/abc.mp4")]
    [InlineData("https://93.184.216.34/abc.mp4")]
    public void Public_https_video_urls_pass(string url)
        => Assert.True(AudioSyncUrlRules.IsAllowedDownloadUrl(url, out _));

    [Theory]
    [InlineData("http://cdn.hypnotube.com/videos/abc.mp4", "scheme")]
    [InlineData("file:///C:/Windows/win.ini", "scheme")]
    [InlineData("ftp://cdn.example.com/a.mp4", "scheme")]
    [InlineData("https://localhost/a.mp4", "localname")]
    [InlineData("https://api.localhost/a.mp4", "localname")]
    [InlineData("https://nas.local/a.mp4", "localname")]
    [InlineData("https://router/a.mp4", "localname")]
    [InlineData("https://127.0.0.1/a.mp4", "address")]
    [InlineData("https://10.0.0.5/a.mp4", "address")]
    [InlineData("https://192.168.1.20:8443/a.mp4", "address")]
    [InlineData("https://[::1]/a.mp4", "address")]
    [InlineData("https://[fd00::1]/a.mp4", "address")]
    [InlineData("https://[::ffff:127.0.0.1]/a.mp4", "address")]
    [InlineData("https://user:pw@cdn.example.com/a.mp4", "userinfo")]
    [InlineData("nonsense", "unparseable")]
    public void Local_or_plain_urls_are_refused(string url, string reason)
    {
        Assert.False(AudioSyncUrlRules.IsAllowedDownloadUrl(url, out var why));
        Assert.Equal(reason, why);
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("127.255.255.254")]
    [InlineData("0.0.0.0")]
    [InlineData("10.1.2.3")]
    [InlineData("172.16.0.1")]
    [InlineData("172.31.255.255")]
    [InlineData("192.168.0.1")]
    [InlineData("169.254.169.254")]
    [InlineData("100.64.0.1")]
    [InlineData("100.127.255.255")]
    [InlineData("224.0.0.1")]
    [InlineData("255.255.255.255")]
    [InlineData("::1")]
    [InlineData("::")]
    [InlineData("fe80::1")]
    [InlineData("fc00::1")]
    [InlineData("fd12:3456::1")]
    [InlineData("ff02::1")]
    [InlineData("::ffff:10.0.0.1")]
    [InlineData("::ffff:192.168.1.1")]
    [InlineData("2002:c0a8:0101::1")]
    [InlineData("64:ff9b::7f00:1")]
    public void Private_and_loopback_addresses_are_blocked(string address)
        => Assert.True(AudioSyncUrlRules.IsBlockedAddress(IPAddress.Parse(address)));

    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("93.184.216.34")]
    [InlineData("172.32.0.1")]
    [InlineData("100.128.0.1")]
    [InlineData("2606:4700:4700::1111")]
    [InlineData("::ffff:8.8.8.8")]
    [InlineData("2002:0808:0808::1")]
    public void Public_addresses_pass(string address)
        => Assert.False(AudioSyncUrlRules.IsBlockedAddress(IPAddress.Parse(address)));

    [Fact]
    public void Size_cap_refuses_declared_or_read_bytes_past_the_cap()
    {
        const long cap = AudioSyncUrlRules.MaxDownloadBytes;
        Assert.Equal(1536L * 1024 * 1024, cap);
        Assert.False(AudioSyncUrlRules.ExceedsSizeCap(null, 0));
        Assert.False(AudioSyncUrlRules.ExceedsSizeCap(cap, 0));
        Assert.False(AudioSyncUrlRules.ExceedsSizeCap(null, cap));
        Assert.True(AudioSyncUrlRules.ExceedsSizeCap(cap + 1, 0));
        Assert.True(AudioSyncUrlRules.ExceedsSizeCap(null, cap + 1));
        Assert.True(AudioSyncUrlRules.ExceedsSizeCap(500, cap + 1));
    }
}
