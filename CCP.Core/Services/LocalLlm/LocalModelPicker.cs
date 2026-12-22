using System.Collections.Generic;
using System.Linq;

namespace ConditioningControlPanel.Services.LocalLlm;

/// <summary>Whether a build can be used, and if not, why. The page turns this into text.</summary>
public enum LocalBuildVerdict { Fits, EngineNotAllowed, ContextTooLong, NotEnoughVram, TooSlow, DropsFrames, NotEnoughRam }

/// <summary>What was measured on this PC. Null means not measured.</summary>
/// <param name="Unsafe">A stress test with it took the PC down, ran out of RAM or broke the engine. It can be used, but is not recommended.</param>
public sealed record LocalBuildMeasurement(double? TokensPerSecond = null, bool? DropsFrames = null, bool Unsafe = false);

/// <param name="Vram">What it needs at the chosen context.</param>
/// <param name="Offload">Null: all of it on the card.</param>
public sealed record LocalBuildOption(LocalModel Model, LocalModelBuild Build, LocalBuildVerdict Verdict, LocalVramPoint Vram, LocalOffload? Offload = null)
{
    private static readonly int[] CardSizes = [6, 8, 12, 16, 24, 32];

    /// <summary>The build's id, with the card size behind it when it offloads. This is what the settings keep.</summary>
    public string Id => Offload == null ? Build.Id : $"{Build.Id}@{Offload.CardGb}";

    /// <summary>The card this suits: the smallest that holds it at 16k with 1 GB free. It does not follow the sliders.</summary>
    public int CardGb
    {
        get
        {
            if (Offload != null) return Offload.CardGb;
            var mib = Build.VramAt(16384).Mib + 1024;
            return CardSizes.FirstOrDefault(gb => mib <= gb * 1024, (mib + 1023) / 1024);
        }
    }

    public LocalVramPoint VramAt(int context) => LocalVramPoint.At(Offload?.Vram ?? Build.Vram, context);
}

/// <param name="Options">Every build in the catalog, once for each offload choice too, best first, with the usable ones on top.</param>
/// <param name="Recommended">Null when nothing can be used.</param>
public sealed record LocalModelPick(IReadOnlyList<LocalBuildOption> Options, LocalBuildOption? Recommended);

public static class LocalModelPicker
{
    public const double MinTokensPerSecond = 15;

    /// <summary>Every build, once for each offload choice too, not judged yet. The sort in <see cref="Pick"/> keeps this order on a tie: the least offload first.</summary>
    internal static IEnumerable<LocalBuildOption> Choices(IReadOnlyList<LocalModel> models, int context) =>
        models.SelectMany(model => model.Builds.SelectMany(build =>
            (build.Offload ?? []).OrderByDescending(o => o.CardGb).Prepend(null).Select(offload =>
                new LocalBuildOption(model, build, LocalBuildVerdict.Fits, LocalVramPoint.At(offload?.Vram ?? build.Vram, context), offload))));

    /// <param name="engines">Engines this PC may use, preferred one first: the order settles ties.</param>
    /// <param name="vramBudgetMib">VRAM the model may take, with the user's reserve already subtracted.</param>
    /// <param name="measured">Measurements by <see cref="LocalBuildOption.Id"/>.</param>
    /// <param name="freeRamMib">Null: unknown, so it rules nothing out.</param>
    /// <param name="canOffload">False: this CPU cannot run part of a model.</param>
    public static LocalModelPick Pick(IReadOnlyList<LocalModel> models, IReadOnlyList<LocalEngineKind> engines,
        int vramBudgetMib, int context, IReadOnlyDictionary<string, LocalBuildMeasurement>? measured = null,
        long? freeRamMib = null, bool canOffload = true, long? totalRamMib = null)
    {
        LocalBuildMeasurement? Of(LocalBuildOption option) => measured?.GetValueOrDefault(option.Id);

        var options = Choices(models, context)
            .Select(option =>
            {
                var (model, build, _, vram, offload) = option;
                var verdict = !engines.Contains(build.Engine) || (offload != null && !canOffload) ? LocalBuildVerdict.EngineNotAllowed
                    : context > model.MaxContext ? LocalBuildVerdict.ContextTooLong
                    : vram.Mib > vramBudgetMib ? LocalBuildVerdict.NotEnoughVram
                    : vram.FreeRamMib > freeRamMib || (freeRamMib == null && vram.FreeRamMib > totalRamMib) ? LocalBuildVerdict.NotEnoughRam
                    : Of(option)?.TokensPerSecond < MinTokensPerSecond ? LocalBuildVerdict.TooSlow
                    : Of(option)?.DropsFrames == true ? LocalBuildVerdict.DropsFrames
                    : LocalBuildVerdict.Fits;
                return option with { Verdict = verdict };
            })
            .ToList();
        // One measured build says nothing about how fast its unmeasured sibling is.
        var comparable = options.Where(o => o.Verdict == LocalBuildVerdict.Fits).GroupBy(o => o.Model)
            .Where(g => g.All(o => Of(o)?.TokensPerSecond != null)).Select(g => g.Key).ToHashSet();
        options = options
            .OrderByDescending(o => o.Verdict == LocalBuildVerdict.Fits)
            .ThenBy(o => o.Offload != null)
            .ThenByDescending(o => o.Model.RpScore ?? 0)
            .ThenByDescending(o => comparable.Contains(o.Model) ? Of(o)?.TokensPerSecond ?? 0 : 0)
            .ThenBy(o => engines.TakeWhile(e => e != o.Build.Engine).Count())
            .ToList();
        return new(options, options.FirstOrDefault(o => o.Verdict == LocalBuildVerdict.Fits && Of(o)?.Unsafe != true
            // Offload can be far too slow, and only a run on this PC tells. TooSlow above already ruled out a slow one.
            && (o.Offload == null || Of(o)?.TokensPerSecond != null)));
    }
}
