using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Services.Friends;
using ConditioningControlPanel.Services.GoonGame;
namespace ConditioningControlPanel.Services.Lobby;
/// <summary>Adapted from WPF LobbyService: one poll while watched, shared rounds, 10 to 60s backoff;
/// the rail badge alone (<see cref="WatchBadge"/>) polls every <see cref="LobbyPollPlan.Badge"/>.
/// Call Watch/Dispose on the timer's UI thread. Changed is delivered on that thread too.</summary>
public sealed class LobbyPoll : IDisposable
{
    private readonly IUiTimer _timer;
    private readonly Func<bool> _signedIn;
    private readonly Func<Task<PbpLobbyReply>> _chess;
    private readonly Func<Task<OpenTablesReply>> _goon;
    private readonly Func<Task<(IReadOnlyList<RemoteSeat> Seats, bool Ok)>> _remote;
    private readonly Func<Task<RaceOpenReply>>? _race;
    private readonly Func<string?> _account; // the account a published round belongs to
    private LobbySnapshot _snapshot = LobbySnapshot.Empty; private string? _snapshotAccount;
    private readonly Func<IReadOnlyList<Friend>> _friends;
    private readonly object _gate = new();
    private Task? _inflight;
    private int _watchers, _badgeWatchers;
    private readonly Func<long> _nowMs;
    private long _lastRoundMs;
    private bool _disposed;
    /// <summary>False once the account that fetched the last round is no longer the current one.</summary>
    public bool SnapshotIsCurrent => string.Equals(_snapshotAccount, _account(), StringComparison.Ordinal);
    /// <summary>The last round, only while <see cref="SnapshotIsCurrent"/>.</summary>
    public LobbySnapshot Snapshot => SnapshotIsCurrent ? _snapshot : LobbySnapshot.Empty;
    public bool LastRoundOk { get; private set; } = true;
    public event Action<LobbySnapshot>? Changed;
    public LobbyPoll(IUiTimer timer, Func<bool> signedIn, Func<IReadOnlyList<Friend>> friends,
        Func<Task<PbpLobbyReply>> chess, Func<Task<OpenTablesReply>> goon,
        Func<Task<(IReadOnlyList<RemoteSeat> Seats, bool Ok)>> remote,
        Func<Task<RaceOpenReply>>? race = null, Func<string?>? account = null, Func<long>? nowMs = null)
    {
        _timer = timer; _signedIn = signedIn; _friends = friends;
        _chess = chess; _goon = goon; _remote = remote; _race = race; _account = account ?? (() => null);
        _nowMs = nowMs ?? (() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        _timer.Interval = LobbyPollPlan.Base;
        _timer.Tick += OnTick;
    }
    public IDisposable Watch()
    {
        if (_disposed) return new Lease(null, false);
        if (++_watchers == 1) { _timer.Interval = LobbyPollPlan.Base; _timer.Start(); }
        _ = RefreshAsync();
        return new Lease(this, false);
    }
    /// <summary>WPF LobbyService.WatchBadge: the rail badge's slow lease. No round on taking it while
    /// the last one is fresher than the badge pace; a full <see cref="Watch"/> beside it wins.</summary>
    public IDisposable WatchBadge()
    {
        if (_disposed) return new Lease(null, true);
        if (++_badgeWatchers == 1 && _watchers == 0) { _timer.Interval = LobbyPollPlan.Badge; _timer.Start(); }
        if (_watchers == 0 && LobbyPollPlan.BadgeWantsRoundNow(_nowMs(), _lastRoundMs)) _ = RefreshAsync();
        return new Lease(this, true);
    }
    private bool BadgeOnly => _watchers == 0 && _badgeWatchers > 0;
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
        var account = _account();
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
                var race = _race == null ? Task.FromResult(RaceOpenReply.Empty) : Safe(_race, RaceOpenReply.Empty);
                await Task.WhenAll(chess, goon, remote, race).ConfigureAwait(false);
                ok = chess.Result.Ok || remote.Result.Item2 || race.Result.Ok; // Goon has no error distinction in WPF.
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
            var switched = false;
            try
            {
                if (_disposed) return;
                // A round fetched for another account is never published (WPF reads one account at a time).
                switched = !string.Equals(account, _account(), StringComparison.Ordinal);
                if (switched) result = LobbySnapshot.Empty;
                _snapshot = result; _snapshotAccount = _account(); LastRoundOk = success; _lastRoundMs = _nowMs();
                _timer.Interval = LobbyPollPlan.Next(_timer.Interval, success, BadgeOnly);
                try { Changed?.Invoke(result); } catch { /* WPF isolates subscriber failures. */ }
            }
            finally
            {
                lock (_gate) _inflight = null;
                completion.TrySetResult();
                if (switched && !_disposed && _signedIn()) _ = RefreshAsync();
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
            if (service == null) return;
            if (badge) { if (service._badgeWatchers > 0) service._badgeWatchers--; }
            else if (service._watchers > 0) service._watchers--;
            else return;
            if (service._watchers + service._badgeWatchers == 0) service._timer.Stop();
            else if (!badge && service.BadgeOnly) service._timer.Interval = LobbyPollPlan.Badge;
        }
    }
}
