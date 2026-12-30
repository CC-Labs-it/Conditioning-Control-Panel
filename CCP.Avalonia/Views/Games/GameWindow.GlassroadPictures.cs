// PORTED from WPF GlassroadHostService.Pictures.cs: the race's Scrolller stills and clips bridge.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
        public GlassroadPool(GoonOnlineMedia pool, Func<bool> chosen)
        {
            // The Core pool owns these copies until Off or Dispose; the server serves this copy prefix only.
            GoonOnlineMedia.Materialize = DtrhRemoteMedia.AssetsTempCopier.Materialize;
            GoonOnlineMedia.ReleaseTempFile = DtrhRemoteMedia.AssetsTempCopier.Release;
            pool.OwnChoiceDownload = DtrhRemoteMedia.OwnChoiceCopier(chosen);
            _pool = pool;
        }
        public void Start(IReadOnlyList<string> channels) => _pool.Start(channels);
        public void Dispose() => _pool.Dispose();
    }

    internal static Func<Action<GoonOnlineMedia.Snapshot>, IGlassroadPictures> GlassroadPoolFactory = callback => new GlassroadPool(GoonOnlineMedia.ForGame("race3d", callback), GlassroadPicturesOn);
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
    private bool _grOwnListInFlight, _grOwnPickInFlight;
    internal Task GlassroadOwnPending { get; private set; } = Task.CompletedTask;

    internal static Func<string>? GlassroadScrolllerCacheDirOverride;
    private static readonly object GlassroadScrolllerCacheLock = new();

    internal static string GlassroadScrolllerCacheDir()
    {
        if (GlassroadScrolllerCacheDirOverride != null) return GlassroadScrolllerCacheDirOverride();
        return Path.Combine(CorePaths.UserData, "glassroad-scrolller-cache");
    }

    internal static bool IsProtectedUserFolder(string cacheDir)
    {
        try
        {
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(cacheDir));
            var userData = Path.TrimEndingDirectorySeparator(Path.GetFullPath(CorePaths.UserData));
            var assets = Path.TrimEndingDirectorySeparator(Path.GetFullPath(CorePaths.EffectiveAssets));
            if (string.Equals(full, userData, StringComparison.Ordinal))
                return true;
            if (string.Equals(full, assets, StringComparison.Ordinal))
                return true;
            var picked = CoreSettings.Current.GlassroadMediaFolder;
            if (!string.IsNullOrWhiteSpace(picked))
            {
                var pickedFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(picked));
                if (string.Equals(full, pickedFull, StringComparison.Ordinal))
                    return true;
            }
            if (Directory.Exists(full))
            {
                var dirInfo = new DirectoryInfo(full);
                if (dirInfo.LinkTarget != null) return true;
                var resolved = Path.TrimEndingDirectorySeparator(ResolveRealPath(full));
                if (string.Equals(resolved, userData, StringComparison.Ordinal)
                    || string.Equals(resolved, assets, StringComparison.Ordinal))
                    return true;
                if (!string.IsNullOrWhiteSpace(picked)
                    && string.Equals(resolved, Path.TrimEndingDirectorySeparator(ResolveRealPath(picked)), StringComparison.Ordinal))
                    return true;
            }
            return false;
        }
        catch { return true; }
    }

    /// <summary>Glassroad keeps no on-disk Scrolller cache (licence 3.4). Any leftover folder from older
    /// builds is swept safely without ever touching user media folders.</summary>
    internal static int SweepExpiredGlassroadScrolllerCache() => PurgeAllGlassroadScrolllerCache();

    internal static int PurgeAllGlassroadScrolllerCache()
    {
        WebAssetServer.ClearSharedScrolllerAtlasCache();
        string cacheDir;
        try { cacheDir = GlassroadScrolllerCacheDir(); }
        catch { return 0; }
        if (string.IsNullOrWhiteSpace(cacheDir) || IsProtectedUserFolder(cacheDir)) return 0;

        lock (GlassroadScrolllerCacheLock)
        {
            if (!Directory.Exists(cacheDir)) return 0;
            if (new DirectoryInfo(cacheDir).LinkTarget != null) return 0;
            int deleted = 0;
            foreach (var filePath in Directory.EnumerateFiles(cacheDir))
            {
                var name = Path.GetFileName(filePath);
                try
                {
                    if (new FileInfo(filePath).LinkTarget != null) continue;
                    File.Delete(filePath);
                    if (!name.StartsWith('.')) deleted++;
                }
                catch { }
            }
            try
            {
                if (!Directory.EnumerateFileSystemEntries(cacheDir).Any())
                    Directory.Delete(cacheDir, recursive: false);
            }
            catch { }
            return deleted;
        }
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
        // "My files" stays strictly local: an empty folder or library never silently falls back to Scrolller.
        GlassroadOwnPending = Task.Run(() =>
        {
            try
            {
                // Identity URLs retain the full relative path until the selection rules build the response.
                var media = GameMediaManifest.Build(root, rel => rel, disabled, disabledFolders: folders, maxEntries: GameMediaManifest.MaxEntries * 2);
                var sources = media.Images.Select(e => (e.Url, Image: true))
                    .Concat(media.Videos.Select(e => (e.Url, Image: false)))
                    .Select(e => new GlassroadOwnMediaSelection.Source(Path.Combine(root, e.Url), e.Image));
                return GlassroadOwnMediaSelection.Rows(sources, root, new Random(), server.AssetUrl);
            }
            catch (Exception ex)
            {
                Log.Debug("Glassroad: own library listing failed ({Type})", ex.GetType().Name);
                return new JArray();
            }
        }).ContinueWith(t => Dispatcher.UIThread.Post(() =>
        {
            _grOwnListInFlight = false;
            if (!_grOpen || _closing || !ReferenceEquals(server, _server) || t.Status != TaskStatus.RanToCompletion) return;
            PostNow(GlassroadOwnMediaSelection.Frame(t.Result, "", asked: false,
                reason: t.Result.Count == 0 ? "empty" : null));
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
        var picked = await VisibleStorageProvider().OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = Loc.Get("media_folder_picker_title"),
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
        string userDataRealWithSep;
        try
        {
            rootRealWithSep = ResolveRealPath(rootFull).TrimEnd(sep) + sep;
            userDataRealWithSep = ResolveRealPath(Path.GetFullPath(CorePaths.UserData)).TrimEnd(sep) + sep;
        }
        catch { return list; }
        var userDataLibraryWithSep = userDataRealWithSep + "assets" + sep;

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
                if (!IsAllowedGlassroadLinkedTarget(sub, rootWithSep, rootRealWithSep, userDataRealWithSep, userDataLibraryWithSep, isDirectory: true, out _))
                    continue;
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
                if (!IsAllowedGlassroadLinkedTarget(path, rootWithSep, rootRealWithSep, userDataRealWithSep, userDataLibraryWithSep, isDirectory: false, out var realPath))
                    continue;
                if (!GlassroadOwnMediaSelection.TryClassify(realPath, out _)) continue;
                list.Add(new GlassroadOwnMediaSelection.Source(path, isImage));
            }
        }
        return list;
    }

    private static bool IsAllowedGlassroadLinkedTarget(
        string path,
        string rootWithSep,
        string rootRealWithSep,
        string userDataRealWithSep,
        string userDataLibraryWithSep,
        bool isDirectory,
        out string realPath)
    {
        realPath = "";
        try
        {
            var sep = Path.DirectorySeparatorChar;
            var full = Path.GetFullPath(path);
            if (!full.StartsWith(rootWithSep, StringComparison.Ordinal)) return false;

            realPath = ResolveRealPath(full);
            if (isDirectory ? !Directory.Exists(realPath) : !File.Exists(realPath)) return false;

            static bool HasDotSegment(string rel) =>
                rel.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries).Any(seg => seg.StartsWith('.'));

            var realWithSep = realPath.TrimEnd(sep) + sep;
            // Reject symlinks resolving into CorePaths.UserData (profile folder), except its default library (<UserData>/assets without dot-folders).
            if (realWithSep.StartsWith(userDataRealWithSep, StringComparison.Ordinal))
            {
                if (!realWithSep.StartsWith(userDataLibraryWithSep, StringComparison.Ordinal)) return false;
                var relLib = realPath.Length > userDataLibraryWithSep.Length ? realPath[userDataLibraryWithSep.Length..] : "";
                if (HasDotSegment(relLib)) return false;
            }

            if (realWithSep.StartsWith(rootRealWithSep, StringComparison.Ordinal))
            {
                var relReal = Path.GetRelativePath(rootRealWithSep.TrimEnd(sep), realPath);
                return !HasDotSegment(relReal);
            }

            var chosen = FirstTargetOutside(full, rootWithSep, rootRealWithSep);
            var past = realPath == chosen
                ? ""
                : realPath.StartsWith(chosen + sep, StringComparison.Ordinal)
                    ? realPath[(chosen.Length + 1)..]
                    : realPath;
            return !HasDotSegment(past);
        }
        catch { return false; }
    }

    private static string FirstTargetOutside(string full, string rootWithSep, string rootRealWithSep)
    {
        var sep = Path.DirectorySeparatorChar;
        var cur = rootRealWithSep.TrimEnd(sep);
        foreach (var seg in full[rootWithSep.Length..].Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries))
        {
            cur = ResolveRealPath(Path.Combine(cur, seg));
            var curWithSep = cur.TrimEnd(sep) + sep;
            if (!curWithSep.StartsWith(rootRealWithSep, StringComparison.Ordinal)) return cur;
        }
        return cur;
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
        server.ClearScrolllerAtlasCache();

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
            return;
        }

        OnGlassroadOwnMediaList();
    }

    private void StartGlassroadPictures(bool forceFetch = false)
    {
        if (!_grOpen || _closing || _server == null || !GlassroadPicturesOn()) return;
        try
        {
            // Clean any leftover legacy disk cache folder from prior runs; Glassroad keeps Scrolller media ephemeral.
            PurgeAllGlassroadScrolllerCache();
            var s = CoreSettings.Current;
            var subs = FypOnlineCoordinator.ResolveChannels(_grNiches, null);
            if (subs.Count == 0) subs = FypOnlineCoordinator.ResolveChannels(s.FypOnlineNiches, s.FypOnlineCustomSubs);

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
        _server?.ClearScrolllerAtlasCache();
        PostGlassroadFeed();
    }

    private void OnGlassroadSnapshot(int version, GoonOnlineMedia.Snapshot snap)
    {
        var paths = snap.Images.Select(i => i.Path).ToArray();
        var clipPaths = snap.Videos.Select(i => i.Path).ToArray();

        Dispatcher.UIThread.Post(() =>
        {
            if (!_grOpen || _closing || version != _grPictureVersion || !GlassroadPicturesOn() || _server == null) return;
            var root = CorePaths.EffectiveAssets;
            _grPictureUrls = paths.Select(path => _server.AssetUrl(Path.GetRelativePath(root, path))).ToArray();
            _grPictureClips = clipPaths.Select(path => _server.AssetUrl(Path.GetRelativePath(root, path))).ToArray();
            PostGlassroadFeed();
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
        _grNiches.Clear();
        _grPictureOffset = 0;
    }
}
