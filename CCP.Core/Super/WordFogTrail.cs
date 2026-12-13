using System;

namespace ConditioningControlPanel.SuperCore;

/// <summary>
/// Where the bouncing word rubs the fog out. The word used to wipe at three points on a flat line however long
/// the phrase was and however far the word was turned, so a long phrase left three dots spread wide apart and a
/// spinning word left them on a line the word no longer lay on (tester report, 13 December 2026). The points now
/// lie along the word as it is drawn, turned with it, and a longer word gets more of them so the wipes still
/// overlap. A word of about three heights keeps the three points it always had.
/// No head, no Skia: device pixels in, device pixels out.
/// </summary>
public static class WordFogTrail
{
    /// <summary>The most wipes one word makes in a frame: each wipe walks a patch of the fog grid.</summary>
    public const int MaxPoints = 16;

    /// <summary>The outer points sit this share of the width from the middle on a short word (the old 0.32).</summary>
    public const double ShortReach = 0.32;

    /// <summary>Neighbouring wipes sit at most this many radii apart, which is the old spacing of a short word.</summary>
    public const double SpacingRadii = 1.4;

    /// <summary>The radius of one wipe: 0.7 of the drawn height, never under 26 DIP.</summary>
    public static double Radius(double heightPx, double pxPerDip) => Math.Max(heightPx * 0.7, 26 * pxPerDip);

    /// <summary>How far from the middle the outer points sit: the old reach on a short word, and on a long one
    /// far enough that the last wipe ends at the end of the word.</summary>
    public static double HalfSpan(double widthPx, double radiusPx)
        => Math.Max(0, Math.Max(widthPx * ShortReach, widthPx / 2 - radiusPx));

    /// <summary>How many wipes cover the word: three at least, more while neighbours would sit too far apart.</summary>
    public static int Count(double widthPx, double radiusPx)
    {
        if (radiusPx <= 0) return 3;
        double span = 2 * HalfSpan(widthPx, radiusPx);
        int n = (int)Math.Ceiling(span / (SpacingRadii * radiusPx) - 1e-9) + 1;
        return Math.Clamp(n, 3, MaxPoints);
    }

    /// <summary>Point <paramref name="i"/> of <paramref name="count"/>, spread evenly along the word's own line
    /// through its centre. The angle is in degrees and turns the way the word is drawn (clockwise on screen).</summary>
    public static (double X, double Y) Point(int i, int count, double centreX, double centreY, double halfSpanPx, double angleDeg)
    {
        double t = count <= 1 ? 0 : -halfSpanPx + 2 * halfSpanPx * i / (count - 1);
        double a = angleDeg * Math.PI / 180.0;
        return (centreX + t * Math.Cos(a), centreY + t * Math.Sin(a));
    }
}
