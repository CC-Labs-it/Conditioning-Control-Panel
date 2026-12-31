using System;
using System.Collections.Generic;
using SkiaSharp;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>WPF FontPickerHelper.HasLetters (7.4.3): icon and symbol families (Segoe MDL2 Assets,
/// Wingdings, Marlett) map no Latin letters, so a word set in one shows as boxes. The pickers leave
/// them out and a stored one resolves to the fallback face. Unknown or unreadable = true.</summary>
internal static class FontLetters
{
    private static readonly Dictionary<string, bool> Known = new(StringComparer.OrdinalIgnoreCase);

    internal static bool HasLetters(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name == "Fredoka (bundled)") return true;
        lock (Known)
        {
            if (Known.TryGetValue(name, out var known)) return known;
            bool ok;
            try
            {
                var face = SKTypeface.FromFamilyName(name); // shared wrapper: never dispose (GlyphFallback.cs:48)
                // A missing family comes back as the default face: judge only the real one, as WPF does.
                ok = face == null || !string.Equals(face.FamilyName, name, StringComparison.OrdinalIgnoreCase) || HasLetters(face);
            }
            catch { ok = true; }
            return Known[name] = ok;
        }
    }

    // WPF FontPickerHelper.cs:118 `!gt.Symbol`: a symbol cmap (Wingdings) may still report A/a/e.
    internal static bool HasLetters(SKTypeface face) =>
        !(face.TryGetTableData(0x636D6170, out var cmap) && IsSymbolCmap(cmap)) // 'cmap'
        && face.ContainsGlyph('A') && face.ContainsGlyph('a') && face.ContainsGlyph('e');

    /// <summary>True when the cmap table has a Windows Symbol subtable (platform 3, encoding 0).</summary>
    internal static bool IsSymbolCmap(byte[] cmap)
    {
        if (cmap.Length < 4) return false;
        int count = (cmap[2] << 8) | cmap[3];
        for (int i = 0, at = 4; i < count && at + 4 <= cmap.Length; i++, at += 8)
            if (cmap[at] == 0 && cmap[at + 1] == 3 && cmap[at + 2] == 0 && cmap[at + 3] == 0) return true;
        return false;
    }
}
