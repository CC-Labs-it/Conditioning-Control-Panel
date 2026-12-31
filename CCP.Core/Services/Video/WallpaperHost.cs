using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Services.Chaos;
using ConditioningControlPanel.Services.Fyp.Online;
using Serilog;
namespace ConditioningControlPanel.Services;
public interface IWallpaperPlatform
{
    /// <summary>The desktop as it is, as an opaque snapshot <see cref="Restore"/> can put back; null when it cannot
    /// be put back (WPF ReadCurrentWallpaper: the Takeover refuses then).</summary>
    string? Capture();
    /// <summary>Set <paramref name="path"/> as the wallpaper, keeping the user's own fit (the Takeover shuffle).</summary>
    bool Apply(string path);
    bool Restore(string snapshot);
    /// <summary>WPF WriteWouldLoseDesktop (WallpaperService.Collage.cs:289): what one write would destroy that a
    /// restore cannot bring back (a slideshow, Spotlight, a picture per monitor), or null when a write is safe.</summary>
    string? WhyNotWritable() => null;
    /// <summary>WPF CaptureOriginalWallpaper (WallpaperService.Collage.cs:358): Studio > Wallpaper's capture, which
    /// also takes a solid colour (restored by clearing the picture). Null when nothing restorable exists.</summary>
    string? CaptureForCollage() => Capture();
    /// <summary>Set <paramref name="path"/> with a fit of CCP's own (#1544); <see cref="Models.WallpaperFit.Windows"/>
    /// leaves the user's fit alone. The snapshot taken before carries the user's fit back on restore.</summary>
    bool Apply(string path, Models.WallpaperFit fit) => Apply(path);
    /// <summary>WPF WindowsDefaultWallpaper (WallpaperService.cs:654): the system's own stock picture, the first choice
    /// to cover an online picture when the user's own cannot come back; null where the platform has none.</summary>
    string? NeutralPicture() => null;
}
public sealed partial class WallpaperHost
{
    private readonly IWallpaperPlatform _platform;
    private readonly Action? _offerRemote;
    private readonly object _gate = new();
    private Task _tail = Task.CompletedTask;
    private string? _original, _current;
    private volatile bool _closed; // queued shuffles must see shutdown before they start
    // WPF WallpaperService.cs:52-96: a small pool of downloaded stills, filled in the background, and one deferred
    // retry when an activation found both pools empty. The retry only follows a fill that brought files, so a dead
    // CDN cannot spin it (WPF _remoteRetryConsumed).
    private const int RemotePoolTarget = 4;
    private readonly List<string> _remote = new();
    private int _fillInFlight, _purgeGen;
    private bool _pending;
    /// <summary>Downloads up to n usable remote stills and returns their local files. Replaceable by tests.</summary>
    internal Func<int, CancellationToken, Task<List<string>>> RemoteFetch = FetchRemoteAsync;
    internal Action<string> ReleaseRemote = DtrhRemoteMedia.AssetsTempCopier.Release;
    internal Func<Models.AppSettings> Settings = () => CoreSettings.Current;
    /// <summary>The mixed-source roll, 0..n-1. Replaceable by tests.</summary>
    internal Func<int, int> Roll = n => Random.Shared.Next(n);
    internal Task LastFill { get; private set; } = Task.CompletedTask;
    public bool IsActive { get; private set; }
    public Task WhenIdle { get { lock (_gate) return _tail; } }
    private static readonly string[] Extensions = [".jpg", ".jpeg", ".png", ".bmp", ".gif", ".tif", ".tiff"];
    public WallpaperHost(IWallpaperPlatform platform, Action? offerRemote = null)
    {
        _platform = platform;
        _offerRemote = offerRemote;
    }
    private Task<bool> Queue(Func<bool> action)
    {
        lock (_gate)
        {
            var next = _tail.ContinueWith(_ =>
            {
                try { return action(); }
                catch (Exception ex) { Log.Warning(ex, "Wallpaper operation failed"); return false; }
            }, TaskScheduler.Default);
            _tail = next;
            return next;
        }
    }
    public Task<bool> RestoreStaleAsync() => Queue(() => Restore(once: true));
    public Task<bool> ShuffleAsync() => Queue(() => Shuffle());
    private bool Shuffle(bool allowRemoteFill = true)
    {
        lock (_remote) if (_closed) return false;
        // WPF Shuffle :335: the collage owns the desktop while it runs; a Takeover pulse never swaps a raw pool
        // image in over it.
        // ccp-bugs #1606: the moving wallpaper (Dynamic) owns it too; a write under it fights its picture.
        if (_collageRunning || Dynamic?.IsRunning == true) return false;
        if (!IsActive && !string.IsNullOrEmpty(Settings().WallpaperOriginalPath)) Restore(once: true);
        // WPF Activate :138-172, in its order: the desktop check and the capture come before the scan, the remote
        // fill and the empty-library offer, so a desktop that cannot be put back never starts a download or an offer.
        string? captured = null;
        if (!IsActive)
        {
            // WPF Activate :138 (#1584): a slideshow, Spotlight or a picture per monitor cannot be put back with one
            // write, so the Takeover wallpaper is skipped there.
            if (_platform.WhyNotWritable() is { } lost)
            {
                Log.Warning("Wallpaper: Takeover wallpaper skipped: {Why} on the desktop", lost);
                return false;
            }
            captured = _platform.Capture();
            if (string.IsNullOrWhiteSpace(captured)) return false;
        }
        var custom = Settings().WallpaperSourceFolder;
        var folder = Directory.Exists(custom) ? custom : Path.Combine(CorePaths.EffectiveAssets, "wallpapers");
        var pool = Directory.Exists(folder) ? Directory.GetFiles(folder)
            .Where(p => Extensions.Contains(Path.GetExtension(p).ToLowerInvariant())).ToArray() : [];
        string[] remote;
        bool remoteCold;
        lock (_remote)
        {
            // The snapshot and the retry flag are taken under the lock the fill adds its files under (WPF holds _lock
            // across Activate, so its fill waits): a fill that lands now is either in this snapshot or sees the flag.
            // Taken apart, a quick fill could land between them and its retry was lost, or land before the snapshot
            // and turn a cold start into an at-once write (CI red WallpaperRemotePoolTests, 9 Dec).
            remote = RemoteEnabled() ? _remote.ToArray() : [];
            remoteCold = _remote.Count == 0;
            if (pool.Length == 0 && remote.Length == 0 && allowRemoteFill) _pending = !IsActive && RemoteEnabled(); // WPF :211
        }
        if (allowRemoteFill) KickRemoteFill(); // WPF :194, :353: never waits on a download
        if (pool.Length == 0 && remote.Length == 0)
        {
            // WPF :196-208: the online offer and EMI's empty-library line only when an activation found BOTH pools
            // empty; a warm online pool over an empty folder says nothing.
            if (allowRemoteFill && !IsActive && remoteCold) _offerRemote?.Invoke();
            return false;
        }
        // WPF PickImage :412: online draws remote, mixed rolls the ratio; an empty side falls back to the other.
        var s = Settings();
        var useRemote = remote.Length > 0 && (pool.Length == 0 || s.MediaSource == "online"
            || (s.MediaSource == "mixed" && Roll(100) < s.RemoteMediaRatio));
        if (useRemote) pool = remote;
        if (!IsActive)
        {
            _original = captured;
            Settings().WallpaperOriginalPath = captured!;
            CoreSettings.SaveImmediate(); // Before the first write, including crash recovery (#692).
        }
        var choices = pool.Where(p => p != _current).ToArray();
        var image = choices.Length > 0 ? choices[Random.Shared.Next(choices.Length)] : pool[0];
        if (ScrolllerCreditRules.IsScrolllerMedia(image)) _current = image;
        IsActive = true; // A failed write may still have changed part of the desktop.
        var applied = false;
        try { applied = _platform.Apply(image); }
        finally { if (!applied) Restore(); }
        if (!applied) return false;
        _current = image;
        lock (_remote) _pending = false;
        return true;
    }
    public Task<bool> DeactivateAsync()
    {
        lock (_remote) _pending = false; // at once: a pool landing after a stop must not put it back
        // and again in order: a shuffle queued ahead of the stop may have re-armed it
        // WPF Deactivate :254: while the collage owns the desktop, outside teardown (a Takeover pulse revert, a
        // remote stop) must not restore and clear the breadcrumb under it. StopCollage clears the flag first.
        return Queue(() => { lock (_remote) _pending = false; return _collageRunning || Restore(); });
    }
    private bool Restore(bool once = false)
    {
        var original = _original ?? Settings().WallpaperOriginalPath;
        if (string.IsNullOrEmpty(original)) return true;
        var ok = _platform.Restore(original);
        if (!ok && ScrolllerCreditRules.IsScrolllerMedia(_current))
        {
            // WPF :258,314: no usable original while an online picture is up. It may not stay set (licence 3.4).
            var neutral = NeutralPath(_platform.NeutralPicture(), CorePaths.UserData);
            if (neutral != null && _platform.Apply(neutral)) { _current = neutral; IsActive = false; }
            Log.Warning("Wallpaper: no usable original to restore, a neutral picture replaces the online one");
        }
        if (!ok && !once) return false; // In session: keep the breadcrumb so the next launch tries once.
        if (!ok) Log.Warning("Stale wallpaper original {Path} could not be restored; clearing it", original);
        Settings().WallpaperOriginalPath = "";
        CoreSettings.SaveImmediate();
        _original = _current = null;
        IsActive = false;
        return ok;
    }
    public Task<bool> ShutdownAsync()
    {
        // WPF Dispose :935: the collage first, so the restore below is not skipped by its guard.
        StopCollage();
        lock (_remote) { _closed = true; _purgeGen++; _pending = false; }
        return Queue(() =>
        {
            var ok = Restore();
            // WPF Dispose :929: the remote files go only after the desktop left them.
            string[] files;
            lock (_remote) { files = _remote.ToArray(); _remote.Clear(); _pending = false; }
            foreach (var file in files) Release(file);
            return ok;
        });
    }
    private bool RemoteEnabled()
    {
        var s = Settings();
        return s.MediaSource != "local" && s.HasRemoteMediaConsent;
    }
    private void KickRemoteFill()
    {
        int wanted, purgeGen;
        lock (_remote)
        {
            if (_closed || !RemoteEnabled() || (wanted = RemotePoolTarget - _remote.Count) <= 0) return;
            purgeGen = _purgeGen;
        }
        if (Interlocked.CompareExchange(ref _fillInFlight, 1, 0) != 0) return;
        LastFill = Task.Run(async () =>
        {
            var retry = false;
            try
            {
                lock (_remote) if (_closed || purgeGen != _purgeGen) return;
                using var cts = new CancellationTokenSource(60000);
                var files = await RemoteFetch(wanted, cts.Token).ConfigureAwait(false);
                List<string>? discard = null;
                lock (_remote)
                {
                    if (_closed || purgeGen != _purgeGen) discard = files;
                    else
                    {
                        _remote.AddRange(files);
                        retry = files.Count > 0 && _pending;
                    }
                }
                if (discard != null) { foreach (var file in discard) Release(file); return; }
            }
            catch (Exception ex) { Log.Warning("Wallpaper: remote fill failed: {Error}", ex.Message); }
            finally { Interlocked.Exchange(ref _fillInFlight, 0); }
            // WPF RetryPendingActivation :546: one more go, rechecked in order behind any stop.
            if (retry) _ = Queue(() =>
            {
                lock (_remote)
                {
                    if (_closed || IsActive || !_pending || purgeGen != _purgeGen) return false;
                    _pending = false;
                }
                return Shuffle(allowRemoteFill: false);
            });
        });
    }
    private static async Task<List<string>> FetchRemoteAsync(int wanted, CancellationToken ct)
    {
        var coordinator = FypOnlineCoordinator.For("wallpaper", () => FypOnlineCoordinator.ResolveChannels(
            CoreSettings.Current.FypOnlineNiches, CoreSettings.Current.FypOnlineCustomSubs), FeedMediaKind.Image);
        var (entries, error) = await coordinator.FetchBatchAsync(ct).ConfigureAwait(false);
        var files = new List<string>();
        if (error != null) { Log.Warning("Wallpaper: remote fetch reported {Error}", error); return files; }
        foreach (var entry in entries)
        {
            if (files.Count >= wanted || ct.IsCancellationRequested) break;
            // WPF :471: webp and other formats the desktop will not take never cost a download.
            if (!RemoteMediaFormats.Validate(entry, FeedMediaKind.Image, out _) || !IsWallpaperFormat(entry.Url)) continue;
            var file = await DtrhRemoteMedia.AssetsTempCopier.Materialize(entry.Url, ct).ConfigureAwait(false);
            if (string.IsNullOrEmpty(file)) continue;
            if (IsWallpaperFormat(file) && File.Exists(file)) files.Add(file);
            else DtrhRemoteMedia.AssetsTempCopier.Release(file);
        }
        return files;
    }
    internal static bool IsWallpaperFormat(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        var cut = path.IndexOfAny(['?', '#']);
        return Extensions.Contains(Path.GetExtension(cut >= 0 ? path[..cut] : path).ToLowerInvariant());
    }
    /// <summary>WPF EnforceRemoteMaxAge :716: no remote wallpaper stays in the pool, on disk or on the desktop past a
    /// day from its download; <paramref name="all"/> (the off switch) takes every one. True when any went.</summary>
    public Task<bool> EnforceRemoteMaxAgeAsync(bool all = false)
    {
        if (all) lock (_remote) { _purgeGen++; _pending = false; }
        return Queue(() =>
        {
            List<string> stale;
            var at = DateTime.UtcNow + ScrolllerDiskCache.SweepPeriod; // gone before the next hourly sweep would be late
            lock (_remote)
            {
                if (all) { _purgeGen++; _pending = false; }
                stale = _remote.Where(p => all || ScrolllerDiskCache.CopyDue(p, t => ScrolllerCacheBook.IsExpiredAt(t, at))).ToList();
                _remote.RemoveAll(stale.Contains);
            }
            var current = _current;
            var onDesktop = IsActive && current != null && (stale.Contains(current) || (all && ScrolllerCreditRules.IsScrolllerMedia(current)));
            if (stale.Count == 0 && !onDesktop) return false;
            if (onDesktop && !Shuffle(allowRemoteFill: !all) && IsActive) Restore();
            if (all && onDesktop && current != null && !stale.Contains(current)) stale.Add(current);
            foreach (var file in stale) Release(file);
            Log.Information("Wallpaper: {Count} online wallpaper(s) past the day limit removed", stale.Count);
            return true;
        });
    }
    private void Release(string file)
    {
        try { ReleaseRemote(file); }
        catch (Exception ex) { Log.Debug("Wallpaper: temp release failed: {Error}", ex.Message); }
    }
    /// <summary>WPF NeutralWallpaperPath :663: the system's own default picture when it is there, else a plain dark
    /// picture written once into <paramref name="fallbackDir"/>. Null when neither can be had (the desktop is then left
    /// as it is, never cleared).</summary>
    internal static string? NeutralPath(string? systemDefault, string? fallbackDir)
    {
        try
        {
            if (!string.IsNullOrEmpty(systemDefault) && File.Exists(systemDefault)) return systemDefault;
            if (string.IsNullOrEmpty(fallbackDir)) return null;
            var path = Path.Combine(fallbackDir, "wallpaper-neutral.bmp");
            if (!File.Exists(path)) { Directory.CreateDirectory(fallbackDir); File.WriteAllBytes(path, SolidBmp(16, 16, 0x22, 0x20, 0x24)); }
            return path;
        }
        catch { return null; }
    }
    internal static byte[] SolidBmp(int width, int height, byte r, byte g, byte b)
    {
        int row = (width * 3 + 3) & ~3, size = 54 + row * height;
        var bmp = new byte[size];
        bmp[0] = (byte)'B'; bmp[1] = (byte)'M';
        BitConverter.GetBytes(size).CopyTo(bmp, 2);
        BitConverter.GetBytes(54).CopyTo(bmp, 10);
        BitConverter.GetBytes(40).CopyTo(bmp, 14);
        BitConverter.GetBytes(width).CopyTo(bmp, 18);
        BitConverter.GetBytes(height).CopyTo(bmp, 22);
        BitConverter.GetBytes((short)1).CopyTo(bmp, 26);
        BitConverter.GetBytes((short)24).CopyTo(bmp, 28);
        BitConverter.GetBytes(row * height).CopyTo(bmp, 34);
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++) { int i = 54 + y * row + x * 3; bmp[i] = b; bmp[i + 1] = g; bmp[i + 2] = r; }
        return bmp;
    }
}
