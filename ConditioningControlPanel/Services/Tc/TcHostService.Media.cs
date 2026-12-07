using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using ConditioningControlPanel.Services.GoonGame;
using Newtonsoft.Json.Linq;

namespace ConditioningControlPanel.Services.Tc;

// ============================ Scrolller pictures + the Sparkles medal ============================
//
// Pictures follow the Glassroad host (device origin): caps.scrolller, set-setting, setting, scrolller-niches,
// scrolller-feed. The fetch is the shared pool (GoonOnlineMedia, own "tc" tenants), so the daily share, the
// 24 h rule, the off switch and temp-file ownership are the ones every game uses; each file is a plain
// https://ccp.assets/.temp/... url. Nothing is fetched before TcMediaRules.PicturesOn (app consent, not offline,
// and the app's online source or the player's own yes in this game, AppSettings.TcPictures). This host does not advertise sessionOptIn or playWarmup, so scrolller-release,
// scrolller-play and scrolller-view are only logged. Every exit runs DisposePictures through Close.
internal static partial class TcHostService
{
    private const string PicturesTenant = "tc";
    private static readonly TimeSpan PicturesTurn = TimeSpan.FromSeconds(90);

    private static GoonOnlineMedia? _pictures;
    private static DispatcherTimer? _picturesTimer;
    private static IReadOnlyList<string> _pictureStills = Array.Empty<string>();
    private static IReadOnlyList<string> _pictureClips = Array.Empty<string>();
    private static IReadOnlyList<string> _pictureNiches = Array.Empty<string>();
    /// <summary>The subs for the last ask (theme plus the pictures choice) and that ask's key.</summary>
    private static IReadOnlyList<string> _pictureSubs = Array.Empty<string>();
    private static string? _pictureAsk;
    private static int _pictureOffset;
    private static bool _picturesOffInWindow;

    private static bool PicturesOnNow
    {
        get
        {
            var s = App.Settings?.Current;
            return s != null && TcMediaRules.PicturesOn(s.TcPictures, s.MediaSource, s.HasRemoteMediaConsent, s.OfflineMode, _picturesOffInWindow);
        }
    }

    /// <summary>page -&gt; host <c>set-setting media.remoteConsent</c>. Only a player's press (<c>ask</c>) can turn
    /// pictures on, and then only through the app's own consent; that press is also the game's own yes
    /// (<c>TcPictures</c>), so a local Library source no longer refuses it. Off always works: it hides pictures
    /// for this window and clears the game's yes; the Library's source is never touched.</summary>
    private static void OnPictureSetting(TcPageFrame f)
    {
        var s = App.Settings?.Current;
        if (s == null || _host == null) return;
        if (f.Value && f.Ask)
        {
            _picturesOffInWindow = false;
            // The question is asked only when its answer can matter (never offline).
            if (!s.HasRemoteMediaConsent && TcMediaRules.ConsentAskMatters(s.OfflineMode)
                && AskPictureConsent())
            {
                s.RemoteMediaConsented = true;
            }
            if (s.HasRemoteMediaConsent && !s.OfflineMode) s.TcPictures = true;
            try { App.Settings?.Save(); } catch (Exception ex) { App.Logger?.Debug("Tc: consent save: {E}", ex.Message); }
        }
        else if (!f.Value)
        {
            _picturesOffInWindow = true;
            if (s.TcPictures != null)
            {
                s.TcPictures = null;
                try { App.Settings?.Save(); } catch (Exception ex) { App.Logger?.Debug("Tc: pictures save: {E}", ex.Message); }
            }
        }
        bool on = PicturesOnNow;
        if (on) StartPictures();
        else StopPictures();
        var reason = on || !f.Value ? null : TcMediaRules.RefusalReason(s.HasRemoteMediaConsent, s.OfflineMode);
        try { _host?.Post(TcMediaRules.SettingEcho(on, reason)); } catch (Exception ex) { Diag.Swallowed(ex); }
    }

    /// <summary>The app's own consent question, the same words as every other picture door.</summary>
    private static bool AskPictureConsent()
    {
        var message = LocOr(Services.Fyp.Online.RemoteMediaConsentCopy.MessageKey, Services.Fyp.Online.RemoteMediaConsentCopy.Message);
        var title = LocOr(Services.Fyp.Online.RemoteMediaConsentCopy.TitleKey, Services.Fyp.Online.RemoteMediaConsentCopy.Title);
        var owner = _host?.Window;
        var answer = owner != null
            ? MessageBox.Show(owner, message, title, MessageBoxButton.YesNo, MessageBoxImage.Question)
            : MessageBox.Show(message, title, MessageBoxButton.YesNo, MessageBoxImage.Question);
        return answer == MessageBoxResult.Yes;
    }

    private static string LocOr(string key, string fallback)
    {
        var v = Localization.Loc.Get(key);
        return string.IsNullOrEmpty(v) || v == key ? fallback : v;
    }

    /// <summary>page -&gt; host <c>scrolller-niches</c>: theme ids and the pictures choice, already checked by
    /// <see cref="TcFrameGate"/>; the subs come from <see cref="TcMediaRules.ThemeSubs"/> and the app's niche catalog,
    /// never from the page. A picked niche's subs are drawn once per changed ask, so a repeat of the same ask (a source
    /// switch, a consent press) keeps the pool it has.</summary>
    private static void OnPictureNiches(TcPageFrame f)
    {
        var niches = f.Niches ?? Array.Empty<string>();
        var key = AskKey(niches, f.Pictures);
        if (key != _pictureAsk || _pictureSubs.Count == 0)
        {
            _pictureAsk = key;
            _pictureNiches = niches;
            _pictureSubs = TcMediaRules.SubsFor(_pictureNiches, f.Pictures);
        }
        if (PicturesOnNow) StartPictures();
    }

    private static string AskKey(IReadOnlyList<string> niches, TcPictures? p)
        => string.Join(",", niches) + (p == null ? "" : (p.Keep ? "|+" : "|=") + string.Join(",", p.Niches));

    private static void StartPictures()
    {
        try
        {
            if (_host == null) return;
            _pictures ??= GoonOnlineMedia.ForGame(PicturesTenant, OnPictureSnapshot);
            if (_pictureSubs.Count == 0) _pictureSubs = TcMediaRules.SubsFor(_pictureNiches);
            _pictures.Start(_pictureSubs.ToList());
            if (_picturesTimer == null)
            {
                _picturesTimer = new DispatcherTimer { Interval = PicturesTurn };
                _picturesTimer.Tick += (_, _) => { _pictureOffset += TcMediaRules.MaxRows / 3; PostPictureFeed(); };
                _picturesTimer.Start();
            }
        }
        catch (Exception ex) { App.Logger?.Warning("Tc: pictures start failed: {E}", ex.Message); }
    }

    private static void StopPictures()
    {
        try { _pictures?.Off(); } catch (Exception ex) { Diag.Swallowed(ex); }
        _pictureStills = Array.Empty<string>();
        _pictureClips = Array.Empty<string>();
        PostPictureFeed();
    }

    /// <summary>Worker thread -&gt; UI thread: the pool's whole current list.</summary>
    private static void OnPictureSnapshot(GoonOnlineMedia.Snapshot snap)
    {
        var stills = snap.Images.Select(i => i.Url).ToList();
        var clips = snap.Videos.Select(i => i.Url).ToList();
        RunOnUi(() => { _pictureStills = stills; _pictureClips = clips; PostPictureFeed(); });
    }

    private static void PostPictureFeed()
    {
        try { _host?.Post(TcMediaRules.Feed(_pictureStills, _pictureClips, _pictureOffset)); }
        catch (Exception ex) { App.Logger?.Debug("Tc: pictures post failed: {E}", ex.Message); }
    }

    /// <summary>Close: stop fetching and hand back every temp file this window owned.</summary>
    private static void DisposePictures()
    {
        try { _picturesTimer?.Stop(); } catch (Exception ex) { Diag.Swallowed(ex); }
        _picturesTimer = null;
        try { _pictures?.Dispose(); } catch (Exception ex) { Diag.Swallowed(ex); }
        _pictures = null;
        _pictureStills = Array.Empty<string>();
        _pictureClips = Array.Empty<string>();
        _pictureNiches = Array.Empty<string>();
        _pictureSubs = Array.Empty<string>();
        _pictureAsk = null;
        _pictureOffset = 0;
        _picturesOffInWindow = false;
    }

    // ============================ the app's own pictures ("Use local files") ============================

    private static bool _ownListInFlight;

    /// <summary>page -&gt; host <c>own-media-list</c> (CONTRACT.md 3.3, the library): the ticked images and videos of the
    /// asset library, read off the UI thread and posted to the window that asked. One read at a time.</summary>
    private static void OnOwnMediaList()
    {
        if (_host == null || _ownListInFlight) return;
        _ownListInFlight = true;
        var asked = _host;
        _ = Task.Run(() => TcOwnMediaRules.Frame(ReadLibrary())).ContinueWith(t => RunOnUi(() =>
        {
            _ownListInFlight = false;
            if (t.Status != TaskStatus.RanToCompletion || !ReferenceEquals(asked, _host)) return;
            App.Logger?.Information("Tc: own library answered with {N} files", ((JArray)t.Result["rows"]!).Count);
            try { _host?.Post(t.Result); } catch (Exception ex) { App.Logger?.Debug("Tc: own library post failed: {E}", ex.Message); }
        }), TaskScheduler.Default);
    }

    /// <summary>The same two sources Back Room's local deal and Just Drop read. Counts only are ever logged.</summary>
    private static JArray ReadLibrary()
    {
        var sources = new List<TcOwnMediaRules.Source>();
        var root = App.EffectiveAssetsPath;
        try
        {
            foreach (var p in App.Flash?.SnapshotLocalImagePaths() ?? new List<string>())
                sources.Add(new TcOwnMediaRules.Source(p, false));
            foreach (var e in Fyp.FypAssetManifest.Build(new Fyp.FypMetaStore()))
                if (e.Type == "video")
                    sources.Add(new TcOwnMediaRules.Source(Path.Combine(root, e.Id.Replace('/', Path.DirectorySeparatorChar)), true));
        }
        catch (Exception ex) { App.Logger?.Debug("Tc: own library listing failed ({Type})", ex.GetType().Name); }
        return TcOwnMediaRules.Rows(sources, root,
            path => BackRoom.BackRoomMedia.ProbeAnimated(path).Ok,
            path =>
            {
                try
                {
                    var fi = new FileInfo(path);
                    return fi.Exists ? new TcOwnMediaRules.Stat(fi.Length, new DateTimeOffset(fi.LastWriteTimeUtc).ToUnixTimeMilliseconds()) : null;
                }
                catch { return null; }
            },
            new Random());
    }

    /// <summary>page -&gt; host <c>fuzz-ended</c>: always the same claim (the finished fee, the ending id and minutes
    /// in detail). The server prices it, including the first-ever gold and the one-a-day cap; the receipt goes
    /// back to the page unchanged as <c>sparkles-receipt</c>.</summary>
    private static void OnRunEnded(TcPageFrame f)
    {
        if (string.IsNullOrEmpty(f.Ending)) return;
        var slipHost = _host;
        _ = Sparkles.SparklesSlip.Deliver(Sparkles.SparklesGameEnd.Claim(GameId, "solo",
                Sparkles.SparklesResult.ForMedal(TcRules.EndingMedal), TimeSpan.FromMinutes(f.Minutes),
                TcMediaRules.ClaimDetail(f.Ending, f.Minutes)),
            json => slipHost?.Post(new JRaw(json)));
    }
}
