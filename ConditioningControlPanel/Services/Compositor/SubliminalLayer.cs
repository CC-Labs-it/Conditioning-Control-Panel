using ConditioningControlPanel.Looks;
using ConditioningControlPanel.Services.Looks;
using SkiaSharp;

namespace ConditioningControlPanel.Services.Compositor;

/// <summary>
/// Compositor twin of the subliminal flash cards. Mirrors the Avalonia port's SubliminalLayer
/// (queued items, per-item 50ms fade envelope, most-recent-wins render) plus the WPF
/// outlined-text construction the Avalonia head doesn't have yet: 8 border-color offset copies
/// under the main text, the SubliminalFont face (Arial Bold by default) at 120 DIP (BuildSubliminalContent parity).
///
/// Renders on the MAIN surface: subliminals stay visible in screen capture BY DESIGN (the
/// legacy windows deliberately set WDA_NONE); the awareness OCR skips the text via
/// <see cref="GetActiveTextRectsPx"/> instead. The focus-steal variant cannot come from the
/// click-through host and stays on the legacy per-screen windows.
///
/// SubliminalService owns ALL state and scheduling; each Flash hands this layer a fully
/// resolved card (colors, opacity, hold time, per-screen geometry).
/// </summary>
public sealed class SubliminalLayer : BaseLayer
{
    /// <summary>WPF AnimateSubliminal fade-in/out duration (50ms each side of the hold), the default a Flash
    /// with no fades of its own gets.</summary>
    private const double FadeMs = 50;
    /// <summary>Arial Bold 120 DIP (CreateTextBlock parity); multiplied by per-screen scale.</summary>
    private const float FontDip = 120f;
    /// <summary>Legacy OCR-rect padding (GetActiveTextScreenRects), in DIP.</summary>
    private const float OcrPadDip = 40f;

    /// <summary>WPF outline offsets in DIP (BuildSubliminalContent parity).</summary>
    private static readonly (float X, float Y)[] Offsets =
    {
        (-3, -3), (3, -3), (-3, 3), (3, 3),
        (0, -4), (0, 4), (-4, 0), (4, 0)
    };

    /// <summary>The WPF card's font (CreateTextBlock parity). Only ever the ACTUAL draw face for
    /// text Arial can render - see <see cref="Item.Runs"/> and bugs #615 / #717.</summary>
    private static readonly SKTypeface BoldArial =
        SKTypeface.FromFamilyName("Arial", SKFontStyle.Bold) ?? SKTypeface.Default;

    // ccp-bugs #1493: the card face follows AppSettings.SubliminalFont like the WPF windows do
    // (CreateTextBlock). Resolved faces are kept for the session: a picker holds a handful at most.
    private static readonly Dictionary<string, SKTypeface> _faces = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object _facesSync = new();

    /// <summary>
    /// The bold Skia face for a stored font picker value (<see cref="Helpers.FontPickerHelper"/>).
    /// Empty, unknown or uninstalled names fall back to Arial Bold, the WPF Resolve fallback.
    /// Skia hands back the default family for a name it cannot find, so a face whose family name
    /// does not match the request counts as missing.
    /// </summary>
    public static SKTypeface ResolveFace(string? name)
    {
        name = name?.Trim();
        if (!string.IsNullOrEmpty(name) && name.Contains(',')) name = name.Split(',')[0].Trim();
        if (string.IsNullOrEmpty(name) || string.Equals(name, "Arial", StringComparison.OrdinalIgnoreCase))
            return BoldArial;

        lock (_facesSync)
        {
            if (_faces.TryGetValue(name, out var cached)) return cached;

            SKTypeface? face = null;
            try
            {
                if (string.Equals(name, Helpers.FontPickerHelper.BundledFredoka, StringComparison.OrdinalIgnoreCase))
                {
                    var info = System.Windows.Application.GetResourceStream(
                        new Uri("pack://application:,,,/Fonts/Fredoka.ttf"));
                    if (info?.Stream != null)
                        using (var s = info.Stream) face = SKTypeface.FromStream(s);
                }
                else
                {
                    var match = SKTypeface.FromFamilyName(name, SKFontStyle.Bold);
                    // An icon font (Segoe MDL2 Assets...) maps no letters: every word drew as boxes.
                    if (match != null && string.Equals(match.FamilyName, name, StringComparison.OrdinalIgnoreCase)
                        && match.ContainsGlyph('A') && match.ContainsGlyph('a') && match.ContainsGlyph('e'))
                        face = match;
                }
            }
            catch (Exception ex)
            {
                App.Logger?.Debug("SubliminalLayer: font {N} failed, using Arial: {E}", name, ex.Message);
            }

            face ??= BoldArial;
            _faces[name] = face;
            return face;
        }
    }

    /// <summary>One screen's card geometry in virtual-desktop device px.</summary>
    public readonly struct Placement
    {
        public Placement(SKRectI boundsPx, float scale)
        {
            BoundsPx = boundsPx;
            Scale = scale <= 0 ? 1f : scale;
        }

        /// <summary>The screen's rectangle in world (virtual-desktop) device px.</summary>
        public SKRectI BoundsPx { get; }
        /// <summary>Physical px per DIP on this screen - DIP-tuned text metrics multiply by it.</summary>
        public float Scale { get; }
    }

    private sealed class Item
    {
        public string Text = "";
        /// <summary>Bugs #615 / #717: the text split into runs, each with the typeface that can
        /// actually DRAW it. Arial for Latin (unchanged appearance), a system fallback family for
        /// anything Arial lacks - CJK, Cyrillic, emoji - and a SEPARATE run per script, because a
        /// phrase like "♤雌畜人妖♤" has no single face that covers all of it. Resolved once at
        /// queue time and reused for BOTH the measure and the draw; measuring in one font and
        /// drawing in another would mis-centre the card and hand the awareness OCR the wrong
        /// skip rect.</summary>
        public GlyphFallback.TextRun[] Runs = Array.Empty<GlyphFallback.TextRun>();
        public SKColor Bg, TextColor, Border;
        public bool BgTransparent;
        public double TargetOpacity;
        public TimeSpan Total, Remaining;
        public Placement[] Placements = Array.Empty<Placement>();
        // Measured text extents per placement (device px), for the OCR skip rects and centring.
        public float[] TextWidthPx = Array.Empty<float>();
        public float[] TextHeightPx = Array.Empty<float>();
        /// <summary>Per-placement, per-run advance widths (device px) so the render tick never
        /// measures. Jagged: [placement][run].</summary>
        public float[][] RunWidthsPx = Array.Empty<float[]>();
        /// <summary>Per-placement baseline offset from the card's vertical centre (device px),
        /// derived from the metrics of every face in the line, not just the first.</summary>
        public float[] BaselineOffsetPx = Array.Empty<float>();

        /// <summary>The card's own fades (WPF storyboard parity: 50 ms each side unless the Flash named its own).</summary>
        public double FadeInMs = FadeMs, FadeOutMs = FadeMs;

        /// <summary>The worn word style (shop). Classic draws exactly the card above; any other
        /// style draws letter by letter from <see cref="Lines"/> (one per placement).</summary>
        public WordStyle Style;
        public WordMotion Motion;
        public WordFace? Look;
        public StyledLine[] Lines = Array.Empty<StyledLine>();

        /// <summary>0..1 fade envelope: ramp up over <see cref="FadeInMs"/>, hold, ramp down over <see cref="FadeOutMs"/>.</summary>
        public double Envelope()
        {
            var elapsedMs = (Total - Remaining).TotalMilliseconds;
            var remainingMs = Remaining.TotalMilliseconds;
            if (elapsedMs < FadeInMs) return Math.Clamp(elapsedMs / FadeInMs, 0.0, 1.0);
            if (remainingMs < FadeOutMs) return Math.Clamp(remainingMs / FadeOutMs, 0.0, 1.0);
            return 1.0;
        }
    }

    private readonly List<Item> _items = new();
    private readonly object _sync = new();

    // #853: a card is STATIC for its whole hold - only the 50ms fade ramps and a change of top
    // card move a pixel. Tracked as (drawn item, quantized alpha) so a queued subliminal stops
    // forcing the shared surface (pink tint + spiral with it) to re-raster at refresh rate.
    // volatile: Flash/Clear are callable from any thread, the engine reads this on the UI thread.
    private volatile bool _dirty = true;
    private Item? _lastDrawn;      // UI thread (Update) only
    private int _lastAlpha = -1;
    private long _lastKey;
    private readonly WordFrame _frame = new();   // under _sync
    // Reused paints, only touched under _sync (no per-frame allocations).
    private readonly SKPaint _bgPaint = new();
    private readonly SKPaint _layerPaint = new();
    private readonly SKPaint _textPaint = new()
    {
        IsAntialias = true,
        TextAlign = SKTextAlign.Center,
        Typeface = BoldArial
    };

    public SubliminalLayer(CompositorEngine engine) : base(engine) { }

    public override int ZIndex => CompositorLayers.Subliminal;

    public override bool WorldSpacePx => true;

    /// <summary>
    /// Queue a subliminal flash across the given screens. <paramref name="holdMs"/> is the hold
    /// time; the 50ms fades are added on top (WPF parity: fade-in + hold + fade-out storyboard).
    /// <paramref name="targetOpacity"/> scales the whole card (background AND text), 0..1 -
    /// exactly like the legacy whole-window Opacity animation. Safe from any thread.
    /// </summary>
    /// <param name="fadeInMs">The card's own fades; the WPF default is 50 ms each side of the hold.</param>
    public void Flash(IReadOnlyList<Placement> placements, string text,
        SKColor bg, SKColor textColor, SKColor border,
        bool bgTransparent, double targetOpacity, int holdMs, double fadeInMs = FadeMs, double fadeOutMs = FadeMs,
        SKTypeface? face = null, WordStyle style = WordStyle.Classic, WordMotion motion = WordMotion.Full)
    {
        if (string.IsNullOrWhiteSpace(text) || placements.Count == 0) return;
        fadeInMs = Math.Max(1, fadeInMs);
        fadeOutMs = Math.Max(1, fadeOutMs);

        // A worn word style brings its own face and colours (WordStyles, CCP.Core); its motion is
        // fitted inside the same fade + hold + fade, so the card stays up exactly as long.
        WordFace? look = null;
        if (style != WordStyle.Classic)
        {
            look = WordStyles.FaceOf(style);
            text = WordStyles.TextFor(style, text);
            face = WordStyleSkia.FaceFor(look, face ?? BoldArial);
            if (look.Colour is uint c) textColor = WordStyleSkia.Colour(c);
            if (look.Border is uint b) border = WordStyleSkia.Colour(b);
        }

        var runs = GlyphFallback.Split(text, face ?? BoldArial, SKFontStyle.Bold);
        if (runs.Length == 0) return;

        var item = new Item
        {
            Text = text,
            // #615/#717: split into draw faces BEFORE measuring (memoised per phrase inside).
            Runs = runs,
            Bg = bg,
            TextColor = textColor,
            Border = border,
            BgTransparent = bgTransparent,
            TargetOpacity = Math.Clamp(targetOpacity, 0.0, 1.0),
            FadeInMs = fadeInMs,
            FadeOutMs = fadeOutMs,
            Total = TimeSpan.FromMilliseconds(holdMs + fadeInMs + fadeOutMs),
            Placements = new Placement[placements.Count],
            TextWidthPx = new float[placements.Count],
            TextHeightPx = new float[placements.Count],
            RunWidthsPx = new float[placements.Count][],
            BaselineOffsetPx = new float[placements.Count],
            Style = style,
            Motion = motion,
            Look = look,
            Lines = look == null ? Array.Empty<StyledLine>() : new StyledLine[placements.Count]
        };
        item.Remaining = item.Total;

        lock (_sync)
        {
            for (int i = 0; i < placements.Count; i++)
            {
                item.Placements[i] = placements[i];
                _textPaint.TextSize = FontDip * placements[i].Scale;
                // #615/#717: measure with the faces we will draw with, and take the vertical
                // extents across ALL of them (a CJK fallback face is not metric-compatible with
                // Arial, so centring on Arial's metrics alone would sit the card off-centre).
                var widths = new float[runs.Length];
                item.RunWidthsPx[i] = widths;
                item.TextWidthPx[i] = GlyphFallback.Measure(runs, _textPaint, widths,
                    out var ascent, out var descent);
                item.TextHeightPx[i] = descent - ascent;
                item.BaselineOffsetPx[i] = -(ascent + descent) / 2f;
                if (look != null)
                {
                    var line = StyledLine.Build(text, face ?? BoldArial, look.Bold ? SKFontStyle.Bold : SKFontStyle.Normal,
                        (float)(FontDip * placements[i].Scale * look.Size));
                    item.Lines[i] = line;
                    var (reach, riseEm) = WordStyles.Reach(style);
                    item.TextWidthPx[i] = (float)(line.Width * reach);
                    item.TextHeightPx[i] = (float)((line.Descent - line.Ascent) * reach + riseEm * 2 * line.Size);
                    item.BaselineOffsetPx[i] = -(line.Ascent + line.Descent) / 2f;
                }
            }
            _items.Add(item);
            _dirty = true;        // new top card: paint it on the very next tick
        }
        SetActive(true);
    }

    /// <summary>Drop every live card (service Stop / mid-run flag flip). Safe from any thread.</summary>
    public void Clear()
    {
        lock (_sync) { _items.Clear(); _dirty = true; }
        SetActive(false);
    }

    public override bool Dirty => _dirty;
    public override void ClearDirty() => _dirty = false;

    /// <summary>
    /// Padded virtual-desktop px rects of the currently DRAWN text (the most recent card, the
    /// only one <see cref="Render"/> shows), for the awareness OCR to skip - same contract as
    /// the legacy GetActiveTextScreenRects window walk. Empty when nothing is visibly flashing.
    /// </summary>
    public System.Drawing.Rectangle[] GetActiveTextRectsPx()
    {
        lock (_sync)
        {
            if (_items.Count == 0) return Array.Empty<System.Drawing.Rectangle>();
            var item = _items[^1];
            if (item.TargetOpacity * item.Envelope() <= 0.01)
                return Array.Empty<System.Drawing.Rectangle>();

            var rects = new System.Drawing.Rectangle[item.Placements.Length];
            for (int i = 0; i < item.Placements.Length; i++)
            {
                var p = item.Placements[i];
                // Text bounds + the 4-DIP max outline offset, then the legacy 40-DIP OCR pad.
                var halfW = item.TextWidthPx[i] / 2f + (4f + OcrPadDip) * p.Scale;
                var halfH = item.TextHeightPx[i] / 2f + (4f + OcrPadDip) * p.Scale;
                var cx = p.BoundsPx.MidX;
                var cy = p.BoundsPx.MidY;
                rects[i] = new System.Drawing.Rectangle(
                    (int)Math.Floor(cx - halfW), (int)Math.Floor(cy - halfH),
                    (int)Math.Ceiling(halfW * 2), (int)Math.Ceiling(halfH * 2));
            }
            return rects;
        }
    }

    public override void Update(TimeSpan delta)
    {
        lock (_sync)
        {
            for (int i = _items.Count - 1; i >= 0; i--)
            {
                _items[i].Remaining -= delta;
                if (_items[i].Remaining <= TimeSpan.Zero)
                    _items.RemoveAt(i);
            }

            // #853: derive dirt from what Render will actually DRAW - the most recent card and its
            // quantized alpha - rather than from "time passed". Through the hold the envelope is
            // flat at 1.0, so the alpha byte doesn't move and the surface is left alone; the fades
            // and any card swap still repaint. Comparing state (not signalling events) is what
            // makes a stuck-clean card impossible: a missed edge self-heals on the next tick.
            var top = _items.Count > 0 ? _items[^1] : null;
            int alpha = top == null ? -1
                : (int)Math.Clamp(top.TargetOpacity * top.Envelope() * 255, 0, 255);
            // A styled card moves through its life: repaint when its frame changes, not every tick.
            long key = 0;
            if (top != null && top.Look != null)
            {
                Fill(top);
                key = _frame.Key();
            }
            if (!ReferenceEquals(top, _lastDrawn) || alpha != _lastAlpha || key != _lastKey)
            {
                _lastDrawn = top;
                _lastAlpha = alpha;
                _lastKey = key;
                _dirty = true;
            }

            if (_items.Count == 0)
                SetActive(false);
        }
    }

    private void Fill(Item item)
        => WordStyles.Fill(item.Style, item.Lines.Length > 0 ? item.Lines[0].Count : 0,
            (item.Total - item.Remaining).TotalSeconds, item.Total.TotalSeconds, item.Motion, _frame);

    /// <summary>
    /// One screen of a styled card: echo ghosts, then each letter with the card's outline copies
    /// under its fill, at its frame place, centred on the screen like the classic card. Static so
    /// the stills test draws exactly this.
    /// </summary>
    internal static void DrawStyledCard(SKCanvas canvas, SKRectI screen, float scale, StyledLine line, WordFace look,
        WordFrame f, SKColor text, SKColor border, double alpha, SKPaint paint, SKPaint layer)
    {
        float cx = screen.MidX, cy = screen.MidY;
        float left = cx - line.Width / 2f, baseline = cy - (line.Ascent + line.Descent) / 2f;
        canvas.Save();
        if (look.Tilt != 0) canvas.RotateDegrees((float)look.Tilt, cx, cy);
        WordStyleSkia.DrawGhosts(canvas, line, left, baseline, cx, cy, f, text, paint, alpha);
        WordStyleSkia.DrawLetters(canvas, line, left, baseline, f, look, text, border, Offsets, scale, alpha, paint, layer);
        WordStyleSkia.DrawCursor(canvas, line, left, baseline, f, text, paint, alpha);
        canvas.Restore();
    }

    public override void Render(SKCanvas canvas, SKRectI boundsPx, double dpiScale, TimeSpan elapsed)
    {
        lock (_sync)
        {
            if (_items.Count == 0) return;

            // Most recent card wins (legacy parity: a new show replaces the previous outright).
            var item = _items[^1];
            var alphaScale = item.TargetOpacity * item.Envelope();
            if (alphaScale <= 0) return;
            var alpha = (byte)Math.Clamp(alphaScale * 255, 0, 255);
            if (item.Look != null) Fill(item);

            for (int i = 0; i < item.Placements.Length; i++)
            {
                var p = item.Placements[i];
                if (!p.BoundsPx.IntersectsWith(boundsPx)) continue;   // cull to this monitor

                if (!item.BgTransparent)
                {
                    // Legacy card bg is fully opaque, scaled only by the window opacity.
                    _bgPaint.Color = item.Bg.WithAlpha(alpha);
                    canvas.DrawRect(p.BoundsPx, _bgPaint);
                }

                if (item.Look != null)
                {
                    DrawStyledCard(canvas, p.BoundsPx, p.Scale, item.Lines[i], item.Look, _frame,
                        item.TextColor, item.Border, alphaScale, _textPaint, _layerPaint);
                    continue;
                }

                // #615/#717: the same faces and advances the card was measured with - metrics AND
                // glyphs must agree, or the line mis-centres and the OCR skip rect is wrong.
                _textPaint.TextSize = FontDip * p.Scale;
                var cx = p.BoundsPx.MidX;
                var baseline = p.BoundsPx.MidY + item.BaselineOffsetPx[i];
                var widths = item.RunWidthsPx[i];
                var total = item.TextWidthPx[i];

                // #615 caveat: a COLOUR emoji glyph (Segoe UI Emoji) paints its own colours and
                // ignores the paint colour, so these 8 border copies come out as full-colour
                // duplicates at +-3-4 DIP rather than an outline. At 120 DIP that reads as a
                // slight thickening behind the glyph, so it is left as-is for parity; monochrome
                // text (everything else, including CJK) outlines exactly as before.
                _textPaint.Color = item.Border.WithAlpha(alpha);
                foreach (var (ox, oy) in Offsets)
                    GlyphFallback.DrawCentered(canvas, item.Runs, cx + ox * p.Scale,
                        baseline + oy * p.Scale, _textPaint, widths, total);

                _textPaint.Color = item.TextColor.WithAlpha(alpha);
                GlyphFallback.DrawCentered(canvas, item.Runs, cx, baseline, _textPaint, widths, total);
            }
        }
    }
}
