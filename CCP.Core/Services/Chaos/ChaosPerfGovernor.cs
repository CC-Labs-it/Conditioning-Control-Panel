using System;

namespace ConditioningControlPanel.Services.Chaos;

/// <summary>
/// WPF ChaosModeService OnChaosRendering + UpdatePerfGovernor (7.4.5, :883-927): while the render thread drops frames
/// the refill cadence stretches, so an overwhelmed machine gets a thinner field instead of a frozen one. A frame gap
/// over 40 ms adds 1 to the hitch score, a stall of 120 ms or more adds 3; four times a second the score decays by
/// 0.93 and the backoff jumps at once to 1.5 (score 5+) or 2.0 (score 12+), then eases back 0.05 a tick. A single
/// stray hitch changes nothing.
/// </summary>
public sealed class ChaosPerfGovernor
{
    public double HitchScore { get; private set; }

    /// <summary>The spawn-interval multiple (1 = full cadence), passed to <see cref="ChaosFieldMath.SpawnIntervalMs"/>.</summary>
    public double Backoff { get; private set; } = 1.0;

    /// <summary>Run start: a clean slate (WPF :534).</summary>
    public void Reset() { HitchScore = 0; Backoff = 1.0; }

    /// <summary>One composed frame's gap from the last, in ms.</summary>
    public void OnFrameGap(double gapMs)
    {
        if (gapMs > 40.0) HitchScore += gapMs >= 120.0 ? 3.0 : 1.0;
    }

    /// <summary>The 4 Hz housekeeping; it also runs while paused so the backoff relaxes during a draft or pause.
    /// Returns true when the cadence just degraded (WPF logs that line).</summary>
    public bool Tick()
    {
        HitchScore = Math.Max(0, HitchScore * 0.93);
        double target = HitchScore >= 12 ? 2.0 : HitchScore >= 5 ? 1.5 : 1.0;
        if (target > Backoff) { Backoff = target; return true; }
        if (target < Backoff) Backoff = Math.Max(target, Backoff - 0.05);
        return false;
    }
}
