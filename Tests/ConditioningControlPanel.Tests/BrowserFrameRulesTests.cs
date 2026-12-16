using ConditioningControlPanel.Services.Browser;
using Xunit;

namespace ConditioningControlPanel.Tests;

/// <summary>
/// The in-app browser forwards subframe messages only when they are media reports, and opens a
/// popup in place only when it is an http(s) address (security audit, 7.4.3).
/// </summary>
public class BrowserFrameRulesTests
{
    [Theory]
    [InlineData("{\"type\":\"ccpMedia\",\"state\":\"playing\",\"dur\":12}")]
    [InlineData("{\"type\":\"ccpMedia\",\"state\":\"stopped\",\"reason\":\"navigated\"}")]
    [InlineData("{ \"state\": \"progress\", \"type\": \"ccpMedia\" }")]
    public void A_media_report_from_a_frame_is_forwarded(string message)
        => Assert.True(BrowserFrameRules.IsAllowedFromFrame(message));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("ccp_exit_fullscreen")]
    [InlineData("\"ccp_exit_fullscreen\"")]
    [InlineData("{\"type\":\"fsExit\"}")]
    [InlineData("{\"type\":\"fsDenied\",\"activation\":false}")]
    [InlineData("{\"type\":\"fsAsk\"}")]
    [InlineData("{\"type\":\"videoStarted\"}")]
    [InlineData("{\"type\":\"videoEnded\",\"reason\":\"x\"}")]
    [InlineData("{\"type\":\"audioSyncVideoDetected\",\"url\":\"https://x/v.mp4\"}")]
    [InlineData("{\"type\":\"audioSyncState\"}")]
    [InlineData("{\"type\":\"CCPMEDIA\"}")]
    [InlineData("{\"type\":\"ccpMedia2\"}")]
    [InlineData("{\"type\":[\"ccpMedia\"]}")]
    [InlineData("{\"kind\":\"ccpMedia\"}")]
    [InlineData("[{\"type\":\"ccpMedia\"}]")]
    // A spoof that only smuggles the marker text the host matches with Contains.
    [InlineData("{\"type\":\"fsExit\",\"x\":\"\\\"type\\\":\\\"ccpMedia\\\"\"}")]
    [InlineData("{\"type\":\"ccpMedia\"")]
    public void Anything_else_from_a_frame_is_dropped(string? message)
        => Assert.False(BrowserFrameRules.IsAllowedFromFrame(message));

    [Fact]
    public void An_oversized_frame_message_is_dropped()
        => Assert.False(BrowserFrameRules.IsAllowedFromFrame(
            "{\"type\":\"ccpMedia\",\"pad\":\"" + new string('a', 70 * 1024) + "\"}"));

    [Theory]
    [InlineData("https://hypnotube.com/video/1", true)]
    [InlineData("http://example.com/", true)]
    [InlineData("  https://example.com/a  ", true)]
    [InlineData("HTTPS://EXAMPLE.COM/", true)]
    [InlineData("file:///C:/Windows/System32/calc.exe", false)]
    [InlineData("file://server/share/x.html", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("JavaScript:alert(1)", false)]
    [InlineData("data:text/html,<script>1</script>", false)]
    [InlineData("vbscript:msgbox", false)]
    [InlineData("ms-settings:privacy", false)]
    [InlineData("ms-msdt:/id", false)]
    [InlineData("about:blank", false)]
    [InlineData("blob:https://example.com/123", false)]
    [InlineData("edge://settings", false)]
    [InlineData("search-ms:query=x", false)]
    [InlineData("example.com/page", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Only_web_popups_are_opened_in_place(string? uri, bool allowed)
        => Assert.Equal(allowed, BrowserFrameRules.IsNavigablePopupUri(uri));
}
