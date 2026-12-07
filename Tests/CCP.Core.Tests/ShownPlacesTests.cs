using ConditioningControlPanel.Services.PrizeCounter;
using Xunit;

namespace CCP.Core.Tests;

public class ShownPlacesTests
{
    [Theory]
    [InlineData("glassroad")]
    [InlineData("piecebypiece")]
    [InlineData("backroom")]
    [InlineData("rain-wardrobe")]
    public void GameDoorsHaveNoDestinations(string door) => Assert.Empty(ShownPlaces.Goes(door, true));

    [Fact]
    public void DeskRequiresEnablement()
    {
        Assert.DoesNotContain("desk", ShownPlaces.Goes("launcher", false));
        Assert.Contains("desk", ShownPlaces.Goes("launcher", true));
        Assert.Contains("profile", ShownPlaces.Goes(null, false));
        Assert.Equal("pinkfilter", ShownPlaces.RackKey("pinkfilter"));
        Assert.Null(ShownPlaces.RackKey("profile"));
    }
}
