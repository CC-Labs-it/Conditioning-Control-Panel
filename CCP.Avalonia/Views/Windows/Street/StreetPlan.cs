using System.Linq;
using Avalonia.Media;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;

namespace ConditioningControlPanel.Avalonia.Views.Windows.Street;

/// <summary>A chapter of the street: its light, its sky once it is awake, what EMI wears there and what waits in the
/// window at its end. The outfits are hers for the tour only; nothing is unlocked or changed in the Arcademy.</summary>
internal sealed record StreetChapter(string Key, Color Light, Color Deep, string Outfit, string Prize)
{
    internal string PrizeName => ExploreArt.T("prize_" + Prize);
    internal string Title => ExploreArt.T(Key);
    internal string Sign => Key;
}

internal static class StreetPlan
{
    internal static readonly StreetChapter[] Chapters =
    [
        new("c1", Color.Parse("#3FE3FF"), Color.Parse("#0B5C86"), "plain", "varsity"),
        new("c2", Color.Parse("#FF5FB0"), Color.Parse("#8A1F5F"), "varsity", "cheer"),
        new("c3", Color.Parse("#A97BFF"), Color.Parse("#4A2A9C"), "cheer", "swim"),
        new("c4", Color.Parse("#5DF0A0"), Color.Parse("#146B4D"), "swim", "labcoat"),
        new("c5", Color.Parse("#FFC94A"), Color.Parse("#86304F"), "labcoat", "gold")
    ];

    internal static StreetChapter ChapterOf(int slot) => Chapters[slot / 6];
    internal static int Lit(DiscoveryBook book, int chapter) => Enumerable.Range(chapter * 6, 6).Count(book.IsComplete);

    /// <summary>EMI wears the prize of the furthest finished chapter. A gate that is about to open does not count yet.</summary>
    internal static string Outfit(DiscoveryBook book, int except = -1)
    {
        var outfit = "plain";
        for (int c = 0; c < 5; c++) if (c != except && book.IsChapterComplete(c)) outfit = Chapters[c].Prize;
        return outfit;
    }

    /// <summary>The sign for an activity. A few activities that only stand in for another share a sign.</summary>
    internal static string Sign(Discovery item) => item.Key switch
    {
        "library" or "folders" => "media",
        "favorite" => "save",
        "progress" => "trophy",
        "skills" => "c5",
        "profile" => "meet",
        _ => item.Key
    };

    /// <summary>The short name on the sign. The full sentence stays as its tooltip.</summary>
    internal static string Name(Discovery item) => Loc.Get("explore_go_" + item.Key);
}
