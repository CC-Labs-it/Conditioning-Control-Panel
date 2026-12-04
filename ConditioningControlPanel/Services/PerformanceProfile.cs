using System.Windows.Media;
using ConditioningControlPanel.Models;

namespace ConditioningControlPanel.Services;

/// <summary>
/// Central resolver for the active <see cref="PerformanceTier"/> and the per-tier rendering
/// knobs used to keep the app smooth when many heavy elements (flashes, bubbles, overlays,
/// video) are on screen at once.
///
/// Tier selection:
///   • <see cref="AppSettings.PerformanceMode"/> ON  → always <see cref="PerformanceTier.Performance"/>.
///   • else if <see cref="AppSettings.AutoPerformanceMode"/> ON → escalate by live heavy-element
///     count (flash windows + bubbles).
///   • else → <see cref="PerformanceTier.Quality"/>.
///
/// The Quality tier is intended to be visually indistinguishable from the pre-optimization app;
/// the cheaper tiers trade a little fidelity for headroom.
/// </summary>
public static class PerformanceProfile
{
    // Auto tier with a buffer (ccp-bugs #1760, #1759): the tier used to be recomputed on every
    // read at exactly 8 and 16 heavy elements, so a count hovering at a threshold flipped every
    // knob (decode size, glow, ambient loops) back and forth many times a second.
    private static readonly AutoTierGate Auto = new(
        () => System.Environment.TickCount64,
        (from, to, count) => App.Logger?.Debug(
            "Auto performance tier {From} -> {To} ({Count} heavy elements)", from, to, count));

    /// <summary>
    /// Live count of heavy on-screen elements (flash windows + ambient bubbles). Cheap to read.
    /// </summary>
    public static int HeavyElementCount =>
        (App.Flash?.ActiveWindowCount ?? 0) + (App.Bubbles?.ActiveBubbles ?? 0);

    /// <summary>
    /// The rendering tier in effect right now. Read this at spawn/start time and cache it in
    /// per-frame loops — do not call it from inside a tick handler for every element.
    /// </summary>
    public static PerformanceTier CurrentTier
    {
        get
        {
            var settings = App.Settings?.Current;
            if (settings == null)
                return PerformanceTier.Quality;

            if (settings.PerformanceMode)
                return PerformanceTier.Performance;

            if (!settings.AutoPerformanceMode)
                return PerformanceTier.Quality;

            return Auto.Resolve(HeavyElementCount);
        }
    }

    /// <summary>Largest pixel dimension to decode flash images/GIF frames at, per tier.</summary>
    public static int MaxDecodeDimension(PerformanceTier tier) => tier switch
    {
        PerformanceTier.Performance => 512,
        PerformanceTier.Balanced => 768,
        _ => 1024,
    };

    /// <summary>Bitmap scaling quality for flash/bubble image controls, per tier.</summary>
    public static BitmapScalingMode ScalingMode(PerformanceTier tier) => tier switch
    {
        PerformanceTier.Performance => BitmapScalingMode.NearestNeighbor,
        _ => BitmapScalingMode.LowQuality,
    };

    /// <summary>
    /// Max tease bubbles running a REAL animated decode at once, per tier. The old flat cap of 2
    /// (ChaosTuning.TEASE_MAX_ANIMATED) left every extra tease bubble frozen on its first frame —
    /// visible on flash-heavy presets as "only the first gif animates" (#523). Frames are decoded
    /// once per path and shared (AnimatedWebp.DecodeCached), so additional same-gif bubbles only add
    /// a lightweight animation clock; scale the budget up on capable machines, keep it tight on weak
    /// ones. The per-file byte ceiling (TEASE_ANIMATED_MAX_BYTES) still guards huge gifs regardless.
    /// </summary>
    public static int MaxAnimatedTeaseBubbles(PerformanceTier tier) => tier switch
    {
        PerformanceTier.Performance => Chaos.ChaosTuning.TEASE_MAX_ANIMATED, // weak GPU: keep the safe floor
        PerformanceTier.Balanced => 6,
        _ => 10,
    };

    /// <summary>Whether decorative glow (DropShadow) is allowed at all, per tier.</summary>
    public static bool AllowGlow(PerformanceTier tier) => tier != PerformanceTier.Performance;

    /// <summary>Upper bound on glow blur radius, per tier (only used when glow is allowed).</summary>
    public static double MaxGlowBlurRadius(PerformanceTier tier) => tier switch
    {
        PerformanceTier.Balanced => 18,
        _ => 24,
    };

    /// <summary>
    /// Whether ambient (idle, always-on) motion is allowed at all, per tier. Every looping FX -
    /// fog drifts, shimmers, animated gradient brushes, marquees, AmbientFxCanvas - checks this
    /// BEFORE starting its clock, so the Performance tier costs zero instead of "less pretty but
    /// still burning CPU". One-shot interaction motion (hover, press, transitions) is not gated.
    /// </summary>
    public static bool AllowAmbientMotion(PerformanceTier tier) => tier != PerformanceTier.Performance;

    /// <summary>Particle budget for one ambient canvas, per tier (0 = no particle layers).</summary>
    public static int MaxAmbientParticles(PerformanceTier tier) => tier switch
    {
        PerformanceTier.Performance => 0,
        PerformanceTier.Balanced => 24,
        _ => 60,
    };

    /// <summary>Target frames per second for ambient Skia canvases, per tier (0 = do not run).</summary>
    public static int FxTargetFps(PerformanceTier tier) => tier switch
    {
        PerformanceTier.Performance => 0,
        PerformanceTier.Balanced => 24,
        _ => 30,
    };

    /// <summary>Brain Drain screen-capture frames per second, per tier.</summary>
    public static int BrainDrainFps(PerformanceTier tier) => tier switch
    {
        PerformanceTier.Performance => 15,
        PerformanceTier.Balanced => 20,
        _ => 30,
    };

    /// <summary>
    /// Linear downscale divisor for the Brain Drain blur source bitmap, per tier
    /// (4 = capture/blur at 1/4 resolution, then upscale — the upscale is part of the blur).
    /// </summary>
    public static int BrainDrainDownscale(PerformanceTier tier) => tier switch
    {
        PerformanceTier.Performance => 8,
        _ => 4,
    };
}

/// <summary>
/// The Auto tier with a buffer (ccp-bugs #1760, #1759). Up to Balanced at <see cref="BalancedUp"/>
/// heavy elements and back to Quality only at <see cref="BalancedDown"/> or fewer; up to Performance
/// at <see cref="PerformanceUp"/> and back down only at <see cref="PerformanceDown"/> or fewer. Any
/// tier is held at least <see cref="HoldMs"/> before it may change again. Each change is reported
/// once. Thread-safe: tiers are read from spawn paths on more than one thread.
/// </summary>
internal sealed class AutoTierGate
{
    internal const int BalancedUp = 8;
    internal const int BalancedDown = 6;
    internal const int PerformanceUp = 16;
    internal const int PerformanceDown = 12;
    internal const long HoldMs = 2000;

    private readonly System.Func<long> _nowMs;
    private readonly System.Action<PerformanceTier, PerformanceTier, int>? _changed;
    private readonly object _lock = new();
    private PerformanceTier _tier = PerformanceTier.Quality;
    private long _changedAtMs = long.MinValue / 2;

    internal AutoTierGate(System.Func<long> nowMs, System.Action<PerformanceTier, PerformanceTier, int>? changed = null)
    {
        _nowMs = nowMs;
        _changed = changed;
    }

    /// <summary>Pure: the tier this count asks for, given the tier in effect now.</summary>
    internal static PerformanceTier Target(PerformanceTier current, int count)
    {
        if (count >= PerformanceUp) return PerformanceTier.Performance;
        if (current == PerformanceTier.Performance && count > PerformanceDown) return PerformanceTier.Performance;
        if (count >= BalancedUp) return PerformanceTier.Balanced;
        if (current != PerformanceTier.Quality && count > BalancedDown) return PerformanceTier.Balanced;
        return PerformanceTier.Quality;
    }

    /// <summary>The tier in effect for this live count.</summary>
    internal PerformanceTier Resolve(int count)
    {
        PerformanceTier from, to;
        lock (_lock)
        {
            var target = Target(_tier, count);
            if (target == _tier) return _tier;
            var now = _nowMs();
            if (now - _changedAtMs < HoldMs) return _tier;
            from = _tier;
            _tier = to = target;
            _changedAtMs = now;
        }
        try { _changed?.Invoke(from, to, count); } catch { }
        return to;
    }
}
