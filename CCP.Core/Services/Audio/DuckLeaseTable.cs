using System;
using System.Collections.Generic;

namespace ConditioningControlPanel.Services.Audio
{
    /// <summary>One active audio-ducking lease held by a caller.</summary>
    public sealed record DuckLeaseEntry(
        long Id,
        long Generation,
        int Strength,
        string Caller,
        DateTimeOffset AcquiredAtUtc,
        Func<bool>? IsAlive,
        bool IsLegacy);

    /// <summary>Result of mutating a <see cref="DuckLeaseTable"/>.</summary>
    public readonly record struct DuckLeaseChange(
        long LeaseId,
        long Generation,
        int PreviousStrength,
        int EffectiveStrength)
    {
        public bool StartedDucking => PreviousStrength == 0 && EffectiveStrength > 0;
        public bool StoppedDucking => PreviousStrength > 0 && EffectiveStrength == 0;
        public bool StrengthChanged => EffectiveStrength != PreviousStrength;
        public bool Active => EffectiveStrength > 0;
    }

    /// <summary>Result of evaluating the watchdog against active duck leases.</summary>
    public readonly record struct DuckWatchdogPruneResult(
        DuckWatchdogStep Step,
        DuckLeaseChange Change,
        int PrunedCount);

    /// <summary>
    /// Tracks overlapping audio-ducking leases by unique lease ID. Effective duck strength is always
    /// the maximum strength across active leases, so stronger ducks take effect immediately and
    /// releasing them steps cleanly back down to any remaining lower-strength lease. Releasing an
    /// unknown, already-released, or pre-force-unduck lease is a guaranteed no-op.
    /// Not internally synchronized: callers synchronize access alongside their platform state.
    /// </summary>
    public sealed class DuckLeaseTable
    {
        private readonly List<DuckLeaseEntry> _entries = new();
        private long _nextId;
        private long _generation;
        private int _effectiveStrength;

        public long Generation => _generation;
        public int EffectiveStrength => _effectiveStrength;
        public bool IsDucked => _effectiveStrength > 0;
        public int ActiveCount => _entries.Count;
        public IReadOnlyList<DuckLeaseEntry> ActiveLeases => _entries;

        /// <summary>
        /// Adds a lease with <paramref name="strength"/> clamped to 0..100. A zero strength is a
        /// no-op (returns LeaseId 0) so it never takes timers or perturbs active leases.
        /// </summary>
        public DuckLeaseChange Acquire(
            int strength,
            string? caller,
            DateTimeOffset acquiredAtUtc,
            Func<bool>? isAlive = null,
            bool isLegacy = false)
        {
            var clamped = Math.Clamp(strength, 0, 100);
            var prev = _effectiveStrength;
            if (clamped <= 0)
                return new DuckLeaseChange(0, _generation, prev, prev);

            var id = ++_nextId;
            var owner = string.IsNullOrWhiteSpace(caller) ? "unknown" : caller;
            _entries.Add(new DuckLeaseEntry(id, _generation, clamped, owner, acquiredAtUtc, isAlive, isLegacy));
            if (clamped > _effectiveStrength) _effectiveStrength = clamped;
            return new DuckLeaseChange(id, _generation, prev, _effectiveStrength);
        }

        /// <summary>
        /// Releases a specific lease by <paramref name="leaseId"/>. Unknown, already-released,
        /// zero, or cleared lease IDs are guaranteed no-ops.
        /// </summary>
        public DuckLeaseChange Release(long leaseId)
        {
            var prev = _effectiveStrength;
            if (leaseId <= 0)
                return new DuckLeaseChange(0, _generation, prev, prev);

            var index = FindIndexById(leaseId);
            if (index < 0)
                return new DuckLeaseChange(0, _generation, prev, prev);

            _entries.RemoveAt(index);
            _effectiveStrength = ComputeMaxStrength();
            return new DuckLeaseChange(leaseId, _generation, prev, _effectiveStrength);
        }

        /// <summary>
        /// Backward-compatible release for legacy <c>Duck</c>/<c>Unduck(generation)</c> callers.
        /// Ignores stale generations and only releases legacy leases so stray <c>Unduck(-1)</c>
        /// calls can never revoke handle-based leases owned by other subsystems.
        /// </summary>
        public DuckLeaseChange ReleaseLegacy(long generation)
        {
            var prev = _effectiveStrength;
            if (generation >= 0 && generation != _generation)
                return new DuckLeaseChange(0, _generation, prev, prev);

            for (var i = _entries.Count - 1; i >= 0; i--)
            {
                if (!_entries[i].IsLegacy) continue;
                var id = _entries[i].Id;
                _entries.RemoveAt(i);
                _effectiveStrength = ComputeMaxStrength();
                return new DuckLeaseChange(id, _generation, prev, _effectiveStrength);
            }

            return new DuckLeaseChange(0, _generation, prev, prev);
        }

        /// <summary>
        /// Panic / exit: advances generation and clears every active lease so stale releases from
        /// pre-panic callers become no-ops and cannot affect post-panic ducks.
        /// </summary>
        public DuckLeaseChange ForceReleaseAll()
        {
            var prev = _effectiveStrength;
            _generation++;
            _entries.Clear();
            _effectiveStrength = 0;
            return new DuckLeaseChange(0, _generation, prev, 0);
        }

        /// <summary>
        /// Evaluates watchdog liveness per lease: leases with an alive predicate stay active while
        /// their predicate returns true; leases without one honor <paramref name="fallbackOwnerAlive"/>
        /// or remain while younger than <paramref name="staleThreshold"/> if another explicit owner is
        /// alive. Dead/leaked leases are pruned; if none survive, generation advances and a full
        /// restore is returned.
        /// </summary>
        public DuckWatchdogPruneResult PruneWatchdog(
            DateTimeOffset nowUtc,
            TimeSpan staleThreshold,
            Func<bool>? fallbackOwnerAlive)
        {
            if (_entries.Count == 0)
                return new DuckWatchdogPruneResult(
                    DuckWatchdogStep.Retire,
                    new DuckLeaseChange(0, _generation, 0, 0),
                    0);

            var explicitAlive = new bool[_entries.Count];
            var anyExplicitAlive = false;
            for (var i = 0; i < _entries.Count; i++)
            {
                if (_entries[i].IsAlive is not { } probe) continue;
                var alive = SafeAlive(probe);
                explicitAlive[i] = alive;
                if (alive) anyExplicitAlive = true;
            }

            bool? cachedFallback = null;
            bool FallbackAlive() => cachedFallback ??= SafeAlive(fallbackOwnerAlive);

            var pruned = 0;
            for (var i = _entries.Count - 1; i >= 0; i--)
            {
                var entry = _entries[i];
                bool keep;
                if (entry.IsAlive != null)
                {
                    keep = explicitAlive[i];
                }
                else if (FallbackAlive())
                {
                    keep = true;
                }
                else
                {
                    // If a long-running live owner kept the watchdog armed, do not kill a fresh
                    // short-lived lease that was just acquired before the tick.
                    keep = anyExplicitAlive && (nowUtc - entry.AcquiredAtUtc) < staleThreshold;
                }

                if (!keep)
                {
                    _entries.RemoveAt(i);
                    pruned++;
                }
            }

            var prev = _effectiveStrength;
            if (pruned == 0)
            {
                return new DuckWatchdogPruneResult(
                    DuckWatchdogRule.Decide(isDucked: true, ownerAlive: true),
                    new DuckLeaseChange(0, _generation, prev, prev),
                    0);
            }

            _effectiveStrength = ComputeMaxStrength();
            if (_entries.Count == 0)
            {
                _generation++;
                return new DuckWatchdogPruneResult(
                    DuckWatchdogRule.Decide(isDucked: true, ownerAlive: false),
                    new DuckLeaseChange(0, _generation, prev, 0),
                    pruned);
            }

            return new DuckWatchdogPruneResult(
                DuckWatchdogRule.Decide(isDucked: true, ownerAlive: true),
                new DuckLeaseChange(0, _generation, prev, _effectiveStrength),
                pruned);
        }

        private int FindIndexById(long id)
        {
            for (var i = 0; i < _entries.Count; i++)
                if (_entries[i].Id == id) return i;
            return -1;
        }

        private int ComputeMaxStrength()
        {
            var max = 0;
            for (var i = 0; i < _entries.Count; i++)
                if (_entries[i].Strength > max) max = _entries[i].Strength;
            return max;
        }

        private static bool SafeAlive(Func<bool>? probe)
        {
            if (probe == null) return false;
            try { return probe(); }
            catch { return false; }
        }
    }
}
