using ConditioningControlPanel.Services.Audio;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Platform
{
    /// <summary>One live WASAPI session: its PID and its own (per-app mixer) volume.</summary>
    internal sealed record DuckSession(int Pid, Func<float> GetVolume, Action<float> SetVolume);

    /// <summary>
    /// Windows ducking, ported from WPF AudioService (Duck / ApplyDuckSweep / RescanSweep / Unduck /
    /// RestoreDuckedVolumes / RestoreRetrySweep / DuckWatchdogTick / ForceUnduck). Same rules: a ref count
    /// and a generation, "ducked" decided synchronously, every session on every active render endpoint
    /// lowered to volume x (1 - strength%) at once (WPF has no fade), never our own process, PID 0 or
    /// (setting ExcludeBambiCloudFromDucking, default on) a WebView2 process; a 2.5 s rescan for sessions
    /// born during the duck, a 5 min watchdog, restores that cannot land retried every 5 s for 3 min,
    /// and our own layers ducked in-process. Every original not yet handed back is journalled in WPF's
    /// ducking_recovery.json shape BEFORE any volume drops, so DuckRecovery restores it after a crash.
    /// All COM work runs on one serialized worker, never the caller's thread.
    /// </summary>
    internal sealed class WindowsDucker
    {
        internal const int WatchdogMs = 300_000, RescanMs = 2_500, RetryMs = 5_000;
        private static readonly TimeSpan RetryWindow = TimeSpan.FromMinutes(3);

        private readonly Func<Func<IReadOnlyList<DuckSession>, int>, int> _sweep;
        private readonly Func<int, string> _nameOf;
        private readonly string? _journalDir;
        private readonly Func<bool> _excludeWebView2;
        private readonly int _ownPid;
        private readonly TimeProvider _clock;

        private readonly object _lock = new();
        private readonly DuckLeaseTable _leases = new();
        private readonly Dictionary<int, float> _originals = new();
        private readonly Dictionary<int, float> _pending = new();
        private readonly Dictionary<int, string> _names = new();
        private bool _restoreRetryPending;
        private float _amount;
        private long _epoch;
        private long _appliedEpoch;
        private float _appliedAmount;
        private Timer? _watchdog, _rescan, _retry;
        private DateTime _retryDeadline;
        private Task _work;
        private int _depth;

        /// <param name="sweep">Runs one sweep body over the live sessions and releases them after
        /// (WASAPI in the app, a stub in tests). <paramref name="after"/>: work to finish first (the launch recovery).</param>
        internal WindowsDucker(Func<Func<IReadOnlyList<DuckSession>, int>, int> sweep, Func<int, string> nameOf, string? journalDir,
            Func<bool> excludeWebView2, int ownPid, Task? after = null, TimeProvider? clock = null)
        {
            _sweep = sweep;
            _nameOf = nameOf;
            _journalDir = journalDir;
            _excludeWebView2 = excludeWebView2;
            _ownPid = ownPid;
            _work = after ?? Task.CompletedTask;
            _clock = clock ?? TimeProvider.System;
        }

        /// <summary>The app's ducker: WASAPI sessions, WPF's journal under <paramref name="userData"/>, after the launch recovery.</summary>
        [System.Runtime.Versioning.SupportedOSPlatform("windows")]
        internal static WindowsDucker ForApp(string userData) => ForApp(userData, body =>
            {
                using var scope = WasapiSessions.Collect();
                return body(scope.Sessions);
            }, ProcessName);

        /// <summary>The app's policy over any sessions. WPF AudioService.cs:1030-1031: a browser video session's
        /// sound comes out of WebView2 and is the app's own, so it is never ducked whatever the setting.</summary>
        internal static WindowsDucker ForApp(string? userData, Func<Func<IReadOnlyList<DuckSession>, int>, int> sweep, Func<int, string> nameOf) =>
            new(sweep, nameOf, userData, () => (CoreSettings.Current?.ExcludeBambiCloudFromDucking ?? true) || BrowserVideoSurface.SessionActive,
                Environment.ProcessId, DuckRecovery.LaunchRecovery);

        internal long Generation { get { lock (_lock) return _leases.Generation; } }
        internal int EffectiveStrength { get { lock (_lock) return _leases.EffectiveStrength; } }
        internal bool IsDucked { get { lock (_lock) return _leases.IsDucked || _restoreRetryPending; } }

        public IDisposable AcquireDuck(int strength, Func<bool>? isAlive = null)
        {
            if ((CoreSettings.Current?.MasterVolume ?? 100) == 0) return NoopLease.Instance; // as WPF: nothing of ours will play
            var caller = CoreAudio.CurrentDuckCaller;
            DuckLeaseChange change;
            lock (_lock)
            {
                change = _leases.Acquire(strength, caller, _clock.GetUtcNow(), isAlive, isLegacy: false);
                ApplyDuckChangeLocked(change);
            }
            if (change.StartedDucking) NoteDuckRecentSound(caller);
            return change.LeaseId > 0 ? new LeaseHandle(this, change.LeaseId) : NoopLease.Instance;
        }

        public void Duck(int strength)
        {
            if ((CoreSettings.Current?.MasterVolume ?? 100) == 0) return; // as WPF: nothing of ours will play
            var caller = CoreAudio.CurrentDuckCaller;
            DuckLeaseChange change;
            lock (_lock)
            {
                change = _leases.Acquire(strength, caller, _clock.GetUtcNow(), isAlive: null, isLegacy: true);
                ApplyDuckChangeLocked(change);
            }
            if (change.StartedDucking) NoteDuckRecentSound(caller);
        }

        /// <summary>WPF RescanForNewSessions: skip, never queue behind, a sweep still in flight (#750-#753).</summary>
        internal void Rescan()
        {
            long epoch;
            lock (_lock)
            {
                if (!_leases.IsDucked) return;
                epoch = _epoch;
            }
            if (Volatile.Read(ref _depth) == 0) Enqueue(() => DuckSweep(epoch, rescan: true, reapplyExisting: false));
        }

        public void Unduck(long generation)
        {
            lock (_lock)
            {
                var change = _leases.ReleaseLegacy(generation);
                ApplyDuckChangeLocked(change);
            }
        }

        private void ReleaseLease(long leaseId)
        {
            lock (_lock)
            {
                var change = _leases.Release(leaseId);
                ApplyDuckChangeLocked(change);
            }
        }

        private void ApplyDuckChangeLocked(DuckLeaseChange change)
        {
            if (!change.StrengthChanged) return;

            if (change.StartedDucking)
            {
                _restoreRetryPending = false;
                var epoch = ++_epoch;
                var amount = change.EffectiveStrength / 100f;
                _amount = amount;
                _watchdog?.Dispose();
                _watchdog = new Timer(_ => WatchdogTick(epoch), null, WatchdogMs, WatchdogMs);
                _rescan?.Dispose();
                _rescan = new Timer(_ => Rescan(), null, RescanMs, RescanMs);
                // Queue the layers and OS sweep in the same order as the duck state changes.
                try { LayeredAudio.Instance?.ApplyDuck(amount); } catch { }
                Enqueue(() => DuckSweep(epoch, rescan: false, reapplyExisting: false));
                return;
            }

            if (change.StoppedDucking)
            {
                StopDuckingLocked();
                return;
            }

            // Effective strength changed while staying ducked (stepped up or stepped back down).
            var activeEpoch = _epoch;
            var updatedAmount = change.EffectiveStrength / 100f;
            _amount = updatedAmount;
            try { LayeredAudio.Instance?.ApplyDuck(updatedAmount); } catch { }
            if (change.EffectiveStrength > change.PreviousStrength)
                Enqueue(() => DuckSweep(activeEpoch, rescan: false, reapplyExisting: true));
            else
                Enqueue(() => ReapplyDuckVolumes(activeEpoch));
        }

        private void StopDuckingLocked()
        {
            _amount = 0f;
            DisposeDuckTimers();
            try { LayeredAudio.Instance?.ReleaseDuck(); } catch { }
            Enqueue(Restore);
        }

        private static void NoteDuckRecentSound(string caller)
        {
            // WPF AudioService.cs:976,1013: record every duck that really lowers other apps with its caller.
            try { RecentSounds.Shared.Note("duck", caller, CoreEngine.IsRunning || CoreSession.IsSessionRunning, false, DateTime.Now); }
            catch (Exception ex) { Log.Debug("[Audio] recent-sounds duck note failed: {E}", ex.Message); }
        }

        private sealed class NoopLease : IDisposable
        {
            public static readonly NoopLease Instance = new();
            public void Dispose() { }
        }

        private sealed class LeaseHandle(WindowsDucker owner, long leaseId) : IDisposable
        {
            private int _released;
            public void Dispose()
            {
                if (Interlocked.Exchange(ref _released, 1) != 0) return;
                owner.ReleaseLease(leaseId);
            }
        }

        /// <summary>Panic / exit: advancing the generation turns every pending Unduck into a stale no-op.</summary>
        internal void ForceUnduck()
        {
            lock (_lock)
            {
                var retryPending = _restoreRetryPending;
                _restoreRetryPending = false;
                var change = _leases.ForceReleaseAll();
                if (change.StoppedDucking || retryPending)
                    StopDuckingLocked();
            }
        }

        /// <summary>App exit: hand everything back within WPF's 4 s flush budget.</summary>
        internal void Shutdown()
        {
            if (IsDucked) ForceUnduck();
            Drain(4000);
            lock (_lock) { _retry?.Dispose(); _retry = null; }
        }

        // A completion barrier by default; shutdown supplies its bounded exit budget.
        internal void Drain(int ms = Timeout.Infinite)
        {
            Task work;
            lock (_lock) work = _work;   // Enqueue swaps the chain under the lock
            try { work.Wait(ms); } catch { }
        }

        private void DisposeDuckTimers()
        {
            _watchdog?.Dispose(); _watchdog = null;
            _rescan?.Dispose(); _rescan = null;   // #686: a surviving rescan re-ducks the machine forever
        }

        private void Enqueue(Action work)
        {
            Interlocked.Increment(ref _depth);
            lock (_lock)
                _work = _work.ContinueWith(_ =>
                {
                    try { work(); }
                    catch (Exception ex) { Log.Debug("[Ducking] sweep failed: {E}", ex.Message); }
                    finally { Interlocked.Decrement(ref _depth); }
                }, TaskScheduler.Default);
        }

        private int Sweep(Func<IReadOnlyList<DuckSession>, int> body) => _sweep(body);

        /// <summary>WPF ApplyDuckSweep / RescanSweep. Two passes: capture and journal every original, then lower.</summary>
        private void DuckSweep(long epoch, bool rescan, bool reapplyExisting)
        {
            float initialAmount;
            lock (_lock)
            {
                if (!_leases.IsDucked || epoch != _epoch) return;
                initialAmount = _amount;
                if (!rescan && reapplyExisting && _appliedEpoch == epoch && _appliedAmount == initialAmount) return;
            }
            var webView = _excludeWebView2();
            var ducked = Sweep(sessions =>
            {
                float amount;
                var toLower = new List<(DuckSession S, float Original)>();
                var excluded = new List<DuckSession>();
                var hasNewOriginals = false;
                lock (_lock)
                {
                    if (!_leases.IsDucked || epoch != _epoch) return 0;
                    amount = _amount;
                }
                foreach (var s in sessions)
                {
                    try
                    {
                        if (s.Pid == _ownPid || s.Pid == 0) continue;
                        var name = _nameOf(s.Pid);
                        if (webView && name.Contains("webview2", StringComparison.OrdinalIgnoreCase)) { excluded.Add(s); continue; }
                        float original;
                        bool existing;
                        lock (_lock)
                        {
                            if (!_leases.IsDucked || epoch != _epoch) return 0;
                            amount = _amount;
                            if (_originals.TryGetValue(s.Pid, out var savedOriginal))
                            {
                                if (!reapplyExisting) continue;
                                original = savedOriginal;
                                existing = true;
                            }
                            else
                            {
                                existing = false;
                                original = 0f;
                            }
                        }
                        if (!existing)
                        {
                            var volume = s.GetVolume();
                            lock (_lock)
                            {
                                if (!_leases.IsDucked || epoch != _epoch) return 0;
                                amount = _amount;
                                // Never overwrite a surviving entry: it is the TRUE original (volumes ratcheted to 0 otherwise).
                                if (_originals.TryGetValue(s.Pid, out var savedOriginal))
                                {
                                    if (!reapplyExisting) continue;
                                    original = savedOriginal;
                                }
                                else
                                {
                                    // WPF AudioService.cs:1575: a silent session is left alone on a rescan unless a restore is parked.
                                    if (rescan && volume <= 0.001f && _pending.Count == 0) continue;
                                    // WPF AudioService.cs:1071, :1586 (DuckRecoveryRule.ClaimOriginal): a parked restore still owes this
                                    // app its TRUE original, by the same PID or, for an app restarted under a new PID, the same name;
                                    // a silent session on a rescan without one is most likely our own old duck (skipSilent).
                                    var claimed = DuckRecoveryRule.ClaimOriginal(s.Pid, name, volume, _originals, _pending, _names, skipSilent: rescan);
                                    if (claimed == null) continue;
                                    original = claimed.Value;
                                    _names[s.Pid] = name;
                                    hasNewOriginals = true;
                                }
                            }
                        }
                        toLower.Add((s, original));
                    }
                    catch { /* the session may have ended */ }
                }
                ReturnExcluded(excluded, epoch);
                if (toLower.Count == 0) return 0;
                if (hasNewOriginals) Journal();   // before any new volume drops: a crash in between must still find the originals
                var n = 0;
                foreach (var (s, original) in toLower)
                {
                    try { s.SetVolume(Math.Max(0f, original * (1f - amount))); n++; }
                    catch { /* the session may have ended */ }
                }
                lock (_lock)
                {
                    if (_leases.IsDucked && epoch == _epoch)
                    {
                        _appliedEpoch = epoch;
                        _appliedAmount = amount;
                    }
                }
                return n;
            });
            if (ducked > 0) Log.Information(rescan ? "[Ducking] Rescan ducked {Count} new session(s)" : "Ducked {Count} audio sessions", ducked);
        }

        /// <summary>The browser was lowered before the setting, or a browser video, took it out of ducking: hand it
        /// back at the next rescan, not when the duck ends (ccp-bugs #2048).</summary>
        private void ReturnExcluded(List<DuckSession> sessions, long epoch)
        {
            var returned = new HashSet<int>();
            foreach (var s in sessions)
            {
                float original;
                lock (_lock)
                {
                    if (!_leases.IsDucked || epoch != _epoch) return;
                    if (!_originals.TryGetValue(s.Pid, out original)) continue;
                }
                try { s.SetVolume(original); returned.Add(s.Pid); }
                catch { /* the session may have ended */ }
            }
            if (returned.Count == 0) return;
            lock (_lock)
                foreach (var pid in returned) { _originals.Remove(pid); if (!_pending.ContainsKey(pid)) _names.Remove(pid); }
            Journal();
        }

        private void ReapplyDuckVolumes(long epoch)
        {
            float amount;
            Dictionary<int, float> originals;
            lock (_lock)
            {
                if (!_leases.IsDucked || epoch != _epoch) return;
                amount = _amount;
                if (_appliedEpoch == epoch && _appliedAmount == amount) return;
                if (_originals.Count == 0) return;
                originals = new Dictionary<int, float>(_originals);
            }
            Sweep(sessions =>
            {
                var n = 0;
                foreach (var s in sessions)
                {
                    if (!originals.TryGetValue(s.Pid, out var original)) continue;
                    lock (_lock)
                    {
                        if (!_leases.IsDucked || epoch != _epoch) return n;
                        amount = _amount;
                    }
                    try { s.SetVolume(Math.Max(0f, original * (1f - amount))); n++; }
                    catch { /* the session may have ended */ }
                }
                return n;
            });
            lock (_lock)
            {
                if (_leases.IsDucked && epoch == _epoch)
                {
                    _appliedEpoch = epoch;
                    _appliedAmount = amount;
                }
            }
        }

        /// <summary>WPF RestoreDuckedVolumes + RestoreRetrySweep: same PID, else the same app by name (DuckRecoveryRule.Match).</summary>
        private void Restore() => HandBack(retry: false);

        private void HandBack(bool retry)
        {
            Dictionary<int, float> wanted;
            Dictionary<int, string> names;
            lock (_lock)
            {
                wanted = new Dictionary<int, float>(retry ? _pending : _originals);
                names = new Dictionary<int, string>(_names);
            }
            if (wanted.Count == 0) { Journal(); return; }
            HashSet<int> busy;
            lock (_lock) busy = retry ? new HashSet<int>(_originals.Keys) : new HashSet<int>();
            var restored = new HashSet<int>();
            try
            {
                Sweep(sessions =>
                {
                    void Set(int pid, float volume, int stored)
                    {
                        foreach (var s in sessions)
                            if (s.Pid == pid) try { s.SetVolume(volume); restored.Add(stored); } catch { }
                    }
                    // Same PID first.
                    foreach (var (pid, volume) in wanted)
                        if (pid != _ownPid && pid != 0) Set(pid, volume, pid);
                    // WPF: the name fallback looks only at sessions that are not themselves owed (nor, on a
                    // retry, held ducked right now), so a gone entry never lands on an app with its own entry.
                    var nameToPid = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    foreach (var s in sessions)
                    {
                        if (s.Pid == 0 || s.Pid == _ownPid || wanted.ContainsKey(s.Pid) || busy.Contains(s.Pid)) continue;
                        try { var n = _nameOf(s.Pid); if (n.Length > 0) nameToPid.TryAdd(n, s.Pid); } catch { }
                    }
                    foreach (var (pid, volume) in wanted)
                    {
                        if (restored.Contains(pid) || !names.TryGetValue(pid, out var name) || string.IsNullOrEmpty(name)) continue;
                        if (!nameToPid.Remove(name, out var fresh)) continue;
                        Set(fresh, volume, pid);
                    }
                    return restored.Count;
                });
            }
            catch (Exception ex)
            {
                // WPF: keep the originals (re-reading ducked volumes as originals ratchets them to 0) and
                // pin the duck on with one ref so the watchdog retries.
                Log.Warning("Audio unducking failed, preserving state for retry: {Error}", ex.Message);
                if (retry) return;
                lock (_lock)
                {
                    _restoreRetryPending = true;
                    var retryEpoch = _epoch;
                    _watchdog ??= new Timer(_ => WatchdogTick(retryEpoch), null, WatchdogMs, WatchdogMs);
                }
                return;
            }
            lock (_lock)
            {
                foreach (var pid in wanted.Keys)
                {
                    if (retry) { if (restored.Contains(pid)) _pending.Remove(pid); continue; }
                    _originals.Remove(pid);
                    if (!restored.Contains(pid)) _pending[pid] = wanted[pid];
                }
                if (_pending.Count == 0) { _names.Clear(); _retry?.Dispose(); _retry = null; }
                else if (!retry)
                {
                    _retryDeadline = DateTime.UtcNow + RetryWindow;
                    _retry?.Dispose();
                    _retry = new Timer(_ => RetryTick(), null, RetryMs, RetryMs);
                }
            }
            Journal();   // parked restores stay in the file: an exit inside the retry window still heals at launch
        }

        private void RetryTick()
        {
            lock (_lock)
            {
                if (_pending.Count == 0 || DateTime.UtcNow > _retryDeadline)
                {
                    // Stop retrying, keep them: the journal hands them back at the next launch.
                    _retry?.Dispose(); _retry = null;
                    return;
                }
            }
            if (Volatile.Read(ref _depth) == 0) Enqueue(() => HandBack(retry: true));
        }

        internal Func<bool> DuckOwnerAlive { get; set; } = () => Views.Overlays.MandatoryVideoOverlay.Instance.HoldsAudioDuck;

        private bool OwnerAlive()
        {
            try { return DuckOwnerAlive(); }
            catch (Exception ex) { Log.Debug("[Ducking] Owner check failed: {E}", ex.Message); return false; }
        }

        internal void WatchdogTick()
        {
            long epoch;
            lock (_lock) epoch = _epoch;
            WatchdogTick(epoch);
        }

        private void WatchdogTick(long epoch)
        {
            lock (_lock)
            {
                if (!_leases.IsDucked && _restoreRetryPending)
                {
                    Log.Warning("[Ducking] Watchdog retrying failed restore after {Ms}ms", WatchdogMs);
                    _restoreRetryPending = false;
                    StopDuckingLocked();
                    return;
                }
                if (epoch != _epoch) return;
                var result = _leases.PruneWatchdog(_clock.GetUtcNow(), TimeSpan.FromMilliseconds(WatchdogMs), OwnerAlive);
                if (result.Step == DuckWatchdogStep.Retire)
                {
                    _watchdog?.Dispose();
                    _watchdog = null;
                    return;
                }
                if (result.Step == DuckWatchdogStep.ForceRestore)
                {
                    Log.Warning("[Ducking] Watchdog fired after {Ms}ms: force-unducking {Count} leaked lease(s)", WatchdogMs, result.PrunedCount);
                    ApplyDuckChangeLocked(result.Change);
                    return;
                }
                if (result.PrunedCount > 0)
                {
                    Log.Warning("[Ducking] Watchdog pruned {Count} leaked lease(s); effective strength {Prev}% -> {Now}%",
                        result.PrunedCount, result.Change.PreviousStrength, result.Change.EffectiveStrength);
                    ApplyDuckChangeLocked(result.Change);
                }
            }
        }

        /// <summary>WPF SaveDuckingState: every original not yet handed back, the live ducks and the parked ones.</summary>
        private void Journal()
        {
            if (_journalDir is not { } dir) return;
            Dictionary<int, float> owed;
            Dictionary<int, string> names;
            lock (_lock)
            {
                owed = global::ConditioningControlPanel.Services.Audio.DuckRecoveryRule.ToPersist(_originals, _pending);
                names = new Dictionary<int, string>(_names);
            }
            DuckRecovery.SaveWpfJournal(dir, owed, names);
        }

        private static string ProcessName(int pid)
        {
            try { using var p = Process.GetProcessById(pid); return p.ProcessName ?? ""; }
            catch { return ""; }
        }
    }
}
