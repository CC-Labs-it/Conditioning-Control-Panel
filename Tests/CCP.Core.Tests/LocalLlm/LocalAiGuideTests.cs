using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ConditioningControlPanel.Services.LocalLlm;
using ConditioningControlPanel.Tests;
using Xunit;

namespace CCP.Core.Tests.LocalLlm;

/// <summary>The model tables in LOCAL-AI.md follow the shipped catalog. After a catalog change, paste what this test prints.</summary>
public sealed class LocalAiGuideTests
{
    private const string Start = "<!-- models: from the catalog, checked by LocalAiGuideTests -->\n", End = "\n<!-- /models -->";

    [Fact]
    public void TheGuideShowsTheShippedCatalog()
    {
        var guide = File.ReadAllText(Path.Combine(SourceRoots.RepoRoot, "LOCAL-AI.md")).ReplaceLineEndings("\n");
        var expected = Tables();
        Assert.True(guide.Contains(Start + expected + End),
            $"LOCAL-AI.md differs from local-ai-models.json. Put this between its two \"models\" comments:\n\n{expected}\n");
    }

    private static string Tables()
    {
        // The page's own rows and order.
        var rows = LocalModelPicker.Pick(LocalModelCatalog.Models, [], int.MaxValue, LocalAiManager.MinContext).Options
            .OrderBy(o => o.CardGb).ToList();

        List<string> lines = ["| Model | Roleplay score | Engine | Licence |", "|---|---|---|---|"];
        lines.AddRange(rows.DistinctBy(o => o.Build.Id).OrderByDescending(o => o.Model.RpScore).Select(o =>
            FormattableString.Invariant($"| [{o.Model.Name}](https://huggingface.co/{o.Build.Repo}) | {(o.Model.RpScoreEstimated ? "≈ " : "")}{o.Model.RpScore:0.0} | {EngineLabel(o.Build.Engine)} | {o.Model.Licence ?? "none listed"} |")));
        lines.AddRange(["", "| Card size | Model | On the graphics card, 16k | On the graphics card, 64k | In RAM | Free RAM needed | Size on disk |",
            "|---|---|---|---|---|---|---|"]);
        lines.AddRange(rows.Select(o =>
        {
            var (low, high) = (o.Vram, o.VramAt(LocalAiManager.MaxContext));
            string Ram(int mib) => mib > 0 ? Gb(mib, false) : "-";   // "measured" in the catalog is about graphics memory
            return $"| {o.CardGb} GB | {NameOf(o)} | {Gb(low.Mib, low.Measured)} | {Gb(high.Mib, high.Measured)} | {Ram(low.RamMib)} | {Ram(low.FreeRamMib)} | {Gb(o.Build.DownloadBytes / 1048576.0, true)} |";
        }));
        return string.Join("\n", lines);
    }

    private static string EngineLabel(LocalEngineKind engine) => engine == LocalEngineKind.LlamaCpp ? "llama.cpp" : engine.ToString();
    private static string NameOf(LocalBuildOption o) => o.Model.Builds.Count > 1 ? $"{o.Model.Name} ({EngineLabel(o.Build.Engine)})" : o.Model.Name;
    private static string Gb(double mib, bool measured) => FormattableString.Invariant($"{(measured ? "" : "≈ ")}{mib / 1024:0.0} GB");
}
