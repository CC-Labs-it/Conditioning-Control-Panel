using System.Collections.Generic;
using System.Linq;
using ConditioningControlPanel.Services.LocalLlm;
using Xunit;
using static ConditioningControlPanel.Services.LocalLlm.LocalEngineKind;

namespace CCP.Core.Tests.LocalLlm;

public sealed class LocalModelPickerTests
{
    private static LocalModelBuild Build(string id, LocalEngineKind engine, int mib) =>
        new(id, engine, "r", "", [new(1000, mib, true), new(2000, mib + 100, true)], []);

    private static readonly LocalModel[] Models =
    [
        new("small", "s", 4000, [Build("small", LlamaCpp, 3000)], 40),
        new("unscored", "u", 4000, [Build("unscored", LlamaCpp, 1000)]),
        new("big", "b", 2000, [Build("big-exl3", ExLlamaV3, 9000), Build("big-basalt", Basalt, 9000)], 70),
    ];

    private static LocalModelPick Pick(int budget = 10000, int context = 1000, LocalEngineKind[]? engines = null,
        params (string Id, LocalBuildMeasurement Measured)[] measured) =>
        LocalModelPicker.Pick(Models, engines ?? [Basalt, ExLlamaV3, LlamaCpp], budget, context,
            measured.ToDictionary(m => m.Id, m => m.Measured));

    private static LocalBuildVerdict Verdict(LocalModelPick pick, string id) => pick.Options.Single(o => o.Build.Id == id).Verdict;

    [Fact]
    public void HighestScoreWinsAndThePreferredEngineSettlesTies()
    {
        Assert.Equal("big-basalt", Pick().Recommended!.Build.Id);
        Assert.Equal("big-exl3", Pick(engines: [ExLlamaV3, Basalt, LlamaCpp]).Recommended!.Build.Id);
        Assert.Equal("big-exl3", Pick(measured: [("big-exl3", new(50)), ("big-basalt", new(30))]).Recommended!.Build.Id);
    }

    [Fact]
    public void SpeedCountsOnlyWhenEveryUsableBuildOfTheModelIsMeasured()
    {
        Assert.Equal("big-basalt", Pick(measured: ("big-exl3", new(50))).Recommended!.Build.Id);
        // An engine this PC may not use needs no measurement.
        LocalModel[] models =
        [
            new("a", "a", 4000, [Build("a-llama", LlamaCpp, 1000), Build("a-exl3", ExLlamaV3, 1000), Build("a-basalt", Basalt, 1000)], 50),
        ];
        Assert.Equal("a-exl3", LocalModelPicker.Pick(models, [LlamaCpp, ExLlamaV3], 5000, 1000,
            new Dictionary<string, LocalBuildMeasurement> { ["a-llama"] = new(20), ["a-exl3"] = new(40) }).Recommended!.Build.Id);
    }

    [Fact]
    public void EveryBuildComesBackWithItsVerdict()
    {
        var pick = Pick(budget: 5000, engines: [ExLlamaV3, LlamaCpp]);
        Assert.Equal(["small", "unscored", "big-exl3", "big-basalt"], pick.Options.Select(o => o.Build.Id));
        Assert.Equal([LocalBuildVerdict.Fits, LocalBuildVerdict.Fits, LocalBuildVerdict.NotEnoughVram, LocalBuildVerdict.EngineNotAllowed],
            pick.Options.Select(o => o.Verdict));
        Assert.Equal("small", pick.Recommended!.Build.Id);
    }

    [Theory]
    [InlineData(3000, 1000, LocalBuildVerdict.Fits)] // exactly the budget
    [InlineData(2999, 1000, LocalBuildVerdict.NotEnoughVram)]
    [InlineData(3000, 2000, LocalBuildVerdict.NotEnoughVram)] // more context, more VRAM
    [InlineData(10000, 4000, LocalBuildVerdict.Fits)]
    [InlineData(10000, 4001, LocalBuildVerdict.ContextTooLong)]
    public void BudgetAndContextLimits(int budget, int context, LocalBuildVerdict expected) =>
        Assert.Equal(expected, Verdict(Pick(budget, context), "small"));

    [Theory]
    [InlineData(14.9, null, LocalBuildVerdict.TooSlow)]
    [InlineData(15.0, null, LocalBuildVerdict.Fits)]
    [InlineData(null, true, LocalBuildVerdict.DropsFrames)]
    [InlineData(null, false, LocalBuildVerdict.Fits)]
    public void MeasurementsRuleABuildOut(double? speed, bool? dropsFrames, LocalBuildVerdict expected) =>
        Assert.Equal(expected, Verdict(Pick(measured: ("small", new(speed, dropsFrames))), "small"));

    private static readonly LocalModel[] Splits =
        [new("m", "m", 4000, [Build("m", ExLlamaV3, 20000) with { Offload = [new(8, [new(1000, 7000, false, 12000, 16000), new(2000, 7100, false, 13000, 17000)]),
            new(12, [new(1000, 11000, false, 8000, 12000), new(2000, 11100, false, 9000, 13000)])] }])];

    [Theory]
    [InlineData(20000, "m", "m")]      // all of it on the card before any offload
    [InlineData(19999, "m@12", null)]  // then the least offload, but its speed here is not known
    [InlineData(10999, "m@8", null)]
    [InlineData(6999, null, null)]
    public void EveryOffloadChoiceIsItsOwnOption(int budget, string? first, string? recommended)
    {
        var pick = LocalModelPicker.Pick(Splits, [ExLlamaV3], budget, 1000);
        Assert.Equal(first, pick.Options.FirstOrDefault(o => o.Verdict == LocalBuildVerdict.Fits)?.Id);
        Assert.Equal(recommended, pick.Recommended?.Id);
        Assert.Equal(["m", "m@12", "m@8"], pick.Options.OrderByDescending(o => o.Vram.Mib).Select(o => o.Id));
        Assert.Equal(new LocalVramPoint(1000, 7000, false, 12000, 16000), pick.Options.Single(o => o.Id == "m@8").Vram);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData(14.9, null)]
    [InlineData(15.0, "m@8")]
    public void OffloadIsRecommendedOnlyAfterItWasFastEnoughHere(double? speed, string? recommended) =>
        Assert.Equal(recommended, LocalModelPicker.Pick(Splits, [ExLlamaV3], 7000, 1000,
            new Dictionary<string, LocalBuildMeasurement> { ["m@8"] = new(speed) }).Recommended?.Id);

    [Fact]
    public void ABuildThatBrokeTheStressTestStaysUsableButIsNotRecommended()
    {
        var pick = Pick(measured: ("big-basalt", new(Unsafe: true)));
        Assert.Equal("big-exl3", pick.Recommended!.Build.Id);
        Assert.Equal(LocalBuildVerdict.Fits, Verdict(pick, "big-basalt"));
    }

    [Fact]
    public void AWorseModelThatFitsOnTheCardComesBeforeAFastOffloadedOne() =>
        Assert.Equal("small", LocalModelPicker.Pick([Splits[0] with { RpScore = 90 }, Models[0]], [ExLlamaV3, LlamaCpp], 7000, 1000,
            new Dictionary<string, LocalBuildMeasurement> { ["m@8"] = new(50) }).Recommended!.Id);

    [Theory]
    [InlineData(16000L, true, LocalBuildVerdict.Fits)]   // exactly enough
    [InlineData(15999L, true, LocalBuildVerdict.NotEnoughRam)]
    [InlineData(null, true, LocalBuildVerdict.Fits)]     // unknown rules nothing out
    [InlineData(64000L, false, LocalBuildVerdict.EngineNotAllowed)]
    public void OffloadNeedsRamAndTheRightCpu(long? freeRam, bool canOffload, LocalBuildVerdict expected)
    {
        var pick = LocalModelPicker.Pick(Splits, [ExLlamaV3], 20000, 1000, null, freeRam, canOffload);
        Assert.Equal(expected, pick.Options.Single(o => o.Id == "m@8").Verdict);
        Assert.Equal(LocalBuildVerdict.Fits, pick.Options.Single(o => o.Id == "m").Verdict);
    }

    [Theory]
    [InlineData(5120, 6)]   // 1 GB stays free
    [InlineData(5121, 8)]
    [InlineData(15360, 16)]
    [InlineData(23553, 32)]
    [InlineData(40000, 41)]
    public void TheCardSizeIsTheSmallestThatHoldsTheModel(int mib, int gb) =>
        Assert.Equal(gb, new LocalBuildOption(Models[0], Build("x", LlamaCpp, mib) with { Vram = [new(16384, mib, true), new(65536, mib + 9000, true)] },
            LocalBuildVerdict.Fits, new(65536, mib + 9000, true)).CardGb);

    [Fact]
    public void NothingIsRecommendedWhenNothingFits() => Assert.Null(Pick(budget: 0).Recommended);

    [Fact]
    public void ShippedCatalogOnAnEightGigabyteCardPicksCastor() => // 8151 MiB minus a 1000 MiB reserve
        Assert.Equal("castor-e4b-gguf", LocalModelPicker.Pick(LocalModelCatalog.Models,
            [Basalt, ExLlamaV3, LlamaCpp], 7151, 16384).Recommended!.Build.Id);
}
