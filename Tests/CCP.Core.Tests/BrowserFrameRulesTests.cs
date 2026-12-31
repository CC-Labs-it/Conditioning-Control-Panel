using ConditioningControlPanel.Services.Browser;
using Xunit;

namespace CCP.Core.Tests;

public class BrowserFrameRulesTests
{
    [Theory]
    [InlineData("{\"type\":\"ccpMedia\"}", true)]
    [InlineData("{\"type\":\"fsExit\"}", false)]
    [InlineData("{\"type\":\"ccpmedia\"}", false)]
    [InlineData("[]", false)]
    [InlineData("not json", false)]
    [InlineData(null, false)]
    public void FramesMayOnlyReportMedia(string? message, bool allowed) =>
        Assert.Equal(allowed, BrowserFrameRules.IsAllowedFromFrame(message));

    [Fact]
    public void FramesCannotSendOversizedMessages() =>
        Assert.False(BrowserFrameRules.IsAllowedFromFrame(new string('x', 65537)));

    [Theory]
    [InlineData("https://example.com/path", true)]
    [InlineData(" HTTP://example.com/ ", true)]
    [InlineData("file:///tmp/test", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("data:text/html,hi", false)]
    [InlineData("blob:https://example.com/id", false)]
    [InlineData("about:blank", false)]
    [InlineData("ms-settings:privacy", false)]
    [InlineData("/relative", false)]
    [InlineData(null, false)]
    public void PopupRequiresWebScheme(string? target, bool allowed) =>
        Assert.Equal(allowed, BrowserFrameRules.IsNavigablePopupUri(target));
}
