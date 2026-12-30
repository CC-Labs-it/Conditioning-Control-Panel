using System;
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

    /// <summary>It works on this PC, even if a test found it slow or stuttering: that is for the user to weigh.</summary>
    public bool Runs => Verdict is LocalBuildVerdict.Fits or LocalBuildVerdict.TooSlow or LocalBuildVerdict.DropsFrames;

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

/// <summary>When to pick a build, compared with the others that run here. <see cref="Between"/>: it scores below the best, but needs less memory.</summary>
[Flags]
public enum LocalPickReason { None = 0, BestRoleplay = 1, BestOnCard = 2, MostRoom = 4, Between = 8 }

/// <param name="Better">Scores higher and needs no more memory, so there is little reason to pick this one.</param>
public sealed record LocalPickAdvice(LocalBuildOption Option, LocalPickReason Reasons, LocalBuildOption? Better = null);

public static class LocalModelPicker
{
    public const double MinTokensPerSecond = 15;

    /// <summary>Every build, once for each offload choice too, not judged yet. The sort in <see cref="Pick"/> keeps this order on a tie: the least offload first.</summary>
    internal static IEnumerable<LocalBuildOption> Choices(IReadOnlyList<LocalModel> models, int context) =>
        models.SelectMany(model => model.Builds.SelectMany(build =>
            (build.Offload ?? []).OrderByDescending(o => o.CardGb).Prepend(null).Select(offload =>
                new LocalBuildOption(model, build, LocalBuildVerdict.Fits, LocalVramPoint.At(offload?.Vram ?? build.Vram, context), offload))));

    /// <summary>What to pick when: every build that runs here with its least offload, plus the selected and the tested choices.
    /// A choice that did badly in a test gets no reason: its result says enough.</summary>
    public static IReadOnlyList<LocalPickAdvice> Explain(IReadOnlyList<LocalBuildOption> options, string? selected,
        IReadOnlySet<string> tested, IReadOnlyDictionary<string, LocalBuildMeasurement>? measured)
    {
        var least = options.Where(o => o.Runs).DistinctBy(o => o.Build.Id).Select(o => o.Id).ToHashSet();
        var shown = options.Where(o => tested.Contains(o.Id) || (o.Runs && (o.Id == selected || least.Contains(o.Id)))).ToList();
        var good = shown.Where(o => o.Verdict == LocalBuildVerdict.Fits && measured?.GetValueOrDefault(o.Id)?.Unsafe != true).ToList();
        if (good.Count < 2) return shown.Select(o => new LocalPickAdvice(o, LocalPickReason.None)).ToList();

        // The highest scores count the bad ones too: next to a crashed 68, a 48 must not be called the best.
        var runs = shown.Where(o => o.Runs).ToList();
        var (top, onCard, room) = (runs.Max(o => o.Model.RpScore), runs.Where(o => o.Offload == null).Max(o => o.Model.RpScore), good.Min(o => o.Vram.Mib));
        return shown.Select(o =>
        {
            if (!good.Contains(o)) return new LocalPickAdvice(o, LocalPickReason.None);
            var score = o.Model.RpScore;
            var reasons = (score != null && score == top ? LocalPickReason.BestRoleplay
                    : score != null && score == onCard && o.Offload == null ? LocalPickReason.BestOnCard : LocalPickReason.None)
                | (o.Vram.Mib == room ? LocalPickReason.MostRoom : LocalPickReason.None);
            if (reasons != LocalPickReason.None || score == null) return new(o, reasons);
            var better = good.FirstOrDefault(b => b.Model.RpScore > score && b.Vram.Mib <= o.Vram.Mib && b.Vram.RamMib <= o.Vram.RamMib);
            return new(o, better == null ? LocalPickReason.Between : LocalPickReason.None, better);
        }).ToList();
    }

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
