using System;
using Avalonia;
using Avalonia.Media.Imaging;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Flash;
using ConditioningControlPanel.SuperCore;

namespace ConditioningControlPanel.Avalonia.Views.Overlays
{
    /// <summary>
    /// The Deck card takes each new picture's shape (WPF FlashLayer.Reshape :1135-1163, the eased draw :581-595, the
    /// rules Core <see cref="DeckCardFit"/>): the same area, the new picture's aspect, about the same centre, kept on its
    /// monitor. The click box (the window, its input rect and <see cref="FlashOverlay.Active"/>) moves at once; the card
    /// eases from the old shape over the opening half of the flip, or over the cross-fade with motion Off (longer under
    /// Gentle visuals). A moving card keeps its own centre (its path owns it), a still one eases there too. WPF's item
    /// rect carries the glow inset, so the fit here works on the picture plus its glow, as WPF's does.
    /// </summary>
    internal sealed partial class FlashOverlayWindow
    {
        /// <summary>WPF FlashItem.DeckShapeFrom: the shape the card eases out of (world px, glow included), null at rest.</summary>
        internal CardBox? DeckShapeFrom { get; private set; }
        /// <summary>WPF FlashItem.DeckShapeSpan: how long the ease runs (seconds).</summary>
        internal double DeckShapeSpan { get; private set; }
        /// <summary>WPF FlashItem.DeckBounds: the monitor the card stays on (world px; empty = none known).</summary>
        internal PixelRect DeckBounds { get; set; }
        /// <summary>The card's margin at rest, while an ease moves the card inside its window.</summary>
        private Thickness _deckRest;

        /// <summary>The room round a card for its lift (x1.1 and 10% up), wobble, peek, shadow and puff (px).</summary>
        internal static int DeckRoomPx(double width, double height) => (int)Math.Ceiling(Math.Max(width, height) * 0.25) + 32;

        private int DeckGlowPx => GlowPadPx - DeckPadPx;
        private double DeckScaling => DesktopScaling > 0 ? DesktopScaling : 1;

        private int ActiveIndex()
        {
            var active = FlashOverlay.Active;
            for (var i = 0; i < active.Count; i++) if (active[i].Window == this) return i;
            return -1;
        }

        private FlashMotionState? DeckMotion()
        {
            var drifting = FlashOverlay.Drifting;
            for (var i = 0; i < drifting.Count; i++) if (drifting[i].Window == this) return drifting[i].Motion;
            return null;
        }

        /// <summary>WPF FlashLayer.Reshape (:1140): the new face <paramref name="picture"/> reshapes the card.</summary>
        private void ReshapeDeck(Bitmap picture, bool off)
        {
            var size = picture.PixelSize;
            if (size.Width <= 0 || size.Height <= 0) return;
            var i = ActiveIndex();
            if (i < 0) return;
            var rect = FlashOverlay.Active[i].Rect;
            var g = DeckGlowPx;
            var from = new CardBox(rect.X - g, rect.Y - g, rect.Width + 2 * g, rect.Height + 2 * g);
            var b = DeckBounds;
            var to = DeckCardFit.Refit(from, g, size.Width / (double)size.Height, new CardBox(b.X, b.Y, b.Width, b.Height));
            if (Math.Abs(to.W - from.W) < 1 && Math.Abs(to.H - from.H) < 1 && Math.Abs(to.X - from.X) < 1 && Math.Abs(to.Y - from.Y) < 1)
                return;
            if (DeckShapeFrom == null) _deckRest = _card.Margin;
            DeckShapeFrom = from;
            DeckShapeSpan = off
                ? DeckTurn.FadeLength(ConditioningControlPanel.Services.Safety.GentleVisuals.On)
                : FlickerDeck.FlipSec / 2;
            double pw = to.W - 2 * g, ph = to.H - 2 * g;
            var m = DeckMotion();
            var moving = m is { Style: not FlashMotionStyle.Still };
            PixelRect now;
            if (moving)
            {
                // A moving card keeps its path: its media size changes about its own centre.
                double cx = m!.X + m.W / 2, cy = m.Y + m.H / 2;
                m.MediaW = pw; m.MediaH = ph;
                if (m.Style != FlashMotionStyle.Pendulum) { m.W = pw; m.H = ph; m.X = cx - pw / 2; m.Y = cy - ph / 2; }
                now = new PixelRect((int)Math.Round(m.X), (int)Math.Round(m.Y), (int)Math.Ceiling(m.W), (int)Math.Ceiling(m.H));
            }
            else now = new PixelRect((int)Math.Round(to.X + g), (int)Math.Round(to.Y + g), (int)Math.Round(pw), (int)Math.Round(ph));

            // WPF draws on one full-screen layer; this card is a window, so it keeps room for the old shape while it eases.
            var fp = new CardBox(from.X + g, from.Y + g, from.W - 2 * g, from.H - 2 * g);
            double over = moving
                ? Math.Max(fp.W - pw, fp.H - ph) / 2
                : Math.Max(Math.Max(now.X - fp.X, fp.X + fp.W - now.Right), Math.Max(now.Y - fp.Y, fp.Y + fp.H - now.Bottom));
            var room = DeckRoomPx(pw, ph) + (int)Math.Ceiling(Math.Max(0, over));
            if (room > DeckPadPx)
            {
                var d = room - DeckPadPx;
                var dip = d / DeckScaling;
                DeckPadPx = room;
                GlowPadPx += d;
                _deckRest = new Thickness(_deckRest.Left + dip, _deckRest.Top + dip, _deckRest.Right + dip, _deckRest.Bottom + dip);
            }
            if (m is { Style: FlashMotionStyle.Pendulum })
            {
                _card.Margin = _deckRest;
                ApplyMotion(m);   // the swing box, the eased media and the clickable part
                return;
            }
            FlashOverlay.Active[i] = (this, now);
            var k = DeckScaling;
            Width = now.Width / k + 2 * GlowPadPx / k;
            Height = now.Height / k + 2 * GlowPadPx / k;
            Position = new PixelPoint(now.X - GlowPadPx, now.Y - GlowPadPx);
            if (DeckInputPx is { } input)
            {
                // WPF: "the click box moves at once".
                input[0] = new PixelRect(DeckPadPx, DeckPadPx, now.Width + 2 * g, now.Height + 2 * g);
                X11Overlay.SetInputRect(this, input[0]);   // Windows: the deck tick polls DeckInputPx
            }
            ShapeCard();
        }

        /// <summary>WPF FlashLayer.cs:583-595: the box to draw this frame (world px, glow included) for a card whose
        /// click box is <paramref name="now"/>; a moving card keeps its own centre.</summary>
        internal CardBox ShapedBox(CardBox now, bool moving)
        {
            if (DeckShapeFrom is not { } from || Deck is not { } deck) return now;
            var k = DeckCardFit.Progress(deck.SinceSwap, DeckShapeSpan);
            if (k >= 1) return now;
            if (moving) from = new CardBox(now.Cx - from.W / 2, now.Cy - from.H / 2, from.W, from.H);
            return DeckCardFit.Between(from, now, k);
        }

        /// <summary>A hanging card's media size (DIP) this frame: its eased size while it reshapes.</summary>
        internal (double W, double H) DeckShapedMedia(double width, double height)
        {
            if (DeckShapeFrom == null) return (width, height);
            var k = DeckScaling;
            var g = DeckGlowPx;
            var b = ShapedBox(new CardBox(0, 0, width * k + 2 * g, height * k + 2 * g), moving: true);
            return ((b.W - 2 * g) / k, (b.H - 2 * g) / k);
        }

        /// <summary>Test seam: how the face fits its card (a card's fills it, a plain flash's is letterboxed).</summary>
        internal global::Avalonia.Media.Stretch PictureStretch => _image.Stretch;

        /// <summary>Test seam: the picture box the card was laid out at last (world px, glow excluded).</summary>
        internal CardBox DeckShapeDrawn { get; private set; }

        /// <summary>Lay the card out at this frame's eased box inside its window.</summary>
        private void ShapeCard()
        {
            var i = ActiveIndex();
            if (i < 0 || DeckShapeFrom == null) return;
            var r = FlashOverlay.Active[i].Rect;
            var g = DeckGlowPx;
            var k = DeckScaling;
            var m = DeckMotion();
            if (m is { Style: FlashMotionStyle.Pendulum } hang)
            {
                var (cw, ch) = DeckShapedMedia(hang.MediaW / k, hang.MediaH / k);
                (_card.Width, _card.Height) = (cw, ch);
                DeckShapeDrawn = new CardBox(r.X + r.Width / 2.0 - cw * k / 2, r.Y + r.Height / 2.0 - ch * k / 2, cw * k, ch * k);
                return;
            }
            var now = new CardBox(r.X - g, r.Y - g, r.Width + 2 * g, r.Height + 2 * g);
            var b = ShapedBox(now, m is { Style: not FlashMotionStyle.Still });
            DeckShapeDrawn = new CardBox(b.X + g, b.Y + g, b.W - 2 * g, b.H - 2 * g);
            double left = (b.X - now.X) / k, top = (b.Y - now.Y) / k;
            double right = (now.X + now.W - b.X - b.W) / k, bottom = (now.Y + now.H - b.Y - b.H) / k;
            _card.Margin = new Thickness(_deckRest.Left + left, _deckRest.Top + top, _deckRest.Right + right, _deckRest.Bottom + bottom);
        }

        /// <summary>WPF StepDeck :1113-1117: the ease lets go once it has run (and at the swap to the back, or a leave).</summary>
        private void EndDeckShape(bool layout = true)
        {
            if (DeckShapeFrom == null) return;
            DeckShapeFrom = null;
            if (!layout) return;
            _card.Margin = _deckRest;
            if (DeckMotion() is { Style: FlashMotionStyle.Pendulum } hang)
                (_card.Width, _card.Height) = (hang.MediaW / DeckScaling, hang.MediaH / DeckScaling);
            if (ActiveIndex() is var i and >= 0)
            {
                var r = FlashOverlay.Active[i].Rect;
                DeckShapeDrawn = new CardBox(r.X, r.Y, r.Width, r.Height);
            }
        }

        /// <summary>One frame of the ease (from <see cref="StepDeck"/>).</summary>
        private void StepDeckShape(FlickerDeckState deck)
        {
            if (DeckShapeFrom == null) return;
            if (Exit != null) EndDeckShape(layout: false);   // the leave holds the card where it is
            else if (deck.SinceSwap >= DeckShapeSpan) EndDeckShape();
            else ShapeCard();
        }
    }
}
