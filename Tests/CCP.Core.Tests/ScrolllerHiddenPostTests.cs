using ConditioningControlPanel.Services.Fyp.Online;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Core.Tests;

public class ScrolllerHiddenPostTests
{
    private static JObject Post(long id) => JObject.Parse(
        $$"""{ "id": {{id}}, "title": "t", "mediaSources": [ { "url": "https://images.scrolller.com/p{{id}}.jpg", "width": 640, "height": 480 } ] }""");

    [Fact]
    public void AHiddenPostIsNeverServedAndAnOrdinaryOneIs()
    {
        Assert.NotNull(ScrolllerSource.MapItem(Post(905), "hypno", stills: true));
        Assert.NotEmpty(ScrolllerSource.HiddenPosts);
        foreach (var id in ScrolllerSource.HiddenPosts)
            Assert.Null(ScrolllerSource.MapItem(Post(id), "hypno", stills: true));
    }
}
