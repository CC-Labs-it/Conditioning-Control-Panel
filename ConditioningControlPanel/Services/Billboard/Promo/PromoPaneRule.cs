using System;

namespace ConditioningControlPanel.Services.Billboard.Promo
{
    /// <summary>
    /// When Home opens on the offer by itself: the first launch of a new version, once, and never
    /// on a normal launch (staff request, 2026-12-10). Pure.
    /// </summary>
    public static class PromoPaneRule
    {
        /// <param name="enabled"><c>AppSettings.PromoPaneAfterUpdate</c>.</param>
        /// <param name="lastSeenVersion"><c>AppSettings.LastSeenVersion</c> BEFORE What's New stamps
        /// this launch. Empty means a fresh install, which is not an update.</param>
        /// <param name="spentVersion"><c>AppSettings.PromoPaneVersion</c>: the version whose one
        /// chance is gone. It is spent at the first launch whether or not an offer was running, so
        /// an offer that starts a week later never takes over a normal launch. It also covers a
        /// What's New that never closed and so left <paramref name="lastSeenVersion"/> old.</param>
        /// <param name="currentVersion">The running build.</param>
        public static bool IsDue(bool enabled, string? lastSeenVersion, string? spentVersion, string currentVersion) =>
            enabled
            && !string.IsNullOrEmpty(lastSeenVersion)
            && !string.Equals(lastSeenVersion, currentVersion, StringComparison.Ordinal)
            && !string.Equals(spentVersion, currentVersion, StringComparison.Ordinal);
    }
}
