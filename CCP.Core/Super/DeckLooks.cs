namespace ConditioningControlPanel.SuperCore;

/// <summary>A Deck card's look (shop slot <c>card</c>, sold as "Card frames"): the patterned border round
/// the picture. Plain is today's card: no frame.</summary>
public enum DeckBack { Plain, Ink, Check, Lace, YearOne }

/// <summary>
/// The Deck's card frames (shop rework, owner 2026-11-17). The same three patterns were first sold as
/// card backs shown mid-flip, which read as nothing; they are a border round every Deck card now, and
/// the turn shows no patterned back (the spiral back belongs to the "words behind the card" look,
/// <see cref="DeckSpiralBack"/>). Colours are ARGB.
/// </summary>
public static class DeckLooks
{
    public const string PlainRow = "fx.card.plain", InkRow = "fx.card.ink", CheckRow = "fx.card.check", LaceRow = "fx.card.lace";

    /// <summary>The first-anniversary band (owner 2026-12-02): never sold, granted with the Year One profile frame.</summary>
    public const string YearOneRow = "fx.card.year-one";

    /// <summary>The back a worn row names. Anything unknown is Plain (today's card).</summary>
    public static DeckBack BackOf(string? row) => row switch
    {
        InkRow => DeckBack.Ink,
        CheckRow => DeckBack.Check,
        LaceRow => DeckBack.Lace,
        YearOneRow => DeckBack.YearOne,
        _ => DeckBack.Plain,
    };

    // ---- the house palette (mockup drawBack) ----
    public const uint InkBlack = 0xFF17202B, InkPaper = 0xFFF1EFE6, Pink = 0xFFFF5FA8;
    public const uint LacePaper = 0xFFF6E9F0, LaceThread = 0xFFD98BB0;
    public const uint Gilt = 0xFFFFD75A, GiltDeep = 0xFFD98A12, GiltLight = 0xFFFFF4C2;

    /// <summary>The ground a back is painted on.</summary>
    public static uint Ground(DeckBack back) => back switch
    {
        DeckBack.Ink => InkPaper,
        DeckBack.Check => InkBlack,
        DeckBack.Lace => LacePaper,
        DeckBack.YearOne => Gilt,
        _ => Pink,
    };

    /// <summary>The colour its pattern is drawn in.</summary>
    public static uint Mark(DeckBack back) => back switch
    {
        DeckBack.Ink => InkBlack,
        DeckBack.Check => Pink,
        DeckBack.Lace => LaceThread,
        DeckBack.YearOne => GiltDeep,
        _ => Pink,
    };

    // ---- card frames (owner 2026-11-17: "Turn them into card frames") ----
    // The back shows for a blink mid-flip, so the item read as doing nothing. The same three patterns
    // are now worn as a border round every Deck card, there the whole time the picture is up. The
    // band lies over the picture's own edge (never past the card, so the hit area is unchanged) and
    // covers a small margin only; an ink line runs along both edges of the band, cartoon style.
    // Plain draws no frame: the stock card is exactly today's. A frame is static (no motion to gate).

    /// <summary>Does this look draw a frame? Plain never does.</summary>
    public static bool FrameShows(DeckBack back) => back != DeckBack.Plain;

    /// <summary>The band is this share of the card's shorter side, held between these pixel sizes.</summary>
    public const double FrameShare = 0.055, FrameMinPx = 5, FrameMaxPx = 26;

    /// <summary>The band's width in pixels for a card <paramref name="w"/> by <paramref name="h"/>.
    /// A card too small to carry a band (under 40 px) gets none.</summary>
    public static double FrameBand(double w, double h)
    {
        double side = Math.Min(w, h);
        if (side < 40) return 0;
        return Math.Clamp(side * FrameShare, FrameMinPx, FrameMaxPx);
    }

    /// <summary>The ink line on each edge of the band: a fifth of the band, at least 1.5 px.</summary>
    public static double FrameInk(double band) => Math.Max(1.5, band * 0.2);

    /// <summary>The picture's corner inside the band: the card's own corner less the band, never sharper
    /// than half the band (a cartoon frame has round inner corners even on a square card).</summary>
    public static double FrameInnerRadius(double outerRadius, double band) => Math.Max(outerRadius - band, band * 0.5);

    /// <summary>The pattern's repeat inside the band, in pixels (one tile, built once per size and reused):
    /// Ink = one hatch line per tile, Check = two squares across the band, Lace = one dot per tile.</summary>
    public static int FrameTile(DeckBack back, double band) => back switch
    {
        DeckBack.Ink => Math.Max(3, (int)Math.Round(band * 0.5)),
        DeckBack.Check => Math.Max(2, (int)Math.Round(band * 0.5)),
        DeckBack.Lace => Math.Max(3, (int)Math.Round(band * 0.55)),
        _ => 0,
    };

    // ---- Year One: a living gilt band, not a tiled pattern. A rainbow foil sheen turns under a light line and a
    // deep line, a wave of light runs round the beads, sparkles leave the band and drift off, and a star turns
    // on each pink corner boss. It is the one band that moves, so it has its own clock (GiltSpeed) and a
    // redraw rate (GiltFps); with motion Off the clock stands still (t = 0 on a fresh layer). Nothing in it blinks. ----

    /// <summary>Redraws a second while a Year One card is up (a layer's Dirty re-rasters the whole surface).</summary>
    public const double GiltFps = 30;

    /// <summary>How fast the band's clock runs: 0 with motion Off, half at Reduced, never above half under Gentle.</summary>
    public static double GiltSpeed(bool off, bool gentle, double level) => off ? 0 : Math.Min(Math.Clamp(level, 0, 1), gentle ? 0.5 : 1);

    /// <summary>Degrees the foil sheen has turned at <paramref name="t"/> seconds (a turn every 14 s).</summary>
    public static double GiltFoilDeg(double t) => t * 360 / 14 % 360;

    /// <summary>The wave of light on a bead at perimeter share <paramref name="u"/> (0..1 round the card): 0..1,
    /// three swells chasing round, a lap every 2.6 s.</summary>
    public static double GiltWave(double u, double t) => 0.5 + 0.5 * Math.Cos(2 * Math.PI * (u * 3 - t / 2.6));

    /// <summary>Sparkles on one card.</summary>
    public const int GiltSparks = 46;

    private static double Frac(double x) => x - Math.Floor(x);

    /// <summary>Sparkle <paramref name="i"/> at <paramref name="t"/>: where on the perimeter it was born (0..1),
    /// how far through its life it is (0..1), and its turn in radians. Each has its own pace and start, and a new
    /// place each life, so the sparkles never queue at the same spots.</summary>
    public static (double U, double Life, double Turn) GiltSpark(int i, double t)
    {
        double age = t / (2.4 + i % 5 * 0.45) + i * 0.381966;
        double u = Frac(i * 0.618034 + Math.Floor(age) * 0.2764 + 0.11);
        return (u, Frac(age), t * (i % 2 == 0 ? 1.4 : -1.1) + i);
    }

    /// <summary>How far a sparkle has drifted from the middle of the band, in bands (it starts just inside the
    /// band and leaves the card), its size in bands and its opacity 0..1, by its life.</summary>
    public static (double Out, double Size, double Alpha) GiltSparkPose(double life)
    {
        life = Math.Clamp(life, 0, 1);
        return (-0.15 + 2.9 * life * life, 0.82 - 0.36 * life, Math.Sin(Math.PI * Math.Sqrt(life)));
    }

    /// <summary>A point on the rectangle <paramref name="w"/> by <paramref name="h"/> inset by <paramref name="inset"/>,
    /// at perimeter share <paramref name="u"/> clockwise from the top left, with the outward normal.</summary>
    public static (double X, double Y, double Nx, double Ny) GiltPoint(double u, double w, double h, double inset)
    {
        double iw = Math.Max(1, w - 2 * inset), ih = Math.Max(1, h - 2 * inset), p = Frac(u) * 2 * (iw + ih);
        if (p < iw) return (inset + p, inset, 0, -1);
        p -= iw;
        if (p < ih) return (w - inset, inset + p, 1, 0);
        p -= ih;
        if (p < iw) return (w - inset - p, h - inset, 0, 1);
        p -= iw;
        return (inset, h - inset - p, -1, 0);
    }

    /// <summary>A bead's radius, and a corner boss's, as shares of the band.</summary>
    public const double GiltBeadShare = 0.19, GiltBossShare = 0.36;
}
