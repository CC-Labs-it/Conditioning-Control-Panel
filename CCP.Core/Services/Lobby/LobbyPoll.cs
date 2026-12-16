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
    private bool _disposed;
    public LobbySnapshot Snapshot { get; private set; } = LobbySnapshot.Empty;
    public bool LastRoundOk { get; private set; } = true;
    public event Action<LobbySnapshot>? Changed;
    internal Func<long> NowMs { get; set; } = () => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    private bool BadgeOnly => _watchers == 0 && _badgeWatchers > 0;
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
        if (_disposed) return new Lease(null, badge: false);
        if (++_watchers == 1) Pace(LobbyPollPlan.Base, start: _badgeWatchers == 0);
        _ = RefreshAsync();
        return new Lease(this, badge: false);
    }
    /// <summary>WPF LobbyService.WatchBadge: the rail badge's slow lease. A full lease beside it wins.</summary>
    public IDisposable WatchBadge()
    {
        if (_disposed) return new Lease(null, badge: true);
        if (++_badgeWatchers == 1 && _watchers == 0) Pace(LobbyPollPlan.Badge, start: true);
        if (_watchers == 0 && LobbyPollPlan.BadgeWantsRoundNow(NowMs(), _lastRoundMs)) _ = RefreshAsync();
        return new Lease(this, badge: true);
    }
    private void Pace(TimeSpan interval, bool start) { _timer.Interval = interval; if (start) _timer.Start(); }
    private void Unwatch(bool badge)
    {
        if (badge) { if (_badgeWatchers > 0) _badgeWatchers--; }
        else if (_watchers > 0) _watchers--;
        if (_watchers == 0 && _badgeWatchers == 0) _timer.Stop();
        else if (!badge && BadgeOnly) Pace(LobbyPollPlan.Badge, start: false);
    }
    private void OnTick(object? sender, EventArgs e)
    {
        if (!_disposed && _watchers + _badgeWatchers > 0) _ = RefreshAsync();
    }
    public Task RefreshAsync()
    {
        lock (_gate)
        {
            if (_disposed) return Task.CompletedTask;
            if (_inflight != null) return _inflight;
            // Set before running: synchronous fake wires and Changed callbacks may re-enter.
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _inflight = completion.Task;
            _ = RunAsync(completion);
            return completion.Task;
        }
    }
    private static async Task<T> Safe<T>(Func<Task<T>> fetch, T empty)
    {
        try { return await fetch().ConfigureAwait(false); } catch { return empty; }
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
                var race = _race == null ? Task.FromResult(RaceOpenReply.Empty) : Safe(_race, RaceOpenReply.Empty);
                await Task.WhenAll(chess, goon, remote, race).ConfigureAwait(false);
                // Goon has no error distinction in WPF; a race tier refusal counts as an answer.
                ok = chess.Result.Ok || remote.Result.Item2 || race.Result.Ok;
                IReadOnlyList<Friend> friends;
                try { friends = _friends(); } catch { friends = Array.Empty<Friend>(); }
                snapshot = LobbyMerge.Build(chess.Result, goon.Result, remote.Result.Item1, friends, true,
                    DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), race.Result);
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
                _lastRoundMs = NowMs();
                if (_disposed) return;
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
        _disposed = true; _watchers = 0; _badgeWatchers = 0;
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
