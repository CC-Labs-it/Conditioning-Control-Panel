using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Flash;
using ConditioningControlPanel.Services.Super.Draw;
using ConditioningControlPanel.SuperCore;
using Serilog;
using SkiaSharp;
using GentleVisuals = ConditioningControlPanel.Services.Safety.GentleVisuals;

namespace ConditioningControlPanel.Avalonia.Views.Overlays
{
    /// <summary>
    /// The shop looks a Deck card wears (WPF FlashLayer.cs:413-423, 655-661, 719-783, 1069-1132, 1165-1240; rules in
    /// Core <see cref="DeckLooks"/>, <see cref="DeckWhisper"/>, <see cref="DeckSpiralBack"/>, picture in Core
    /// <see cref="DeckLookDraw"/>): the bought card frame round every card (Ink, Check, Lace, the Year One band and its
    /// sparkles), and the "words behind the card" spiral back with the player's own phrase coming at the viewer. What is
    /// worn is <see cref="DeckLookChoice"/>; nothing worn draws nothing, so the stock card is exactly today's.
    /// </summary>
    internal sealed partial class FlashOverlayWindow
    {
        /// <summary>WPF FlashItem.DeckBackNext: this flip turns to the spiral back, not to a new picture.</summary>
        internal bool DeckBackNext { get; private set; }
        /// <summary>WPF FlashItem.DeckOnBack: the card shows its spiral back (the picture stays for a give-up).</summary>
        internal bool DeckOnBack { get; private set; }
        internal string? WhisperText { get; private set; }
        internal string[]? WhisperLines { get; private set; }
        internal float WhisperHue { get; private set; } = 320;
        internal LoomSpec? DeckSpiralSpec { get; private set; }
        internal uint DeckSpiralGround { get; private set; }
        internal double DeckSpiralTurn { get; private set; }

        /// <summary>The face layer (inside the picture's clip, under the sheen and cracks) and the Year One sparkle layer
        /// (on the card, past its clip). Test seams.</summary>
        internal DeckLookLayer? DeckLookFace { get; private set; }
        internal DeckLookLayer? DeckLookSparks { get; private set; }
        private Thickness? _creditMargin;

        /// <summary>The worn look's layers go on with the card (WPF draws them inside the card's pose).</summary>
        private void AttachDeckLook()
        {
            DeckLookFace = new DeckLookLayer(this, sparks: false);
            DeckLookSparks = new DeckLookLayer(this, sparks: true);
            _picture.Children.Insert(_picture.Children.IndexOf(_image) + 1, DeckLookFace);
            _card.Children.Insert(_card.Children.IndexOf(_picture) + 1, DeckLookSparks);
            SyncCreditToLook();
        }

        /// <summary>The picture's fit in the card's own DIPs, and its corner (the clip <see cref="ClipCorners"/> sets): the whole
        /// card while it is a card (WPF FlashLayer.cs:646, its face fills it, so a worn frame follows each new shape).</summary>
        internal (Rect Fit, double Radius) DeckLookBox()
        {
            if (_image.Source is not { } src || _image.Bounds.Width <= 0 || _image.Bounds.Height <= 0) return (default, 0);
            var box = _image.Bounds.Size;
            var fit = Deck != null ? box : Stretch.Uniform.CalculateSize(box, src.Size);
            var r = CornerRadiusDip <= 0 ? 0 : Math.Min(CornerRadiusDip, Math.Min(fit.Width, fit.Height) / 2);
            return (new Rect((box.Width - fit.Width) / 2, (box.Height - fit.Height) / 2, fit.Width, fit.Height), r);
        }

        internal double LookScale => DesktopScaling > 0 ? DesktopScaling : 1;

        /// <summary>WPF FlashService.DeckPress + FlashLayer.PrepareDeckBack (:1177): with the look worn and the card showing
        /// a picture, this flip turns to the spiral back; a new spiral and phrase are rolled now, so the face is ready at
        /// the edge. False: the flip fetches a picture as usual.</summary>
        internal bool PrepareDeckBack()
        {
            DeckBackNext = false;
            if (Deck == null || DeckOnBack || !DeckLookChoice.Whisper || DeckLookFace == null) return false;
            try { RollBack(CoreSettings.Current.SubliminalPool, AccentRgb(), FlashOverlay.Rng); }
            catch (Exception ex) { Log.Debug("Deck spiral back: {E}", ex.Message); return false; }
            DeckBackNext = true;
            return true;
        }

        // WPF FlashLayer.cs:1165-1170: the back is worked out small and stretched (SKIA STRETCH TRAP: Bgra8888, Low), rolled
        // once per flip to the back, never per frame. One generator for every card.
        internal const int BackSpiralPx = 320;
        private static LoomSpiral? _backLoom;
        private static byte[]? _backPx;

        /// <summary>WPF FlashLayer.RollBack (:1188): the back's spiral into the face layer's own small bitmap, and its phrase.</summary>
        internal void RollBack(IEnumerable<KeyValuePair<string, bool>>? pool, uint accentRgb, Random rng)
        {
            var spec = DeckSpiralBack.Roll(rng, accentRgb, DeckSpiralSpec);
            _backLoom ??= new LoomSpiral(BackSpiralPx);
            _backPx ??= new byte[BackSpiralPx * BackSpiralPx * 4];
            _backLoom.Clear();
            _backLoom.Add(spec, 0, 0, 1);
            uint ground = DeckSpiralBack.Ground(accentRgb);
            _backLoom.CopyToBgraOver(_backPx, ground & 0xFFFFFF);
            DeckLookFace?.SetSpiral(_backPx, BackSpiralPx);
            DeckSpiralSpec = spec;
            DeckSpiralGround = ground;
            DeckSpiralTurn = rng.NextDouble() * Math.PI * 2;
            var phrase = DeckWhisper.Pick(pool, WhisperText, rng, DeckSpiralBack.MaxChars, lower: false);
            WhisperText = phrase;
            WhisperLines = phrase != null ? DeckSpiralBack.Lines(phrase) : null;
            WhisperHue = (float)(270 + rng.NextDouble() * 65);   // the slot's house flavour, pink to purple
        }

        /// <summary>WPF FlashLayer.AccentRgb: the mod's accent, else hot pink.</summary>
        private static uint AccentRgb()
        {
            try
            {
                if (App.Mods is { } mods) { var (r, g, b) = mods.GetAccentColorRgb(); return ((uint)r << 16) | ((uint)g << 8) | b; }
            }
            catch { }
            return 0xFF69B4;
        }

        /// <summary>WPF FlashLayer.StepDeck :1079-1088: edge-on, the back turns into view (the picture stays for the next
        /// flip's fall-back). True when it did.</summary>
        private bool SwapToBack(FlickerDeckState deck, MotionLevel level)
        {
            if (!DeckBackNext) return false;
            DeckBackNext = false;
            DeckOnBack = true;
            DeckSparks = SwapPuff(deck, level);
            BuildSparkLayer();
            SyncCreditToLook();
            DeckLookFace?.InvalidateVisual();
            return true;
        }

        /// <summary>A new picture or a give-up: the card is on its picture again.</summary>
        private void LeaveBack()
        {
            DeckBackNext = false;
            if (!DeckOnBack) return;
            DeckOnBack = false;
            SyncCreditToLook();
            DeckLookFace?.InvalidateVisual();
        }

        /// <summary>WPF FlashLayer.StepBack (:1221) and the Year One clock (:411): the back turns slowly while it shows and
        /// keeps drawing while its phrase is up; taking the look off turns the card to its picture; a worn band redraws on
        /// the shared gilt clock.</summary>
        private void StepDeckLook(double dt, MotionLevel level, bool giltFrame)
        {
            if (DeckLookFace == null) return;
            var back = DeckLookChoice.Back;
            if (back != DeckLookFace.DrawnBack) { DeckLookFace.InvalidateVisual(); SyncCreditToLook(); }   // a frame put on or taken off shows at once
            if (giltFrame && back == DeckBack.YearOne) { DeckLookFace.InvalidateVisual(); DeckLookSparks?.InvalidateVisual(); }
            else if (DeckLookSparks?.DrawnBack == DeckBack.YearOne && back != DeckBack.YearOne) DeckLookSparks.InvalidateVisual();
            if (!DeckOnBack) return;
            if (!DeckLookChoice.Whisper) { LeaveBack(); return; }
            var gentle = GentleVisuals.On;
            var rate = DeckSpiralBack.TurnRate(level == MotionLevel.Off, gentle, level == MotionLevel.Reduced ? 0.5 : 1.0);
            var redraw = false;
            if (rate > 0) { DeckSpiralTurn += rate * dt; redraw = true; }
            if (WhisperLines != null && Deck is { } deck && deck.SinceSwap < DeckSpiralBack.Life(level == MotionLevel.Off, gentle)) redraw = true;
            if (redraw) DeckLookFace.InvalidateVisual();
        }

        /// <summary>WPF FlashLayer.cs:752-757, 780: the "via Scrolller" mark keeps inside a worn band and is not on the back.</summary>
        private void SyncCreditToLook()
        {
            if (CreditMark is not { } mark) return;
            _creditMargin ??= mark.Margin;
            var m = _creditMargin.Value;
            var (fit, _) = DeckLookBox();
            var band = Deck != null && DeckLooks.FrameShows(DeckLookChoice.Back)
                ? DeckLooks.FrameBand(fit.Width * LookScale, fit.Height * LookScale) / LookScale : 0;
            mark.Margin = new Thickness(m.Left + band, m.Top + band, m.Right + band, m.Bottom + band);
            if (Exit == null) mark.IsVisible = !DeckOnBack && mark.Shown;   // a local face after a flip wears no mark
        }

        /// <summary>The card is a plain flash again (the switch went off): no back, no look layers drawn.</summary>
        private void ClearDeckLook()
        {
            DeckBackNext = false;
            DeckOnBack = false;
            DeckLookFace?.InvalidateVisual();
            DeckLookSparks?.InvalidateVisual();
            SyncCreditToLook();
        }
    }

    /// <summary>
    /// One Deck card's worn look, drawn with Core <see cref="DeckLookDraw"/> on the render thread. The face layer sits on
    /// the picture (inside its rounded clip): the spiral back with its phrase when the card shows its back, then the worn
    /// frame. The sparkle layer sits on the card past the clip: the Year One sparkles that leave the band. Each draw is
    /// a snapshot taken on the UI thread; the Skia objects belong to this layer and are touched only under its own lock
    /// (held for one card's draw, never for anything the UI thread waits on).
    /// </summary>
    internal sealed class DeckLookLayer : Control
    {
        private readonly FlashOverlayWindow _owner;
        private readonly bool _sparks;
        private readonly object _gate = new();
        private DeckLookDraw? _draw;
        private SKBitmap? _spiral;
        private SpiralBackCache? _cache;
        private bool _gone;

        /// <summary>The look the last draw was taken for (UI thread).</summary>
        internal DeckBack DrawnBack { get; private set; }
        /// <summary>Tests: the last snapshot showed the back, and drew a frame band of this many pixels.</summary>
        internal bool DrewBack { get; private set; }
        internal float DrewBandPx { get; private set; }

        /// <summary>--render-all (RenderProof): the face layer of the sample Deck card (FlashOverlayWindow.DeckSample, two
        /// flips in, never shown). It paints what the profile wears: with no bought look worn the stock card draws nothing
        /// here (WPF FlashLayer.cs:747-757), and the whole worn card is the FlashDeckCard still.</summary>
        internal DeckLookLayer() : this(FlashOverlayWindow.DeckSample(), sparks: false) { }

        internal DeckLookLayer(FlashOverlayWindow owner, bool sparks)
        {
            _owner = owner;
            _sparks = sparks;
            IsHitTestVisible = false;
        }

        /// <summary>UI thread: the rolled spiral's pixels (Bgra8888, premultiplied, opaque) into the layer's own bitmap.</summary>
        internal void SetSpiral(byte[] bgra, int size)
        {
            lock (_gate)
            {
                if (_gone) return;
                _spiral ??= new SKBitmap(new SKImageInfo(size, size, SKColorType.Bgra8888, SKAlphaType.Premul));
                System.Runtime.InteropServices.Marshal.Copy(bgra, 0, _spiral.GetPixels(), Math.Min(bgra.Length, _spiral.ByteCount));
                _spiral.NotifyPixelsChanged();
                _cache?.Invalidate();   // same bitmap, new pixels: the half-size back draws again
            }
            InvalidateVisual();
        }

        /// <summary>What one draw paints. <see cref="Part"/> Under is the spiral back (and its phrase), Over is the turn's
        /// shade and the worn frame, Sparks the Year One sparkles; the motion-Off old face goes between Under and Over.</summary>
        private enum Part { Under, Over, Sparks }

        private readonly record struct Shot(
            Part Part, DeckBack Back, SKRect Card, float RadiusPx, float Scale, double GiltT, bool Gentle,
            byte BackAlpha, uint Ground, double Turn, string[]? Lines, BackWordPose Word, float Hue,
            double Shade, bool FarRight, byte FrameAlpha);

        /// <summary>Tests: the last face draw's turn shade (0 = none), the motion-Off old face's opacity (0 = none),
        /// the faded back's alpha (0 = none) and the frame's alpha.</summary>
        internal double DrewShade { get; private set; }
        internal double DrewOldFace { get; private set; }
        internal byte DrewFadedBack { get; private set; }
        internal byte DrewFrameAlpha { get; private set; }

        public override void Render(DrawingContext context)
        {
            var w = _owner;
            var back = w.Deck != null ? DeckLookChoice.Back : DeckBack.Plain;
            DrawnBack = back;
            (DrewShade, DrewOldFace, DrewFadedBack, DrewFrameAlpha) = (0, 0, 0, 0);
            // WPF FlashLayer.cs:647-663: a card still flying out of its bubble is the bubble's circle opening to the card,
            // its picture cropped to fill, and a worn frame grows in with it (it follows the morphing corner).
            var entering = w.EntranceProgress < 1;
            var (fit, radius) = entering ? w.EntranceBox() : w.DeckLookBox();
            if (fit.Width <= 0 || w.Deck is not { } deck) { DrewBack = false; DrewBandPx = 0; return; }
            float k = (float)w.LookScale;
            var card = new SKRect((float)(fit.X * k), (float)(fit.Y * k), (float)(fit.Right * k), (float)(fit.Bottom * k));
            var level = FlashOverlayWindow.DeckLevel;
            var gentle = GentleVisuals.On;
            var giltT = FlashOverlay.GiltClock;
            if (_sparks)
            {
                // WPF :782: the Year One sparkles, never during a leave nor while the card flies in.
                if (entering || back != DeckBack.YearOne || w.Exit != null) { DrewBandPx = 0; return; }
                // The sparkles drift up to about three bands off the card: their draw claims that much room.
                context.Custom(new Op(this, new Rect(Bounds.Size).Inflate(DeckLooks.FrameMaxPx * 3.2 / k),
                    new Shot(Part.Sparks, back, card, 0, k, giltT, gentle, 0, 0, 0, null, default, 0, 0, false, 255)));
                return;
            }
            var bounds = new Rect(Bounds.Size);
            var frames = DeckLooks.FrameShows(back);
            DrewBandPx = frames ? (float)DeckLooks.FrameBand(card.Width, card.Height) : 0;
            if (entering)
            {
                DrewBack = false;
                if (!frames) return;
                var a = (byte)Math.Clamp(255 * w.EntranceProgress, 0, 255);
                DrewFrameAlpha = a;
                context.Custom(new Op(this, bounds,
                    new Shot(Part.Over, back, card, (float)(radius * k), k, giltT, gentle, 0, 0, 0, null, default, 0, 0, false, a)));
                return;
            }
            var onBack = w.DeckOnBack && DeckLookChoice.Whisper;
            DrewBack = onBack;
            // WPF FlashLayer.cs:730-746: motion Off, the old face (or the back) fades out over the new one.
            var oa = w.DeckFading && w.Exit == null
                ? global::ConditioningControlPanel.SuperCore.DeckTurn.FadeOut(deck.SinceSwap, gentle) : 0;
            byte backAlpha = 0;
            var lines = (string[]?)null;
            BackWordPose word = default;
            if (onBack)
            {
                backAlpha = 255;
                lines = w.Exit == null ? w.WhisperLines : null;
                if (lines != null)
                    word = DeckSpiralBack.Word(deck.SinceSwap, level == MotionLevel.Reduced ? 0.5 : 1.0, level == MotionLevel.Off, gentle);
            }
            else if (w.DeckFadeFromBack && oa > 0)
                DrewFadedBack = backAlpha = (byte)Math.Clamp(oa * 255, 0, 255);   // the back fades out over the new picture, no phrase
            if (backAlpha > 0)
                context.Custom(new Op(this, bounds, new Shot(Part.Under, back, card, (float)(radius * k), k, giltT, gentle,
                    backAlpha, w.DeckSpiralGround, w.DeckSpiralTurn, lines, word, w.WhisperHue, 0, false, 255)));
            if (oa > 0 && !(w.DeckFadeFromBack && !onBack))
            {
                var old = w.DeckFadeFromFront && onBack ? w.Picture as IImage : w.DeckFadeFace;
                if (old != null && CoverSourceOf(old, fit.Size) is { Width: > 0 } src)
                {
                    DrewOldFace = oa;
                    using (context.PushOpacity(oa)) context.DrawImage(old, src, fit);
                }
            }
            // WPF FlashLayer.cs:747-757: the turn's shade on the face, then the worn frame over it.
            var shade = w.DeckShade > 0.004 && w.Exit == null ? w.DeckShade : 0;
            DrewShade = shade;
            if (shade <= 0 && !frames) return;   // the stock card at rest: nothing drawn at all
            if (frames) DrewFrameAlpha = 255;
            context.Custom(new Op(this, bounds, new Shot(Part.Over, back, card, (float)(radius * k), k, giltT, gentle,
                0, 0, 0, null, default, 0, shade, w.DeckShadeFarRight, 255)));
        }

        private static Rect CoverSourceOf(IImage image, Size dst) => FlashOverlayWindow.CoverSource(image.Size, dst);

        /// <summary>Set while the card moves to the stage: its drawing resources stay.</summary>
        internal bool Moving;

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnDetachedFromVisualTree(e);
            if (Moving) return;   // the card only changes windows (LeaveOnStage)
            lock (_gate)
            {
                if (_gone) return;
                _gone = true;
                _draw?.Dispose(); _draw = null;
                _cache?.Dispose(); _cache = null;
                _spiral?.Dispose(); _spiral = null;
            }
        }

        /// <summary>Render thread (or a test's own canvas): one card's look, in device pixels.</summary>
        private void Draw(SKCanvas canvas, in Shot s)
        {
            lock (_gate)
            {
                if (_gone) return;
                var draw = _draw ??= new DeckLookDraw();
                int save = canvas.Save();
                try
                {
                    canvas.Scale(1 / s.Scale);   // DeckLooks sizes its band in pixels, as WPF's world-pixel layer does
                    switch (s.Part)
                    {
                        case Part.Sparks:
                            draw.DrawGiltSparks(canvas, s.Card, 255, s.GiltT);
                            return;
                        case Part.Under:
                            if (_spiral == null) return;
                            draw.DrawSpiralBack(canvas, s.Card, _spiral, s.Ground, s.Turn, s.BackAlpha, _cache ??= new SpiralBackCache());
                            if (s.Lines != null) draw.DrawBackWord(canvas, s.Card, s.Lines, s.Word, s.Hue, s.BackAlpha);
                            return;
                    }
                    if (s.Shade > 0.004) draw.DrawShade(canvas, s.Card, s.Shade, s.FarRight, 255);
                    if (DeckLooks.FrameShows(s.Back))
                        draw.DrawFrame(canvas, s.Card, s.RadiusPx, s.Back, s.FrameAlpha, s.GiltT, s.Gentle);
                }
                finally { canvas.RestoreToCount(save); }
            }
        }

        private sealed class Op : ICustomDrawOperation
        {
            private readonly DeckLookLayer _owner;
            private readonly Shot _shot;
            public Op(DeckLookLayer owner, Rect bounds, Shot shot) { _owner = owner; Bounds = bounds; _shot = shot; }
            public Rect Bounds { get; }
            public bool HitTest(Point p) => false;
            public bool Equals(ICustomDrawOperation? other) => false;
            public void Dispose() { }

            public void Render(ImmediateDrawingContext context)
            {
                var lease = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
                if (lease == null) return;
                using var leased = lease.Lease(); global::ConditioningControlPanel.Avalonia.Platform.GpuSweep.Tick(leased.GrContext);
                try { _owner.Draw(leased.SkCanvas, _shot); }
                catch (Exception ex) { Log.Debug("Deck look: draw failed: {E}", ex.Message); }
            }
        }
    }
}
