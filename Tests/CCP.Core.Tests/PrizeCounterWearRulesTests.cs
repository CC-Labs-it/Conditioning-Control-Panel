using ConditioningControlPanel.Services.PrizeCounter;
using Xunit;

namespace ConditioningControlPanel.Tests;

/// <summary>Core Prize Counter wear family classification and init.wears selection (WPF PrizeCounterHostService).</summary>
public class PrizeCounterWearRulesTests
{
    [Theory]
    [InlineData("chess.finish.polka", "chess")]
    [InlineData("chess.finish.marble", "chess")]
    [InlineData("chess.finish.contour", "chess")]
    [InlineData("chess.finish.opal", "chess")]
    [InlineData("chess.finish.kintsugi", "chess")]
    [InlineData("chess.set.royal-capes", "chess")]
    [InlineData("chess.board.observatory", "chess")]
    [InlineData("chess.companion.emi", "chess")]
    [InlineData("chess.banner.crest", "chess")]
    [InlineData("chess.insignia.heart", "chess")]
    [InlineData("prime.banner.arena", "chess")]
    [InlineData("rain.dress.rose-flare", "rain")]
    [InlineData("desk.hat.party", "desk")]
    [InlineData("desk.toy.snow-globe", "desk")]
    [InlineData("profile.frame.lace", "profile")]
    [InlineData("profile.avatar.emi-pixel", "profile")]
    [InlineData("prime.frame.room-host", "profile")]
    [InlineData("kart.outfit.ringmaster", "kart")]
    [InlineData("kart.umbrella.lace", "kart")]
    [InlineData("prime.paint.host-gold", "kart")]
    [InlineData("prime.trail.podium", "kart")]
    [InlineData("jackpot_remix", null)]
    [InlineData("fx.bubble.soap", null)]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData(null, null)]
    public void WearFamily_MapsEveryShopPrefixAndRefusesNonWearables(string? id, string? expected)
        => Assert.Equal(expected, PrizeCounterRules.WearFamily(id));

    [Fact]
    public void WearsFor_IncludesKartOnlyFromGlassroad_AndRainOnlyWhenGateIsOn()
    {
        Assert.Equal(new[] { "desk", "chess", "profile" }, PrizeCounterRules.WearsFor("wallet", rainOn: false));
        Assert.Equal(new[] { "desk", "chess", "profile" }, PrizeCounterRules.WearsFor("piecebypiece", rainOn: false));
        Assert.Equal(new[] { "desk", "chess", "profile" }, PrizeCounterRules.WearsFor(null, rainOn: false));
        Assert.Equal(new[] { "desk", "chess", "profile", "kart" }, PrizeCounterRules.WearsFor("glassroad", rainOn: false));

        Assert.Equal(new[] { "rain", "desk", "chess", "profile" }, PrizeCounterRules.WearsFor("wallet", rainOn: true));
        Assert.Equal(new[] { "rain", "desk", "chess", "profile", "kart" }, PrizeCounterRules.WearsFor("glassroad", rainOn: true));
    }
}
