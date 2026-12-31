using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.VisualTree;

namespace ConditioningControlPanel.Avalonia.Views.Controls
{
    /// <summary>
    /// The one Sparkles star (WPF Controls/SparkleStar.cs; owner 2026-11-17: Sparkles are one star picture everywhere).
    /// Set its Height; the width follows the square picture. Decorative: no automation peer of its own, so the amount
    /// beside it stays the accessible name. The bitmap is decoded once and shared by every star on screen and the flight.
    /// </summary>
    public sealed class SparkleStar : Image
    {
        public const string AssetUri = "avares://CCP.Avalonia/Resources/features/sparkle_star.png";

        private static readonly Lazy<Bitmap?> Picture = new(Load);

        static SparkleStar() =>
            AutomationProperties.AccessibilityViewProperty.OverrideDefaultValue<SparkleStar>(AccessibilityView.Raw);

        /// <summary>The shared picture, for surfaces that draw the star themselves (the flight).</summary>
        internal static Bitmap? Shared => Picture.Value;

        public SparkleStar()
        {
            Source = Picture.Value;
            Stretch = Stretch.Uniform;
            IsHitTestVisible = false;
            Focusable = false;
            RenderOptions.SetBitmapInterpolationMode(this, global::Avalonia.Media.Imaging.BitmapInterpolationMode.HighQuality);
        }

        /// <summary>The first star inside <paramref name="root"/> (the wallet's or the launcher chip's).</summary>
        internal static SparkleStar? FindStar(Visual? root)
        {
            if (root == null) return null;
            foreach (var v in root.GetVisualDescendants()) if (v is SparkleStar star) return star;
            return null;
        }

        private static Bitmap? Load()
        {
            // A missing picture must never take a wallet down with it: the amount still reads.
            try { using var s = Helpers.ShippedAsset.TryOpen(AssetUri); return s == null ? null : new Bitmap(s); }
            catch { return null; }
        }
    }
}

namespace ConditioningControlPanel.Avalonia.Views.Controls
{
    /// <summary>A landing kick on a scale (WPF SparkleWallet.Kick and LauncherWindow.KickChipStar): out fast with a
    /// quadratic ease, then a back-ease settle, on the window's 30 fps beat (never an Animation on a transform).
    /// Reduced motion halves it; the caller skips it when transitions are off.</summary>
    internal sealed class StarKick
    {
        private readonly global::Avalonia.Media.ScaleTransform _scale;
        private readonly Helpers.BeatLoop _loop;
        private double _peak, _upMs, _ms, _amp;

        internal StarKick(Visual owner, global::Avalonia.Media.ScaleTransform scale)
        {
            _scale = scale;
            _loop = new Helpers.BeatLoop(owner, Step);
        }

        internal void Kick(bool settle, double small, double big)
        {
            var reduced = ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.Level == ConditioningControlPanel.Models.MotionLevel.Reduced;
            (_peak, _upMs, _ms, _amp) = ((settle ? big : small) * (reduced ? 0.5 : 1), settle ? 90 : 50, settle ? 340 : 160, settle ? 0.8 : 0.3);
            _loop.Stop();
            _loop.Start();
        }

        /// <summary>The scale <paramref name="ms"/> into a kick of <paramref name="peak"/> (pure, for tests).</summary>
        internal static double At(double ms, double peak, double upMs, double totalMs, double amp)
        {
            if (ms >= totalMs) return 1;
            if (ms < upMs) { var k = ms / upMs; return 1 + peak * (1 - (1 - k) * (1 - k)); }
            var u = 1 - (ms - upMs) / (totalMs - upMs);   // WPF BackEase EaseOut = 1 - EaseIn(1 - t)
            var back = 1 - (u * u * u - u * amp * Math.Sin(Math.PI * u));
            return 1 + peak * (1 - back);
        }

        private void Step(double t)
        {
            var ms = t * 1000;
            _scale.ScaleX = _scale.ScaleY = At(ms, _peak, _upMs, _ms, _amp);
            if (ms >= _ms) _loop.Stop();
        }
    }
}
