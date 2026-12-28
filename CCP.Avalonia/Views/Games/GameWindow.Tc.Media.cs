// PORTED from ConditioningControlPanel/Services/Tc/TcHostService.Media.cs (main ed66bf9f44, 41c57f2de9, 7c9a76bca3, d7642c74ce):
// T&C's Scrolller pictures, "Use local files" from the app's own ticked pictures, and the Sparkles medal. Pictures
// are the shared pool on its own "tc" tenants; nothing is fetched before Core TcMediaRules.PicturesOn (app consent, not
// offline, not switched off in this window, and the online source or the game's own yes, AppSettings.TcPictures). Files are served by this window's asset server, so the
// caps carry no mediaOrigin (the page then takes its own origin). Close and panic dispose the pool (CloseTc).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Fyp;
using ConditioningControlPanel.Services.Fyp.Online;
using ConditioningControlPanel.Services.GoonGame;
using ConditioningControlPanel.Services.Sparkles.Claims;
using ConditioningControlPanel.Services.Tc;
using Newtonsoft.Json.Linq;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Games;

internal sealed partial class GameWindow
{
    /// <summary>Test seam: the "tc" pool (WPF GoonOnlineMedia.ForGame("tc"), stills and clips).</summary>
    internal static Func<Action<GoonOnlineMedia.Snapshot>, IGlassroadPictures> TcPoolFactory =
        cb => new GlassroadPool(GoonOnlineMedia.ForGame("tc", cb), TcPicturesChosen);

    /// <summary>The card's yes or the app's online source, as they stand now (a window that hides its pictures drops the pool).</summary>
    private static bool TcPicturesChosen()
    {
        var s = CoreSettings.Current;
        return TcMediaRules.PicturesOn(s.TcPictures, s.MediaSource, s.HasRemoteMediaConsent, s.OfflineMode, offInWindow: false);
    }

    /// <summary>Test seam: the app's consent question (null = the dialog every picture door uses).</summary>
    internal Func<Task<bool>>? TcAskConsent;

    /// <summary>Test seam: native folder picker for T&amp;C "Pick a whole folder" (null = StorageProvider).</summary>
    internal Func<Task<string?>>? TcPickFolder;

    /// <summary>Test seam: Linux GStreamer Ogg demuxer probe (<c>libgstogg.so</c>), null off Linux.</summary>
    internal static Func<bool?> TcOggAudioPresent { get; set; } =
        () => OperatingSystem.IsLinux() ? LinuxDependencies.GstPluginPresent("libgstogg.so") : null;

    /// <summary>Test seam: the library sources (WPF ReadLibrary: the Flash Images disk pool and the ticked videos).</summary>
    internal static Func<IEnumerable<TcOwnMediaRules.Source>> TcLibrarySources = () =>
    {
        var root = CorePaths.EffectiveAssets;
        return FlashOverlay.FlashFiles(CoreSettings.Current).Select(p => new TcOwnMediaRules.Source(p, false))
            .Concat(FypAssetManifest.Build(new FypMetaStore()).Where(e => e.Type == "video")
                .Select(e => new TcOwnMediaRules.Source(Path.Combine(root, e.Id.Replace('/', Path.DirectorySeparatorChar)), true)))
            .ToList();
    };

    private IGlassroadPictures? _tcPictures;
    private DispatcherTimer? _tcPicturesTimer;
    private IReadOnlyList<string> _tcStills = Array.Empty<string>(), _tcClips = Array.Empty<string>(), _tcNiches = Array.Empty<string>();
    // WPF 7.4.7 TcHostService.Media.cs:32-33: the pool's subs and the ask they were drawn for (theme ids plus the
    // page's pictures choice), so a picked niche's subs are drawn once per changed ask.
    private IReadOnlyList<string> _tcPictureSubs = Array.Empty<string>();
    private string? _tcPictureAsk;
    private int _tcPictureOffset, _tcPictureVersion;
    private ScrolllerMiss _tcMiss;   // why the last finished wave brought nothing; kept while a retry runs
    private bool _tcPicturesOffInWindow, _tcOwnListInFlight, _tcOwnPickInFlight, _tcWritingSetting;
    // The settings object this window watches; a cloud restore/reset swaps CoreSettings.Current (Glassroad's rebind).
    private AppSettings? _tcMediaSettings;
    private SettingsService? _tcMediaSettingsService;

    /// <summary>The last own-media-list read (tests await it).</summary>
    internal Task TcOwnMediaPending { get; private set; } = Task.CompletedTask;

    private bool TcPicturesOnNow
    {
        get
        {
            var s = CoreSettings.Current;
            return TcMediaRules.PicturesOn(s.TcPictures, s.MediaSource, s.HasRemoteMediaConsent, s.OfflineMode, _tcPicturesOffInWindow);
        }
    }

    /// <summary>WPF PostInit's media caps: device-origin pictures, the library, Sparkles when signed in.</summary>
    private static JObject TcMediaInit(JObject init)
    {
        var caps = (JObject)init["caps"]!;
        (caps["scrolller"] as JObject)?.Remove("mediaOrigin");   // rows come from this page's own origin
        if (caps["ownMedia"] is JObject own)
        {
            own.Remove("mediaOrigin");
            // WebKitGTK does not implement <input webkitdirectory>, so the host opens the native folder dialog.
            own["pickFolder"] = true;
        }
        return init;
    }

    private static bool TcSparklesOn => SparklesHead.Service != null && !string.IsNullOrEmpty(CoreAccount.UnifiedUserId);

    /// <summary>WPF OnPictureSetting: only a press (<c>ask</c>) can turn pictures on, and only through the app's
    /// consent, asked only when it can matter (41c57f2de9); the press is the game's own yes (<c>TcPictures</c>), so a
    /// local Library source no longer refuses it (d7642c74ce). Off hides pictures for this window and clears that yes;
    /// the Library's source is never touched.</summary>
    internal async Task SetTcPicturesAsync(TcPageFrame f)
    {
        var s = CoreSettings.Current;
        if (f.Value && f.Ask)
        {
            _tcPicturesOffInWindow = false;
            bool yes = false;
            if (!s.HasRemoteMediaConsent && TcMediaRules.ConsentAskMatters(s.OfflineMode))
            {
                var (title, message) = AssetsTabView.RemoteMediaConsentText();
                yes = TcAskConsent != null ? await TcAskConsent()
                    : await MessageDialog.AskConsentAsync(this, title, message, MessageIcon.Question);
                if (!_tcOpen || _closing) return;   // panic during the question: nothing starts
            }
            // The page treats its first echo as the answer, so this press answers below, after both writes.
            _tcWritingSetting = true;
            try
            {
                if (yes) s.RemoteMediaConsented = true;
                if (s.HasRemoteMediaConsent && !s.OfflineMode) s.TcPictures = true;
            }
            finally { _tcWritingSetting = false; }
            try { CoreSettings.Save(); } catch (Exception ex) { Log.Debug("Tc: consent save: {E}", ex.Message); }
        }
        else if (!f.Value)
        {
            _tcPicturesOffInWindow = true;
            if (s.TcPictures != null)
            {
                _tcWritingSetting = true;
                try { s.TcPictures = null; } finally { _tcWritingSetting = false; }
                try { CoreSettings.Save(); } catch (Exception ex) { Log.Debug("Tc: pictures save: {E}", ex.Message); }
            }
        }
        bool on = TcPicturesOnNow;
        if (on) StartTcPictures(); else StopTcPictures();
        Post(TcMediaRules.SettingEcho(on, on || !f.Value ? null : TcMediaRules.RefusalReason(s.HasRemoteMediaConsent, s.OfflineMode)));
    }

    /// <summary>WPF OnAppSettingChanged + PushSetting(KeyConsent) (TcHostService.Feel.cs:107-130): the app's own
    /// settings changed while T&amp;C is open start or stop the pictures (Offline Mode stops them on this call) and
    /// post the new value. Hooked in OpenTc, unhooked in CloseTc.</summary>
    private void HookTcSettings(bool on)
    {
        if (_tcMediaSettings != null) _tcMediaSettings.PropertyChanged -= OnTcSettingsChanged;
        if (_tcMediaSettingsService != null) _tcMediaSettingsService.CurrentReplaced -= OnTcMediaSettingsReplaced;
        _tcMediaSettings = on ? CoreSettings.Current : null;
        _tcMediaSettingsService = on ? CoreSettings.Service : null;
        if (_tcMediaSettings != null) _tcMediaSettings.PropertyChanged += OnTcSettingsChanged;
        if (_tcMediaSettingsService != null) _tcMediaSettingsService.CurrentReplaced += OnTcMediaSettingsReplaced;
    }

    private void OnTcMediaSettingsReplaced() => Dispatcher.UIThread.Post(() =>
    {
        if (!_tcOpen || _closing) return;
        HookTcSettings(true);
        ApplyTcSetting();
    });

    private void OnTcSettingsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (_tcWritingSetting) return;
        if (e.PropertyName is not ("OfflineMode" or "MediaSource" or "RemoteMediaConsented" or "FypOnlineConsented" or "TcPictures")) return;
        if (Dispatcher.UIThread.CheckAccess()) ApplyTcSetting(); else Dispatcher.UIThread.Post(ApplyTcSetting);
    }

    private void ApplyTcSetting()
    {
        if (!_tcOpen || _closing) return;
        bool on = TcPicturesOnNow;
        if (on) StartTcPictures(); else StopTcPictures();
        Post(TcMediaRules.SettingEcho(on, null));
    }

    /// <summary>WPF 7.4.7 OnPictureNiches: theme ids and the pictures choice, already checked by <see cref="TcFrameGate"/>;
    /// the subs come from Core TcMediaRules.ThemeSubs and the app's niche catalog, never from the page. A picked niche's
    /// subs are drawn once per changed ask, so a repeat of the same ask (a source switch, a consent press) keeps the pool
    /// it has.</summary>
    private void SetTcNiches(TcPageFrame f)
    {
        var niches = f.Niches ?? Array.Empty<string>();
        var key = TcPictureAskKey(niches, f.Pictures);
        if (key != _tcPictureAsk || _tcPictureSubs.Count == 0)
        {
            _tcPictureAsk = key;
            _tcNiches = niches;
            _tcMiss = ScrolllerMiss.None;   // the last theme's reason is not this one's
            _tcPictureSubs = TcMediaRules.SubsFor(_tcNiches, f.Pictures);
        }
        if (TcPicturesOnNow) StartTcPictures();
    }

    /// <summary>WPF AskKey: the theme ids, then "|+" (keep the theme's pictures) or "|=" (only the picks) and the picks.</summary>
    internal static string TcPictureAskKey(IReadOnlyList<string> niches, TcPictures? p)
        => string.Join(",", niches) + (p == null ? "" : (p.Keep ? "|+" : "|=") + string.Join(",", p.Niches));

    /// <summary>The subs the pool was last started with (tests read it).</summary>
    internal IReadOnlyList<string> TcPictureSubs => _tcPictureSubs;

    private void StartTcPictures()
    {
        if (!_tcOpen || _closing || _server == null || !TcPicturesOnNow) return;
        try
        {
            if (_tcPictures == null)
            {
                int version = ++_tcPictureVersion;
                _tcPictures = TcPoolFactory(snap => OnTcSnapshot(version, snap));
            }
            if (_tcPictureSubs.Count == 0) _tcPictureSubs = TcMediaRules.SubsFor(_tcNiches);
            _tcPictures.Start(_tcPictureSubs.ToList());
            if (_tcPicturesTimer == null)
            {
                _tcPicturesTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(90) };
                _tcPicturesTimer.Tick += (_, _) => RefreshTcFeed();
                _tcPicturesTimer.Start();
            }
        }
        catch (Exception ex) { Log.Warning("Tc: pictures start failed: {E}", ex.Message); }
    }

    /// <summary>Stops fetching and releases every temp file; queued snapshots are dropped by the version.</summary>
    private void StopTcPictures()
    {
        ++_tcPictureVersion;
        try { _tcPictures?.Dispose(); } catch (Exception ex) { Diag.Swallowed(ex); }
        _tcPictures = null;
        _tcPicturesTimer?.Stop();
        _tcPicturesTimer = null;
        _tcStills = _tcClips = Array.Empty<string>();
        _tcMiss = ScrolllerMiss.None;
        PostTcFeed();
    }

    internal bool TcPicturesRunning => _tcPictures != null;

    private void OnTcSnapshot(int version, GoonOnlineMedia.Snapshot snap)
    {
        var stills = snap.Images.Select(i => i.Path).ToArray();
        var clips = snap.Videos.Select(i => i.Path).ToArray();
        Dispatcher.UIThread.Post(() =>
        {
            if (!_tcOpen || _closing || version != _tcPictureVersion || _server is not { } server) return;
            var root = CorePaths.EffectiveAssets;
            _tcStills = stills.Select(p => server.AssetUrl(Path.GetRelativePath(root, p))).ToArray();
            _tcClips = clips.Select(p => server.AssetUrl(Path.GetRelativePath(root, p))).ToArray();
            // A wave of the theme before this one may still be in the queue: its reason is not this theme's.
            bool current = GoonOnlineMediaRules.CleanSubs(_tcPictureSubs).SequenceEqual(GoonOnlineMediaRules.CleanSubs(snap.Subs), StringComparer.OrdinalIgnoreCase);
            if (current && (snap.State != "loading" || stills.Length > 0))
            {
                if (snap.Miss != _tcMiss && snap.Miss != ScrolllerMiss.None)
                    Log.Warning("Tc: no Scrolller pictures: {Reason} ({Detail})", snap.Miss, snap.MissDetail);
                _tcMiss = snap.Miss;
            }
            PostTcFeed();
        });
    }

    internal void RefreshTcFeed()
    {
        if (!_tcOpen || _closing || _tcPictures == null || !TcPicturesOnNow) return;
        _tcPictureOffset += TcMediaRules.MaxRows / 3;
        // Only the page knows whether Scrolller is still selected. Offer a retry on
        // this 90 second tick only, never on a snapshot emitted by Start itself.
        PostTcFeed(retryPictures: _tcStills.Count == 0);
    }

    private void PostTcFeed(bool retryPictures = false)
    {
        if (!_tcOpen || _closing) return;
        var feed = TcMediaRules.Feed(_tcStills, _tcClips, _tcPictureOffset, _tcMiss);
        if (retryPictures) feed["retryPictures"] = true;
        Post(feed);
    }

    /// <summary>WPF DisposePictures, from CloseTc (panic, X, exit): fetching stops on the same call.</summary>
    private void DisposeTcPictures()
    {
        ++_tcPictureVersion;
        try { _tcPictures?.Dispose(); } catch (Exception ex) { Diag.Swallowed(ex); }
        _tcPictures = null;
        _tcPicturesTimer?.Stop();
        _tcPicturesTimer = null;
        _tcStills = _tcClips = _tcNiches = Array.Empty<string>();
        _tcPictureSubs = Array.Empty<string>();
        _tcPictureAsk = null;
        _tcPictureOffset = 0;
        _tcMiss = ScrolllerMiss.None;
        _tcPicturesOffInWindow = false;
        _server?.SetTcFolder(null);
    }

    /// <summary>WPF OnOwnMediaList (7c9a76bca3): the ticked library, read off the UI thread, one read at a time,
    /// posted only to this window while it is open.</summary>
    private void OnTcOwnMediaList()
    {
        if (_tcOwnListInFlight || _server is not { } server) return;
        _tcOwnListInFlight = true;
        var root = CorePaths.EffectiveAssets;
        TcOwnMediaPending = Task.Run(() => TcOwnMediaRules.Frame(TcOwnMediaRules.Rows(TcLibraryOrNone(), root, TcWebpAnimates,
                TcStat, new Random(), server.AssetUrl)))
            .ContinueWith(t => Dispatcher.UIThread.InvokeAsync(() =>
            {
                _tcOwnListInFlight = false;
                if (t.Status != TaskStatus.RanToCompletion) { Log.Debug("Tc: own library failed ({E})", t.Exception?.GetBaseException().GetType().Name); return; }
                if (!_tcOpen || _closing) return;
                Log.Information("Tc: own library answered with {N} files", ((JArray)t.Result["rows"]!).Count);
                Post(t.Result);
            }).GetTask(), TaskScheduler.Default).Unwrap();
    }

    /// <summary>Native folder picker for T&amp;C "Pick a whole folder" (own-media-pick). WebKitGTK exposes
    /// webkitdirectory in DOM but opens a file chooser instead of a directory chooser.</summary>
    internal Task OnTcOwnMediaPickAsync()
    {
        if (_tcOwnPickInFlight || _server is not { } server) return Task.CompletedTask;
        _tcOwnPickInFlight = true;
        var run = RunTcOwnMediaPickAsync(server);
        TcOwnMediaPending = run;
        return run;
    }

    private async Task RunTcOwnMediaPickAsync(WebAssetServer server)
    {
        try
        {
            var folder = TcPickFolder != null ? await TcPickFolder() : await PickTcFolderAsync();
            if (!_tcOpen || _closing) return;
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            {
                Post(TcOwnMediaRules.Frame(new JArray(), "", asked: true, reason: "cancelled"));
                return;
            }
            var fullFolder = Path.GetFullPath(folder);
            server.SetTcFolder(fullFolder);
            var rows = await Task.Run(() =>
            {
                var sources = EnumerateTcFolderSources(fullFolder);
                return TcOwnMediaRules.Rows(sources, fullFolder, TcWebpAnimates, TcStat, new Random(), server.TcFolderUrl);
            });
            if (!_tcOpen || _closing) return;
            if (rows.Count == 0) server.SetTcFolder(null);
            Log.Information("Tc: picked folder answered with {N} files", rows.Count);
            Post(TcOwnMediaRules.Frame(rows, fullFolder, asked: true));
        }
        catch (Exception ex)
        {
            Log.Debug("Tc: folder pick failed ({E})", ex.Message);
            if (_tcOpen && !_closing)
                Post(TcOwnMediaRules.Frame(new JArray(), "", asked: true, reason: "cancelled"));
        }
        finally
        {
            _tcOwnPickInFlight = false;
        }
    }

    internal IStorageProvider VisibleStorageProvider() =>
        IsVisible ? StorageProvider
        : Windows.MainShellWindow.Current is { IsVisible: true } main ? main.StorageProvider
        : global::Avalonia.Application.Current?.ApplicationLifetime is global::Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime d
          && d.Windows.FirstOrDefault(w => w.IsVisible) is { } vis ? vis.StorageProvider
        : StorageProvider;

    private async Task<string?> PickTcFolderAsync()
    {
        var picked = await VisibleStorageProvider().OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = Loc.Get("media_folder_picker_title"),
            AllowMultiple = false,
        });
        return picked.FirstOrDefault()?.TryGetLocalPath();
    }

    private static List<TcOwnMediaRules.Source> EnumerateTcFolderSources(string folder)
    {
        var list = new List<TcOwnMediaRules.Source>();
        var opts = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
        };
        foreach (var path in Directory.EnumerateFiles(folder, "*", opts))
        {
            var rel = Path.GetRelativePath(folder, path);
            if (rel.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(seg => seg.StartsWith('.')))
                continue;
            if (TcOwnMediaRules.Showable(path, video: false))
                list.Add(new TcOwnMediaRules.Source(path, Video: false));
            else if (TcOwnMediaRules.Showable(path, video: true))
                list.Add(new TcOwnMediaRules.Source(path, Video: true));
        }
        return list;
    }

    /// <summary>WPF ReadLibrary: a failed listing still answers own-media (with no rows), so the page's "Use local files"
    /// falls through to its file picker instead of waiting forever.</summary>
    private static IEnumerable<TcOwnMediaRules.Source> TcLibraryOrNone()
    {
        try { return TcLibrarySources(); }
        catch (Exception ex)
        {
            Log.Debug("Tc: own library listing failed ({Type})", ex.GetType().Name);
            return Array.Empty<TcOwnMediaRules.Source>();
        }
    }

    private static bool TcWebpAnimates(string path)
    {
        try
        {
            var head = new byte[30];
            using var fs = File.OpenRead(path);
            return ScrolllerDiskCache.IsAnimatedWebp(head, fs.Read(head, 0, head.Length));
        }
        catch { return false; }
    }

    private static TcOwnMediaRules.Stat? TcStat(string path)
    {
        try
        {
            var fi = new FileInfo(path);
            return fi.Exists ? new TcOwnMediaRules.Stat(fi.Length, new DateTimeOffset(fi.LastWriteTimeUtc).ToUnixTimeMilliseconds()) : null;
        }
        catch { return null; }
    }

    /// <summary>WPF OnRunEnded: always the same claim (finished fee, ending id and minutes); the server prices it.</summary>
    private void OnTcRunEnded(TcPageFrame f)
    {
        if (string.IsNullOrEmpty(f.Ending)) return;
        DeliverSparkles(SparklesGameEnd.Claim(SparklesHead.Service, TcId, "solo", SparklesResult.ForMedal(TcRules.EndingMedal),
            TimeSpan.FromMinutes(f.Minutes), TcMediaRules.ClaimDetail(f.Ending, f.Minutes)));
    }
}
