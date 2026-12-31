#if DEBUG
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Chaos;
using ConditioningControlPanel.Services.GoonGame;
using Newtonsoft.Json.Linq;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>
/// DEBUG desk runs only (compiled out of Release, like the sandbox whitelist): a sandboxed profile has no network, so
/// Racing Thoughts' Scrolller pool can never fill there. With <c>CCP_SANDBOX_PICTURES=&lt;folder&gt;</c> set on such a
/// run, the race's pool hands the page a folder of pictures already fetched from Scrolller (a reviewed capture kit:
/// <c>list.json</c> rows naming <c>stills/</c> and <c>clips/</c> files) through the same <c>.temp</c> copies and
/// snapshot the real pool makes, so every later step (server urls, the shell's media host, the page's feed and its
/// "via Scrolller" credit) is the shipped path. Anything else (no sandbox, no folder) leaves the real pool alone.
/// </summary>
internal static class SandboxPictures
{
    internal static void Install()
    {
        var dir = Environment.GetEnvironmentVariable("CCP_SANDBOX_PICTURES");
        if (!SandboxNet.Active || string.IsNullOrWhiteSpace(dir) || !File.Exists(Path.Combine(dir, "list.json"))) return;
        GameWindow.GlassroadPoolFactory = callback => new Pool(dir, callback);
        Log.Information("SandboxPictures: Racing Thoughts reads its Scrolller pictures from a local kit");
    }

    private sealed class Pool(string dir, Action<GoonOnlineMedia.Snapshot> callback) : GameWindow.IGlassroadPictures
    {
        private readonly List<string> _copies = new();
        private bool _started, _disposed;

        public void Start(IReadOnlyList<string> channels)
        {
            if (_started) return;
            _started = true;
            _ = Task.Run(() =>
            {
                try
                {
                    var rows = (JArray?)JObject.Parse(File.ReadAllText(Path.Combine(dir, "list.json")))["rows"] ?? new JArray();
                    var temp = Path.Combine(CorePaths.EffectiveAssets, ".temp");
                    Directory.CreateDirectory(temp);
                    var images = new List<GoonOnlineMedia.Item>();
                    var videos = new List<GoonOnlineMedia.Item>();
                    foreach (var row in rows)
                    {
                        var file = (string?)row["file"];
                        var source = file == null ? null : Path.Combine(dir, file);
                        if (source == null || !File.Exists(source)) continue;
                        var copy = Path.Combine(temp, $"{DtrhRemoteMedia.CopyPrefix}{Guid.NewGuid():N}{Path.GetExtension(source).ToLowerInvariant()}");
                        File.Copy(source, copy);
                        lock (_copies) { if (_disposed) { File.Delete(copy); return; } _copies.Add(copy); }
                        var item = new GoonOnlineMedia.Item(Path.GetFileName(source), (string?)row["url"] ?? "", copy);
                        ((string?)row["kind"] == "still" ? images : videos).Add(item);
                    }
                    Log.Information("SandboxPictures: {Images} stills and {Clips} clips ready", images.Count, videos.Count);
                    callback(new GoonOnlineMedia.Snapshot("ready", channels.ToArray(), images, videos, images.Count + videos.Count, images.Count + videos.Count));
                }
                catch (Exception ex) { Log.Warning("SandboxPictures: {E}", ex.Message); }
            });
        }

        public void Dispose()
        {
            lock (_copies)
            {
                _disposed = true;
                foreach (var copy in _copies) try { File.Delete(copy); } catch (IOException) { }
                _copies.Clear();
            }
        }
    }
}
#endif
