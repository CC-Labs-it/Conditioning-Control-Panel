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

    private static string Explained(LocalModelPick pick, string? selected = null, string[]? tested = null, Dictionary<string, LocalBuildMeasurement>? measured = null) =>
        string.Join("; ", LocalModelPicker.Explain(pick.Options, selected, (tested ?? []).ToHashSet(), measured)
            .Select(a => $"{a.Option.Id}: {(a.Better == null ? a.Reasons : "less than " + a.Better.Id)}"));

    // "good" is the best and offloads, "card" the best without, "light" the smallest, "poor" worse and larger than "light".
    private static readonly LocalModel[] Mixed =
    [
        new("good", "g", 4000, [Build("good", ExLlamaV3, 20000) with { Offload = [new(8, [new(1000, 7000, true, 12000, 16000), new(2000, 7000, true, 12000, 16000)]),
            new(12, [new(1000, 9500, true, 8000, 12000), new(2000, 9500, true, 8000, 12000)])] }], 70, true),
        new("card", "c", 4000, [Build("card", LlamaCpp, 9000)], 60),
        new("mid", "m", 4000, [Build("mid", LlamaCpp, 6000)], 50),
        new("poor", "p", 4000, [Build("poor", LlamaCpp, 5000)], 30),
        new("light", "l", 4000, [Build("light", LlamaCpp, 3000)], 40),
        new("new", "n", 4000, [Build("new", LlamaCpp, 4000)]),
    ];

    private static LocalModelPick PickMixed(int budget, Dictionary<string, LocalBuildMeasurement>? measured = null) =>
        LocalModelPicker.Pick(Mixed, [ExLlamaV3, LlamaCpp], budget, 1000, measured);

    [Fact]
    public void EveryModelThatRunsSaysWhenToPickIt()
    {
        Assert.Equal("card: BestOnCard; mid: Between; light: MostRoom; poor: less than light; new: None; good@12: BestRoleplay", Explained(PickMixed(10000)));
        // Without offload the best on the card is simply the best, and the reasons add up.
        Assert.Equal("light: BestRoleplay, MostRoom; new: None", Explained(PickMixed(4500)));
        Assert.Equal("light: None", Explained(PickMixed(3500)));   // nothing to compare with
        // The selected and the tested choice show too, also one that does not fit now.
        Assert.Equal("light: BestRoleplay, MostRoom; new: None; good@8: None", Explained(PickMixed(4500), tested: ["good@8"]));
        Assert.Contains("good@12: BestRoleplay; good@8: BestRoleplay", Explained(PickMixed(10000), selected: "good@8"));
    }

    [Theory, InlineData("slow"), InlineData("stutters"), InlineData("crashed")]
    public void AChoiceThatDidBadlyInATestStaysButIsNotAdvised(string how)
    {
        Dictionary<string, LocalBuildMeasurement> measured = new() { ["good@8"] = how switch { "slow" => new(9, false), "stutters" => new(30, true), _ => new(Unsafe: true) } };
        var text = Explained(PickMixed(9200, measured), tested: ["good@8"], measured: measured);
        Assert.Contains("good@8: None", text);
        Assert.Contains("card: BestOnCard", text);
        Assert.DoesNotContain("BestRoleplay", text);
        Assert.True(PickMixed(9200, measured).Options.Single(o => o.Id == "good@8").Runs);
    }

    [Fact]
    public void EveryShippedModelGetsAReasonOnEveryCard()
    {
        foreach (var budget in new[] { 5000, 7000, 11000, 15000, 23000, 31000 })
            Assert.All(LocalModelPicker.Explain(LocalModelPicker.Pick(LocalModelCatalog.Models, [Basalt, ExLlamaV3, LlamaCpp], budget, 16384).Options, null, new HashSet<string>(), null),
                a => Assert.True(budget == 5000 || a.Reasons != LocalPickReason.None || a.Better != null, $"{budget}: {a.Option.Id}"));
    }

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

    [Theory]
    [InlineData(6683, "castor-e4b-gguf")]             // 8 GB llama.cpp-only
    [InlineData(9736, "starry-ocean-12b-gguf")]       // 12 GB llama.cpp-only
    [InlineData(13824, "meromero-26b-gguf")]          // 16 GB llama.cpp-only
    [InlineData(22024, "dark-thoughts-v2-31b-gguf")]  // 24 GB llama.cpp-only
    public void ShippedGgufTiersScaleAcrossTwelveSixteenAndTwentyFourGigabyteCards(int budget, string expected) =>
        Assert.Equal(expected, LocalModelPicker.Pick(LocalModelCatalog.Models, [LlamaCpp], budget, 16384).Recommended!.Build.Id);

    [Fact]
    public void ModernTwentyFourGigabyteNvidiaStillPrefersExLlamaV3OverGgufOnTie() =>
        Assert.Equal("dark-thoughts-v2-31b-exl3", LocalModelPicker.Pick(LocalModelCatalog.Models,
            [ExLlamaV3, LlamaCpp], 22024, 16384).Recommended!.Build.Id);
}
