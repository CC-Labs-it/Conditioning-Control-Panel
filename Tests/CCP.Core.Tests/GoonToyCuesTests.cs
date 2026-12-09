using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.GoonGame;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>The Core copy of WPF GoonToyDirector, held to the same rules as Tests/ConditioningControlPanel.Tests/GoonToyDirectorTests.cs.</summary>
public class GoonToyCuesTests
{
    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]   // haptics on, nothing connected
    [InlineData(false, true, false)]   // connected, master toggle off
    [InlineData(false, false, false)]
    public void The_page_hears_a_toy_only_when_one_can_play(bool enabled, bool connected, bool ready)
        => Assert.Equal(ready, GoonToyCues.Ready(enabled, connected));

    [Fact]
    public void A_cue_is_clamped_to_the_cap_it_carries()
    {
        var cue = GoonToyCues.Parse(JObject.Parse("{\"intensity\":0.9,\"cap\":0.4,\"durationMs\":5000,\"pattern\":\"wave\"}"));
        Assert.NotNull(cue);
        Assert.Equal(0.4, cue!.Value.Level, 3);
        Assert.Equal(5000, cue.Value.Ms);
        Assert.Equal(VibrationMode.Wave, cue.Value.Mode);
    }

    [Fact]
    public void A_cue_with_no_cap_gets_the_default_cap()
    {
        var cue = GoonToyCues.Parse(JObject.Parse("{\"intensity\":5}"));
        Assert.Equal(GoonToyCues.DefaultCap, cue!.Value.Level, 3);
        Assert.Equal(GoonToyCues.SustainMs, cue.Value.Ms);          // durationMs 0 = a sustained bed
        Assert.Equal(VibrationMode.Constant, cue.Value.Mode);
    }

    [Theory]
    [InlineData("{\"intensity\":0.8,\"cap\":0}")]            // the players agreed on zero
    [InlineData("{\"intensity\":0}")]
    [InlineData("{\"intensity\":\"1\"}")]                    // not a number
    [InlineData("{}")]
    public void A_cue_that_asks_for_nothing_plays_nothing(string json)
        => Assert.Null(GoonToyCues.Parse(JObject.Parse(json)));

    [Fact]
    public void A_duration_stays_inside_the_wire_limits()
    {
        Assert.Equal(GoonToyCues.MaxMs, GoonToyCues.Parse(JObject.Parse("{\"intensity\":0.5,\"durationMs\":99999999}"))!.Value.Ms);
        Assert.Equal(GoonToyCues.MinMs, GoonToyCues.Parse(JObject.Parse("{\"intensity\":0.5,\"durationMs\":3}"))!.Value.Ms);
        Assert.Equal(GoonToyCues.SustainMs, GoonToyCues.Parse(JObject.Parse("{\"intensity\":0.5,\"durationMs\":-4}"))!.Value.Ms);
    }

    [Theory]
    [InlineData("pulse", VibrationMode.Pulse)]
    [InlineData("WAVE", VibrationMode.Wave)]
    [InlineData("fireworks", VibrationMode.Heartbeat)]
    [InlineData("earthquake", VibrationMode.Earthquake)]
    [InlineData("anything else", VibrationMode.Constant)]
    [InlineData(null, VibrationMode.Constant)]
    public void A_pattern_name_maps_to_a_known_mode(string? name, VibrationMode mode)
        => Assert.Equal(mode, GoonToyCues.ModeFor(name));
}
