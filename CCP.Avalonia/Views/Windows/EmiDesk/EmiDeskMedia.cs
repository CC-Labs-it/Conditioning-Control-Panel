using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ConditioningControlPanel.Services;

namespace ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk;

// UI owns the snapshot. Workers read only immutable copies of the user's exclusions.
internal sealed class EmiDeskMedia
{
    private readonly string _root = CorePaths.EffectiveAssets;
    private readonly long _created = Environment.TickCount64;
    private readonly HashSet<string> _paths = new(CoreSettings.Current.DisabledAssetPaths);
    private readonly HashSet<string> _folders = new(CoreSettings.Current.DisabledAssetFolders);
    private readonly Func<string, bool> _enabled;
    private Task<List<string>>? _images, _videos;
    private Task<(bool Images, bool Videos)>? _available;

    internal EmiDeskMedia() => _enabled = AssetFolderExclusion.EnabledPredicate(_root, CoreSettings.Current);
    internal bool Current => Environment.TickCount64 - _created < 60000 && _root == CorePaths.EffectiveAssets
        && _paths.SetEquals(CoreSettings.Current.DisabledAssetPaths) && _folders.SetEquals(CoreSettings.Current.DisabledAssetFolders);

    internal Task<(bool Images, bool Videos)> Available() => _available ??= Task.Run(() =>
        (Scan(_root, "images", EmiGifRain.Extensions, _enabled, 1).Count != 0,
         Scan(_root, "videos", EmiOffers.VideoExts, _enabled, 1).Count != 0));
    internal Task<List<string>> Images() => _images ??= Task.Run(() => Scan(_root, "images", EmiGifRain.Extensions, _enabled, 4000));
    internal Task<List<string>> Videos() => _videos ??= Task.Run(() => Scan(_root, "videos", EmiOffers.VideoExts, _enabled, 4000));

    internal static List<string> Scan(string root, string folder, string[] extensions, Func<string, bool> enabled, int limit)
    {
        try
        {
            var dir = Path.Combine(root, folder);
            return Directory.Exists(dir) ? Directory.EnumerateFiles(dir, "*.*", SearchOption.AllDirectories)
                .Where(f => extensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
                .Where(enabled).Take(limit).ToList() : new();
        }
        catch (Exception ex) { Serilog.Log.Debug(ex, "[EmiDesk] {Folder} scan failed", folder); return new(); }
    }
}
