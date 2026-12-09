using System;

namespace ConditioningControlPanel.Services.Chaos;

/// <summary>
/// The pure numbers of the Chaos bubble field, lifted out of WPF <c>ChaosModeService</c>
/// (SpawnTick, OnBenignPopped) so every head spawns and scores alike. Same operations in the
/// same order as the original lines, so WPF's numbers do not move.
/// </summary>
public static class ChaosFieldMath
{
    /// <summary>The refill cadence never runs faster than this (ms) before the perf backoff.</summary>
    public const double MIN_SPAWN_INTERVAL_MS = 280;

    /// <summary>SpawnTick: the run intensity nudged by difficulty, clamped to 0..1.</summary>
    public static double EffectiveIntensity(double intensity, double difficultyMult) =>
        Math.Clamp(intensity + (difficultyMult - 1.0) * 0.15, 0, 1);

    /// <summary>SpawnTick field density: 6 early, 16 late, times the square root of difficulty.</summary>
    public static int MaxConcurrent(double intensity, double difficultyMult) =>
        (int)Math.Round((6 + intensity * 10) * Math.Sqrt(difficultyMult));

    /// <summary>
    /// SpawnTick refill cadence in ms: 1000 early to 320 late (divided by difficulty), divided
    /// by the spawn-rate multiplier, stretched by slow-mo (<paramref name="slowMoFactor"/> is 1
    /// when slow-mo is off), floored at <see cref="MIN_SPAWN_INTERVAL_MS"/>, then times the perf
    /// governor's backoff.
    /// </summary>
    public static double SpawnIntervalMs(double intensity, double difficultyMult, double spawnRateMult,
                                         double slowMoFactor = 1.0, double perfBackoff = 1.0)
    {
        double interval = (1000 - intensity * 680) / difficultyMult;
        interval /= Math.Clamp(spawnRateMult, 0.1, 10.0);
        interval /= slowMoFactor;
        return Math.Max(MIN_SPAWN_INTERVAL_MS, interval) * perfBackoff;
    }

    /// <summary>OnBenignPopped, the ordinary treat: base points times every pay multiplier.</summary>
    public static double TreatPoints(int strength, double benignBaseline, double payMult, double pendulum,
                                     double chanceFlip, double totalMult, double boonPayMult) =>
        ChaosRunEngine.BasePoints(strength) * benignBaseline * payMult * pendulum
            * chanceFlip * totalMult * boonPayMult;

    /// <summary>OnBenignPopped, the mimic prism: ten times base, no treat baseline.</summary>
    public static double PrismPoints(int strength, double totalMult, double boonPayMult) =>
        ChaosRunEngine.BasePoints(strength) * 10.0 * totalMult * boonPayMult;

    /// <summary>Focus a treat pop refuels: heavies (pay above 1x) a little more.</summary>
    public static double TreatFocusGain(double payMult) =>
        payMult > 1 ? ChaosTuning.FOCUS_PER_HEAVY : ChaosTuning.FOCUS_PER_POP;

    /// <summary>Blank Eyes: a pop's payout floats only when the sin is on and it paid something.</summary>
    public static bool ShowsPopScore(bool showPopScores, double points) => showPopScores && points > 0;

    /// <summary>Taking Chances (WPF ChanceFlip): x2 at the level's odds, else x0.5; 1.0 when unworn.</summary>
    public static double ChanceFlip(ChaosRunState s, Random rng) =>
        s.ChanceDoubleOdds > 0 ? (rng.NextDouble() < s.ChanceDoubleOdds ? 2.0 : 0.5) : 1.0;

    /// <summary>
    /// OnBenignPopped's ordinary-treat state change, in WPF order: effects and combo count, focus
    /// refuel, heat, the score itself, then the Drip Feed trickle (doubled in the relapse loop,
    /// clamped to the per-descent cap). The boon pay mult is WPF's BoonPayMult (Blindfold). Returns
    /// the points the pop paid.
    /// </summary>
    public static double ApplyTreatPop(ChaosRunState s, EffectBubbleSpec spec, double pendulum, double chanceFlip)
    {
        s.EffectsFired++;
        s.Combo++;
        s.Focus += TreatFocusGain(spec.PayMult);
        s.Heat = Math.Min(1.0, s.Heat + 0.04);
        double pts = TreatPoints(spec.Strength, s.BenignBaseline, spec.PayMult, pendulum, chanceFlip,
                                 s.TotalMult, s.BlindfoldPayMult);
        s.Score += pts;
        if (s.DropPerPop > 0)
            s.TrickleDrops = Math.Min(ChaosLifetimeBoons.DripFeedCap(s.DropPerPop),
                                      s.TrickleDrops + ChaosRunEngine.DropsPerPop(s));
        return pts;
    }

    /// <summary>OnBenignPopped's mimic-prism state change: focus, effects, combo, heat, ten-times
    /// score. Returns the points paid.</summary>
    public static double ApplyPrismPop(ChaosRunState s, EffectBubbleSpec spec)
    {
        s.Focus += ChaosTuning.FOCUS_PER_PRISM;
        s.EffectsFired++;
        s.Combo++;
        s.Heat = Math.Min(1.0, s.Heat + 0.05);
        double pts = PrismPoints(spec.Strength, s.TotalMult, s.BlindfoldPayMult);
        s.Score += pts;
        return pts;
    }

    /// <summary>WPF DefuseCostFor (ChaosModeService.cs:1922): a Bound half costs half, so a pair costs one defuse.</summary>
    public static double DefuseCost(EffectBubbleSpec spec) =>
        spec.IsBoundHalf ? ChaosTuning.DEFUSE_COST_BOUND : ChaosTuning.DEFUSE_COST;

    /// <summary>
    /// WPF OnDefused (:1984), the state change in WPF order: a held snap pays its focus cost
    /// (DefuseCost; a freeze makes it free, <paramref name="free"/>), Defused and combo count,
    /// heat, then the snap pays base points times Last Breath (a brink snap inside the level's
    /// window), Slowburner (maxed: a snap in the final 1.5 s pays x3), the pendulum, the chance flip
    /// and every pay multiplier; then the Drip Feed trickle. Returns the points and both bonuses.
    /// </summary>
    public static (double Points, double LastBreath, double Slowburn) ApplyDefuse(ChaosRunState s,
        EffectBubbleSpec spec, double fuseSecLeft, bool viaChannel, bool free, double pendulum, double chanceFlip)
    {
        if (viaChannel && !free) s.Focus -= DefuseCost(spec);
        s.Defused++;
        s.Combo++;
        s.Heat = Math.Min(1.0, s.Heat + 0.07);
        double lastBreath = s.LastBreathWindowSec > 0 && fuseSecLeft <= s.LastBreathWindowSec ? s.LastBreathPayMult : 1.0;
        double slowburn = fuseSecLeft <= 1.5 && s.MaxedBoons.Contains("slowburner") ? 3.0 : 1.0;
        double pts = ChaosRunEngine.BasePoints(spec.Strength) * lastBreath * slowburn * pendulum
                     * chanceFlip * s.TotalMult * s.BlindfoldPayMult;
        s.Score += pts;
        if (s.DropPerPop > 0)
            s.TrickleDrops = Math.Min(ChaosLifetimeBoons.DripFeedCap(s.DropPerPop),
                                      s.TrickleDrops + ChaosRunEngine.DropsPerPop(s));
        return (pts, lastBreath, slowburn);
    }

    /// <summary>What a detonation cost (WPF OnDetonated's branches).</summary>
    public enum Detonation { SnapChainHeld, ShieldAbsorbed, CollarHeld, Hit }

    /// <summary>
    /// WPF OnDetonated (:2055), the state change: the payload counts as fired, Detonated counts
    /// (the loop is no longer clean), then the cheapest protection pays: a Snap Chain window
    /// (<paramref name="invulnerable"/>) holds everything, else one resistance (heat -0.2), else
    /// a collar save holds the streak, else the combo and heat break.
    /// </summary>
    public static Detonation ApplyDetonation(ChaosRunState s, bool invulnerable, bool firedEffect = true)
    {
        if (firedEffect) s.EffectsFired++;   // WPF ChaosModeService.cs:2058-2065: an Echo splits instead and fires nothing
        s.Detonated++;
        if (invulnerable) return Detonation.SnapChainHeld;
        if (s.Shields >= 1)
        {
            s.Shields -= 1;
            s.Heat = Math.Max(0, s.Heat - 0.2);
            return Detonation.ShieldAbsorbed;
        }
        if (s.CollarSaves > 0) { s.CollarSaves--; return Detonation.CollarHeld; }
        s.Combo = 0;
        s.Heat = 0;
        return Detonation.Hit;
    }
}
