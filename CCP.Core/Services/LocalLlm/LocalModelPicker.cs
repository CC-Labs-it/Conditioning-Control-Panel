using System.Collections.Generic;
using System.Linq;

namespace ConditioningControlPanel.Services.LocalLlm;

/// <summary>Whether a build can be used, and if not, why. The page turns this into text.</summary>
public enum LocalBuildVerdict { Fits, EngineNotAllowed, ContextTooLong, NotEnoughVram, TooSlow, DropsFrames }

/// <summary>What was measured on this PC. Null means not measured.</summary>
public sealed record LocalBuildMeasurement(double? TokensPerSecond = null, bool? DropsFrames = null);

public sealed record LocalBuildOption(LocalModel Model, LocalModelBuild Build, LocalBuildVerdict Verdict, LocalVramPoint Vram);

/// <param name="Options">Every build in the catalog, best first, with the usable ones on top.</param>
/// <param name="Recommended">Null when nothing can be used.</param>
public sealed record LocalModelPick(IReadOnlyList<LocalBuildOption> Options, LocalBuildOption? Recommended);

public static class LocalModelPicker
{
    public const double MinTokensPerSecond = 15;

    /// <param name="engines">Engines this PC may use, preferred one first: the order settles ties.</param>
    /// <param name="vramBudgetMib">VRAM the model may take, with the user's reserve already subtracted.</param>
    /// <param name="measured">Measurements by build id.</param>
    public static LocalModelPick Pick(IReadOnlyList<LocalModel> models, IReadOnlyList<LocalEngineKind> engines,
        int vramBudgetMib, int context, IReadOnlyDictionary<string, LocalBuildMeasurement>? measured = null)
    {
        LocalBuildMeasurement? Of(LocalModelBuild build) => measured?.GetValueOrDefault(build.Id);

        var options = models.SelectMany(model => model.Builds.Select(build =>
            {
                var vram = build.VramAt(context);
                var verdict = !engines.Contains(build.Engine) ? LocalBuildVerdict.EngineNotAllowed
                    : context > model.MaxContext ? LocalBuildVerdict.ContextTooLong
                    : vram.Mib > vramBudgetMib ? LocalBuildVerdict.NotEnoughVram
                    : Of(build)?.TokensPerSecond < MinTokensPerSecond ? LocalBuildVerdict.TooSlow
                    : Of(build)?.DropsFrames == true ? LocalBuildVerdict.DropsFrames
                    : LocalBuildVerdict.Fits;
                return new LocalBuildOption(model, build, verdict, vram);
            }))
            .ToList();
        // One measured build says nothing about how fast its unmeasured sibling is.
        var comparable = options.Where(o => o.Verdict == LocalBuildVerdict.Fits).GroupBy(o => o.Model)
            .Where(g => g.All(o => Of(o.Build)?.TokensPerSecond != null)).Select(g => g.Key).ToHashSet();
        options = options
            .OrderByDescending(o => o.Verdict == LocalBuildVerdict.Fits)
            .ThenByDescending(o => o.Model.RpScore ?? 0)
            .ThenByDescending(o => comparable.Contains(o.Model) ? Of(o.Build)?.TokensPerSecond ?? 0 : 0)
            .ThenBy(o => engines.TakeWhile(e => e != o.Build.Engine).Count())
            .ToList();
        return new(options, options.FirstOrDefault(o => o.Verdict == LocalBuildVerdict.Fits));
    }
}
