using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>ProfileAdopt.ParseHeartbeatProgression, as WPF ProfileSyncService.ParseHeartbeatProgression.</summary>
public sealed class HeartbeatProgressionParseTests
{
    [Fact]
    public void Reads_level_xp_and_season()
    {
        var p = ProfileAdopt.ParseHeartbeatProgression("{\"progression\":{\"level\":12,\"xp\":3456.5,\"current_season\":\"2026-09\"}}");
        Assert.Equal((12, 3456.5, "2026-09"), p);
        Assert.Equal((3, 900d, (string?)null), ProfileAdopt.ParseHeartbeatProgression("{\"progression\":{\"level\":3,\"xp\":900,\"current_season\":5}}"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("{\"effective_tier\":1}")]
    [InlineData("{\"progression\":{\"level\":2147483648,\"xp\":10}}")]
    [InlineData("{\"progression\":{\"level\":{},\"xp\":10}}")]
    [InlineData("{\"progression\":{\"level\":0,\"xp\":10}}")]
    [InlineData("{\"progression\":{\"level\":\"5\",\"xp\":10}}")]
    [InlineData("{\"progression\":{\"level\":5,\"xp\":\"10\"}}")]
    [InlineData("{\"progression\":{\"level\":5}}")]
    public void Anything_else_is_no_offer(string? body) => Assert.Null(ProfileAdopt.ParseHeartbeatProgression(body));
}
