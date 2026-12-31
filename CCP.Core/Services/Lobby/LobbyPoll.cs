using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Services.Friends;
using ConditioningControlPanel.Services.GoonGame;
namespace ConditioningControlPanel.Services.Lobby;
/// <summary>Adapted from WPF LobbyService: one poll while watched, shared rounds, 10 to 60s backoff.
/// Watch is the page's 10 s pace; WatchBadge alone (the rail badge) polls every 2 min.
/// Call Watch/WatchBadge/Dispose on the timer's UI thread. Changed is delivered on that thread too.</summary>
public sealed class LobbyPoll : IDisposable
{
    private readonly IUiTimer _timer;
    private readonly Func<bool> _signedIn;
    private readonly Func<Task<PbpLobbyReply>> _chess;
    private readonly Func<Task<OpenTablesReply>> _goon;
    private readonly Func<Task<(IReadOnlyList<RemoteSeat> Seats, bool Ok)>> _remote;
    private readonly Func<IReadOnlyList<Friend>> _friends;
    private readonly Func<Task<RaceOpenReply>>? _race;
    private readonly object _gate = new();
    private Task? _inflight;
    private int _watchers;
    private int _badgeWatchers;
    private long _lastRoundMs;
    private RaceOpenReply? _raceLocked;
    private long _raceLockedUntilMs;
    private bool _disposed;
    public LobbySnapshot Snapshot { get; private set; } = LobbySnapshot.Empty;
    public TimeSpan CurrentInterval => _timer.Interval;
    public bool LastRoundOk { get; private set; } = true;
    public bool IsWatched { get { lock (_gate) return _watchers + _badgeWatchers > 0; } }
    public bool BadgeOnly { get { lock (_gate) return _watchers == 0 && _badgeWatchers > 0; } }
    public event Action<LobbySnapshot>? Changed;
    internal Func<long> NowMs { get; set; } = () => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    public LobbyPoll(IUiTimer timer, Func<bool> signedIn, Func<IReadOnlyList<Friend>> friends,
        Func<Task<PbpLobbyReply>> chess, Func<Task<OpenTablesReply>> goon,
        Func<Task<(IReadOnlyList<RemoteSeat> Seats, bool Ok)>> remote,
        Func<Task<RaceOpenReply>>? race = null)
    {
        _timer = timer; _signedIn = signedIn; _friends = friends;
        _chess = chess; _goon = goon; _remote = remote; _race = race;
        _timer.Interval = LobbyPollPlan.Base;
        _timer.Tick += OnTick;
    }
    public IDisposable Watch()
    {
        bool firstFull, start;
        lock (_gate)
        {
            if (_disposed) return new Lease(null, badge: false);
            firstFull = ++_watchers == 1;
            start = firstFull && _badgeWatchers == 0;
            // WPF LobbyService.Watch (LobbyService.cs:104): opening the lobby asks the race list again.
            if (firstFull) { _raceLocked = null; _raceLockedUntilMs = 0; }
        }
        if (firstFull) Pace(LobbyPollPlan.Base, start: start);
        _ = RefreshAsync();
        return new Lease(this, badge: false);
    }
    /// <summary>WPF LobbyService.WatchBadge: the rail badge's slow lease. A full lease beside it wins.</summary>
    public IDisposable WatchBadge()
    {
        bool start, round;
        lock (_gate)
        {
            if (_disposed) return new Lease(null, badge: true);
            start = ++_badgeWatchers == 1 && _watchers == 0;
            round = _watchers == 0 && LobbyPollPlan.BadgeWantsRoundNow(NowMs(), _lastRoundMs);
        }
        if (start) Pace(LobbyPollPlan.Badge, start: true);
        if (round) _ = RefreshAsync();
        return new Lease(this, badge: true);
    }
    private void Pace(TimeSpan interval, bool start) { _timer.Interval = interval; if (start) _timer.Start(); }
    private void Unwatch(bool badge)
    {
        bool stop, slow;
        lock (_gate)
        {
            if (_disposed) return;
            if (badge) { if (_badgeWatchers > 0) _badgeWatchers--; }
            else if (_watchers > 0) _watchers--;
            stop = _watchers == 0 && _badgeWatchers == 0;
            slow = !badge && _watchers == 0 && _badgeWatchers > 0;
        }
        if (stop) _timer.Stop();
        else if (slow) Pace(LobbyPollPlan.Badge, start: false);
    }
    private void OnTick(object? sender, EventArgs e)
    {
        if (!IsWatched) { _timer.Stop(); return; }
        _ = RefreshAsync();
    }
    public Task RefreshAsync()
    {
        TaskCompletionSource completion;
        lock (_gate)
        {
            if (_disposed) return Task.CompletedTask;
            if (_inflight != null) return _inflight;
            // Set before running: synchronous fake wires and Changed callbacks may re-enter.
            completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _inflight = completion.Task;
        }
        _ = RunAsync(completion);
        return completion.Task;
    }
    private static async Task<T> Safe<T>(Func<Task<T>> fetch, T empty)
    {
        try { return await fetch().ConfigureAwait(false); } catch { return empty; }
    }
    /// <summary>WPF LobbyService.SafeRace (LobbyService.cs:235-252): cache a tier refusal for
    /// TierLockHold instead of re-asking every round.</summary>
    private async Task<RaceOpenReply> SafeRace()
    {
        if (_race == null) return RaceOpenReply.Empty;
        long now = NowMs();
        RaceOpenReply? held;
        lock (_gate) held = now < _raceLockedUntilMs ? _raceLocked : null;
        if (held != null) return held;
        try
        {
            var reply = await _race().ConfigureAwait(false);
            lock (_gate)
            {
                if (reply.TierLocked) { _raceLocked = reply; _raceLockedUntilMs = now + (long)LobbyPollPlan.TierLockHold.TotalMilliseconds; }
                else { _raceLocked = null; _raceLockedUntilMs = 0; }
            }
            return reply;
        }
        catch { return RaceOpenReply.Empty; }
    }
    private async Task RunAsync(TaskCompletionSource completion)
    {
        var snapshot = Snapshot;
        var ok = true;
        try
        {
            if (!_signedIn()) snapshot = LobbySnapshot.Empty;
            else
            {
                var chess = Safe(_chess, PbpLobbyReply.Empty);
                var goon = Safe(_goon, OpenTablesReply.Empty);
                var remote = Safe(_remote, ((IReadOnlyList<RemoteSeat>)Array.Empty<RemoteSeat>(), false));
                // WPF LobbyService fans out to /v2/race/open too (Glassroad rooms).
                var race = SafeRace();
                await Task.WhenAll(chess, goon, remote, race).ConfigureAwait(false);
                // Goon has no error distinction in WPF; a race tier refusal counts as an answer.
                ok = chess.Result.Ok || remote.Result.Item2 || race.Result.Ok;
                IReadOnlyList<Friend> friends;
                try { friends = _friends(); } catch { friends = Array.Empty<Friend>(); }
                snapshot = LobbyMerge.Build(chess.Result, goon.Result, remote.Result.Item1, friends, true,
                    NowMs(), race.Result);
                if (!_signedIn()) snapshot = LobbySnapshot.Empty;
            }
        }
        catch { ok = false; }
        var result = snapshot;
        var success = ok;
        _timer.OnUiThread(() =>
        {
            try
            {
                lock (_gate) { if (_disposed) return; _lastRoundMs = NowMs(); }
                if (!_signedIn()) result = LobbySnapshot.Empty;
                Snapshot = result; LastRoundOk = success;
                _timer.Interval = LobbyPollPlan.Next(_timer.Interval, success, BadgeOnly);
                try { Changed?.Invoke(result); } catch { /* WPF isolates subscriber failures. */ }
            }
            finally
            {
                lock (_gate) _inflight = null;
                completion.TrySetResult();
            }
        });
    }
    public void Dispose()
    {
        lock (_gate) { _disposed = true; _watchers = 0; _badgeWatchers = 0; }
        _timer.Stop(); _timer.Tick -= OnTick;
    }
    private sealed class Lease(LobbyPoll? owner, bool badge) : IDisposable
    {
        private LobbyPoll? _owner = owner;
        public void Dispose()
        {
            var service = Interlocked.Exchange(ref _owner, null);
            if (service != null && !service._disposed) service.Unwatch(badge);
        }
    }
}
