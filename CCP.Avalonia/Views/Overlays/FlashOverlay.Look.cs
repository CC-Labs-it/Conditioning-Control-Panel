using System;
using System.Collections.Generic;
using Avalonia;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Flash;

namespace ConditioningControlPanel.Avalonia.Views.Overlays;

/// <summary>
/// WPF FlashService.FlashBurstLook (FlashService.cs:37): an AUTHORED burst (the Back Room's flash-burst,
/// BackRoomFxServices.cs:125-134) names its own peak alpha and stagger instead of the player's Flash sliders,
/// draws distinct pictures that are never topped up, sits in a peripheral lane at the screen's side and, as
/// a Flashes v2 preview, drifts slowly in that lane, always takes the mouse and breaks into nine pieces.
/// </summary>
internal readonly record struct BurstLook(double Opacity, int StaggerMs, bool Peripheral = false, bool PreviewV2 = false);

internal static partial class FlashOverlay
{
    /// <summary>WPF FlashService.BurstSpareCandidates: spares ride along so one unreadable file shortens the
    /// burst instead of forcing a second, repeating draw.</summary>
    internal const int BurstSpareCandidates = 3;

    /// <summary>WPF FlashService.cs:2547: a v2 preview drifts at a third of the player's speed.</summary>
    internal const double PreviewDriftFactor = .35;

    /// <summary>WPF FlashService.cs:1621-1632: the peripheral size, the picture fitted (up or down) into a box of
    /// 18% x 29% of a landscape screen (29% x 16% of a portrait one), both grown by a fifth.</summary>
    internal static (int W, int H) PeripheralSize(PixelRect screen, int imgW, int imgH)
    {
        var portrait = screen.Height > screen.Width;
        var maxW = screen.Width * (portrait ? .29 : .18) * 1.2;
        var maxH = screen.Height * (portrait ? .16 : .29) * 1.2;
        var fit = Math.Min(maxW / Math.Max(1, imgW), maxH / Math.Max(1, imgH));
        return (Math.Max(1, (int)(imgW * fit)), Math.Max(1, (int)(imgH * fit)));
    }

    /// <summary>WPF FlashService.PickPeripheralPoint (:3866): a landscape screen puts the picture's centre at 21% or
    /// 79% of its width at a random height, a portrait one at 23% or 77% of its height at a random x.</summary>
    internal static PixelRect PlacePeripheral(PixelRect screen, int imgW, int imgH, Random rng)
    {
        var (w, h) = PeripheralSize(screen, imgW, imgH);
        var far = rng.Next(2) == 1;
        if (screen.Height > screen.Width)
            return new PixelRect(screen.X + rng.Next(0, Math.Max(1, screen.Width - w)),
                screen.Y + Math.Clamp((int)(screen.Height * (far ? .77 : .23)) - h / 2, 0, Math.Max(0, screen.Height - h)), w, h);
        return new PixelRect(screen.X + Math.Clamp((int)(screen.Width * (far ? .79 : .21)) - w / 2, 0, Math.Max(0, screen.Width - w)),
            screen.Y + rng.Next(0, Math.Max(1, screen.Height - h)), w, h);
    }

    /// <summary>WPF FlashService.cs:2530-2534: an authored preview drifts inside the third of the screen
    /// (34%) on the side its centre is on, never across the running game.</summary>
    internal static PixelRect PreviewLane(PixelRect rect, PixelRect screen)
    {
        if (screen.Height > screen.Width)
        {
            var bottom = rect.Y + rect.Height / 2.0 > screen.Y + screen.Height / 2.0;
            var h = (int)(screen.Height * .34);
            return new PixelRect(screen.X, bottom ? screen.Y + screen.Height - h : screen.Y, screen.Width, h);
        }
        var right = rect.X + rect.Width / 2.0 > screen.X + screen.Width / 2.0;
        var w = (int)(screen.Width * .34);
        return new PixelRect(right ? screen.X + screen.Width - w : screen.X, screen.Y, w, screen.Height);
    }

    /// <summary>WPF FlashService.cs:1014-1025: an authored burst draws distinct pictures (source identity, as
    /// GetChaosImagePaths) plus <see cref="BurstSpareCandidates"/> spares. A remote pick keeps its item, so the
    /// flash records its URL and plays its clip.</summary>
    internal static List<(string Path, RemoteFlashItem? Remote)> DistinctPicks(int count, AppSettings s)
    {
        var remotes = new Dictionary<string, RemoteFlashItem>(StringComparer.Ordinal);
        var picked = global::ConditioningControlPanel.Avalonia.Views.Chaos.ChaosGifCascadeOverlay.PickFiles(count + BurstSpareCandidates, s, () =>
        {
            var item = RemoteFlashSource.TryTake(Rng);
            if (item is { } r) remotes[r.PosterPath] = r;
            return item;
        });
        var picks = new List<(string, RemoteFlashItem?)>(picked.Count);
        foreach (var p in picked)
        {
            if (!p.StartsWith('\0')) { picks.Add((p, null)); continue; }
            var parts = p.Split('\0');
            if (parts.Length < 2 || parts[1].Length == 0) continue;
            picks.Add((parts[1], remotes.TryGetValue(parts[1], out var item) ? item : null));
        }
        return picks;
    }
}
