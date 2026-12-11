// PORTED from WPF GlassroadHostService.Pictures.cs: the race's Scrolller stills and clips bridge.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Chaos;
using ConditioningControlPanel.Services.Fyp.Online;
using ConditioningControlPanel.Services.Glassroad;
using ConditioningControlPanel.Services.GoonGame;
using Newtonsoft.Json.Linq;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Games;

internal sealed partial class GameWindow
{
    internal interface IGlassroadPictures : IDisposable
    {
        void Start(IReadOnlyList<string> channels);
    }

    private sealed class GlassroadPool : IGlassroadPictures
    {
        private readonly GoonOnlineMedia _pool;
        public GlassroadPool(GoonOnlineMedia pool)
        {
            // The Core pool owns these copies until Off or Dispose; the server serves this copy prefix only.
            GoonOnlineMedia.Materialize = DtrhRemoteMedia.AssetsTempCopier.Materialize;
            GoonOnlineMedia.ReleaseTempFile = DtrhRemoteMedia.AssetsTempCopier.Release;
            _pool = pool;
        }
        public void Start(IReadOnlyList<string> channels) => _pool.Start(channels);
        public void Dispose() => _pool.Dispose();
    }

    internal static Func<Action<GoonOnlineMedia.Snapshot>, IGlassroadPictures> GlassroadPoolFactory = callback => new GlassroadPool(GoonOnlineMedia.ForGame("race3d", callback));
    internal Func<Task<bool>>? GlassroadAskConsent;
    internal Func<Task<string?>>? GlassroadPickFolder;
    private IGlassroadPictures? _grPictures;
    private DispatcherTimer? _grPicturesTimer;
    private IReadOnlyList<string> _grPictureUrls = Array.Empty<string>();
    private IReadOnlyList<string> _grPictureClips = Array.Empty<string>();
    private List<string> _grNiches = new();
    private IReadOnlyList<string> _grChannels = Array.Empty<string>();
    private int _grPictureOffset, _grPictureVersion, _grSettingVersion;
    private bool _grWritingSetting;

    // WPF GlassroadHostService.OwnMedia.cs:20: one active walk, with the result sent to the asking window.
    private bool _grOwnListInFlight, _grOwnPickInFlight, _grOwnMediaFellBackToScrolller;
    internal Task GlassroadOwnPending { get; private set; } = Task.CompletedTask;

    internal const int GlassroadScrolllerMinPool = 16;
    internal const int GlassroadScrolllerMaxFiles = 48;
    internal const string GlassroadScrolllerIndexFile = ".cache-index.json";
    internal static readonly TimeSpan GlassroadScrolllerMaxAge = TimeSpan.FromHours(24);
    internal static Func<string>? GlassroadScrolllerCacheDirOverride;
    internal static Func<DateTime> GlassroadScrolllerUtcNow = () => DateTime.UtcNow;
    private static readonly object GlassroadScrolllerCacheLock = new();

    internal static string GlassroadScrolllerCacheDir()
    {
        if (GlassroadScrolllerCacheDirOverride != null) return GlassroadScrolllerCacheDirOverride();
        return Path.Combine(CorePaths.UserData, "glassroad-scrolller-cache");
    }

    private static bool IsProtectedUserFolder(string cacheDir)
    {
        try
        {
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(cacheDir));
            if (string.Equals(full, Path.TrimEndingDirectorySeparator(Path.GetFullPath(CorePaths.UserData)), StringComparison.Ordinal))
                return true;
            if (string.Equals(full, Path.TrimEndingDirectorySeparator(Path.GetFullPath(CorePaths.EffectiveAssets)), StringComparison.Ordinal))
                return true;
            var picked = CoreSettings.Current.GlassroadMediaFolder;
            if (!string.IsNullOrWhiteSpace(picked)
                && string.Equals(full, Path.TrimEndingDirectorySeparator(Path.GetFullPath(picked)), StringComparison.Ordinal))
                return true;
            return false;
        }
        catch { return true; }
    }

    private static Dictionary<string, DateTime> LoadScrolllerManifest(string cacheDir)
    {
        var map = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        var path = Path.Combine(cacheDir, GlassroadScrolllerIndexFile);
        if (!File.Exists(path)) return map;
        try
        {
            using var sr = new StreamReader(path, Encoding.UTF8);
            using var reader = new Newtonsoft.Json.JsonTextReader(sr)
            {
                DateParseHandling = Newtonsoft.Json.DateParseHandling.None,
            };
            var obj = JObject.Load(reader);
            foreach (var prop in obj.Properties())
            {
                if (prop.Value.Type == JTokenType.Date && prop.Value is JValue { Value: DateTime rawDt })
                {
                    map[prop.Name] = rawDt.Kind == DateTimeKind.Utc ? rawDt : rawDt.ToUniversalTime();
                }
                else if (prop.Value.Type == JTokenType.String
                    && DateTime.TryParse((string?)prop.Value, System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.RoundtripKind, out var dt))
                {
                    map[prop.Name] = dt.Kind == DateTimeKind.Utc ? dt : dt.ToUniversalTime();
                }
            }
        }
        catch { }
        return map;
    }

    private static void SaveScrolllerManifest(string cacheDir, Dictionary<string, DateTime> map)
    {
        try
        {
            var path = Path.Combine(cacheDir, GlassroadScrolllerIndexFile);
            if (map.Count == 0)
            {
                if (File.Exists(path)) File.Delete(path);
                return;
            }
            var obj = new JObject();
            foreach (var kvp in map.OrderBy(k => k.Key, StringComparer.Ordinal))
                obj[kvp.Key] = kvp.Value.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture);
            var tmp = Path.Combine(cacheDir, ".cache-index.tmp");
            File.WriteAllText(tmp, obj.ToString(Newtonsoft.Json.Formatting.None));
            File.Move(tmp, path, overwrite: true);
        }
        catch { }
    }

    private static bool IsExpiredScrolllerTimestamp(DateTime downloadedUtc, DateTime nowUtc)
    {
        var age = nowUtc - downloadedUtc;
        return age >= GlassroadScrolllerMaxAge || -age >= GlassroadScrolllerMaxAge;
    }

    private static DateTime EffectiveScrolllerTimestampUtc(string filePath, Dictionary<string, DateTime> manifest)
    {
        var mtimeUtc = File.GetLastWriteTimeUtc(filePath);
        var name = Path.GetFileName(filePath);
        if (manifest.TryGetValue(name, out var recordedUtc) && recordedUtc < mtimeUtc)
            return recordedUtc;
        return mtimeUtc;
    }

    internal static int SweepExpiredGlassroadScrolllerCache()
    {
        string cacheDir;
        try { cacheDir = GlassroadScrolllerCacheDir(); }
        catch { return 0; }
        if (string.IsNullOrWhiteSpace(cacheDir) || IsProtectedUserFolder(cacheDir)) return 0;

        lock (GlassroadScrolllerCacheLock)
        {
            if (!Directory.Exists(cacheDir)) return 0;
            var nowUtc = GlassroadScrolllerUtcNow();
            var manifest = LoadScrolllerManifest(cacheDir);
            bool manifestDirty = false;
            int deleted = 0;

            foreach (var filePath in Directory.EnumerateFiles(cacheDir))
            {
                var name = Path.GetFileName(filePath);
                if (string.Equals(name, GlassroadScrolllerIndexFile, StringComparison.Ordinal)) continue;

                DateTime effectiveUtc;
                try { effectiveUtc = EffectiveScrolllerTimestampUtc(filePath, manifest); }
                catch { continue; }

                if (IsExpiredScrolllerTimestamp(effectiveUtc, nowUtc))
                {
                    try
                    {
                        File.Delete(filePath);
                        deleted++;
                        if (manifest.Remove(name)) manifestDirty = true;
                    }
                    catch { }
                }
            }

            foreach (var key in manifest.Keys.ToArray())
            {
                if (!File.Exists(Path.Combine(cacheDir, key)) || IsExpiredScrolllerTimestamp(manifest[key], nowUtc))
                {
                    manifest.Remove(key);
                    manifestDirty = true;
                }
            }

            if (manifestDirty) SaveScrolllerManifest(cacheDir, manifest);
            return deleted;
        }
    }

    internal static int PurgeAllGlassroadScrolllerCache()
    {
        string cacheDir;
        try { cacheDir = GlassroadScrolllerCacheDir(); }
        catch { return 0; }
        if (string.IsNullOrWhiteSpace(cacheDir) || IsProtectedUserFolder(cacheDir)) return 0;

        lock (GlassroadScrolllerCacheLock)
        {
            if (!Directory.Exists(cacheDir)) return 0;
            int deleted = 0;
            foreach (var filePath in Directory.EnumerateFiles(cacheDir))
            {
                var name = Path.GetFileName(filePath);
                try
                {
                    File.Delete(filePath);
                    if (!name.StartsWith('.')) deleted++;
                }
                catch { }
            }
            return deleted;
        }
    }

    private static List<GlassroadOwnMediaSelection.Source> EnumerateScrolllerCacheSources(string cacheDir)
    {
        if (string.IsNullOrWhiteSpace(cacheDir) || !Directory.Exists(cacheDir))
            return new List<GlassroadOwnMediaSelection.Source>();
        var list = EnumerateGlassroadFolderSources(cacheDir);
        lock (GlassroadScrolllerCacheLock)
        {
            var manifest = LoadScrolllerManifest(cacheDir);
            list.Sort((a, b) =>
            {
                var tb = EffectiveScrolllerTimestampUtc(b.Path, manifest);
                var ta = EffectiveScrolllerTimestampUtc(a.Path, manifest);
                int cmp = tb.CompareTo(ta);
                return cmp != 0 ? cmp : StringComparer.Ordinal.Compare(a.Path, b.Path);
            });
        }
        return list;
    }

    internal static string? PersistScrolllerCacheFile(string srcPath, string itemUrl, string? cacheDir)
    {
        if (string.IsNullOrWhiteSpace(cacheDir) || string.IsNullOrWhiteSpace(srcPath) || !File.Exists(srcPath))
            return null;
        if (IsProtectedUserFolder(cacheDir) || !GlassroadOwnMediaSelection.TryClassify(srcPath, out _)) return null;
        var ext = Path.GetExtension(srcPath).ToLowerInvariant();
        var key = string.IsNullOrWhiteSpace(itemUrl) ? srcPath : itemUrl;
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))).ToLowerInvariant()[..24] + ext;
        try
        {
            lock (GlassroadScrolllerCacheLock)
            {
                Directory.CreateDirectory(cacheDir);
                var nowUtc = GlassroadScrolllerUtcNow();
                var manifest = LoadScrolllerManifest(cacheDir);
                var dest = Path.Combine(cacheDir, hash);
                if (File.Exists(dest))
                {
                    var effectiveUtc = EffectiveScrolllerTimestampUtc(dest, manifest);
                    if (!IsExpiredScrolllerTimestamp(effectiveUtc, nowUtc))
                    {
                        // Never silently extend an existing non-expired entry's 24h TTL.
                        if (!manifest.ContainsKey(hash))
                        {
                            manifest[hash] = effectiveUtc;
                            SaveScrolllerManifest(cacheDir, manifest);
                        }
                        return hash;
                    }
                    if (string.Equals(Path.GetFullPath(srcPath), Path.GetFullPath(dest), StringComparison.Ordinal))
                    {
                        File.Delete(dest);
                        manifest.Remove(hash);
                        SaveScrolllerManifest(cacheDir, manifest);
                        return null;
                    }
                    File.Delete(dest);
                    manifest.Remove(hash);
                }

                var tmp = Path.Combine(cacheDir, "." + hash + ".tmp");
                File.Copy(srcPath, tmp, overwrite: true);
                File.Move(tmp, dest, overwrite: true);
                try { File.SetLastWriteTimeUtc(dest, nowUtc); } catch { }
                manifest[hash] = nowUtc;
                SaveScrolllerManifest(cacheDir, manifest);
                return hash;
            }
        }
        catch (Exception ex)
        {
            Log.Debug("Glassroad: failed to persist Scrolller cache file: {E}", ex.Message);
            return null;
        }
    }

    private static void TrimScrolllerCache(string cacheDir, int maxFiles)
    {
        try
        {
            if (IsProtectedUserFolder(cacheDir) || !Directory.Exists(cacheDir)) return;
            lock (GlassroadScrolllerCacheLock)
            {
                var manifest = LoadScrolllerManifest(cacheDir);
                var files = new DirectoryInfo(cacheDir).GetFiles()
                    .Where(f => !f.Name.StartsWith('.'))
                    .OrderByDescending(f => EffectiveScrolllerTimestampUtc(f.FullName, manifest))
                    .ToList();
                bool dirty = false;
                for (int i = maxFiles; i < files.Count; i++)
                {
                    try
                    {
                        var name = files[i].Name;
                        files[i].Delete();
                        if (manifest.Remove(name)) dirty = true;
                    }
                    catch { }
                }
                if (dirty) SaveScrolllerManifest(cacheDir, manifest);
            }
        }
        catch { }
    }

    private static string? CurrentGlassroadFolderName()
    {
        try
        {
            var folder = CoreSettings.Current.GlassroadMediaFolder;
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return null;
            var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)));
            return string.IsNullOrWhiteSpace(name) ? null : name;
        }
        catch { return null; }
    }

    private void OnGlassroadOwnMediaList()
    {
        var server = _server;
        if (!_grOpen || _closing || server == null || _grOwnListInFlight) return;
        _grOwnListInFlight = true;
        var pickedFolder = CoreSettings.Current.GlassroadMediaFolder;
        if (!string.IsNullOrWhiteSpace(pickedFolder) && Directory.Exists(pickedFolder))
        {
            _grOwnMediaFellBackToScrolller = false;
            var fullFolder = Path.GetFullPath(pickedFolder);
            server.SetGlassroadFolder(fullFolder);
            GlassroadOwnPending = Task.Run(() =>
            {
                try
                {
                    var sources = EnumerateGlassroadFolderSources(fullFolder);
                    return GlassroadOwnMediaSelection.Rows(sources, fullFolder, new Random(), server.GlassroadFolderUrl);
                }
                catch (Exception ex)
                {
                    Log.Debug("Glassroad: picked folder listing failed ({Type})", ex.GetType().Name);
                    return new JArray();
                }
            }).ContinueWith(t => Dispatcher.UIThread.Post(() =>
            {
                _grOwnListInFlight = false;
                if (!_grOpen || _closing || !ReferenceEquals(server, _server) || t.Status != TaskStatus.RanToCompletion) return;
                if (t.Result.Count == 0) server.SetGlassroadFolder(null);
                PostNow(GlassroadOwnMediaSelection.Frame(t.Result, fullFolder, asked: false,
                    reason: t.Result.Count == 0 ? "empty" : null));
            }), TaskScheduler.Default);
            return;
        }
        server.SetGlassroadFolder(null);
        var root = CorePaths.EffectiveAssets;
        var settings = CoreSettings.Current;
        var disabled = settings.DisabledAssetPaths.ToArray();
        var folders = settings.DisabledAssetFolders.ToArray();
        var allowScrolllerFallback = GlassroadPicturesOn();
        GlassroadOwnPending = Task.Run(() =>
        {
            try
            {
                // Identity URLs retain the full relative path until the selection rules build the response.
                var media = GameMediaManifest.Build(root, rel => rel, disabled, disabledFolders: folders, maxEntries: GameMediaManifest.MaxEntries * 2);
                var sources = media.Images.Select(e => (e.Url, Image: true))
                    .Concat(media.Videos.Select(e => (e.Url, Image: false)))
                    .Select(e => new GlassroadOwnMediaSelection.Source(Path.Combine(root, e.Url), e.Image));
                var rows = GlassroadOwnMediaSelection.Rows(sources, root, new Random(), server.AssetUrl);
                if (rows.Count == 0 && allowScrolllerFallback)
                {
                    SweepExpiredGlassroadScrolllerCache();
                    var cacheDir = GlassroadScrolllerCacheDir();
                    var cached = EnumerateScrolllerCacheSources(cacheDir);
                    if (cached.Count > 0)
                    {
                        server.SetGlassroadScrolllerFolder(cacheDir);
                        return (Rows: GlassroadOwnMediaSelection.Rows(cached, cacheDir, new Random(), server.GlassroadScrolllerUrl), FellBackToScrolller: true);
                    }
                    return (Rows: rows, FellBackToScrolller: true);
                }
                return (Rows: rows, FellBackToScrolller: false);
            }
            catch (Exception ex)
            {
                Log.Debug("Glassroad: own library listing failed ({Type})", ex.GetType().Name);
                return (Rows: new JArray(), FellBackToScrolller: false);
            }
        }).ContinueWith(t => Dispatcher.UIThread.Post(() =>
        {
            _grOwnListInFlight = false;
            if (!_grOpen || _closing || !ReferenceEquals(server, _server) || t.Status != TaskStatus.RanToCompletion) return;
            _grOwnMediaFellBackToScrolller = t.Result.FellBackToScrolller;
            PostNow(GlassroadOwnMediaSelection.Frame(t.Result.Rows, "", asked: false));
            if (t.Result.FellBackToScrolller && GlassroadPicturesOn())
            {
                EnsureGlassroadPicturesTimer();
                if (t.Result.Rows.Count < GlassroadScrolllerMinPool)
                    StartGlassroadPictures();
            }
        }), TaskScheduler.Default);
    }

    internal Task OnGlassroadOwnMediaPickAsync()
    {
        if (!_grOpen || _closing || _grOwnPickInFlight || _server is not { } server) return Task.CompletedTask;
        _grOwnPickInFlight = true;
        var run = RunGlassroadOwnMediaPickAsync(server);
        GlassroadOwnPending = run;
        return run;
    }

    private async Task RunGlassroadOwnMediaPickAsync(WebAssetServer server)
    {
        try
        {
            var folder = GlassroadPickFolder != null ? await GlassroadPickFolder() : await PickGlassroadFolderAsync();
            if (!_grOpen || _closing || !ReferenceEquals(server, _server)) return;
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            {
                PostNow(GlassroadOwnMediaSelection.Frame(new JArray(), "", asked: true, reason: "cancelled"));
                return;
            }
            var fullFolder = Path.GetFullPath(folder);
            server.SetGlassroadFolder(fullFolder);
            var rows = await Task.Run(() =>
            {
                var sources = EnumerateGlassroadFolderSources(fullFolder);
                return GlassroadOwnMediaSelection.Rows(sources, fullFolder, new Random(), server.GlassroadFolderUrl);
            });
            if (!_grOpen || _closing || !ReferenceEquals(server, _server)) return;
            if (rows.Count == 0)
            {
                server.SetGlassroadFolder(null);
                PostNow(GlassroadOwnMediaSelection.Frame(rows, fullFolder, asked: true, reason: "empty"));
                return;
            }
            CoreSettings.Current.GlassroadMediaFolder = fullFolder;
            CoreSettings.Save();
            Log.Information("Glassroad: picked media folder answered with {N} files", rows.Count);
            PostNow(GlassroadOwnMediaSelection.Frame(rows, fullFolder, asked: true));
        }
        catch (Exception ex)
        {
            Log.Debug("Glassroad: folder pick failed ({E})", ex.Message);
            if (_grOpen && !_closing)
                PostNow(GlassroadOwnMediaSelection.Frame(new JArray(), "", asked: true, reason: "cancelled"));
        }
        finally
        {
            _grOwnPickInFlight = false;
        }
    }

    private void OnGlassroadOwnMediaClearFolder()
    {
        CoreSettings.Current.GlassroadMediaFolder = null;
        CoreSettings.Save();
        _server?.SetGlassroadFolder(null);
        OnGlassroadOwnMediaList();
    }

    private async Task<string?> PickGlassroadFolderAsync()
    {
        var provider = IsVisible ? StorageProvider
            : Windows.MainShellWindow.Current is { IsVisible: true } main ? main.StorageProvider : StorageProvider;
        var picked = await provider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Pick a folder of pictures or videos",
            AllowMultiple = false,
        });
        return picked.FirstOrDefault()?.TryGetLocalPath();
    }

    private static List<GlassroadOwnMediaSelection.Source> EnumerateGlassroadFolderSources(string folder)
    {
        var list = new List<GlassroadOwnMediaSelection.Source>();
        var rootFull = Path.GetFullPath(folder);
        var sep = Path.DirectorySeparatorChar;
        var rootWithSep = rootFull.TrimEnd(sep) + sep;
        string rootRealWithSep;
        try { rootRealWithSep = ResolveRealPath(rootFull).TrimEnd(sep) + sep; }
        catch { return list; }

        var visitedDirs = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<string>();
        stack.Push(rootFull);
        var opts = new EnumerationOptions
        {
            RecurseSubdirectories = false,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
        };
        while (stack.Count > 0)
        {
            var dir = stack.Pop();
            string dirReal;
            try { dirReal = ResolveRealPath(dir); }
            catch { continue; }
            if (!visitedDirs.Add(dirReal)) continue;

            IEnumerable<string> subDirs;
            try { subDirs = Directory.EnumerateDirectories(dir, "*", opts); }
            catch { continue; }
            foreach (var sub in subDirs)
            {
                var name = Path.GetFileName(sub);
                if (string.IsNullOrEmpty(name) || name.StartsWith('.')) continue;
                if (!LinkStaysInside(sub, rootWithSep, rootRealWithSep)) continue;
                stack.Push(sub);
            }

            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(dir, "*", opts); }
            catch { continue; }
            foreach (var path in files)
            {
                var name = Path.GetFileName(path);
                if (string.IsNullOrEmpty(name) || name.StartsWith('.')) continue;
                if (!GlassroadOwnMediaSelection.TryClassify(path, out bool isImage)) continue;
                if (!LinkStaysInside(path, rootWithSep, rootRealWithSep)) continue;
                list.Add(new GlassroadOwnMediaSelection.Source(path, isImage));
            }
        }
        return list;
    }

    private static bool LinkStaysInside(string path, string rootWithSep, string rootRealWithSep)
    {
        try
        {
            var full = Path.GetFullPath(path);
            if (!full.StartsWith(rootWithSep, StringComparison.Ordinal)) return false;
            var resolved = ResolveRealPath(full);
            return resolved.StartsWith(rootRealWithSep, StringComparison.Ordinal);
        }
        catch { return false; }
    }

    private static string ResolveRealPath(string path, int depth = 0)
    {
        if (depth > 64) throw new IOException("link loop");
        var full = Path.GetFullPath(path);
        var cur = Path.GetPathRoot(full) ?? "";
        var seps = new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar };
        foreach (var seg in full[cur.Length..].Split(seps, StringSplitOptions.RemoveEmptyEntries))
        {
            if (seg == ".") continue;
            if (seg == "..") { cur = Path.GetDirectoryName(cur) ?? cur; continue; }
            var next = Path.Combine(cur, seg);
            FileSystemInfo info = Directory.Exists(next) ? new DirectoryInfo(next) : new FileInfo(next);
            cur = info.LinkTarget is { } target
                ? ResolveRealPath(Path.GetFullPath(Path.Combine(cur, target)), depth + 1)
                : next;
        }
        return cur;
    }

    private static bool GlassroadPicturesOn()
    {
        var s = CoreSettings.Current;
        return GlassroadPictures.On(s.GlassroadPictures, s.MediaSource, s.HasRemoteMediaConsent, s.OfflineMode,
            GlassroadHostRules.RemotePicturesOffered);
    }

    internal async Task SetGlassroadPicturesAsync(JObject o)
    {
        if ((string?)o["key"] != GlassroadPictures.SettingKey || !_grOpen || _closing) return;
        var version = ++_grSettingVersion;
        var s = CoreSettings.Current;
        bool want = o["value"]?.Type == JTokenType.Boolean && (bool)o["value"]!;
        bool asked = o["ask"]?.Type == JTokenType.Boolean && (bool)o["ask"]!;
        if (want && !GlassroadHostRules.RemotePicturesOffered)
        {
            // B2: this host offers no Scrolller pictures. Nothing is asked, nothing is written; the page hears no
            // and keeps My files / Off.
            Post(new { type = "setting", key = GlassroadPictures.SettingKey, value = false });
            return;
        }
        try
        {
            bool consent = false, newConsent = false;
            if (want && asked)
            {
                consent = s.HasRemoteMediaConsent;
                if (!consent)
                {
                    var (title, message) = AssetsTabView.RemoteMediaConsentText();
                    consent = GlassroadAskConsent != null ? await GlassroadAskConsent()
                        : await MessageDialog.AskConsentAsync(this, title, message, MessageIcon.Question);
                    if (!_grOpen || _closing || version != _grSettingVersion) return;
                    newConsent = consent;
                }
            }
            // The page treats its first echo as the answer, so publish only after both writes.
            _grWritingSetting = true;
            try
            {
                if (newConsent) s.RemoteMediaConsented = true;
                if (want && asked && consent) s.GlassroadPictures = true;
                else if (!want) s.GlassroadPictures = false;
                CoreSettings.Save();
            }
            finally { _grWritingSetting = false; }
            bool on = GlassroadPicturesOn();
            if (on) StartGlassroadPictures(); else StopGlassroadPictures();
            Post(new { type = "setting", key = GlassroadPictures.SettingKey, value = on });
        }
        catch (Exception ex) { Log.Warning("Glassroad: picture setting failed: {E}", ex.Message); }
    }

    private void SetGlassroadNiches(JObject o)
    {
        _grNiches = (o["niches"] as JArray)?.Where(t => t.Type == JTokenType.String)
            .Select(t => (string)t!).Distinct(StringComparer.OrdinalIgnoreCase).Take(8).ToList() ?? new List<string>();
        if (GlassroadPicturesOn()) StartGlassroadPictures();
    }

    private void EnsureGlassroadPicturesTimer()
    {
        if (_grPicturesTimer != null) return;
        _grPicturesTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(90) };
        _grPicturesTimer.Tick += (_, _) => OnGlassroadPicturesTimerTick();
        _grPicturesTimer.Start();
    }

    internal void OnGlassroadPicturesTimerTick()
    {
        if (!_grOpen || _closing || _server == null) return;
        int expired = SweepExpiredGlassroadScrolllerCache();
        if (expired > 0)
        {
            string? cacheDir = null;
            List<GlassroadOwnMediaSelection.Source> remaining;
            try
            {
                cacheDir = GlassroadScrolllerCacheDir();
                remaining = EnumerateScrolllerCacheSources(cacheDir);
            }
            catch
            {
                remaining = new List<GlassroadOwnMediaSelection.Source>();
            }

            if (GlassroadPicturesOn())
            {
                if (remaining.Count > 0 && cacheDir != null)
                {
                    _server.SetGlassroadScrolllerFolder(cacheDir);
                    _grPictureUrls = remaining.Where(x => x.IsImage)
                        .Select(x => _server.GlassroadScrolllerUrl(Path.GetRelativePath(cacheDir, x.Path))).ToArray();
                    _grPictureClips = remaining.Where(x => !x.IsImage)
                        .Select(x => _server.GlassroadScrolllerUrl(Path.GetRelativePath(cacheDir, x.Path))).ToArray();
                }
                else
                {
                    _grPictureUrls = Array.Empty<string>();
                    _grPictureClips = Array.Empty<string>();
                }
                _grPictureOffset = 0;
                PostGlassroadFeed();

                if (_grOwnMediaFellBackToScrolller)
                {
                    var rows = remaining.Count > 0 && cacheDir != null
                        ? GlassroadOwnMediaSelection.Rows(remaining, cacheDir, new Random(), _server.GlassroadScrolllerUrl)
                        : new JArray();
                    PostNow(GlassroadOwnMediaSelection.Frame(rows, "", asked: false));
                }

                if (remaining.Count < GlassroadScrolllerMinPool)
                    StartGlassroadPictures(forceFetch: true);
                return;
            }

            if (_grOwnMediaFellBackToScrolller)
                PostNow(GlassroadOwnMediaSelection.Frame(new JArray(), "", asked: false));
            return;
        }

        if (GlassroadPicturesOn())
        {
            _grPictureOffset += GlassroadPictures.Step;
            PostGlassroadFeed();
        }
    }

    internal void OnGlassroadRefreshMediaCache()
    {
        var server = _server;
        if (!_grOpen || _closing || server == null) return;
        PurgeAllGlassroadScrolllerCache();

        if (GlassroadPicturesOn())
        {
            ++_grPictureVersion;
            try { _grPictures?.Dispose(); } catch (Exception ex) { Diag.Swallowed(ex); }
            _grPictures = null;
            _grChannels = Array.Empty<string>();
            _grPictureUrls = Array.Empty<string>();
            _grPictureClips = Array.Empty<string>();
            _grPictureOffset = 0;
            PostGlassroadFeed();
            StartGlassroadPictures(forceFetch: true);
            if (_grOwnMediaFellBackToScrolller)
                PostNow(GlassroadOwnMediaSelection.Frame(new JArray(), "", asked: false));
            return;
        }

        OnGlassroadOwnMediaList();
    }

    private void StartGlassroadPictures(bool forceFetch = false)
    {
        if (!_grOpen || _closing || _server == null || !GlassroadPicturesOn()) return;
        try
        {
            var s = CoreSettings.Current;
            var subs = FypOnlineCoordinator.ResolveChannels(_grNiches, null);
            if (subs.Count == 0) subs = FypOnlineCoordinator.ResolveChannels(s.FypOnlineNiches, s.FypOnlineCustomSubs);

            string? cacheDir = null;
            List<GlassroadOwnMediaSelection.Source>? cached = null;
            try
            {
                SweepExpiredGlassroadScrolllerCache();
                cacheDir = GlassroadScrolllerCacheDir();
                if (!forceFetch && Directory.Exists(cacheDir))
                    cached = EnumerateScrolllerCacheSources(cacheDir);
            }
            catch { }

            if (!forceFetch && cached is { Count: > 0 } && cacheDir != null && _grPictureUrls.Count == 0 && _grPictureClips.Count == 0)
            {
                _server.SetGlassroadScrolllerFolder(cacheDir);
                _grPictureUrls = cached.Where(x => x.IsImage)
                    .Select(x => _server.GlassroadScrolllerUrl(Path.GetRelativePath(cacheDir, x.Path))).ToArray();
                _grPictureClips = cached.Where(x => !x.IsImage)
                    .Select(x => _server.GlassroadScrolllerUrl(Path.GetRelativePath(cacheDir, x.Path))).ToArray();
                PostGlassroadFeed();
            }

            if (!forceFetch && cached is { Count: >= GlassroadScrolllerMinPool })
            {
                EnsureGlassroadPicturesTimer();
                return;
            }

            if (forceFetch && _grPictures != null)
            {
                ++_grPictureVersion;
                try { _grPictures.Dispose(); } catch (Exception ex) { Diag.Swallowed(ex); }
                _grPictures = null;
                _grChannels = Array.Empty<string>();
            }
            else if (_grPictures != null && !subs.SequenceEqual(_grChannels, StringComparer.OrdinalIgnoreCase))
            {
                ++_grPictureVersion;
                _grPictures.Dispose();
                _grPictures = null;
                _grPictureUrls = Array.Empty<string>();
                _grPictureClips = Array.Empty<string>();
                PostGlassroadFeed();
            }
            if (_grPictures == null)
            {
                int version = ++_grPictureVersion;
                _grPictures = GlassroadPoolFactory(snap => OnGlassroadSnapshot(version, snap));
                _grChannels = subs.ToArray();
            }
            _grPictures.Start(subs);
            EnsureGlassroadPicturesTimer();
        }
        catch (Exception ex) { Log.Warning("Glassroad: pictures start failed: {E}", ex.Message); }
    }

    private void StopGlassroadPictures()
    {
        // Dispose also invalidates any snapshots already queued on the UI thread.
        ++_grPictureVersion;
        try { _grPictures?.Dispose(); } catch (Exception ex) { Diag.Swallowed(ex); }
        _grPictures = null;
        _grChannels = Array.Empty<string>();
        _grPicturesTimer?.Stop();
        _grPicturesTimer = null;
        _grPictureUrls = Array.Empty<string>();
        _grPictureClips = Array.Empty<string>();
        PostGlassroadFeed();
    }

    private void OnGlassroadSnapshot(int version, GoonOnlineMedia.Snapshot snap)
    {
        string? cacheDir = null;
        try { cacheDir = GlassroadScrolllerCacheDir(); } catch { }
        var images = snap.Images.Select(i => (i.Path, CachedRel: PersistScrolllerCacheFile(i.Path, i.Url, cacheDir))).ToArray();
        var clips = snap.Videos.Select(i => (i.Path, CachedRel: PersistScrolllerCacheFile(i.Path, i.Url, cacheDir))).ToArray();
        if (cacheDir != null && (images.Any(x => x.CachedRel != null) || clips.Any(x => x.CachedRel != null)))
            TrimScrolllerCache(cacheDir, GlassroadScrolllerMaxFiles);

        Dispatcher.UIThread.Post(() =>
        {
            if (!_grOpen || _closing || version != _grPictureVersion || !GlassroadPicturesOn() || _server == null) return;
            var root = CorePaths.EffectiveAssets;
            bool anyCached = images.Any(x => x.CachedRel != null) || clips.Any(x => x.CachedRel != null);
            if (anyCached && cacheDir != null) _server.SetGlassroadScrolllerFolder(cacheDir);
            _grPictureUrls = images.Select(x => x.CachedRel != null
                ? _server.GlassroadScrolllerUrl(x.CachedRel)
                : _server.AssetUrl(Path.GetRelativePath(root, x.Path))).ToArray();
            _grPictureClips = clips.Select(x => x.CachedRel != null
                ? _server.GlassroadScrolllerUrl(x.CachedRel)
                : _server.AssetUrl(Path.GetRelativePath(root, x.Path))).ToArray();
            PostGlassroadFeed();
            if (_grOwnMediaFellBackToScrolller && anyCached && cacheDir != null)
            {
                var cached = EnumerateScrolllerCacheSources(cacheDir);
                var rows = GlassroadOwnMediaSelection.Rows(cached, cacheDir, new Random(), _server.GlassroadScrolllerUrl);
                PostNow(GlassroadOwnMediaSelection.Frame(rows, "", asked: false));
            }
        });
    }

    private void PostGlassroadFeed()
    {
        if (!_grOpen || _closing) return;
        PostNow(GlassroadPictures.Feed(_grPictureUrls, _grPictureOffset,
            FypOnlineCoordinator.Catalog.Select(n => (n.Id, n.Label)), _grPictureClips));
    }

    private void OnGlassroadSettingsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (_grWritingSetting) return;
        if (e.PropertyName is not ("OfflineMode" or "MediaSource" or "RemoteMediaConsented" or "FypOnlineConsented" or "GlassroadPictures")) return;
        void Apply()
        {
            if (!_grOpen || _closing) return;
            if (GlassroadPicturesOn()) StartGlassroadPictures(); else StopGlassroadPictures();
            Post(new { type = "setting", key = GlassroadPictures.SettingKey, value = GlassroadPicturesOn() });
        }
        if (Dispatcher.UIThread.CheckAccess()) Apply(); else Dispatcher.UIThread.Post(Apply);
    }

    private void DisposeGlassroadPictures()
    {
        ++_grSettingVersion;
        StopGlassroadPictures();
        _server?.SetGlassroadFolder(null);
        _server?.SetGlassroadScrolllerFolder(null);
        _grOwnMediaFellBackToScrolller = false;
        _grNiches.Clear();
        _grPictureOffset = 0;
    }
}
