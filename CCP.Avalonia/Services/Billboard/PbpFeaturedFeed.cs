using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Friends;
using ConditioningControlPanel.Services.Lobby;
using ConditioningControlPanel.Services.PieceByPiece;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Serilog;

namespace ConditioningControlPanel.Avalonia.BillboardServices;

/// <summary>The featured match as <c>GET /v2/pbp/featured</c> names it. Names are display names only.</summary>
public sealed record PbpFeaturedMatch(string Id, string White, string Black, int Moves, int Watchers);

/// <summary>One answer of the featured route: a match (or none), and whether an admin pinned it.</summary>
public sealed record PbpFeaturedReply(PbpFeaturedMatch? Match, bool Pinned)
{
    public static readonly PbpFeaturedReply None = new(null, false);
}

/// <summary>What a round came back as. Dark = the route is not deployed (PBP_WATCH off).</summary>
public enum PbpFeaturedOutcome { Ok, Dark, Error }

/// <summary>
/// Ported from WPF <c>PbpFeaturedWire</c> (<c>Services/PieceByPiece/PbpFeaturedFeed.cs</c>).
/// A 200 body must carry a <c>match</c> key (object or null); a match needs a well-formed <c>m_</c>
/// id and both names, or it is no match. A 404 that says <c>not_deployed</c> is Dark; anything else
/// that is not a 200 is an Error.
/// </summary>
public static class PbpFeaturedWire
{
    public const int MaxName = 32;

    private static readonly JsonSerializerSettings ReadSettings = new() { DateParseHandling = DateParseHandling.None };

    public static (PbpFeaturedOutcome Outcome, PbpFeaturedReply Reply) Parse(int status, string? body)
    {
        var o = Json(body);
        if (status == 404 && o != null && o["error"]?.Type == JTokenType.String && (string?)o["error"] == "not_deployed")
            return (PbpFeaturedOutcome.Dark, PbpFeaturedReply.None);
        if (status != 200 || o == null || !o.ContainsKey("match")) return (PbpFeaturedOutcome.Error, PbpFeaturedReply.None);

        if (o["match"] is not JObject m) return (PbpFeaturedOutcome.Ok, PbpFeaturedReply.None);
        var id = Str(m["id"]);
        var white = Name(m["white"]);
        var black = Name(m["black"]);
        if (!PbpWatchRules.IsMatchId(id) || white == null || black == null) return (PbpFeaturedOutcome.Ok, PbpFeaturedReply.None);

        var match = new PbpFeaturedMatch(id!, white, black,
            (int)Math.Clamp(Long(m["moves"]), 0, 9999), (int)Math.Clamp(Long(m["watchers"]), 0, 99999));
        bool pinned = o["pinned"]?.Type == JTokenType.Boolean && o.Value<bool>("pinned");
        return (PbpFeaturedOutcome.Ok, new PbpFeaturedReply(match, pinned));
    }

    private static JObject? Json(string? body)
    {
        try { return JsonConvert.DeserializeObject<JToken>(body ?? "", ReadSettings) as JObject; }
        catch { return null; }
    }

    private static string? Name(JToken? t)
    {
        var s = t is JObject o ? Str(o["display_name"]) ?? Str(o["name"]) : Str(t);
        s = s?.Trim();
        if (string.IsNullOrEmpty(s)) return null;
        return s.Length > MaxName ? s.Substring(0, MaxName) : s;
    }

    private static string? Str(JToken? t) => t?.Type == JTokenType.String ? (string?)t : null;

    private static long Long(JToken? t) => t?.Type switch
    {
        JTokenType.Integer => t.Value<long>(),
        JTokenType.Float => (long)t.Value<double>(),
        _ => 0,
    };
}

/// <summary>
/// Ported from WPF <c>PbpFeaturedPoll</c>: every 20 s while the board is on screen, doubling to
/// two minutes after a failed round; a dark route is asked again only every ten minutes.
/// Offline mode strictly suppresses polling.
/// </summary>
public static class PbpFeaturedPoll
{
    public static readonly TimeSpan Base = TimeSpan.FromSeconds(20);
    public static readonly TimeSpan Max = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan Dark = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan KeepOnError = TimeSpan.FromSeconds(60);

    public static bool ShouldRun(bool boardVisible, bool minimized, bool offlineMode = false) =>
        boardVisible && !minimized && !offlineMode;

    public static TimeSpan Next(TimeSpan current, PbpFeaturedOutcome outcome) => outcome switch
    {
        PbpFeaturedOutcome.Ok => Base,
        PbpFeaturedOutcome.Dark => Dark,
        _ => TimeSpan.FromTicks(Math.Min(Max.Ticks, Math.Max(Base.Ticks, current.Ticks) * 2)),
    };

    public static PbpFeaturedReply After(PbpFeaturedReply last, PbpFeaturedOutcome outcome, PbpFeaturedReply fresh, TimeSpan sinceLastOk) =>
        outcome switch
        {
            PbpFeaturedOutcome.Ok => fresh,
            PbpFeaturedOutcome.Dark => PbpFeaturedReply.None,
            _ => sinceLastOk <= KeepOnError ? last : PbpFeaturedReply.None,
        };
}

/// <summary>
/// Ported from WPF <c>PbpFeaturedFeed</c> (<c>Services/PieceByPiece/PbpFeaturedFeed.cs</c>).
/// Polls the public <c>GET /v2/pbp/featured</c> (no auth token) only while the Tonight Board is
/// on screen and OfflineMode is off. Raises <see cref="Changed"/> on the UI thread when the answer moves.
/// </summary>
public static class PbpFeaturedFeed
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(8);

    private static readonly HttpClient Http = new() { Timeout = System.Threading.Timeout.InfiniteTimeSpan };

    private static IUiTimer? _timer;
    private static bool _timerHooked;
    private static CancellationTokenSource? _activeCts;
    private static TimeSpan _interval = PbpFeaturedPoll.Base;
    private static bool _active;
    private static bool _inflight;
    private static int _generation;
    private static DateTime _lastOkUtc = DateTime.MinValue;
    private static DateTime _lastAskUtc = DateTime.MinValue;

    /// <summary>The match the board should show, or <see cref="PbpFeaturedReply.None"/>.</summary>
    public static PbpFeaturedReply Current { get; private set; } = PbpFeaturedReply.None;

    public static event Action? Changed;

    internal static bool IsActive => _active;
    internal static bool HasSubscribers => Changed != null;
    internal static TimeSpan CurrentInterval => _interval;
    internal static Task Pending { get; private set; } = Task.CompletedTask;

    /// <summary>Seams for deterministic headless tests.</summary>
    internal static Func<CancellationToken, Task<(int Status, string? Body)>> Fetch { get; set; } = HttpFetchAsync;
    internal static Func<DateTime> UtcNow { get; set; } = () => DateTime.UtcNow;
    internal static Func<IUiTimer> CreateTimer { get; set; } = () => new Platform.FriendsHead.Timer();

    private static bool IsOffline() => CoreSettings.HasProvider && CoreSettings.Current.OfflineMode;

    /// <summary>Starts or stops the poll. UI thread only.</summary>
    public static void SetActive(bool active)
    {
        bool offline = IsOffline();
        if (offline) active = false;

        if (!active)
        {
            _active = false;
            _generation++;
            _inflight = false;
            StopAndReleaseTimer();
            CancelInflight();
            if (offline) ClearForOffline();
            return;
        }

        if (_active) return;
        _active = true;
        _activeCts = new CancellationTokenSource();
        _timer ??= CreateTimer();
        if (!_timerHooked)
        {
            _timer.Tick += OnTick;
            _timerHooked = true;
        }
        // A quick tab hop does not ask again before the interval is up.
        var wait = _interval - (UtcNow() - _lastAskUtc);
        if (wait <= TimeSpan.Zero)
        {
            _timer.Interval = _interval;
            _timer.Start();
            Pending = RoundAsync();
        }
        else
        {
            _timer.Interval = wait;
            _timer.Start();
        }
    }

    private static void StopAndReleaseTimer()
    {
        if (_timer == null) return;
        try { _timer.Stop(); } catch { }
        if (_timerHooked)
        {
            _timer.Tick -= OnTick;
            _timerHooked = false;
        }
        _timer = null;
    }

    private static void CancelInflight()
    {
        var cts = _activeCts;
        _activeCts = null;
        if (cts == null) return;
        try { cts.Cancel(); } catch { }
        cts.Dispose();
    }

    private static void ClearForOffline()
    {
        _generation++;
        _inflight = false;
        _lastAskUtc = DateTime.MinValue;
        if (Current == PbpFeaturedReply.None) return;
        Current = PbpFeaturedReply.None;
        RaiseChanged();
    }

    private static void OnTick(object? sender, EventArgs e)
    {
        if (!_active || IsOffline())
        {
            SetActive(false);
            return;
        }
        if (_timer != null) _timer.Interval = _interval;
        Pending = RoundAsync();
    }

    private static async Task RoundAsync()
    {
        if (_inflight || !_active || IsOffline()) return;
        _inflight = true;
        int gen = _generation;
        var timer = _timer;
        var activeToken = _activeCts?.Token ?? CancellationToken.None;

        PbpFeaturedOutcome outcome;
        PbpFeaturedReply fresh;
        try
        {
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(activeToken);
            budget.CancelAfter(Timeout);
            var (status, body) = await Fetch(budget.Token).ConfigureAwait(false);
            (outcome, fresh) = PbpFeaturedWire.Parse(status, body);
        }
        catch (OperationCanceledException)
        {
            (outcome, fresh) = (PbpFeaturedOutcome.Error, PbpFeaturedReply.None);
        }
        catch (Exception ex)
        {
            Log.Debug("PbpFeatured: round failed: {E}", ex.Message);
            (outcome, fresh) = (PbpFeaturedOutcome.Error, PbpFeaturedReply.None);
        }

        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Apply()
        {
            try
            {
                if (gen != _generation) return;
                _inflight = false;
                if (IsOffline())
                {
                    SetActive(false);
                    return;
                }
                if (!_active) return;

                var now = UtcNow();
                _lastAskUtc = now;
                var next = PbpFeaturedPoll.After(Current, outcome, fresh, now - _lastOkUtc);
                if (outcome == PbpFeaturedOutcome.Ok) _lastOkUtc = now;
                _interval = PbpFeaturedPoll.Next(_interval, outcome);
                if (_timer != null) _timer.Interval = _interval;

                if (next == Current) return;
                Current = next;
                RaiseChanged();
            }
            finally
            {
                done.TrySetResult();
            }
        }

        if (timer != null) timer.OnUiThread(Apply);
        else if (Dispatcher.UIThread.CheckAccess()) Apply();
        else Dispatcher.UIThread.Post(Apply, DispatcherPriority.Background);
        await done.Task.ConfigureAwait(false);
    }

    private static void RaiseChanged()
    {
        try { Changed?.Invoke(); }
        catch (Exception ex) { Log.Debug("PbpFeatured: Changed handler threw: {E}", ex.Message); }
    }

    private static async Task<(int, string?)> HttpFetchAsync(CancellationToken ct)
    {
        if (IsOffline()) return (0, null);
        var baseUrl = LobbyWire.DefaultBaseUrl();
        if (string.IsNullOrEmpty(baseUrl)) return (0, null);
        using var res = await Http.GetAsync($"{baseUrl}/v2/pbp/featured", ct).ConfigureAwait(false);
        var text = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return ((int)res.StatusCode, text.Length > 16 * 1024 ? null : text);
    }

    /// <summary>Test seam: stops the timer, cancels any in-flight round and clears state.</summary>
    internal static void ResetForTests()
    {
        _generation++;
        _active = false;
        _inflight = false;
        CancelInflight();
        StopAndReleaseTimer();
        _interval = PbpFeaturedPoll.Base;
        _lastOkUtc = DateTime.MinValue;
        _lastAskUtc = DateTime.MinValue;
        Current = PbpFeaturedReply.None;
        Changed = null;
        Pending = Task.CompletedTask;
        Fetch = HttpFetchAsync;
        UtcNow = () => DateTime.UtcNow;
        CreateTimer = () => new Platform.FriendsHead.Timer();
    }
}
