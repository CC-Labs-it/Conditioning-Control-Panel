using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using Avalonia.Media;
using Avalonia.Media.Fonts;
using Avalonia.Platform;

namespace ConditioningControlPanel.Avalonia.Platform
{
    /// <summary>
    /// The bundled CCP Sans (Selawik with Segoe UI's line height, OFL-CCPSans.txt), the stand-in for Segoe UI where
    /// Segoe UI cannot ship (Linux; decision 2026-12-09 "type faces"). It answers each asked weight with the face WPF
    /// draws from Segoe UI for that weight, measured on WPF 7.4.5's own font matching (handoff-1209/linux-parity/lane-q6.log):
    /// Light 300 -> Light, Normal -> Regular, Medium 500 -> Semibold, SemiBold -> Semibold, Bold -> Bold,
    /// ExtraBold 800 and Black -> Black. Avalonia's own nearest match (the CSS rule) draws Medium in Regular, and the
    /// head asks Medium at about sixty sites. CCP Sans has no Black, so 900 is its Bold with a synthetic embolden,
    /// the nearest it can draw. "CCP Sans Black" is the stand-in for the "Segoe UI Black" family name.
    /// </summary>
    internal sealed class UiSansFontCollection : FontCollectionBase
    {
        public static readonly Uri CollectionKey = new("fonts:CCPSans");
        public const string Family = "CCP Sans";
        public const string BlackFamily = "CCP Sans Black";
        private static readonly Uri Folder = new("avares://CCP.Avalonia/Resources/fonts/ccpsans/");

        /// <summary>The Segoe UI weights WPF picks between (Light, Regular, Semibold, Bold, Black).</summary>
        internal static readonly int[] SegoeUiFaceWeights = { 300, 400, 600, 700, 900 };

        public override Uri Key => CollectionKey;

        internal UiSansFontCollection() : this(OpenBundled()) { }

        internal UiSansFontCollection(IEnumerable<Stream> faces)
        {
            foreach (var face in faces)
                using (face) TryAddGlyphTypeface(face, out _);
        }

        private static IEnumerable<Stream> OpenBundled() =>
            AssetLoader.GetAssets(Folder, null)
                .Where(u => u.AbsolutePath.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase))
                .OrderBy(u => u.AbsolutePath, StringComparer.Ordinal)
                .Select(u => AssetLoader.Open(u));

        /// <summary>WPF's pick among Segoe UI's faces: the nearest weight, and a tie goes to the heavier face
        /// (Medium 500 -> Semibold 600, ExtraBold 800 -> Black 900).</summary>
        internal static FontWeight SegoeUiWeight(FontWeight asked)
        {
            var want = (int)asked;
            var best = SegoeUiFaceWeights[0];
            foreach (var w in SegoeUiFaceWeights)
            {
                var d = Math.Abs(w - want);
                var bestD = Math.Abs(best - want);
                if (d < bestD || (d == bestD && w > best)) best = w;
            }
            return (FontWeight)best;
        }

        public override bool TryGetGlyphTypeface(string familyName, FontStyle style, FontWeight weight, FontStretch stretch,
            [NotNullWhen(true)] out GlyphTypeface? glyphTypeface)
        {
            if (string.Equals(familyName, BlackFamily, StringComparison.OrdinalIgnoreCase))
                (familyName, weight) = (Family, FontWeight.Black);
            else if (string.Equals(familyName, Family, StringComparison.OrdinalIgnoreCase))
                weight = SegoeUiWeight(weight);
            return base.TryGetGlyphTypeface(familyName, style, weight, stretch, out glyphTypeface);
        }
    }
}
