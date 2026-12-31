using System;
using System.Collections.Generic;
using System.Linq;

namespace ConditioningControlPanel.Services.Browser
{
    /// <summary>
    /// Which screens get a copy of a fullscreen browser video (ccp-bugs #1639), shared by both heads. Pure, so it is
    /// testable: every "Show content on" screen except the one the real fullscreen host sits on.
    /// Only when the picker covers two screens or more, the same condition the 7.2.3 clone had:
    /// content pinned to one screen never spreads to the others.
    /// </summary>
    internal static class BrowserFullscreenMirrorRule
    {
        public static IReadOnlyList<string> ExtraScreens(string? hostDevice, IEnumerable<string?> contentDevices)
        {
            var content = contentDevices
                .Where(d => !string.IsNullOrEmpty(d))
                .Select(d => d!)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (content.Count < 2) return Array.Empty<string>();
            return content.Where(d => !string.Equals(d, hostDevice, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        /// <summary>The source picture scaled to fit inside the destination, centred (letterbox,
        /// never crop: the copy shows the whole video the main screen shows).</summary>
        public static (int Left, int Top, int Right, int Bottom) FitRect(int srcW, int srcH, int destW, int destH)
        {
            destW = Math.Max(1, destW);
            destH = Math.Max(1, destH);
            if (srcW <= 0 || srcH <= 0) return (0, 0, destW, destH);
            double scale = Math.Min((double)destW / srcW, (double)destH / srcH);
            int w = Math.Clamp((int)Math.Round(srcW * scale), 1, destW);
            int h = Math.Clamp((int)Math.Round(srcH * scale), 1, destH);
            int left = (destW - w) / 2;
            int top = (destH - h) / 2;
            return (left, top, left + w, top + h);
        }
    }
}
