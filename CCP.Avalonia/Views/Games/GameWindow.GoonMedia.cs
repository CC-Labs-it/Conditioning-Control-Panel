using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Input.Platform;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.GoonGame;
using ConditioningControlPanel.Services.Chaos;
using Newtonsoft.Json.Linq;

namespace ConditioningControlPanel.Avalonia.Views.Games;

internal sealed partial class GameWindow
{
    private GoonOnlineMedia? _goonMedia, _goonPeerMedia;
    private readonly Dictionary<string, GoonOnlineMedia> _goonNoise = new(StringComparer.Ordinal);
    private bool _goonOptIn;
    private int _goonMediaGeneration, _goonPeerGeneration, _goonNoiseGeneration;
    // Per-window hooks let headless tests observe a deal without contacting the feed.
    internal Action<string, IReadOnlyList<string>>? GoonStartForTests;
    internal Action? GoonMoreForTests;

    internal object GoonMediaBlock()
    {
        var s = CoreSettings.Current;
        var stored = GoonOnlineMediaRules.CleanFlavour(s.GoonMediaFlavour);
        return new { flavour = _goonOptIn ? stored : "", last = stored,
            custom = GoonOnlineMediaRules.ParseCustom(s.GoonMediaCustom), online = s.GoonMediaOnline };
    }

    private bool HandleGoonMedia(JObject o)
    {
        var type = (string?)o["type"];
        if (_closing || _shellExiting)
            return type is "media-flavour" or "media-more" or "peer-niches" or "noise-want";
        var s = CoreSettings.Current;
        switch (type)
        {
            case "media-flavour":
                var flavour = GoonOnlineMediaRules.CleanFlavour((string?)o["flavour"]);
                s.GoonMediaFlavour = flavour;
                if (o["custom"] is JObject) s.GoonMediaCustom = GoonOnlineMediaRules.CleanCustom(o["custom"]);
                s.GoonMediaSubs = GoonOnlineMediaRules.JoinSubs(CleanGoonSubs(o));
                if (o["online"]?.Type == JTokenType.Boolean) s.GoonMediaOnline = (bool)o["online"]!;
                _goonOptIn = GoonOnlineMediaRules.IsSessionOptIn(s.GoonMediaOnline, flavour);
                try { CoreSettings.Save(); } catch { }
                if (_goonOptIn && !s.OfflineMode) StartGoonMedia();
                else { _goonMediaGeneration++; _goonMedia?.Off(); }
                return true;
            case "media-more":
                if (!s.OfflineMode && _goonOptIn && GoonOnlineMediaRules.ShouldFetch(s.GoonMediaOnline,
                    GoonOnlineMediaRules.CleanFlavour(s.GoonMediaFlavour), GoonOnlineMediaRules.SplitSubs(s.GoonMediaSubs)))
                {
                    if (GoonMoreForTests is { } more) more();
                    else _goonMedia?.More();
                }
                return true;
            case "peer-niches":
                _goonPeerGeneration++;
                var peer = CleanGoonSubs(o);
                EnsureGoonMedia();
                if (peer.Count == 0) _goonPeerMedia!.Off();
                else if (s.OfflineMode || !GoonHostRules.PeerFetchAllowed(s.GoonMediaOnline))
                {
                    _goonPeerMedia!.Off();
                    Post(new { type = "peer-media", state = "declined", subs = Array.Empty<string>(), images = Array.Empty<object>(), videos = Array.Empty<object>() });
                }
                else if (GoonStartForTests is { } startPeer) startPeer("peer", peer);
                else _goonPeerMedia!.Start(peer);
                return true;
            case "noise-want":
                var set = o["set"]?.Type == JTokenType.String ? (string?)o["set"] : null;
                if (string.IsNullOrEmpty(set)) { ReleaseGoonNoise(); return true; }
                var sub = GoonNoiseSets.SubFor(set);
                if (sub == null) return true;
                if (s.OfflineMode || !GoonNoiseSets.FetchAllowed(s.GoonMediaOnline, _goonOptIn, s.MediaSource, s.HasRemoteMediaConsent))
                {
                    Post(new { type = "noise-media", set, state = "declined", images = Array.Empty<object>() });
                    return true;
                }
                EnsureGoonMedia();
                if (!_goonNoise.TryGetValue(set, out var pool))
                {
                    pool = GoonOnlineMedia.ForNoise(set, snap => PostGoonSnapshot("noise-media", snap, set))!;
                    pool.OwnChoiceDownload = DtrhRemoteMedia.OwnChoiceCopier(() => GoonNoiseSets.FetchAllowed(CoreSettings.Current.GoonMediaOnline,
                        _goonOptIn, CoreSettings.Current.MediaSource, CoreSettings.Current.HasRemoteMediaConsent));
                    _goonNoise[set] = pool;
                }
                if (GoonStartForTests is { } startNoise) startNoise(set, new[] { sub });
                else pool.Start(new[] { sub });
                return true;
            default: return false;
        }
    }

    private static System.Collections.Generic.List<string> CleanGoonSubs(JObject o) => GoonOnlineMediaRules.CleanSubs(
        (o["subs"] as JArray)?.Select(t => t.Type == JTokenType.String ? (string?)t : null));

    private void StartGoonMedia()
    {
        _goonMediaGeneration++;
        if (CoreSettings.Current.OfflineMode) { _goonMedia?.Off(); return; }
        var subs = GoonOnlineMediaRules.SplitSubs(CoreSettings.Current.GoonMediaSubs);
        EnsureGoonMedia();
        if (GoonStartForTests is { } start) start("online", subs);
        else _goonMedia!.Start(subs);
    }

    private void EnsureGoonMedia()
    {
        GoonOnlineMedia.Materialize = DtrhRemoteMedia.AssetsTempCopier.Materialize;
        GoonOnlineMedia.ReleaseTempFile = DtrhRemoteMedia.AssetsTempCopier.Release;
        // The player's own flavour pick; the opponent's pool keeps the Library's rule.
        _goonMedia ??= new GoonOnlineMedia(s => PostGoonSnapshot("online-media", s)) { OwnChoiceDownload = DtrhRemoteMedia.OwnChoiceCopier(() => _goonOptIn) };
        _goonPeerMedia ??= GoonOnlineMedia.ForPeer(s => PostGoonSnapshot("peer-media", s));
    }

    internal void PostGoonSnapshot(string type, GoonOnlineMedia.Snapshot snap, string? set = null)
    {
        var generation = type == "online-media" ? _goonMediaGeneration : type == "peer-media" ? _goonPeerGeneration : _goonNoiseGeneration;
        Dispatcher.UIThread.Post(() =>
        {
            var current = type == "online-media" ? _goonMediaGeneration : type == "peer-media" ? _goonPeerGeneration : _goonNoiseGeneration;
            if (_closing || _shellExiting || _server == null || generation != current) return;
            string Url(GoonOnlineMedia.Item item) => _server.AssetUrl(Path.GetRelativePath(CorePaths.EffectiveAssets, item.Path));
            var images = snap.Images.Select(i => new { name = i.Name, url = Url(i) }).ToArray();
            var videos = snap.Videos.Select(i => new { name = i.Name, url = Url(i) }).ToArray();
            if (set != null) Post(new { type, set, state = snap.State, images, progress = new { have = snap.Have, want = snap.Want } });
            else Post(new { type, state = snap.State, subs = snap.Subs, images, videos, progress = new { have = snap.Have, want = snap.Want } });
        });
    }

    private void ReleaseGoonNoise() { _goonNoiseGeneration++; foreach (var pool in _goonNoise.Values) pool.Dispose(); _goonNoise.Clear(); }
    private void DisposeGoonMedia() { _goonMedia?.Dispose(); _goonPeerMedia?.Dispose(); ReleaseGoonNoise(); }

    internal Task GoonSharePending { get; private set; } = Task.CompletedTask;

    // WPF GoonShareCard.cs:70-150 (#5743): PNG bytes only, one share-card-result per request.
    internal static Func<GameWindow, string, Task<string?>> GoonSavePicker = async (w, name) =>
    {
        var file = await w.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            SuggestedFileName = name, DefaultExtension = ".png", ShowOverwritePrompt = true,
            SuggestedStartLocation = await w.StorageProvider.TryGetWellKnownFolderAsync(WellKnownFolder.Pictures),
            FileTypeChoices = new[] { new FilePickerFileType(Loc.Get("goon_share_png_filter")) { Patterns = new[] { "*.png" } } },
        });
        return file?.TryGetLocalPath();
    };

    internal static Func<GameWindow, byte[], Task> GoonCopyBitmap = async (w, png) =>
    {
        var clip = w.Clipboard ?? throw new InvalidOperationException("Clipboard unavailable");
        using var ms = new MemoryStream(png);
        // Avalonia's clipboard holds bmp lazily for X11/Win32/macOS paste; dispose only on handoff failure.
        var bmp = new Bitmap(ms);
        try { await clip.SetBitmapAsync(bmp); }
        catch { bmp.Dispose(); throw; }
    };

    private async Task ShareGoonCard(JObject o)
    {
        var id = o["id"]?.Type == JTokenType.String ? (string?)o["id"] ?? "" : "";
        void Reply(bool ok, string err) { if (!_closing) Post(new { type = "share-card-result", id, ok, error = err }); }
        GoonShareCard.Request? req;
        string error;
        try { req = GoonShareCard.Parse(o, out error); }
        catch (Exception ex) { Diag.Swallowed(ex); Reply(false, "bad-format"); return; }
        if (req == null) { Reply(false, error); return; }
        try
        {
            using var ms = new MemoryStream(req.Png);
            using var bmp = new Bitmap(ms);
            if (bmp.PixelSize.Width > GoonShareCard.MaxPixels || bmp.PixelSize.Height > GoonShareCard.MaxPixels)
            { Reply(false, "bad-format"); return; }
            if (req.Action == "copy")
            {
                // WPF GoonShareCard.cs:117-129 retries a busy clipboard four times.
                for (var attempt = 0; attempt < 4; attempt++)
                {
                    try { await GoonCopyBitmap(this, req.Png); }
                    catch (Exception ex)
                    {
                        Serilog.Log.Debug("[Goon] clipboard attempt failed: {E}", ex.Message);
                        if (attempt < 3) await Task.Delay(60);
                        continue;
                    }
                    Reply(true, "");
                    return;
                }
                Reply(false, "clipboard-busy");
                return;
            }
            var path = await GoonSavePicker(this, req.FileName);
            if (path == null) { Reply(false, "cancelled"); return; }
            await File.WriteAllBytesAsync(path, req.Png);
            Reply(true, "");
        }
        catch (Exception ex) { Serilog.Log.Warning("[Goon] share-card {A} failed: {E}", req.Action, ex.Message); Reply(false, "failed"); }
    }
}
