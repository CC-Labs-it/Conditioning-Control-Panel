namespace ConditioningControlPanel.BubbleCore;

/// <summary>
/// Baubles, the winter skin (brief handoff-1201/WINTER-BRIEF.md, lane DRESS): every plain bubble becomes a glossy
/// glass ornament (red, gold, pink, mint or ice) with a gold cap and loop, swaying slowly on its loop while a soft
/// glint wanders round the glass and now and then catches the light. The pop breaks the glass: cracks run over the
/// ball, then glitter in the ball's colour and pale gold, a few glass slivers, the cap and a few snowflakes fall away.
/// It is no shop item: the desktop puts it on for everyone while the winter season is on, and only when no bought
/// skin is worn (<see cref="BubbleSkinChoice.ForNewBubble"/>). Look approved in the winter mockup (drawBauble/popBauble).
/// </summary>
public static partial class BubbleSkins
{
    /// <summary>The five ornament colours (0xAARRGGBB): red, gold, pink, mint, ice.</summary>
    public static readonly uint[] BaublePalette = { 0xFFE8344F, 0xFFFFCC4D, 0xFFFF5FAE, 0xFF58D6A8, 0xFF9FC8FF };
    public const uint BaubleGoldArgb = 0xFFD9B24A, BaublePaleGoldArgb = 0xFFFFF6D0, BaubleWhiteArgb = 0xF2F4F8FF;

    /// <summary>The ball's radius and its centre's drop below the bubble's middle, in glass units. The cap and the
    /// loop sit above the ball, so the whole ornament stays near the glass and inside the sprite square.</summary>
    public const double BaubleBall = .8, BaubleDrop = .14;
    /// <summary>Top of the loop (the pivot the ornament sways from), glass units.</summary>
    public const double BaublePivotY = BaubleDrop - BaubleBall - .26;
    public const int BaubleCracks = 6, BaubleSpecks = 7, BaubleSlivers = 7, MaxBaubleGlitter = 48, MaxBaubleStars = 8, MaxBaubleFlakes = 10;

    public static int BaubleGlitterCount(double radiusPx) => Math.Clamp((int)Math.Round(radiusPx * .7), 20, MaxBaubleGlitter);
    public static int BaubleStarCount(double radiusPx) => Math.Clamp((int)Math.Round(radiusPx * .1), 3, MaxBaubleStars);
    public static int BaubleFlakeCount(double radiusPx) => Math.Clamp((int)Math.Round(radiusPx * .15), 4, MaxBaubleFlakes);

    /// <summary>The ornament's colour, fixed per bubble.</summary>
    public static uint BaubleColor(int seed) => BaublePalette[Math.Min(BaublePalette.Length - 1, (int)(Hash(seed, 21) * BaublePalette.Length))];

    /// <summary>The slow sway on the loop, radians (about 0.12 either way, one swing in some six seconds).
    /// Motion Off holds it still at its rest angle.</summary>
    public static double BaubleSway(int seed, double seconds, double motion)
    {
        double t = seconds * Math.Clamp(motion, 0, 1);
        return Math.Sin(t * (.9 + Hash(seed, 22) * .4) + Hash(seed, 23) * Tau) * .12;
    }

    /// <summary>
    /// The life inside the glass, in BALL units (the ball's centre at 0,0, radius 1): prim 0 is the soft glint
    /// (a <see cref="SkinPrimKind.Glint"/> whose R is the four-point sparkle's size, 0 between twinkles, and whose
    /// X, Y wander slowly round the upper left); the rest are a few faint <see cref="SkinPrimKind.Speck"/>s of glitter
    /// drifting round inside the glass. The sparkle twinkles at most once in about two seconds, so nothing blinks.
    /// </summary>
    private static int BaublesInterior(int seed, double seconds, double motion, double radiusPx, Span<SkinPrim> dst)
    {
        if (dst.Length < 1 + BaubleSpecks || radiusPx <= 0) return 0;
        double t = seconds * Math.Clamp(motion, 0, 1), minR = MinPx / (radiusPx * BaubleBall);
        double wander = t * .35 + Hash(seed, 24) * Tau;
        double gx = -.36 + Math.Cos(wander) * .12, gy = -.4 + Math.Sin(wander * 1.3) * .1;
        // A twinkle: a short swell once in each period, period 2.2 to 3.4 s.
        double period = 2.2 + Hash(seed, 25) * 1.2, ph = Frac(t / period + Hash(seed, 26));
        double tw = motion <= 0 ? 0 : Math.Max(0, Math.Sin(Math.Min(1, ph / .28) * Math.PI));
        dst[0] = new SkinPrim((float)gx, (float)gy, (float)(.34 * tw), (float)(.45 + .55 * tw), SkinPrimKind.Glint, BaubleWhiteArgb);
        int n = 1;
        for (int i = 0; i < BaubleSpecks; i++)
        {
            double an = Hash(seed + 3, i) * Tau + t * (.25 + Hash(seed + 5, i) * .3) * (i % 2 == 0 ? 1 : -1);
            double rr = .35 + Hash(seed + 7, i) * .45;
            double s = Math.Max(minR, .022 + Hash(seed + 9, i) * .02);
            double al = .35 + .4 * Math.Abs(Math.Sin(t * (.6 + Hash(seed + 11, i)) + i));
            dst[n++] = new SkinPrim((float)(Math.Cos(an) * rr), (float)(Math.Sin(an) * rr * .8 + .1), (float)s, (float)al,
                SkinPrimKind.Speck, BaublePaleGoldArgb);
        }
        return n;
    }

    /// <summary>The direction of crack <paramref name="i"/> of the breaking glass, radians.</summary>
    public static double BaubleCrack(int seed, int i) => (i + Hash(seed, 30 + i) * .6) / BaubleCracks * Tau + Hash(seed, 29) * Tau;

    /// <summary>The breaking glass: glitter in the ball's colour and pale gold (falling, swaying), a few glass slivers
    /// and the gold cap tumbling down, a handful of snowflakes drifting and, unless Gentle, a few sparkles.</summary>
    private static int BaublesBurst(int seed, double radiusPx, double motion, bool gentle, Span<SkinParticle> dst)
    {
        if (dst.Length < BaubleSlivers + 1 + MaxBaubleGlitter + MaxBaubleStars + MaxBaubleFlakes || radiusPx <= 0 || motion <= 0) return 0;
        var rnd = new Mulberry((uint)seed);
        float m = (float)motion, minS = (float)(MinPx / radiusPx);
        uint col = BaubleColor(seed);
        float cy = (float)BaubleDrop;
        int n = 0;

        // Glass slivers in the ball's colour, thrown out and falling.
        for (int i = 0; i < BaubleSlivers; i++)
        {
            double an = i / (double)BaubleSlivers * Tau + rnd.Next() * .6, v = 1.4 + rnd.Next() * 1.6;
            dst[n++] = new SkinParticle((float)(Math.Cos(an) * .45), cy + (float)(Math.Sin(an) * .45), (float)(Math.Cos(an) * v) * m,
                (float)(Math.Sin(an) * v - .6) * m, (float)(.8 + rnd.Next() * .4), (float)(.18 + rnd.Next() * .16), SkinParticleKind.Stick,
                Rise: 5f * m * m, Drag: 1.4f, Rot: (float)an, Spin: (float)((rnd.Next() - .5) * 10) * m, Argb: col);
        }
        // The gold cap drops off.
        dst[n++] = new SkinParticle(0, (float)(BaubleDrop - BaubleBall - .08), (float)((rnd.Next() - .5) * .8) * m, -.8f * m, 1f, .3f,
            SkinParticleKind.Stick, Rise: 6f * m * m, Drag: .8f, Spin: (float)((rnd.Next() - .5) * 8) * m, Argb: BaubleGoldArgb);

        // Glitter: fine dots, half in the ball's colour, half pale gold, sprayed out then sinking and swaying.
        int glitter = BaubleGlitterCount(radiusPx);
        for (int i = 0; i < glitter; i++)
        {
            double an = rnd.Next() * Tau, v = 1 + rnd.Next() * 4, d = rnd.Next() * .7;
            float life = (float)(.8 + rnd.Next() * 1.1), size = Math.Max(minS, (float)(.012 + rnd.Next() * .03));
            float swf = (float)(2 + rnd.Next() * 3), sw0 = (float)(rnd.Next() * 6);
            dst[n++] = new SkinParticle((float)(Math.Cos(an) * d), cy + (float)(Math.Sin(an) * d), (float)(Math.Cos(an) * v) * m,
                (float)(Math.Sin(an) * v - 1) * m, life, size, SkinParticleKind.Dot, Rise: 2.2f * m * m, Drag: 2.8f,
                SwayAmp: .5f * m, SwayFreq: swf, SwayPhase: sw0, Argb: i % 2 == 0 ? col : BaublePaleGoldArgb);
        }

        // A few sparkles in the glitter (a flash of light: left out under Gentle visuals).
        if (!gentle)
        {
            int stars = BaubleStarCount(radiusPx);
            for (int i = 0; i < stars; i++)
            {
                double an = rnd.Next() * Tau, v = 1 + rnd.Next() * 2.5;
                dst[n++] = new SkinParticle((float)(Math.Cos(an) * .3), cy + (float)(Math.Sin(an) * .3), (float)(Math.Cos(an) * v) * m,
                    (float)(Math.Sin(an) * v) * m, (float)(.5 + rnd.Next() * .5), (float)(.07 + rnd.Next() * .06), SkinParticleKind.Star,
                    Rise: 1.5f * m * m, Drag: 3f, Grow: (float)(5 + rnd.Next() * 4), Argb: BaublePaleGoldArgb);
            }
        }

        // A few snowflakes drift down from where the ornament hung.
        int flakes = BaubleFlakeCount(radiusPx);
        for (int i = 0; i < flakes; i++)
        {
            double an = rnd.Next() * Tau, v = .6 + rnd.Next() * 2;
            float life = (float)(1.2 + rnd.Next()), size = Math.Max(minS, (float)(.03 + rnd.Next() * .03));
            float swf = (float)(1.5 + rnd.Next() * 2), sw0 = (float)(rnd.Next() * 6);
            dst[n++] = new SkinParticle((float)(Math.Cos(an) * .5), cy + (float)(Math.Sin(an) * .5), (float)(Math.Cos(an) * v) * m,
                (float)(Math.Sin(an) * v) * m, life, size, SkinParticleKind.Flake, Rise: 1.4f * m * m, Drag: 3f,
                SwayAmp: .8f * m, SwayFreq: swf, SwayPhase: sw0, Rot: (float)(rnd.Next() * 3), Spin: (float)((rnd.Next() - .5) * 2) * m,
                Argb: FrostWhiteArgb);
        }
        return n;
    }
}
