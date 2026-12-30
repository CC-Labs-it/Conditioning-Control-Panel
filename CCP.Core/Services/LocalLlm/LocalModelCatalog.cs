using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Serilog;

namespace ConditioningControlPanel.Services.LocalLlm;

/// <summary>The engines a build can run on. The catalog names them in lower case.</summary>
public enum LocalEngineKind { LlamaCpp, ExLlamaV3, Basalt }

/// <summary>Peak VRAM at one context size. Not measured means estimated, and counts for every figure here.</summary>
/// <param name="RamMib">What offload keeps in RAM. 0: no offload.</param>
/// <param name="FreeRamMib">RAM that must be free before the start: <paramref name="RamMib"/>, what the engine itself takes, and room for the rest of the PC.</param>
/// <param name="CpuExperts">Experts per layer that run from RAM. More experts, less VRAM.</param>
public sealed record LocalVramPoint(int Context, int Mib, bool Measured, int RamMib = 0, int FreeRamMib = 0, int CpuExperts = 0)
{
    /// <summary>The figures at a context size. Only an exact hit on a measured point counts as measured.</summary>
    public static LocalVramPoint At(IReadOnlyList<LocalVramPoint> points, int context)
    {
        // Below the first point its own figures are used: too high is safe, too low crashes.
        if (context <= points[0].Context)
            return points[0] with { Context = context, Measured = points[0].Measured && context == points[0].Context };

        // Past the last point the last segment's slope carries on.
        var i = 1;
        while (i < points.Count - 1 && context > points[i].Context) i++;
        var (from, to) = (points[i - 1], points[i]);
        if (context == to.Context) return to;
        int Between(int low, int high) => Math.Max(context > to.Context ? high : int.MinValue,
            (int)Math.Ceiling(low + (double)(high - low) / (to.Context - from.Context) * (context - from.Context)));
        return new(context, Between(from.Mib, to.Mib), false, Between(from.RamMib, to.RamMib), Between(from.FreeRamMib, to.FreeRamMib),
            Between(from.CpuExperts, to.CpuExperts));   // rounded up: that is the side that saves VRAM
    }
}

/// <summary>A way to run a build on a smaller card, with part of it in RAM.</summary>
public sealed record LocalOffload(int CardGb, IReadOnlyList<LocalVramPoint> Vram);

/// <summary>One file of a build, relative to its repo. <see cref="Sha256"/> is null when unknown.</summary>
public sealed record LocalModelFile(string Path, long Bytes, string? Sha256 = null);

/// <summary>One downloadable version of a model, made for one engine and pinned to a Hugging Face commit.</summary>
/// <param name="Offload">One choice per card size. Null: this build always stays on the card.</param>
public sealed record LocalModelBuild(string Id, LocalEngineKind Engine, string Repo, string Revision,
    IReadOnlyList<LocalVramPoint> Vram, IReadOnlyList<LocalModelFile> Files, IReadOnlyList<LocalOffload>? Offload = null)
{
    [JsonIgnore] public long DownloadBytes => Files.Sum(f => f.Bytes);

    /// <summary>What it needs with all of it on the card.</summary>
    public LocalVramPoint VramAt(int context) => LocalVramPoint.At(Vram, context);
}

/// <summary>A model with its roleplay score (0 to 100). A null licence means none is listed.</summary>
public sealed record LocalModel(string Id, string Name, int MaxContext, IReadOnlyList<LocalModelBuild> Builds,
    double? RpScore = null, bool RpScoreEstimated = false, string? Licence = null);

/// <summary>The models CCP offers. To add or replace one, edit <c>local-ai-models.json</c> next to this file.</summary>
public static class LocalModelCatalog
{
    private sealed record CatalogFile(List<JsonElement> Models);
    private sealed record ModelEntry(string Id, string Name, int MaxContext, List<JsonElement> Builds,
        double? RpScore = null, bool RpScoreEstimated = false, string? Licence = null);

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) },
    };

    private static readonly Lazy<IReadOnlyList<LocalModel>> Shipped = new(() =>
    {
        using var stream = typeof(LocalModelCatalog).Assembly.GetManifestResourceStream("local-ai-models.json")!;
        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd());
    });

    public static IReadOnlyList<LocalModel> Models => Shipped.Value;

    // How the estimated 64k points are worked out. They assume an 8-bit cache: cache mode 8,8 on exllamav3, --kv int8 on Basalt.
    // exllamav3: 16k point + 49152 tokens x full-attention layers x KV heads x head size x 2.125 bytes x 1.23, rounded.
    //   2.125 is one byte each for K and V plus their scales. Sliding-window and linear layers do not grow.
    //   1.23 is measured: Qwen3.5-9B at 8,8 peaked 1004 MiB higher at 64k than at 16k, its cache alone is 816.
    //   Gemma 12B: 49152 x 8 x 1 x 512 x 2.125 x 1.23 = 502 MiB, listed as 500.
    //   Qwen4 also keeps 320 bytes per layer and token for its indexer: 660 x 1.23 = 812 MiB.
    // Offload: each choice leaves 1024 MiB free beside a desktop that takes 650 MiB on an 8 GB card and 1528 on 12 and 16 GB (both seen).
    //   One expert per layer is 53.09 MiB for Qwen4 and 116.63 for MeroMero.
    //   Qwen4 VRAM: measured on one 8 GB laptop, peak minus the 444 in use before. 6298 with 212 experts at 16k (7k prompt), 6318
    //   with 225 at 64k (57k prompt). 12 and 16 GB: the figure of the same context + 53 for each expert fewer.
    //   MeroMero VRAM: nothing measured, so the full build's figure minus 116 per expert, with 500 overhead.
    //   Free RAM: experts + 3262 for the engine's two processes (measured with Qwen4) + 512 checkpoints + 2048 for CCP, video and
    //   the system, which the engine itself also refuses to touch.
    // Basalt, both points, from its Qwen4 guide: 17280 MiB of experts + 4608 fixed + 13 KiB per token (11.8 model, 1.2 drafter).
    // Basalt offload (--expert-cache auto fills free - reserve; 64k KV +567 MiB displaces ~336 experts into RAM, so VRAM stays flat):
    //   Fixed VRAM ~3973 MiB (3373 Basalt + 400 CUDA ctx + 200 WDDM margin); 10240 experts at 1.6877 MiB VRAM / 1.6914 MiB pinned RAM.
    //   Free RAM: ramMib + 1206 pinned + 650 spares + 512 host/PLE + pin tracking + 2048 post-plan + 2048 reserve (~6730 to 6950 MiB).
    //   Windows WDDM caps page-locked expert RAM at 45% of total RAM (14.4 GiB on 32 GB), so coldest experts on 8 GB cards fall back to mmap.
    // llama.cpp (FP16 KV, -fa on, SWA size 1536): calibrated from Castor E4B (3599 / 4413) and Nyx-RP-9B (5703 / 7287).
    //   Unmeasured Gemma 4 GGUFs (tied embeddings put weights on GPU): weights + FP16 KV (4 B/elem, SWA + full) + compute/Vulkan overhead.
    //   Starry Ocean 12B Q4_K_M: 7039 + 736 + 825 = 8600 MiB at 16k, +900 -> 9500 at 64k.
    //   MeroMero 26B-A4B IQ3_M: 11818 + 620 + 912 = 13350 MiB at 16k, +1100 -> 14450 at 64k.
    //   Dark Thoughts V2 31B IQ4_XS: 15960 + 2480 + 1010 = 19450 MiB at 16k, +4100 -> 23550 at 64k.

    /// <summary>Reads a catalog. A bad build or model is logged and left out, the rest stays.</summary>
    internal static IReadOnlyList<LocalModel> Parse(string json)
    {
        var models = new List<LocalModel>();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var modelJson in Read<CatalogFile>(json, "catalog", _ => null)?.Models ?? [])
        {
            var entry = Read<ModelEntry>(modelJson.GetRawText(), "model", m =>
                string.IsNullOrWhiteSpace(m.Id) || string.IsNullOrWhiteSpace(m.Name) ? "id or name is empty"
                : m.MaxContext <= 0 ? "maxContext is not positive"
                : !ids.Add(m.Id) ? "id is already used" : null);
            if (entry == null) continue;

            var builds = entry.Builds
                .Select(b => Read<LocalModelBuild>(b.GetRawText(), "build", x => Problem(x) ?? (ids.Add(x.Id) ? null : "id is already used")))
                .OfType<LocalModelBuild>().ToList();
            if (builds.Count == 0)
            {
                Log.Warning("Local AI catalog: dropped model {Id:l}: no usable build", entry.Id);
                continue;
            }
            models.Add(new(entry.Id, entry.Name, entry.MaxContext, builds, entry.RpScore, entry.RpScoreEstimated, entry.Licence));
        }
        return models;
    }

    private static T? Read<T>(string json, string what, Func<T, string?> problem) where T : class
    {
        string? reason;
        try
        {
            var value = JsonSerializer.Deserialize<T>(json, Json);
            reason = value == null ? "it is null" : problem(value);
            if (reason == null) return value;
        }
        catch (JsonException ex) { reason = ex.Message; }
        Log.Warning("Local AI catalog: dropped {What:l} {Json:l}: {Reason}", what, json.Length > 120 ? json[..120] : json, reason);
        return null;
    }

    private static string? Problem(LocalModelBuild b)
    {
        if (string.IsNullOrWhiteSpace(b.Id) || string.IsNullOrWhiteSpace(b.Repo)) return "id or repo is empty";
        if (b.Id.Contains('@')) return "id contains @, which marks an offload choice";
        if (!IsHex(b.Revision, 40)) return "revision is not a full commit hash";
        if (b.Files.Count == 0 || b.Files.Any(f => f is null || string.IsNullOrWhiteSpace(f.Path) || f.Bytes <= 0
            || (f.Sha256 != null && !IsHex(f.Sha256, 64)))) return "a file is missing or malformed";
        if (!Rising(b.Vram) || b.Vram.Any(p => p.RamMib != 0 || p.FreeRamMib != 0 || p.CpuExperts != 0)) return "vram needs two or more points, in rising order and without RAM";
        if (b.Offload != null && b.Engine is not (LocalEngineKind.ExLlamaV3 or LocalEngineKind.Basalt)) return "only exllamav3 and basalt can offload";
        if (b.Offload is { } offload && (offload.Any(o => o is null || o.CardGb <= 0 || !Rising(o.Vram)
                || o.Vram.Any(p => p.RamMib <= 0 || p.FreeRamMib < p.RamMib
                    || (b.Engine == LocalEngineKind.ExLlamaV3 ? p.CpuExperts <= 0 : p.CpuExperts != 0)))
            || offload.DistinctBy(o => o.CardGb).Count() != offload.Count)) return "an offload choice is malformed or its card size is used twice";
        return null;
    }

    // Two rising points are the least that says what more context costs.
    private static bool Rising(IReadOnlyList<LocalVramPoint> points) => points.Count >= 2 && points.All(p => p is { Context: > 0, Mib: > 0 })
        && points.Zip(points.Skip(1)).All(p => p.Second.Context > p.First.Context
            && (p.Second.Mib >= p.First.Mib || p.Second.CpuExperts > p.First.CpuExperts)   // more in RAM can outweigh the longer context
            && p.Second.RamMib >= p.First.RamMib && p.Second.FreeRamMib >= p.First.FreeRamMib
            && p.Second.CpuExperts >= p.First.CpuExperts);

    private static bool IsHex(string s, int length) => s.Length == length && s.All(char.IsAsciiHexDigit);
}
