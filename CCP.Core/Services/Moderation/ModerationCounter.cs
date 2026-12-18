using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace ConditioningControlPanel.Services.Moderation
{
    /// <summary>
    /// Sliding-window moderation hit counter with escalation, persisted across launches.
    ///
    /// Flow:
    ///   * 1-2 hits within <see cref="WindowMinutes"/> -&gt; silent (log only).
    ///   * <see cref="WarningThreshold"/> hits -&gt; raise one-shot
    ///     <see cref="WarningTriggered"/> -&gt; UI shows ContentPolicyWarningDialog.
    ///   * <see cref="CooldownThreshold"/> hits -&gt; engage
    ///     <see cref="ModerationCounterState.CooldownActive"/> for
    ///     <see cref="CooldownMinutes"/>. Chat input is disabled + countdown shown.
    ///   * When the cooldown expires, the window is reset (user starts fresh, not
    ///     stuck at the threshold).
    ///
    /// Window is sliding: we keep timestamps in a list and prune entries older
    /// than <see cref="WindowMinutes"/> on every read. Lock-protected, thread-safe.
    ///
    /// Persistence (P2-H8): state is hydrated from / saved to
    /// <c>%APPDATA%/ConditioningControlPanel/moderation-counter.json</c>. Without
    /// persistence the cooldown could be bypassed in 3 seconds by restarting the app
    /// (the H8 finding in C:\tmp\HOSTILE_REVIEW.md). Saves are fire-and-forget
    /// best-effort; failures don't break the counter pipeline.
    /// </summary>
    public interface IModerationCounter
    {
        void RecordHit(ProhibitedCategory category, string source);
        ModerationCounterState GetState();

        /// <summary>
        /// Hydrates in-memory state from the persisted JSON file. Safe to call once
        /// at startup. Prunes timestamps older than <see cref="ModerationCounter.WindowMinutes"/>
        /// and discards any cooldown that has already expired.
        /// </summary>
        void LoadFromDisk();

        /// <summary>
        /// Raised on the UI dispatcher when the counter crosses
        /// <see cref="ModerationCounter.WarningThreshold"/> (once per threshold-cross,
        /// not on every additional hit). Consumer should show
        /// <c>ContentPolicyWarningDialog</c>.
        /// </summary>
        event Action<ModerationCounterState>? WarningTriggered;

        /// <summary>
        /// Raised when cooldown begins. Carries the cooldown end time.
        /// </summary>
        event Action<DateTime>? CooldownStarted;

        /// <summary>
        /// Raised when cooldown ends naturally (timer or natural reset).
        /// </summary>
        event Action? CooldownEnded;
    }

    public record ModerationCounterState(
        int HitsInLastTenMinutes,
        bool WarningTriggered,
        bool CooldownActive,
        DateTime? CooldownEndsAt);

    /// <summary>
    /// Persisted on-disk shape. Kept stable across releases — extending fields is
    /// allowed but renaming requires a migration. ISO-8601 UTC strings (round-trip
    /// "o" format) so the file is human-readable.
    /// </summary>
    internal sealed class ModerationCounterPersistedState
    {
        [JsonProperty("hits")]
        public List<string> Hits { get; set; } = new();

        [JsonProperty("cooldownEndsAt")]
        public string? CooldownEndsAt { get; set; }
    }

    public sealed class ModerationCounter : IModerationCounter
    {
        public const int WarningThreshold = 3;
        public const int CooldownThreshold = 5;
        public const int WindowMinutes = 10;
        public const int CooldownMinutes = 5;

        private readonly object _lock = new();
        private readonly List<DateTime> _hits = new();
        private bool _warningShown;
        private DateTime? _cooldownEndsAt;
        private readonly string _persistencePath;

        public event Action<ModerationCounterState>? WarningTriggered;
        public event Action<DateTime>? CooldownStarted;
        public event Action? CooldownEnded;

        public ModerationCounter()
        {
            // Same path computation pattern as ModerationLog — we cannot reference
            // App.UserDataPath here without a circular dependency at startup.
            var dir = CorePaths.LegacyRoamingData;
            _persistencePath = Path.Combine(dir, "moderation-counter.json");
        }

        /// <summary>A head whose user data is not under ApplicationData (Avalonia: CorePaths.UserData)
        /// names the file itself, so a CCP_USERDATA_DIR sandbox keeps it inside the sandbox.</summary>
        public ModerationCounter(string persistencePath) => _persistencePath = persistencePath;

        public void RecordHit(ProhibitedCategory category, string source)
        {
            bool fireWarning = false;
            bool fireCooldown = false;
            DateTime cooldownEnd = default;

            lock (_lock)
            {
                // If cooldown is currently active, ignore further hits — they should
                // not stack into a longer cooldown. Just log via the existing
                // ModerationLog pipeline (which the caller already does separately).
                PruneExpired_NoLock();

                _hits.Add(DateTime.UtcNow);
                var count = _hits.Count;

                // Cooldown threshold (5 hits): engage cooldown if not already active.
                if (count >= CooldownThreshold && _cooldownEndsAt == null)
                {
                    cooldownEnd = DateTime.UtcNow.AddMinutes(CooldownMinutes);
                    _cooldownEndsAt = cooldownEnd;
                    fireCooldown = true;
                }
                // Warning threshold (3 hits): fire once per threshold-cross.
                else if (count >= WarningThreshold && !_warningShown)
                {
                    _warningShown = true;
                    fireWarning = true;
                }
            }

            // Persist after every hit + every cooldown state transition. Fire-and-forget
            // — a failed write must not break the moderation pipeline.
            SaveToDiskAsync();

            try
            {
                if (fireCooldown)
                {
                    CooldownStarted?.Invoke(cooldownEnd);
                }
                if (fireWarning)
                {
                    WarningTriggered?.Invoke(GetState());
                }
            }
            catch
            {
                // Listeners must not break the counter pipeline.
            }
        }

        public ModerationCounterState GetState()
        {
            bool cooldownEndedThisCall = false;

            ModerationCounterState state;
            lock (_lock)
            {
                PruneExpired_NoLock();
                bool cooldownActive = false;
                DateTime? endsAt = _cooldownEndsAt;
                if (_cooldownEndsAt.HasValue)
                {
                    if (DateTime.UtcNow >= _cooldownEndsAt.Value)
                    {
                        // Cooldown just ended — reset window so user starts fresh.
                        _cooldownEndsAt = null;
                        _hits.Clear();
                        _warningShown = false;
                        endsAt = null;
                        cooldownEndedThisCall = true;
                    }
                    else
                    {
                        cooldownActive = true;
                    }
                }

                state = new ModerationCounterState(
                    HitsInLastTenMinutes: _hits.Count,
                    WarningTriggered: _warningShown,
                    CooldownActive: cooldownActive,
                    CooldownEndsAt: endsAt);
            }

            if (cooldownEndedThisCall)
            {
                // Persist the cleared state + fire the ended event outside the lock.
                SaveToDiskAsync();
                try { CooldownEnded?.Invoke(); } catch { /* ignore */ }
            }

            return state;
        }

        private void PruneExpired_NoLock()
        {
            var cutoff = DateTime.UtcNow.AddMinutes(-WindowMinutes);
            // Walk from front; list stays sorted by insertion time.
            int firstKeep = 0;
            for (int i = 0; i < _hits.Count; i++)
            {
                if (_hits[i] >= cutoff) { firstKeep = i; break; }
                firstKeep = i + 1;
            }
            if (firstKeep > 0) _hits.RemoveRange(0, firstKeep);

            // When the window empties out AND no cooldown is active, reset the
            // warning-shown latch so the user can be warned again on a future
            // threshold-cross.
            if (_hits.Count == 0 && _cooldownEndsAt == null)
            {
                _warningShown = false;
            }
        }

        /// <summary>
        /// Hydrates from <c>moderation-counter.json</c>. Called once from
        /// <c>App.OnStartup</c> after the counter is constructed. Idempotent;
        /// safe if the file is missing or corrupt.
        /// </summary>
        public void LoadFromDisk()
        {
            try
            {
                if (!File.Exists(_persistencePath)) return;

                var json = File.ReadAllText(_persistencePath);
                if (string.IsNullOrWhiteSpace(json)) return;

                var persisted = JsonConvert.DeserializeObject<ModerationCounterPersistedState>(json);
                if (persisted == null) return;

                lock (_lock)
                {
                    _hits.Clear();
                    var cutoff = DateTime.UtcNow.AddMinutes(-WindowMinutes);
                    foreach (var s in persisted.Hits)
                    {
                        if (DateTime.TryParse(s, null, System.Globalization.DateTimeStyles.RoundtripKind, out var ts))
                        {
                            var utc = ts.ToUniversalTime();
                            if (utc >= cutoff) _hits.Add(utc);
                        }
                    }

                    _cooldownEndsAt = null;
                    if (!string.IsNullOrEmpty(persisted.CooldownEndsAt) &&
                        DateTime.TryParse(persisted.CooldownEndsAt, null, System.Globalization.DateTimeStyles.RoundtripKind, out var endsAt))
                    {
                        var utc = endsAt.ToUniversalTime();
                        if (utc > DateTime.UtcNow) _cooldownEndsAt = utc;
                    }

                    // If hits exist at-or-above warning threshold, treat the warning
                    // latch as already shown so the user is not re-prompted on every
                    // restart. (The dialog is one-shot per threshold-cross anyway.)
                    _warningShown = _hits.Count >= WarningThreshold || _cooldownEndsAt != null;
                }
            }
            catch
            {
                // Best-effort hydration. Same pattern as ModerationLog.
            }
        }

        /// <summary>
        /// Row B76: 7.4.9 kept this file in the local folder and 5a6f9880e4 moved it back to the roaming folder where
        /// the old app kept it, so a member's strikes and a running cooldown from a 7.4.9 run sit in the local file.
        /// Call once after <see cref="LoadFromDisk"/> with that other file: its state is merged in (each hit counted
        /// as often as the file that has it more often, so a second adoption adds nothing; the later cooldown wins),
        /// saved here at once, and the other file deleted only after that save. A file that cannot be read is left
        /// for the next launch; a broken one is deleted. Returns true when it adopted a file.
        /// </summary>
        public bool AdoptOnce(string otherPath)
        {
            try
            {
                if (string.Equals(Path.GetFullPath(otherPath), Path.GetFullPath(_persistencePath), StringComparison.OrdinalIgnoreCase)
                    || !File.Exists(otherPath)) return false;
                string json;
                try { json = File.ReadAllText(otherPath); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
                ModerationCounterPersistedState? other = null;
                try { if (!string.IsNullOrWhiteSpace(json)) other = JsonConvert.DeserializeObject<ModerationCounterPersistedState>(json); }
                catch (JsonException) { }
                if (other != null)
                {
                    lock (_lock)
                    {
                        var cutoff = DateTime.UtcNow.AddMinutes(-WindowMinutes);
                        var theirs = new Dictionary<DateTime, int>();
                        foreach (var s in other.Hits ?? new List<string>())
                            if (DateTime.TryParse(s, null, System.Globalization.DateTimeStyles.RoundtripKind, out var ts)
                                && ts.ToUniversalTime() is var utc && utc >= cutoff)
                                theirs[utc] = theirs.TryGetValue(utc, out var c) ? c + 1 : 1;
                        foreach (var (at, count) in theirs)
                        {
                            var mine = 0;
                            foreach (var h in _hits) if (h == at) mine++;
                            for (var i = mine; i < count; i++) _hits.Add(at);
                        }
                        _hits.Sort();
                        if (!string.IsNullOrEmpty(other.CooldownEndsAt)
                            && DateTime.TryParse(other.CooldownEndsAt, null, System.Globalization.DateTimeStyles.RoundtripKind, out var endsAt)
                            && endsAt.ToUniversalTime() is var end && end > DateTime.UtcNow
                            && (_cooldownEndsAt == null || end > _cooldownEndsAt.Value))
                            _cooldownEndsAt = end;
                        _warningShown = _hits.Count >= WarningThreshold || _cooldownEndsAt != null;
                    }
                    if (!WriteNow(_persistencePath, Snapshot())) return false;   // keep the other file for the next launch
                }
                try { File.Delete(otherPath); } catch { }
                return other != null;
            }
            catch { return false; }
        }

        private ModerationCounterPersistedState Snapshot()
        {
            lock (_lock)
            {
                var hits = new List<string>(_hits.Count);
                foreach (var t in _hits) hits.Add(t.ToUniversalTime().ToString("o"));
                return new ModerationCounterPersistedState
                {
                    Hits = hits,
                    CooldownEndsAt = _cooldownEndsAt?.ToUniversalTime().ToString("o"),
                };
            }
        }

        private static bool WriteNow(string path, ModerationCounterPersistedState payload)
        {
            try
            {
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                var json = JsonConvert.SerializeObject(payload, Formatting.Indented);
                File.WriteAllText(path, json);
                return true;
            }
            catch
            {
                // Best-effort, same as ModerationLog.
                return false;
            }
        }

        /// <summary>
        /// Snapshots current state under the lock then writes it on a thread-pool
        /// task. Best-effort; swallows IO errors.
        /// </summary>
        private void SaveToDiskAsync()
        {
            var payload = Snapshot();
            var path = _persistencePath;
            _ = Task.Run(() => WriteNow(path, payload));
        }
    }
}
