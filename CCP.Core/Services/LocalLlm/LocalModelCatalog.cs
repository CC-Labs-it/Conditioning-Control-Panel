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

/// <summary>Peak VRAM at one context size. Not measured means estimated.</summary>
public sealed record LocalVramPoint(int Context, int Mib, bool Measured);

/// <summary>One file of a build, relative to its repo. <see cref="Sha256"/> is null when unknown.</summary>
public sealed record LocalModelFile(string Path, long Bytes, string? Sha256 = null);

/// <summary>One downloadable version of a model, made for one engine and pinned to a Hugging Face commit.</summary>
public sealed record LocalModelBuild(string Id, LocalEngineKind Engine, string Repo, string Revision,
    IReadOnlyList<LocalVramPoint> Vram, IReadOnlyList<LocalModelFile> Files)
{
    [JsonIgnore] public long DownloadBytes => Files.Sum(f => f.Bytes);

    /// <summary>VRAM needed at a context size. Only an exact hit on a measured point counts as measured.</summary>
    public LocalVramPoint VramAt(int context)
    {
        // Below the first point its own figure is used: too high is safe, too low crashes.
        if (context <= Vram[0].Context)
            return new(context, Vram[0].Mib, Vram[0].Measured && context == Vram[0].Context);

        // Past the last point the last segment's slope carries on.
        var i = 1;
        while (i < Vram.Count - 1 && context > Vram[i].Context) i++;
        var (from, to) = (Vram[i - 1], Vram[i]);
        if (context == to.Context) return to;
        var perToken = (double)(to.Mib - from.Mib) / (to.Context - from.Context);
        return new(context, Math.Max(context > to.Context ? to.Mib : int.MinValue, (int)Math.Ceiling(from.Mib + perToken * (context - from.Context))), false);
    }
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
    // Basalt, both points, from its Qwen4 guide: 17280 MiB of experts + 4608 fixed + 13 KiB per token (11.8 model, 1.2 drafter).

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
        if (!IsHex(b.Revision, 40)) return "revision is not a full commit hash";
        if (b.Files.Count == 0 || b.Files.Any(f => f is null || string.IsNullOrWhiteSpace(f.Path) || f.Bytes <= 0
            || (f.Sha256 != null && !IsHex(f.Sha256, 64)))) return "a file is missing or malformed";
        // Two rising points are the least that says what more context costs.
        if (b.Vram.Count < 2 || b.Vram.Any(p => p is null || p.Context <= 0 || p.Mib <= 0)
            || b.Vram.Zip(b.Vram.Skip(1)).Any(p => p.Second.Context <= p.First.Context || p.Second.Mib < p.First.Mib))
            return "vram needs two or more points, in rising order";
        return null;
    }

    private static bool IsHex(string s, int length) => s.Length == length && s.All(char.IsAsciiHexDigit);
}
