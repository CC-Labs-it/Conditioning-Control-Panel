using System;
using ConditioningControlPanel.Services.Safety;

namespace ConditioningControlPanel.Services.BackRoom.Overlays;

/// <summary>
/// Gentle visuals (Services/Safety/GentleVisuals) on the Back Room's desktop overlays. With the switch off every
/// curve here is exactly <see cref="BackRoomOverlayMath"/>'s; with it on no rise is faster than
/// <see cref="GentleVisuals.RiseFloorMs"/>, no fade shorter than the player's gentle fade, and loops play at the
/// gentle speed. Pure: the switch comes in as a parameter, so tests never touch settings.
/// </summary>
public static class BackRoomOverlayGentle
{
    /// <summary>The wash's rise: 80 ms, or the 300 ms floor while gentle.</summary>
    public static int WashRiseMs(bool gentle) => GentleVisuals.RiseMs(BackRoomOverlayMath.WashRiseMs, gentle);

    /// <summary>When a wash is gone: 900 ms, plus whatever the gentle rise added before its decay.</summary>
    public static int WashEndMs(int riseMs) => BackRoomFxPlan.WashMs + Math.Max(0, riseMs - BackRoomOverlayMath.WashRiseMs);

    /// <summary><see cref="BackRoomOverlayMath.WashEnvelope"/> with its rise stretched to <paramref name="riseMs"/>.</summary>
    public static double WashEnvelope(double ageMs, int riseMs)
    {
        if (riseMs <= BackRoomOverlayMath.WashRiseMs) return BackRoomOverlayMath.WashEnvelope(ageMs);
        if (ageMs < 0 || ageMs >= WashEndMs(riseMs)) return 0;
        if (ageMs < riseMs) return ageMs / riseMs;
        return Math.Exp(-(ageMs - riseMs) / 1000.0 * BackRoomOverlayMath.WashDecayPerSec);
    }

    /// <summary>A gif-from picture appears at full alpha on its first frame; while gentle it rises over the floor.</summary>
    public static double GifFromRise(double ageMs, bool gentle)
        => gentle ? Math.Clamp(ageMs / GentleVisuals.RiseFloorMs, 0, 1) : 1;

    /// <summary>The gif-from's fade at its end: 900 ms, or the gentle fade when that is longer.</summary>
    public static int GifFromFadeMs(bool gentle, double gentleSeconds)
        => (int)Math.Round(GentleVisuals.Fade(BackRoomOverlayMath.GifFadeMs / 1000.0, gentle, gentleSeconds) * 1000);

    /// <summary>
    /// <see cref="BackRoomOverlayMath.GifFrom"/> with the gentle rise and fade. Off, it is the plain frame. On, the
    /// picture's alpha rises over the floor and its last fade runs over <paramref name="fadeMs"/>; the dim follows
    /// the picture.
    /// </summary>
    public static GifFromFrame GifFrom(double ageMs, int durationMs, PxRect from, double w, double h, double aspect,
        double scale, double dimLevel, bool gentle, int fadeMs)
    {
        var f = BackRoomOverlayMath.GifFrom(ageMs, durationMs, from, w, h, aspect, scale, dimLevel);
        if (!gentle || ageMs < 0 || ageMs >= durationMs) return f;
        double rise = GifFromRise(ageMs, true);
        double fade = fadeMs > 0 && ageMs > durationMs - fadeMs ? Math.Max(0, (durationMs - ageMs) / fadeMs) : 1;
        double plain = f.ImageAlpha > 0 ? f.ImageAlpha : 1;
        double alpha = Math.Min(rise, fade);
        return f with { ImageAlpha = alpha, DimAlpha = f.DimAlpha / plain * alpha };
    }

    /// <summary>The spiral's fade-out: 500 ms, or the gentle fade when that is longer (its 1250 ms bloom is already
    /// slower than the rise floor).</summary>
    public static int SpiralFadeOutMs(bool gentle, double gentleSeconds)
        => (int)Math.Round(GentleVisuals.Fade(BackRoomOverlayMath.SpiralFadeOutMs / 1000.0, gentle, gentleSeconds) * 1000);

    /// <summary><see cref="BackRoomOverlayMath.SpiralEnvelope"/> with its fade-out over <paramref name="fadeOutMs"/>.</summary>
    public static double SpiralEnvelope(double ageMs, int holdMs, double? releasedAtAgeMs, int fadeOutMs)
    {
        if (fadeOutMs <= BackRoomOverlayMath.SpiralFadeOutMs) return BackRoomOverlayMath.SpiralEnvelope(ageMs, holdMs, releasedAtAgeMs);
        if (ageMs < 0) return 0;
        double a = Math.Min(1, ageMs / BackRoomOverlayMath.SpiralFadeInMs);
        a = a * a * (3 - 2 * a);
        double outFrom = releasedAtAgeMs is { } r ? Math.Min(r, holdMs) : holdMs;
        if (ageMs > outFrom) a *= 1 - Math.Min(1, (ageMs - outFrom) / fadeOutMs);
        return Math.Max(0, a);
    }

    public static bool SpiralDone(double ageMs, int holdMs, double? releasedAtAgeMs, int fadeOutMs)
        => ageMs >= (releasedAtAgeMs is { } r ? Math.Min(r, holdMs) : holdMs) + Math.Max(BackRoomOverlayMath.SpiralFadeOutMs, fadeOutMs);

    /// <summary>A loop's frame delay: the slow variant doubles it (reduced motion), and gentle speed divides it.</summary>
    public static double FrameDelayMs(double delayMs, bool slow, double gentleSpeed)
        => GentleVisuals.ScaleDelayMs(delayMs * (slow ? 2 : 1), gentleSpeed);
}
