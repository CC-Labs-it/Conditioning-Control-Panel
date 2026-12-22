using System;
using System.Collections.Generic;
using System.Linq;
using ConditioningControlPanel.Services.LocalLlm;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Xunit;

namespace CCP.Core.Tests.LocalLlm;

public sealed class LocalModelCatalogTests : IDisposable
{
    private sealed class Sink : ILogEventSink
    {
        public readonly List<string> Lines = [];
        public void Emit(LogEvent e) => Lines.Add(e.RenderMessage());
    }

    private readonly ILogger _oldLogger = Log.Logger;
    private readonly Sink _log = new();

    public LocalModelCatalogTests() => Log.Logger = new LoggerConfiguration().WriteTo.Sink(_log).CreateLogger();
    public void Dispose() => Log.Logger = _oldLogger;

    private static LocalModelBuild Shipped(string buildId) =>
        LocalModelCatalog.Models.SelectMany(m => m.Builds).Single(b => b.Id == buildId);

    [Fact]
    public void ShippedCatalogIsCompleteUniqueAndPinned()
    {
        var models = LocalModelCatalog.Models;
        var builds = models.SelectMany(m => m.Builds).ToList();

        // Counts catch an entry the loader dropped.
        Assert.Equal(7, models.Count);
        Assert.Equal(10, builds.Count);
        var ids = models.Select(m => m.Id).Concat(builds.Select(b => b.Id)).ToList();
        Assert.Equal(ids.Count, ids.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(builds, b => Assert.Matches("^[0-9a-f]{40}$", b.Revision));
        Assert.All(builds.SelectMany(b => b.Files), f => Assert.NotNull(f.Sha256));
        Assert.Equal(5390342176, Shipped("castor-e4b-gguf").DownloadBytes);
        Assert.Equal(["meromero-26b-exl3", "qwen4-35b-unbound-exl3", "qwen4-35b-unbound-basalt"], builds.Where(b => b.Offload != null).Select(b => b.Id));
    }

    // Free on a real desktop: 7707 on this 8 GB laptop, 14848 on a 16 GB card. The 12 GB one takes as much as the 16 GB one.
    [Theory, InlineData(8, 7707), InlineData(12, 10760), InlineData(16, 14848)]
    public void EveryShippedOffloadChoiceFitsItsCardBesideADesktopAndTheReserve(int cardGb, int freeMib)
    {
        foreach (var build in LocalModelCatalog.Models.SelectMany(m => m.Builds).Where(b => b.Offload != null))
        {
            var offload = build.Offload!.Single(o => o.CardGb == cardGb);
            foreach (var context in new[] { 16384, 32768, 65536 })
            {
                var need = LocalVramPoint.At(offload.Vram, context);
                Assert.InRange(need.Mib, 1, freeMib - 1024);
                Assert.True(need.FreeRamMib >= need.RamMib + 3262 + 512 + 2048, $"{build.Id}@{cardGb}");
                Assert.Equal((build.Id, cardGb) == ("qwen4-35b-unbound-exl3", 8) && context != 32768, need.Measured);
            }
        }
    }

    [Fact]
    public void Qwen4OffloadFiguresFollowTheTwoMeasuredRuns()
    {
        var offload = Shipped("qwen4-35b-unbound-exl3").Offload!;
        var measured = offload.Single(o => o.CardGb == 8).Vram;
        // Peak minus the 444 MiB in use before.
        Assert.Equal([new(16384, 6742 - 444, true, 11255, 17077, 212), new(65536, 6762 - 444, true, 11945, 17767, 225)], measured);
        foreach (var points in offload.Select(o => o.Vram))
            for (var i = 0; i < points.Count; i++)
            {
                Assert.Equal(measured[i].Mib + 53 * (measured[i].CpuExperts - points[i].CpuExperts), points[i].Mib);
                Assert.Equal((int)Math.Ceiling(points[i].CpuExperts * 13590 / 256.0), points[i].RamMib);
            }
    }

    [Theory]
    [InlineData("castor-e4b-gguf", 16384, 3599, true)]
    [InlineData("castor-e4b-gguf", 65536, 4413, true)]
    [InlineData("nyx-rp-9b-gguf", 16384, 5703, true)]
    [InlineData("nyx-rp-9b-gguf", 65536, 7287, true)]
    [InlineData("starry-ocean-12b-gguf", 16384, 8600, false)]
    [InlineData("starry-ocean-12b-gguf", 65536, 9500, false)]
    [InlineData("meromero-26b-gguf", 16384, 13350, false)]
    [InlineData("meromero-26b-gguf", 65536, 14450, false)]
    [InlineData("dark-thoughts-v2-31b-gguf", 16384, 19450, false)]
    [InlineData("dark-thoughts-v2-31b-gguf", 65536, 23550, false)]
    [InlineData("qwen4-35b-unbound-exl3", 16384, 18652, false)] // 16.75 GiB + 1500, without the n-gram file
    public void ShippedVramFigures(string buildId, int context, int mib, bool measured) =>
        Assert.Equal(new LocalVramPoint(context, mib, measured), Shipped(buildId).VramAt(context));

    [Fact]
    public void ShippedScoresAndLicencesAreHonest()
    {
        var estimated = Assert.Single(LocalModelCatalog.Models, m => m.RpScoreEstimated);
        Assert.Equal(("qwen4-35b-unbound", 66.9), (estimated.Id, estimated.RpScore!.Value));
        Assert.Equal(["gemma4-12b-styletune", "castor-e4b"],
            LocalModelCatalog.Models.Where(m => m.Licence == null).Select(m => m.Id));
    }

    [Theory]
    [InlineData(8000, 1000)]    // below the first point: never less than it
    [InlineData(10000, 1000)]
    [InlineData(15000, 1500)]
    [InlineData(20000, 2000)]
    [InlineData(25000, 2050)]   // second segment has its own slope
    [InlineData(40000, 2200)]   // past the end: the last slope carries on
    [InlineData(40001, 2201)]   // rounded up
    public void VramFollowsThePoints(int context, int mib)
    {
        var build = new LocalModelBuild("b", LocalEngineKind.LlamaCpp, "r", "", [new(10000, 1000, true), new(20000, 2000, true), new(30000, 2100, true)], []);
        var need = build.VramAt(context);
        Assert.Equal(mib, need.Mib);
        Assert.Equal(context is 10000 or 20000, need.Measured);
    }

    [Fact]
    public void VramNeverExtrapolatesDownwardPastLastPoint()
    {
        var build = new LocalModelBuild("b", LocalEngineKind.ExLlamaV3, "r", "", [new(16384, 7000, true), new(65536, 6500, true)], []);
        Assert.Equal(6500, build.VramAt(131072).Mib);
    }

    private const string Points = """[{"context":1,"mib":1,"measured":true},{"context":2,"mib":2,"measured":true}]""";
    private static readonly string Revision = new('a', 40);

    private static string Build(string id = "b", string engine = "\"llamacpp\"", string? revision = null, string vram = Points,
        string files = """[{"path":"f","bytes":1}]""", string? offload = null) =>
        $$"""{"id":"{{id}}","engine":{{engine}},"repo":"r","revision":"{{revision ?? Revision}}","vram":{{vram}},"files":{{files}}{{(offload == null ? "" : $",\"offload\":{offload}")}}}""";

    private static string Model(string id, params string[] builds) =>
        $$"""{"id":"{{id}}","name":"n","maxContext":9,"builds":[{{string.Join(",", builds)}}]}""";

    private static string Catalog(params string[] models) => $$"""{"models":[{{string.Join(",", models)}}]}""";

    private static string Split(int gb = 8, string first = "\"ramMib\":10,\"freeRamMib\":20,\"cpuExperts\":5", string second = "\"ramMib\":30,\"freeRamMib\":40,\"cpuExperts\":8") =>
        $$"""{"cardGb":{{gb}},"vram":[{"context":100,"mib":1,"measured":false,{{first}}},{"context":200,"mib":1,"measured":true,{{second}}}]}""";

    private static string Exl3(string offload) => Build(engine: "\"exllamav3\"", offload: offload);
    private static string Basalt(string offload) => Build(engine: "\"basalt\"", offload: offload);

    [Fact]
    public void BasaltOffloadRequiresZeroCpuExpertsWhileExLlamaV3RequiresPositive()
    {
        var basaltSplit = Split(first: "\"ramMib\":10,\"freeRamMib\":20", second: "\"ramMib\":30,\"freeRamMib\":40");
        var parsed = Assert.Single(LocalModelCatalog.Parse(Catalog(Model("m", Basalt($"[{basaltSplit}]")))));
        Assert.Equal(0, parsed.Builds[0].Offload![0].Vram[0].CpuExperts);
        Assert.Empty(LocalModelCatalog.Parse(Catalog(Model("m", Basalt($"[{Split()}]")))));
        Assert.Empty(LocalModelCatalog.Parse(Catalog(Model("m", Exl3($"[{basaltSplit}]")))));
    }

    [Fact]
    public void AnOffloadChoiceHasItsOwnFiguresAtEveryContext()
    {
        var offload = LocalModelCatalog.Parse(Catalog(Model("m", Exl3($"[{Split(8)},{Split(12)}]"))))[0].Builds[0].Offload!;
        Assert.Equal([8, 12], offload.Select(o => o.CardGb));
        Assert.Equal(new LocalVramPoint(150, 1, false, 20, 30, 7), LocalVramPoint.At(offload[0].Vram, 150));
        Assert.Equal(new LocalVramPoint(200, 1, true, 30, 40, 8), LocalVramPoint.At(offload[0].Vram, 200));
        Assert.Equal(new LocalVramPoint(50, 1, false, 10, 20, 5), LocalVramPoint.At(offload[0].Vram, 50));
    }

    [Fact]
    public void MoreContextMayTakeLessVramOnlyWhenMoreExpertsLeaveTheCard()
    {
        var falling = Split().Replace("\"context\":100,\"mib\":1", "\"context\":100,\"mib\":9");
        var build = LocalModelCatalog.Parse(Catalog(Model("m", Exl3($"[{falling}]"))))[0].Builds[0];
        Assert.Equal(new LocalVramPoint(150, 5, false, 20, 30, 7), LocalVramPoint.At(build.Offload![0].Vram, 150));
        Assert.Empty(LocalModelCatalog.Parse(Catalog(Model("m", Exl3($"[{falling.Replace("\"cpuExperts\":8", "\"cpuExperts\":5")}]")))));
    }

    public static TheoryData<string> BadBuilds() =>
    [
        "null", "7", "{}",
        Build(engine: "\"warp\""), Build(engine: "0"), Build().Replace("\"engine\":\"llamacpp\",", ""),
        Build(revision: "main"), Build(id: ""), Build(id: "good"),
        Build(files: "[]"), Build(files: "[null]"), Build(files: """[{"path":"f","bytes":0}]"""), Build(files: """[{"path":"f","bytes":1,"sha256":"x"}]"""),
        Build(vram: "[]"), Build(vram: "[null,null]"), Build(vram: """[{"context":1,"mib":1,"measured":true}]"""),
        Build(vram: """[{"context":1,"mib":2,"measured":true},{"context":2,"mib":1,"measured":true}]"""),
        Build(id: "a@8"), Build(vram: Points.Replace("\"mib\":2", "\"mib\":2,\"ramMib\":5")),   // RAM belongs to an offload choice
        Exl3("[null]"), Exl3(Split()), Exl3($"[{Split(0)}]"), Exl3($"[{Split()},{Split()}]"),
        Build(offload: $"[{Split()}]"),   // llama.cpp gets no offload options
        Exl3($"[{Split(first: "\"ramMib\":0,\"cpuExperts\":5")}]"), Exl3($"[{Split(second: "\"ramMib\":9,\"freeRamMib\":40,\"cpuExperts\":8")}]"),
        Exl3($"[{Split(first: "\"ramMib\":10,\"freeRamMib\":20")}]"), Exl3($"[{Split(second: "\"ramMib\":30,\"freeRamMib\":40,\"cpuExperts\":4")}]"),
        Exl3($"[{Split(second: "\"ramMib\":30,\"freeRamMib\":29,\"cpuExperts\":8")}]"), Exl3("""[{"cardGb":8,"vram":[]}]"""),
    ];

    [Theory, MemberData(nameof(BadBuilds))]
    public void BadBuildIsDroppedAndLoggedAndTheRestStays(string bad)
    {
        var model = Assert.Single(LocalModelCatalog.Parse(Catalog(Model("m", Build("good"), bad, Build("last")))));
        Assert.Equal(["good", "last"], model.Builds.Select(b => b.Id));
        Assert.Contains("dropped build", Assert.Single(_log.Lines));
    }

    [Fact]
    public void BadModelIsDroppedAndLoggedAndTheRestStays()
    {
        var models = LocalModelCatalog.Parse(Catalog(
            Model("one", Build("a")), "null", """{"id":"x"}""", Model("one", Build("c")), Model("empty"), Model("two", Build("d"))));
        Assert.Equal(["one", "two"], models.Select(m => m.Id));
        Assert.Null(models[0].Licence);
        Assert.Equal(4, _log.Lines.Count);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    public void UnreadableCatalogIsEmptyAndLogged(string json)
    {
        Assert.Empty(LocalModelCatalog.Parse(json));
        Assert.Single(_log.Lines);
    }
}
