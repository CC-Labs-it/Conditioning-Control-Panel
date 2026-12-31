using System;
using System.Collections.Generic;
using ConditioningControlPanel.Services.Startup.Conversion;

namespace ConditioningControlPanel.Services.Season
{
    /// <summary>
    /// The anniversary gift on this PC (owner 2026-12-02): pure rules. The SERVER decides who gets what
    /// (CCP-Server year-one.js, switch <c>YEAR_ONE</c>); the app only reads the claim's and the status' <c>year_one</c>
    /// block, shows the card once and wears the set when asked.
    /// </summary>
    public static class YearOneRules
    {
        /// <summary>The key in <c>AppSettings.InboxStamps</c> (machine-local): which card this PC has shown, and to whom.</summary>
        public const string StampKey = "year_one_card";
        public const string Frame = FrameCore.ProfileFrames.YearOne;
        public const string Band = SuperCore.DeckLooks.YearOneRow;

        /// <summary>The gift days start here, and a card can still be owed for a while after them (a subscription up
        /// to 14 January earns the set): the server is asked inside this window even with the winter look off.</summary>
        public static readonly DateTime From = new(2026, 12, 22, 0, 0, 0, DateTimeKind.Utc);
        public static readonly DateTime AskUntil = new(2027, 2, 1, 0, 0, 0, DateTimeKind.Utc);

        public static bool InWindow(DateTime utc) => utc >= From && utc < AskUntil;

        /// <summary>A card with the set on it is a different card from the one that only held the pass, so an
        /// account that subscribes later sees the second one too.</summary>
        public static string StampValue(string account, YearOnePresent p) => account + (p.Set ? ":set" : ":pass");

        /// <summary>The server says a card is owed; has this PC already shown that very card to this account?</summary>
        public static bool CardOwed(IReadOnlyDictionary<string, string>? stamps, string? account, YearOnePresent? p)
            => p != null && !string.IsNullOrEmpty(account) && ConversionRules.Owed(stamps, StampKey, StampValue(account!, p));
    }
}
