using System;
using System.Linq;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using ConditioningControlPanel.Localization;

namespace ConditioningControlPanel.Avalonia.Views.Features
{
    /// <summary>
    /// WPF Features/DashCardTip.cs (owner, 2026-11-15): the hover nudge on the dashboard's feature tiles, which
    /// click opens the settings and which one switches the feature. It reads "Invert clicks" when it opens, so it
    /// always says what the next click will do, and stays quiet over children with their own hover card (the "?"
    /// buttons, the V2 corner).
    /// </summary>
    internal static class DashCardTip
    {
        // The line this nudge last put on each tile, so a tip someone else set (a teased tile) is left alone.
        private static readonly ConditionalWeakTable<Control, string> Written = new();

        /// <param name="card">The tile.</param>
        /// <param name="applies">False = no nudge (a tile with no on/off of its own).</param>
        /// <param name="quiet">Children with their own hover card.</param>
        public static void Attach(Control card, Func<bool> applies, Func<Control?[]> quiet)
        {
            ToolTip.SetTip(card, "");
            ToolTip.SetShowDelay(card, 900);
            ToolTip.SetPlacement(card, PlacementMode.Pointer);
            ToolTip.AddToolTipOpeningHandler(card, (_, e) =>
            {
                // Another owner set its own words on the tile (a teased tile): leave them alone.
                if (ToolTip.GetTip(card) is not string shown) return;
                if (shown.Length > 0 && !(Written.TryGetValue(card, out var mine) && mine == shown)) return;
                if (!applies() || OverAny(quiet())) { e.Cancel = true; return; }
                var line = Text();
                Written.AddOrUpdate(card, line);
                ToolTip.SetTip(card, line);
            });
        }

        /// <summary>The line for the click mode set now.</summary>
        public static string Text() => Loc.Get(Inverted ? "dash_card_tip_inverted" : "dash_card_tip");

        public static bool Inverted => CoreSettings.Current?.DashboardInvertClicks == true;

        private static bool OverAny(Control?[] elements) => elements.Any(e => e is { IsPointerOver: true });
    }
}
