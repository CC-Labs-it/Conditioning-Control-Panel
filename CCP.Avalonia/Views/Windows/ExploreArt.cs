using System;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using ConditioningControlPanel.Localization;

namespace ConditioningControlPanel.Avalonia.Views.Windows;

internal static class ExploreArt
{
    internal static string T(string key) => Loc.Get("explore_" + key);
    internal static readonly Lazy<Bitmap> Sticker = new(() =>
    {
        using var stream = AssetLoader.Open(new Uri("avares://CCP.Avalonia/Resources/emi/guide.png"));
        return Bitmap.DecodeToWidth(stream, 260);
    });
}
