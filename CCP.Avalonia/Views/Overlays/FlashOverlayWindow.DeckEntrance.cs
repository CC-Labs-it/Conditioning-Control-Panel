using System;
using Avalonia;
using Avalonia.Media;

namespace ConditioningControlPanel.Avalonia.Views.Overlays
{
    /// <summary>
    /// A picture flying out of its bubble (WPF FlashLayer.cs:641-664, entrance numbers in FlashDelivery.Sample): while
    /// <see cref="EntranceProgress"/> runs 0..1 the card is the bubble's face circle opening to the card's own corner
    /// (radius = half the short side x (1 - p) + the corner x p), the picture cropped to fill it, with no glow card,
    /// no black backing, no shadow, sheen, cracks, credit or dodge ring; a bought Deck frame grows in with it at p of its
    /// strength, following the morphing corner (<see cref="DeckLookLayer"/>). The window's own size is the flight
    /// (<see cref="FlashOverlay.StepDelivery"/>); at p = 1 everything is the resting flash again.
    /// </summary>
    internal sealed partial class FlashOverlayWindow
    {
        /// <summary>WPF FlashItem.EntranceProgress: 1 at rest, below 1 while the picture still opens out of its bubble.</summary>
        internal double EntranceProgress { get; private set; } = 1;
        private bool _ringBeforeEntrance;

        /// <summary>One entrance frame (UI thread). <paramref name="progress"/> is FlashDelivery's eased 0..1.</summary>
        internal void SetEntrance(double progress)
        {
            var p = Math.Clamp(progress, 0, 1);
            var was = EntranceProgress;
            if (p == was) return;
            EntranceProgress = p;
            if (was >= 1 && p < 1) EnterChrome(true);
            else if (p >= 1) EnterChrome(false);
            ClipCorners();
            DeckLookFace?.InvalidateVisual();
            DeckLookSparks?.InvalidateVisual();
        }

        /// <summary>The resting chrome goes away while the card flies in, and comes back when it lands.</summary>
        private void EnterChrome(bool entering)
        {
            _image.Stretch = entering || Deck != null ? Stretch.UniformToFill : Stretch.Uniform;   // a card's face always fills it
            _glow.IsVisible = !entering;
            if (DeckShadow != null) DeckShadow.IsVisible = !entering && Deck != null;
            if (_deckFx != null) _deckFx.IsVisible = !entering && Deck != null;
            if (_dodgeRing != null)
            {
                if (entering) { _ringBeforeEntrance = _dodgeRing.IsVisible; _dodgeRing.IsVisible = false; }
                else _dodgeRing.IsVisible = _ringBeforeEntrance && !NatashaDodged;
            }
            if (CreditMark != null)
            {
                CreditMark.IsVisible = !entering && CreditMark.Shown && Exit == null;
                if (!entering) SyncCreditToLook();
            }
            if (!entering) LayoutDeckFx();
        }

        /// <summary>The card while it flies in, in its own DIPs: the whole picture box, and the morphing corner.</summary>
        internal (Rect Inner, double Radius) EntranceBox()
        {
            var b = _image.Bounds;
            if (b.Width <= 0 || b.Height <= 0) return (default, 0);
            return (new Rect(0, 0, b.Width, b.Height), EntranceRadius(b.Width, b.Height, CornerRadiusDip, EntranceProgress));
        }

        /// <summary>WPF FlashLayer.cs:650-651: the bubble's circle at 0, the card's own corner at 1.</summary>
        internal static double EntranceRadius(double width, double height, double corner, double progress)
            => Math.Min(width, height) * .5 * (1 - progress) + corner * progress;

        /// <summary>WPF FlashLayer.cs:652: the entrance clip, the whole picture box rounded by the morphing corner.</summary>
        private void ClipEntrance()
        {
            var (inner, r) = EntranceBox();
            _picture.Clip = inner.Width > 0 ? new RectangleGeometry(inner, r, r) : null;
        }
    }
}
