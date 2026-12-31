using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.BackRoom;
using ConditioningControlPanel.Services.Chaos;
using ConditioningControlPanel.Services.GoonGame;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.BackRoom;

/// <summary>
/// THE MEDIA FEED, ported from WPF <c>Services/BackRoom/BackRoomMedia.cs</c> (CONTRACT section 5, 10.13.C). Deals up to
/// <c>count</c> animated pictures (4 by default, 13 for the card table) and four words for one sit-down, from one of the
/// four resolved sources: <c>local</c> (the disk half of the flash pool, deselections applied), <c>online</c> (the warm
/// Scrolller clip pool, <see cref="RoomClipPool"/>; a cold pool degrades to the player's folders), <c>mixed</c> (both,
/// rolled per pick against <c>RemoteMediaRatio</c>) and <c>bundled</c> (the four built-in loops on purpose). The ladder
/// only goes one way (clips, the player's folders, the bundled loops) and never deals an empty wall.
///
/// <para>The one difference from WPF is the url: WPF deals <c>https://ccp.assets/&lt;rel&gt;</c> and
/// <c>https://ccp.game/&lt;rel&gt;</c> virtual hosts; this head's pages load through the window's token-gated loopback
/// server, so the deal maps a file under the assets root through <paramref name="assetUrl"/> and a bundled loop through
/// <paramref name="webUrl"/>. No path ever leaves this class, and the log line carries counts only (PII rule).</para>
/// </summary>
internal sealed class RoomMediaFeed : IBackRoomMedia
{
    internal const int Slots = 4;
    internal const int MaxCount = 13;
    internal const int FallbackSize = 180;
    internal const int ProbeBudget = 48;
    internal const string SourceLocal = "local", SourceOnline = "online", SourceMixed = "mixed",
        SourceBundled = "bundled", SourceAuto = "auto";
    internal const string SrcPool = "pool", SrcOnline = "online", SrcFallback = "fallback";
    /// <summary>WPF ArcademyHostService.AnimatedImageHint: a local <c>.webp</c> that proves it animates is dealt with it.</summary>
    internal const string AnimatedImageHint = "#.gif";

    internal static int ProbeBudgetFor(int count) => Math.Max(ProbeBudget, count * 4);

    internal static readonly (string Key, string Fallback)[] PresetWords =
    {
        ("br_word_drop", "Drop"), ("br_word_relax", "Relax"), ("br_word_let_go", "Let Go"), ("br_word_sink", "Sink"),
    };

    private static readonly Regex StationLabel = new("^[a-z0-9_-]{1,24}$", RegexOptions.CultureInvariant);

    private readonly Func<IReadOnlyList<string>> _listImages;
    private readonly Func<IReadOnlyList<string>> _listWords;
    private readonly Func<string?> _assetsRoot;
    private readonly Func<string, string, string> _lex;
    private readonly Func<AppSettings?> _settings;
    private readonly Func<IRoomClipPool?> _remote;
    private readonly Func<string, string> _assetUrl, _webUrl;

    /// <param name="assetUrl">A path relative to the assets root -> the url the page loads it by.</param>
    /// <param name="webUrl">A path under the web root (the bundled loops) -> the url the page loads it by.</param>
    internal RoomMediaFeed(Func<IReadOnlyList<string>> listImages, Func<IReadOnlyList<string>> listWords,
        Func<string?> assetsRoot, Func<string, string, string>? lex, Func<AppSettings?> settings,
        Func<IRoomClipPool?> remote, Func<string, string> assetUrl, Func<string, string> webUrl)
    {
        _listImages = listImages;
        _listWords = listWords;
        _assetsRoot = assetsRoot;
        _lex = lex ?? ((_, fallback) => fallback);
        _settings = settings;
        _remote = remote;
        _assetUrl = assetUrl;
        _webUrl = webUrl;
    }

    /// <summary>The app's live sources (WPF <c>new BackRoomMedia(LexOrFallback)</c>): the flash pool's disk half with the
    /// player's deselections (WPF SnapshotLocalImagePaths), the active words, the effective assets folder, the settings
    /// and the shared warm clip pool.</summary>
    internal static RoomMediaFeed Live(Func<string, string> assetUrl, Func<string, string> webUrl) => new(
        () => BackRoomFlashBridge.OwnImages(ChaosImagePool.GetFiles(), CorePaths.EffectiveAssets, CoreSettings.Current),
        () => ActiveWords(CoreSettings.Current),
        () => CorePaths.EffectiveAssets,
        LexOrFallback,
        () => CoreSettings.Current,
        () => RoomClipPool.Shared,
        assetUrl, webUrl);

    /// <summary>WPF BackRoomHostService.LexOrFallback: Loc.Get returns the key itself on a miss.</summary>
    private static string LexOrFallback(string key, string fallback)
    {
        var s = ConditioningControlPanel.Localization.Loc.Get(key);
        return string.IsNullOrWhiteSpace(s) || s == key ? fallback : s;
    }

    /// <summary>WPF EffectiveSource: a request may narrow the source but never widen it past consent.</summary>
    internal string EffectiveSource(string? requested)
    {
        AppSettings? s;
        string resolved;
        try
        {
            s = _settings();
            resolved = BackRoomWire.EffectiveMediaSource(s);
        }
        catch { return SourceLocal; }
        if (string.IsNullOrEmpty(requested) || requested == SourceAuto) return resolved;
        if (requested is not (SourceLocal or SourceOnline or SourceMixed or SourceBundled)) return resolved;
        if (requested is SourceOnline or SourceMixed && !(s?.HasRemoteMediaConsent ?? false)) return SourceLocal;
        return requested;
    }

    public void WarmForRoomOpen()
    {
        try { _remote()?.EnsureWarm(); }
        catch (Exception ex) { Log.Debug("BackRoomMedia: warm kick failed ({Type})", ex.GetType().Name); }
    }

    public void ReleaseWarmPool()
    {
        try { _remote()?.Drain(); }
        catch (Exception ex) { Log.Debug("BackRoomMedia: warm release failed ({Type})", ex.GetType().Name); }
    }

    public async Task<bool> WaitForWarmAsync(CancellationToken ct = default)
    {
        try
        {
            var pool = _remote();
            if (pool == null || !pool.Wanted) return false;
            var warm = pool.WarmInFlight();
            if (warm == null) return false;
            await warm.WaitAsync(ct).ConfigureAwait(false);
            return pool.Ready().Count > 0;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception ex)
        {
            Log.Debug("BackRoomMedia: warm wait failed ({Type})", ex.GetType().Name);
            return false;
        }
    }

    public async Task<BackRoomMediaDeal> DealAsync(string station, int seed, int count = Slots, string? source = null, CancellationToken ct = default)
    {
        var resolved = EffectiveSource(source);
        if (resolved is SourceOnline or SourceMixed && _remote() is { } pool)
        {
            try { await pool.WarmAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Log.Debug("BackRoomMedia: warm wait failed ({Type})", ex.GetType().Name); }
        }
        return DealFrom(resolved, station, seed, count);
    }

    public BackRoomMediaDeal Deal(string station, int seed, int count = Slots) => DealFrom(EffectiveSource(null), station, seed, count);

    private BackRoomMediaDeal DealFrom(string source, string station, int seed, int count)
    {
        var gifs = DealGifs(source, seed, Math.Clamp(count, 1, MaxCount), out var tally);
        var words = DealWords(seed);
        var label = station != null && StationLabel.IsMatch(station) ? station : "?";
        Log.Information(
            "BackRoomMedia: dealt {Station} from {Source}: {PoolGifs} pool + {OnlineGifs} online ({ClipGifs} clip) + {FallbackGifs} fallback gifs from {Candidates} candidates and {WarmClips} warm clips, {PoolWords} pool + {PresetWords} preset words",
            label, source, gifs.Count(g => g.Src == SrcPool), gifs.Count(g => g.Src == SrcOnline), tally.Clips,
            gifs.Count(g => g.Src == SrcFallback), tally.Candidates, tally.WarmClips,
            words.Count(w => w.Src == "pool"), words.Count(w => w.Src == "preset"));
        return new BackRoomMediaDeal(seed, gifs, words, source);
    }

    private readonly record struct Pick(string Url, int W, int H, string Src, bool Clip = false);
    private readonly record struct DealTally(int Candidates, int WarmClips, int Clips);

    private List<BackRoomGif> DealGifs(string source, int seed, int count, out DealTally tally)
    {
        tally = default;
        if (source == SourceBundled) return Bundled();
        int warmClips = 0;
        var remote = source is SourceOnline or SourceMixed ? RemotePicks(seed, count, out warmClips) : new List<Pick>();
        int localCandidates = 0;
        List<Pick> picks;
        if (source == SourceMixed) picks = Blend(LocalPicks(seed, count, out localCandidates), remote, count, seed);
        else if (source == SourceOnline) picks = remote.Count > 0 ? remote : LocalPicks(seed, count, out localCandidates);
        else picks = LocalPicks(seed, count, out localCandidates);
        tally = new DealTally(localCandidates, warmClips, picks.Take(count).Count(p => p.Clip));
        if (picks.Count == 0) return Bundled();
        return picks.Take(count).Select((p, i) => new BackRoomGif("g" + i, p.Url, p.W, p.H, p.Src)).ToList();
    }

    private List<BackRoomGif> Bundled()
    {
        var dealt = new List<BackRoomGif>(Slots);
        for (int k = 0; k < Slots; k++)
            dealt.Add(new BackRoomGif("g" + k, _webUrl($"backroom/stations/slot/fallback/gif{k}.webp"), FallbackSize, FallbackSize, SrcFallback));
        return dealt;
    }

    private List<Pick> LocalPicks(int seed, int count, out int candidates)
    {
        var dealt = new List<Pick>(count);
        int budget = ProbeBudgetFor(count);
        candidates = 0;
        try
        {
            var root = _assetsRoot();
            if (!string.IsNullOrEmpty(root))
            {
                var rootFull = Path.GetFullPath(root);
                var pool = (_listImages() ?? Array.Empty<string>())
                    .Where(p => !string.IsNullOrWhiteSpace(p) && !IsRemote(p))
                    .Where(IsLoopExtension)
                    .Select(SafeFullPath).Where(p => p != null).Select(p => p!)
                    .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(p => p, StringComparer.Ordinal)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                candidates = pool.Count;
                var rng = new Random(seed);
                int probes = 0;
                for (int i = 0; i < pool.Count && dealt.Count < count && probes < budget; i++)
                {
                    int j = rng.Next(i, pool.Count);
                    (pool[i], pool[j]) = (pool[j], pool[i]);
                    var rel = RelativeUnder(rootFull, pool[i]);
                    if (rel == null) continue;
                    probes++;
                    var (ok, w, h) = ProbeAnimated(pool[i]);
                    if (!ok) continue;
                    var url = _assetUrl(rel);
                    if (Path.GetExtension(pool[i]).Equals(".webp", StringComparison.OrdinalIgnoreCase)) url += AnimatedImageHint;
                    dealt.Add(new Pick(url, w, h, SrcPool));
                }
            }
        }
        catch (Exception ex) { Log.Debug("BackRoomMedia: gif pool unavailable ({Type})", ex.GetType().Name); }
        return dealt;
    }

    private List<Pick> RemotePicks(int seed, int count, out int warmClips)
    {
        warmClips = 0;
        var dealt = new List<Pick>(count);
        try
        {
            var pool = _remote();
            if (pool == null) return dealt;
            var clips = pool.Ready();
            warmClips = clips.Count;
            var root = _assetsRoot();
            if (warmClips == 0 || string.IsNullOrEmpty(root)) return dealt;
            var rootFull = Path.GetFullPath(root);
            var order = clips.Select(c => (Rel: RelativeUnder(rootFull, c.Path), c.W, c.H)).Where(c => c.Rel != null).ToList();
            var rng = new Random(unchecked(seed * 23 + 5));
            for (int i = 0; i < order.Count && dealt.Count < count; i++)
            {
                int j = rng.Next(i, order.Count);
                (order[i], order[j]) = (order[j], order[i]);
                dealt.Add(new Pick(_assetUrl(order[i].Rel!), order[i].W, order[i].H, SrcOnline, Clip: true));
            }
        }
        catch (Exception ex) { Log.Debug("BackRoomMedia: remote pool unavailable ({Type})", ex.GetType().Name); }
        return dealt;
    }

    private List<Pick> Blend(List<Pick> local, List<Pick> remote, int count, int seed)
    {
        var picks = new List<Pick>(count);
        int ratio;
        try { ratio = Math.Clamp(_settings()?.RemoteMediaRatio ?? 30, 0, 100); }
        catch { ratio = 30; }
        var rng = new Random(unchecked(seed * 7 + 11));
        int li = 0, ri = 0;
        while (picks.Count < count && (li < local.Count || ri < remote.Count))
        {
            bool wantRemote = rng.Next(100) < ratio;
            if (wantRemote && ri < remote.Count) picks.Add(remote[ri++]);
            else if (li < local.Count) picks.Add(local[li++]);
            else picks.Add(remote[ri++]);
        }
        return picks;
    }

    private List<BackRoomWord> DealWords(int seed)
    {
        var dealt = new List<BackRoomWord>(Slots);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var pool = (_listWords() ?? Array.Empty<string>())
                .Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.Trim())
                .OrderBy(t => t, StringComparer.Ordinal).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var rng = new Random(unchecked(seed * 31 + 7));
            for (int i = 0; i < pool.Count && dealt.Count < Slots; i++)
            {
                int j = rng.Next(i, pool.Count);
                (pool[i], pool[j]) = (pool[j], pool[i]);
                if (seen.Add(pool[i])) dealt.Add(new BackRoomWord("s" + dealt.Count, pool[i], "pool"));
            }
        }
        catch (Exception ex) { Log.Debug("BackRoomMedia: word pool unavailable ({Type})", ex.GetType().Name); }
        foreach (var (key, fallback) in PresetWords)
        {
            if (dealt.Count >= Slots) break;
            string text;
            try { text = _lex(key, fallback); } catch { text = fallback; }
            if (string.IsNullOrWhiteSpace(text)) text = fallback;
            if (seen.Add(text.Trim())) dealt.Add(new BackRoomWord("s" + dealt.Count, text.Trim(), "preset"));
        }
        return dealt;
    }

    /// <summary>WPF ActiveWords / WordsFrom: the enabled subliminal pool and every enabled plain-text keyword (a Regex
    /// keyword is a pattern, not a word).</summary>
    internal static IReadOnlyList<string> ActiveWords(AppSettings? settings)
    {
        var words = new List<string>();
        if (settings == null) return words;
        foreach (var kv in settings.SubliminalPool)
            if (kv.Value && !string.IsNullOrWhiteSpace(kv.Key)) words.Add(kv.Key);
        foreach (var t in settings.KeywordTriggers)
            if (t is { Enabled: true } && t.MatchType != KeywordMatchType.Regex && !string.IsNullOrWhiteSpace(t.Keyword)) words.Add(t.Keyword);
        return words;
    }

    private static bool IsRemote(string p) => p.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || p.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    private static bool IsLoopExtension(string path)
    {
        var ext = Path.GetExtension(path);
        return ext.Equals(".gif", StringComparison.OrdinalIgnoreCase) || ext.Equals(".webp", StringComparison.OrdinalIgnoreCase);
    }

    private static string? SafeFullPath(string path)
    {
        try { return Path.GetFullPath(path); }
        catch { return null; }
    }

    /// <summary>WPF ToAssetsUrl's guard: the path relative to the assets root, '/'-separated, or null for anything outside it.</summary>
    internal static string? RelativeUnder(string rootFull, string fileFull)
    {
        string rel;
        try { rel = Path.GetRelativePath(rootFull, fileFull); }
        catch { return null; }
        if (Path.IsPathRooted(rel) || rel == ".." || rel.StartsWith(".." + Path.DirectorySeparatorChar) || rel.StartsWith("../")) return null;
        return rel.Replace('\\', '/');
    }

    /// <summary>WPF BackRoomMedia.ProbeAnimated: one 30-byte read. A <c>.gif</c> by its magic; a <c>.webp</c> needs the VP8X
    /// animation flag. Size from the same bytes.</summary>
    internal static (bool Ok, int W, int H) ProbeAnimated(string file)
    {
        try
        {
            Span<byte> h = stackalloc byte[30];
            int read;
            using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read)) read = fs.Read(h);
            if (read >= 10 && h[0] == 'G' && h[1] == 'I' && h[2] == 'F' && h[3] == '8')
                return (true, h[6] | h[7] << 8, h[8] | h[9] << 8);
            if (read >= 30 && h[0] == 'R' && h[1] == 'I' && h[2] == 'F' && h[3] == 'F'
                && h[8] == 'W' && h[9] == 'E' && h[10] == 'B' && h[11] == 'P'
                && h[12] == 'V' && h[13] == 'P' && h[14] == '8' && h[15] == 'X' && (h[20] & 0x02) != 0)
                return (true, 1 + (h[24] | h[25] << 8 | h[26] << 16), 1 + (h[27] | h[28] << 8 | h[29] << 16));
            return (false, 0, 0);
        }
        catch { return (false, 0, 0); }
    }
}

/// <summary>One warm remote clip: the file the bytes were written to under the assets folder's <c>.temp</c> (so it has
/// an assets url like a local pick) and the provider's size, 0 when unknown.</summary>
internal readonly record struct RoomClip(string Path, int W, int H);

/// <summary>The warm clip pool as the deal sees it (WPF IBackRoomRemotePool). A seam so the suite drives every source
/// without a network.</summary>
internal interface IRoomClipPool
{
    bool Wanted { get; }
    void EnsureWarm();
    Task WarmAsync(CancellationToken ct = default);
    IReadOnlyList<RoomClip> Ready();
    Task? WarmInFlight();
    void Drain();
}

/// <summary>
/// THE ROOM'S REMOTE MEDIA, WPF <c>BackRoomRemotePool</c> on this head's shared Scrolller clip deck
/// (<see cref="GoonOnlineMedia.ForGameClips"/>, the same fetch, validation, device-only cache and temp-file ownership
/// as every other game's pool, on the room's own <c>backroom</c> tenant). Only when the effective source wants remote
/// pictures AND the player consented (<c>HasRemoteMediaConsent</c>); fills toward 16 clips, refills no sooner than
/// every 8 s, and a deal waits at most 2 s, and only while the set is empty. The pool outlives a room close (the cold
/// re-open) and is drained on a source, niche or consent change and at app exit, which hands every materialized file
/// back; <c>RemoteMediaCache</c>'s sweep and the device cache's 24 h rule cover anything a crash leaves.
/// </summary>
internal sealed class RoomClipPool : IRoomClipPool
{
    internal const string ConsumerId = "backroom";
    internal const int ReadyTarget = 16;
    internal const int WarmGapMs = 8000;
    internal const int WarmWaitMs = 2000;

    private static RoomClipPool? _shared;
    internal static RoomClipPool Shared => _shared ??= new RoomClipPool();

    /// <summary>App exit (WPF ShutdownFlush): every materialized file goes back.</summary>
    internal static void ReleaseShared() => _shared?.Drain();

    private readonly object _gate = new();
    private readonly Func<AppSettings?> _settings;
    private readonly Func<Action<GoonOnlineMedia.Snapshot>, IClipDeck> _newDeck;
    private readonly Func<long> _clock;
    private IClipDeck? _deck;
    private string _key = "";
    private IReadOnlyList<RoomClip> _clips = Array.Empty<RoomClip>();
    private TaskCompletionSource<bool>? _firstClip, _wave;
    private bool _waveRunning;
    private long? _lastWarm;
    private int _gen;

    /// <summary>The deck the pool fills from; a seam over <see cref="GoonOnlineMedia"/>.</summary>
    internal interface IClipDeck : IDisposable
    {
        void Start(IReadOnlyList<string> channels);
        bool More();
    }

    private sealed class GoonDeck(GoonOnlineMedia media) : IClipDeck
    {
        public void Start(IReadOnlyList<string> channels) => media.Start(channels);
        public bool More() => media.More();
        public void Dispose() => media.Dispose();
    }

    private RoomClipPool() : this(() => CoreSettings.Current, onSnapshot =>
    {
        GoonOnlineMedia.Materialize = DtrhRemoteMedia.AssetsTempCopier.Materialize;
        GoonOnlineMedia.ReleaseTempFile = DtrhRemoteMedia.AssetsTempCopier.Release;
        var pool = GoonOnlineMedia.ForGameClips(ConsumerId, onSnapshot);
        pool.OwnChoiceDownload = DtrhRemoteMedia.OwnChoiceCopier(() => WantedBy(CoreSettings.Current));
        return new GoonDeck(pool);
    }, () => Environment.TickCount64) { }

    internal RoomClipPool(Func<AppSettings?> settings, Func<Action<GoonOnlineMedia.Snapshot>, IClipDeck> newDeck, Func<long> clock)
    {
        _settings = settings;
        _newDeck = newDeck;
        _clock = clock;
    }

    public bool Wanted
    {
        get
        {
            try
            {
                return WantedBy(_settings());
            }
            catch { return false; }
        }
    }

    /// <summary>The room's own source choice, else the app's, with the user's yes to remote media.</summary>
    internal static bool WantedBy(AppSettings? s)
        => s != null && s.HasRemoteMediaConsent && BackRoomWire.EffectiveMediaSource(s) is "online" or "mixed";

    /// <summary>What the set is filled FOR: the effective source and the channel list (WPF BackRoomRemotePool key).</summary>
    private static (string Key, List<string> Channels) KeyFor(AppSettings s)
    {
        var channels = Games.GameWindow.BreakoutChannels(s);
        return (BackRoomWire.EffectiveMediaSource(s) + "|" + string.Join(",", channels.Select(c => c.ToLowerInvariant())), channels);
    }

    public void EnsureWarm()
    {
        AppSettings? s;
        try { s = _settings(); } catch { return; }
        if (s == null || !Wanted) return;
        var (key, channels) = KeyFor(s);
        IClipDeck? start = null, more = null, stale = null;
        lock (_gate)
        {
            if (_deck != null && key != _key) DrainLocked(out stale);
            long now = _clock();
            if (_deck == null)
            {
                _key = key;
                _clips = Array.Empty<RoomClip>();
                int gen = ++_gen;
                _deck = _newDeck(snap => OnSnapshot(gen, snap));
                start = _deck;
            }
            else if (_clips.Count < ReadyTarget && !_waveRunning && (_lastWarm == null || now - _lastWarm >= WarmGapMs)) more = _deck;
            else return;
            _lastWarm = now;
            _waveRunning = true;
            _wave = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (_clips.Count == 0) _firstClip ??= new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        try { stale?.Dispose(); } catch (Exception ex) { Log.Debug("BackRoomMedia: pool release failed ({Type})", ex.GetType().Name); }
        try
        {
            if (start != null) start.Start(channels);
            else if (more != null && !more.More()) EndWave(start ?? more);
        }
        catch (Exception ex)
        {
            Log.Debug("BackRoomMedia: warm start failed ({Type})", ex.GetType().Name);
            EndWave(start ?? more);
        }
    }

    private void EndWave(IClipDeck? deck)
    {
        TaskCompletionSource<bool>? wave, first;
        lock (_gate)
        {
            if (!ReferenceEquals(deck, _deck)) return;
            _waveRunning = false;
            (wave, _wave) = (_wave, null);
            (first, _firstClip) = (_clips.Count == 0 ? _firstClip : null, _clips.Count == 0 ? null : _firstClip);
        }
        wave?.TrySetResult(true);
        first?.TrySetResult(false);
    }

    private void OnSnapshot(int gen, GoonOnlineMedia.Snapshot snapshot)
    {
        TaskCompletionSource<bool>? wave = null, first = null;
        lock (_gate)
        {
            // A drained (or replaced) deck's late snapshot never reaches the current set.
            if (_deck == null || gen != _gen) return;
            _clips = snapshot.Videos.Select(v => new RoomClip(v.Path, 0, 0)).ToArray();
            if (_clips.Count > 0) (first, _firstClip) = (_firstClip, null);
            if (snapshot.State != "loading")
            {
                _waveRunning = false;
                (wave, _wave) = (_wave, null);
                if (first == null) (first, _firstClip) = (_firstClip, null);
            }
        }
        first?.TrySetResult(_clips.Count > 0);
        wave?.TrySetResult(true);
    }

    public async Task WarmAsync(CancellationToken ct = default)
    {
        EnsureWarm();
        Task? first;
        lock (_gate) first = _clips.Count == 0 ? _firstClip?.Task : null;
        if (first == null) return;
        try { await first.WaitAsync(TimeSpan.FromMilliseconds(WarmWaitMs), ct).ConfigureAwait(false); }
        catch (TimeoutException) { }
    }

    public IReadOnlyList<RoomClip> Ready()
    {
        IReadOnlyList<RoomClip> clips;
        lock (_gate) clips = _clips;
        // The temp tracker may sweep a file out from under the set: deal only what is still on disk.
        return clips.Where(c => File.Exists(c.Path)).ToArray();
    }

    public Task? WarmInFlight() { lock (_gate) return _wave?.Task; }

    public void Drain()
    {
        IClipDeck? deck;
        lock (_gate) DrainLocked(out deck);
        try { deck?.Dispose(); } catch (Exception ex) { Log.Debug("BackRoomMedia: pool release failed ({Type})", ex.GetType().Name); }
    }

    private void DrainLocked(out IClipDeck? deck)
    {
        deck = _deck;
        _deck = null;
        _key = "";
        _clips = Array.Empty<RoomClip>();
        _waveRunning = false;
        _lastWarm = null;
        _wave?.TrySetResult(false);
        _firstClip?.TrySetResult(false);
        _wave = _firstClip = null;
        // The caller disposes the deck outside the lock: GoonOnlineMedia raises an "off" snapshot from Dispose.
    }
}
