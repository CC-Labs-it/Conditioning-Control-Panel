using ConditioningControlPanel.Services.Browser;
using Xunit;

namespace CCP.Core.Tests;

public class BrowserFullscreenScreenTests
{
    [Theory]
    [InlineData(@"\.\DISPLAY2", new[] { @"\.\DISPLAY1", @"\.\DISPLAY2" }, true)]
    [InlineData(@"\.\DISPLAY2", new[] { @"\.\DISPLAY2" }, true)]
    [InlineData(@"\.\DISPLAY2", new[] { @"\.\DISPLAY1" }, false)]
    [InlineData(@"\.\display1", new[] { @"\.\DISPLAY1" }, true)]
    [InlineData("", new[] { @"\.\DISPLAY1" }, false)]
    [InlineData(null, new[] { @"\.\DISPLAY1" }, false)]
    public void PanelShowsContentMatchesContentDevicesIgnoringCase(string? panel, string[] content, bool stays) =>
        Assert.Equal(stays, BrowserFullscreenScreen.PanelShowsContent(panel, content));
}
