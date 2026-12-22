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

    [Fact]
    public void NothingIsRecommendedWhenNothingFits() => Assert.Null(Pick(budget: 0).Recommended);

    [Fact]
    public void ShippedCatalogOnAnEightGigabyteCardPicksCastor() => // 8151 MiB minus a 1000 MiB reserve
        Assert.Equal("castor-e4b-gguf", LocalModelPicker.Pick(LocalModelCatalog.Models,
            [Basalt, ExLlamaV3, LlamaCpp], 7151, 16384).Recommended!.Build.Id);
}
