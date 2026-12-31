using System;
using System.Globalization;

namespace ConditioningControlPanel.Services
{
    /// <summary>
    /// Row B235: the "yyyy-MM-dd" key of a LOCAL day, written with the invariant culture, so a PC set to the Thai,
    /// Saudi or Persian calendar keys today by the Gregorian date like every other PC. Builds before this one wrote
    /// the same date with the member's own culture, so <see cref="IsSameDay"/> also accepts that old form: a stamp
    /// stored before the update still reads as today, and nothing a member has used up today starts again.
    /// </summary>
    public static class LocalDayKey
    {
        /// <summary>The key of <paramref name="local"/>'s day, Gregorian.</summary>
        public static string For(DateTime local) => local.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        /// <summary>The same day as older builds wrote it, with the current culture.</summary>
        public static string OldFormFor(DateTime local) => local.ToString("yyyy-MM-dd", CultureInfo.CurrentCulture);

        /// <summary>True when <paramref name="stored"/> names <paramref name="local"/>'s day, in either form.</summary>
        public static bool IsSameDay(string? stored, DateTime local) =>
            stored != null && (string.Equals(stored, For(local), StringComparison.Ordinal)
                               || string.Equals(stored, OldFormFor(local), StringComparison.Ordinal));
    }
}
