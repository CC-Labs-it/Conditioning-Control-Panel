using Avalonia;
using Avalonia.Media.Imaging;

namespace ConditioningControlPanel.Avalonia.Views.Overlays
{
    /// <summary>
    /// The Deck card's turn on this head (WPF FlashLayer.cs:96-101, 183-194, 618-623, 730-749, 1078-1112; maths in Core
    /// <see cref="ConditioningControlPanel.SuperCore.DeckTurn"/>). With motion on the card turns about its upright axis:
    /// the width in the pose scale, the perspective in <see cref="DeckTurnMatrix"/>, the shade on the face layer. With
    /// motion Off there is no turn: at the swap the old face (or the spiral back, or the picture going to the back) stays
    /// and fades out over the new one, over <see cref="ConditioningControlPanel.SuperCore.DeckTurn.FadeSec"/>, or
    /// <see cref="ConditioningControlPanel.SuperCore.DeckTurn.GentleFadeSec"/> under Gentle visuals.
    /// </summary>
    internal sealed partial class FlashOverlayWindow
    {
        /// <summary>WPF FlashItem.DeckFadeFrames: Off, the old picture fading out over the new face (its first frame).</summary>
        internal Bitmap? DeckFadeFace { get; private set; }
        private bool _deckFadeOwned;
        /// <summary>WPF FlashItem.DeckFadeFromBack: Off, the spiral back fading out over the new picture.</summary>
        internal bool DeckFadeFromBack { get; private set; }
        /// <summary>WPF FlashItem.DeckFadeFromFront: Off, the picture (still the image) fading out over the spiral back.</summary>
        internal bool DeckFadeFromFront { get; private set; }

        /// <summary>A motion-Off cross-fade is under way.</summary>
        internal bool DeckFading => DeckFadeFace != null || DeckFadeFromBack || DeckFadeFromFront;

        /// <summary>WPF FlashItem.DropDeckFade: the fade is over (or replaced): let go of the old face.</summary>
        internal void DropDeckFade()
        {
            var fading = DeckFadeFace;
            var owned = _deckFadeOwned;
            (DeckFadeFace, _deckFadeOwned, DeckFadeFromBack, DeckFadeFromFront) = (null, false, false, false);
            if (fading != null && owned) fading.Dispose();
            DeckLookFace?.InvalidateVisual();
        }

        /// <summary>WPF FlashLayer.DrawCover (:1243): the part of <paramref name="picture"/> that fills <paramref name="dst"/>
        /// edge to edge, cropped about its centre.</summary>
        internal static Rect CoverSource(Size picture, Size dst)
        {
            if (picture.Width <= 0 || picture.Height <= 0 || dst.Width <= 0 || dst.Height <= 0) return default;
            var scale = System.Math.Max(dst.Width / picture.Width, dst.Height / picture.Height);
            double sw = dst.Width / scale, sh = dst.Height / scale;
            return new Rect((picture.Width - sw) / 2, (picture.Height - sh) / 2, sw, sh);
        }
    }
}
