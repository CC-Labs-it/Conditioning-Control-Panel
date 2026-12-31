using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.BackRoom;
using ConditioningControlPanel.Avalonia.Views.Chaos;
using ConditioningControlPanel.Avalonia.Views.Overlays;

namespace ConditioningControlPanel.Avalonia.Views.BackRoom;

// The room host owns this bridge and calls StopAll on teardown, on the UI thread.
internal sealed class BackRoomFlashBridge
{
    private readonly Action<int, double> _wash;
    private readonly Action<string, int, double, bool, Action> _hero;
    private readonly Action _stopHero;
    private readonly Action _close;
    private readonly Func<bool> _chaosRunning;
    private readonly Func<long> _now;
    private readonly Func<IReadOnlyList<string>> _library;
    private readonly string _assetsRoot, _webRoot;
    private readonly int _port;
    private readonly Func<string, string?>? _resolve;
    private long _washAt = long.MinValue / 2;

    internal BackRoomFlashBridge(Visual host, Func<bool> chaosRunning, string assetsRoot, string webRoot, int port = 0, Func<string, string?>? resolve = null)
        : this((ms, alpha) => ChaosFlashOverlay.Show(host, ms, alpha),
            (path, ms, alpha, still, shown) => ChaosFlashOverlay.ShowHero(host, path, ms, alpha, still, shown),
            ChaosFlashOverlay.StopHero, ChaosFlashOverlay.CloseActive, chaosRunning,
            () => Environment.TickCount64, assetsRoot, webRoot, port, resolve,
            () => OwnImages(ChaosImagePool.GetFiles(), CorePaths.EffectiveAssets, CoreSettings.Current)) { }

    // WPF SnapshotLocalImagePaths is pruned by PruneDeselectedFromPools (FlashService.cs:4385): unticked files never stand in.
    internal static IReadOnlyList<string> OwnImages(List<string> files, string assetsRoot, AppSettings? settings) =>
        AssetFolderExclusion.Enabled(files, assetsRoot, settings);

    internal BackRoomFlashBridge(Action<int, double> wash, Action<string, int, double, bool, Action> hero,
        Action stopHero, Action close, Func<bool> chaosRunning, Func<long> now, string assetsRoot, string webRoot, int port = 0, Func<string, string?>? resolve = null,
        Func<IReadOnlyList<string>>? library = null)
    {
        _library = library ?? (() => Array.Empty<string>());
        _wash = wash; _hero = hero; _stopHero = stopHero; _close = close;
        _chaosRunning = chaosRunning; _now = now; _assetsRoot = assetsRoot; _webRoot = webRoot;
        _port = port; _resolve = resolve;
    }

    internal void GlitchWash(int durationMs, double opacity)
    {
        _washAt = _now();
        _wash(durationMs, opacity);
    }

    internal void GifFull(BackRoomGif gif, int durationMs, double opacity, Action shown)
    {
        if (PicturePath(gif) is { } path) _hero(path, durationMs, opacity, false, shown);
    }

    /// <summary>WPF BackRoomFxServices.LocalFile (:193-210): the local file a desktop overlay draws for a dealt item. A
    /// dealt clip cannot be drawn, so it takes a stand-in; a picture maps back to its file under the two room origins
    /// (or the loopback server). Null when there is nothing local: a remote url is never fetched here.</summary>
    internal string? PicturePath(BackRoomGif? gif)
    {
        if (gif == null) return null;
        return IsDrawablePicture(gif.Url) ? LocalFile(gif.Url) : StandInFor(gif.Key, _library(), _webRoot);
    }

    private string? LocalFile(string url)
    {
        try
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;
            // Breakout deals URLs from its own loopback server. Reuse its file policy.
            if (uri.Scheme == Uri.UriSchemeHttp && uri.Host == "127.0.0.1" && uri.Port == _port
                && (uri.AbsolutePath.StartsWith("/ccp.assets/", StringComparison.Ordinal)
                    || uri.AbsolutePath.StartsWith("/backroom/", StringComparison.Ordinal)))
                return _resolve?.Invoke(uri.AbsolutePath);
            if (uri.Scheme != Uri.UriSchemeHttps) return null;
            var root = uri.Host switch { "ccp.assets" => _assetsRoot, "ccp.game" => _webRoot, _ => null };
            if (string.IsNullOrEmpty(root)) return null;
            var relative = Uri.UnescapeDataString(uri.AbsolutePath).TrimStart('/').Replace('/', Path.DirectorySeparatorChar);
            if (relative.Length == 0) return null;
            var prefix = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var path = Path.GetFullPath(Path.Combine(prefix, relative));
            return path.StartsWith(prefix, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
                && File.Exists(path) ? path : null;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException or UnauthorizedAccessException) { return null; }
    }

    private static readonly string[] DrawableExtensions =
        { ".gif", ".webp", ".png", ".jpg", ".jpeg", ".jfif", ".bmp", ".tif", ".tiff" };

    // WPF BackRoomFxServices.cs:183-191. The extension is read from the path, so a loopback ?ccp_t= token does not hide it.
    internal static bool IsDrawablePicture(string? url) =>
        DrawableExtensions.Contains(Path.GetExtension(Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.AbsolutePath : url ?? string.Empty),
            StringComparer.OrdinalIgnoreCase);

    private const int StandInProbes = 8;
    private const int FallbackLoops = 4; // WPF BackRoomMedia.Slots

    // WPF BackRoomFxServices.cs:222-260: one of the player's own animated files (seeded by the key's digits,
    // at most 8 header reads), else the bundled loop. Null when there is nothing.
    internal static string? StandInFor(string? key, IReadOnlyList<string>? library, string? webRoot)
    {
        int n = 0;
        foreach (var ch in key ?? string.Empty)
            if (char.IsDigit(ch)) n = n * 10 + (ch - '0');

        var own = (library ?? Array.Empty<string>())
            .Where(p => !string.IsNullOrWhiteSpace(p)
                && (Path.GetExtension(p).Equals(".gif", StringComparison.OrdinalIgnoreCase)
                    || Path.GetExtension(p).Equals(".webp", StringComparison.OrdinalIgnoreCase)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var rng = new Random(unchecked(n * 31 + 7));
        for (int i = 0; i < own.Count && i < StandInProbes; i++)
        {
            int j = rng.Next(i, own.Count);
            (own[i], own[j]) = (own[j], own[i]);
            if (Animates(own[i])) return own[i];
        }

        if (string.IsNullOrEmpty(webRoot)) return null;
        var loop = Path.Combine(webRoot, "backroom", "stations", "slot", "fallback", $"gif{n % FallbackLoops}.webp");
        return File.Exists(loop) ? loop : null;
    }

    // WPF BackRoomMedia.ProbeAnimated: a gif by its magic, a webp by its animation flag.
    private static bool Animates(string file)
    {
        if (file.EndsWith(".webp", StringComparison.OrdinalIgnoreCase)) return ChaosGifCascadeOverlay.IsAnimatedWebp(file);
        try
        {
            using var fs = File.OpenRead(file);
            Span<byte> h = stackalloc byte[4];
            return fs.Read(h) == 4 && h[0] == 'G' && h[1] == 'I' && h[2] == 'F' && h[3] == '8';
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    internal void StopAll()
    {
        _stopHero();
        if (_now() - _washAt < 12000 && !_chaosRunning()) _close();
        _washAt = long.MinValue / 2;
    }
}
