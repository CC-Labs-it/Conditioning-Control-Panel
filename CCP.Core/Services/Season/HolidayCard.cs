using System;
using System.Collections.Generic;
using System.Globalization;
using ConditioningControlPanel.Services.Startup.Conversion;

namespace ConditioningControlPanel.Services.Season
{
    /// <summary>Which holiday card a day gets: the one with today's gift on it, or the one that only says thanks.</summary>
    public enum HolidayCardKind { Gift, Thanks }

    /// <summary>
    /// The rules of the holiday card (owner 2026-12-01, "go with the paper card, build it"): once per player and
    /// winter, the first time the panel opens while the winter look is on. Pure, so the tests pin them.
    /// </summary>
    public static class HolidayCardRules
    {
        /// <summary>The key in <c>AppSettings.InboxStamps</c> (machine-local, never synced).</summary>
        public const string StampKey = "holiday_card";

        /// <summary>The winter a day belongs to, named by its December: 6 January 2027 is still winter 2026.</summary>
        public static string SeasonKey(DateTime local) =>
            (local.Month == 1 ? local.Year - 1 : local.Year).ToString(CultureInfo.InvariantCulture);

        /// <summary>EMI wraps one gift a day until the 31st (owner 2026-12-01, was the 24th): from 1 January the
        /// card only says thanks. Inside December the server's status decides which days really hold a gift.</summary>
        public static bool GiftDays(DateTime local) => local.Month == 12;

        /// <summary>The gift card needs a gift that can be opened right now. Anything else (the server switch off,
        /// today's already opened, signed out, offline, after the 31st) is the thanks card, never an error.</summary>
        public static HolidayCardKind Kind(DateTime local, WinterGiftStatus? status) =>
            GiftDays(local) && status is { On: true, Open: true } ? HolidayCardKind.Gift : HolidayCardKind.Thanks;

        /// <summary>Is the card owed? Only while the winter look is on, and once per winter on this PC.</summary>
        public static bool Owed(bool seasonOn, IReadOnlyDictionary<string, string>? stamps, DateTime local, bool forced = false) =>
            forced || (seasonOn && ConversionRules.Owed(stamps, StampKey, SeasonKey(local)));
    }
}
