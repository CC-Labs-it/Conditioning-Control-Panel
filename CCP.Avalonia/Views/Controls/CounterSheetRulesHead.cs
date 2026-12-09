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

        /// <summary>The steps of a game sheet, in WPF's order (GameCounterSheet Freeze, CaptureAsync, Cut, Thaw).</summary>
        public enum GameStep { Freeze, Still, Cut, Thaw }
    }
}
