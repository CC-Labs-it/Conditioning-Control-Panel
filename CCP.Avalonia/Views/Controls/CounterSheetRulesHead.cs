namespace ConditioningControlPanel.Avalonia.Views.Controls
{
    /// <summary>The head's own pure rules for the counter sheet (the shared ones are Core <c>CounterSheetRules</c>).</summary>
    internal static class CounterSheetRulesHead
    {
        /// <summary>WPF CounterSheetView.cs:666 and :839: an open sheet's page is shown to its browser; a closed one stays
        /// shown (kept warm for the next press) unless the show is on screen, when it is hidden and stops painting.</summary>
        public static bool PageShownToBrowser(bool down, bool panelQuiet) => down || !panelQuiet;

        /// <summary>WPF GameCounterSheet: the still is never waited on for longer than this; the game is cut out by then.</summary>
        public const int GameStillBudgetMs = 350;

        /// <summary>WPF ApplyRegion (CounterSheetView.cs:710-728) as rectangles: a <paramref name="w"/> x <paramref name="h"/>
        /// page rounded at <paramref name="radius"/> (CreateRoundRectRgn's corners), minus its top <paramref name="top"/> rows
        /// (what is still above the bar line). Device pixels; empty when nothing shows. Corner rows are one rectangle each.</summary>
        public static global::Avalonia.PixelRect[] PageShape(int w, int h, int top, int radius)
        {
            var rects = new System.Collections.Generic.List<global::Avalonia.PixelRect>();
            if (w <= 0 || h <= 0) return rects.ToArray();
            top = System.Math.Clamp(top, 0, h);
            int r = System.Math.Clamp(radius, 0, System.Math.Min(w, h) / 2);
            int Inset(int y)
            {
                // How far a row's ends sit in from the sides at a corner (0 outside the corner rows).
                double dy = y < r ? r - y - 0.5 : y >= h - r ? y - (h - r) + 0.5 : 0;
                if (dy <= 0) return 0;
                return (int)System.Math.Ceiling(r - System.Math.Sqrt(System.Math.Max(0, (double)r * r - dy * dy)));
            }
            int y0 = top;
            while (y0 < h)
            {
                int inset = Inset(y0), y1 = y0 + 1;
                while (y1 < h && Inset(y1) == inset) y1++;
                if (w - 2 * inset > 0) rects.Add(new global::Avalonia.PixelRect(inset, y0, w - 2 * inset, y1 - y0));
                y0 = y1;
            }
            return rects.ToArray();
        }

        /// <summary>The steps of a game sheet, in WPF's order (GameCounterSheet Freeze, CaptureAsync, Cut, Thaw).</summary>
        public enum GameStep { Freeze, Still, Cut, Thaw }
    }
}
