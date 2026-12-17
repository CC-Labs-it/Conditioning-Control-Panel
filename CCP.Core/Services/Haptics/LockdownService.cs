using System;
using System.IO;
using System.Threading;
using System.Collections.Generic;
using Newtonsoft.Json;
using ConditioningControlPanel.Services.Possession;
using Serilog;

namespace ConditioningControlPanel.Services;

/// <summary>
/// Manages lockdown mode — a timed state that forces strict lock ON, panic key OFF,
/// and blocks all escape mechanisms. State is ephemeral (not persisted to settings.json),
/// but the pre-lockdown values are written to a tiny recovery file. If anything calls
/// settings.Save() while lockdown is active (which is common — many code paths do), the
/// false PanicKeyEnabled would otherwise stick on disk and survive the lockdown window
/// and a reboot, leaving the panic key permanently broken (#162). On next start, the
/// recovery file lets us restore the user's real values.
/// </summary>
public class LockdownService : IDisposable
{
    /// <summary>The head's live instance (WPF App.Lockdown, the Avalonia App), for Core rules that read
    /// "is a lockdown running" (<see cref="LockdownStrictHold.HoldsNow"/>). Null when no head set one.</summary>
    public static LockdownService? Current { get; set; }

    /// <summary>Pushes a PanicKeyEnabled change made here into the head's UI (WPF: the keyboard hook
    /// and the Settings ▸ Devices checkbox, MainWindow.SyncNoPanicState). Run on the UI thread.</summary>
    public static Action? PanicKeyUiSync { get; set; }

    /// <summary>Told true when a lockdown starts and false when it ends, before the Activated /
    /// Deactivated events. WPF: MotionFx.SetLockdownRunning, so panel chrome stands down while a
    /// lockdown runs (7.4.4, ccp-bugs #1808). Null on a head that has no such gate.</summary>
    public static Action<bool>? RunningChanged { get; set; }

    private static void RaiseRunningChanged(bool running)
    {
        try { RunningChanged?.Invoke(running); }
        catch (Exception ex) { Log.Debug("Lockdown running sink failed: {Msg}", ex.Message); }
    }

    /// <summary>The lockdown clock. UTC, not local: a DST fall-back or a clock set back must never
    /// lengthen a lockdown (WPF used DateTime.Now; docs/avalonia-decisions.html). Tests swap it.</summary>
    internal Func<DateTime> UtcNow { get; set; } = () => DateTime.UtcNow;

    private bool _isActive;
    /// <summary>When the CURRENT stretch of clock started. <see cref="RestartTimer"/> rebases it, so
    /// the countdown and the Possession ladder both rewind with the Emergency Exit's sendback.</summary>
    private DateTime _activatedAt;
    /// <summary>When the user was first locked in. Set ONLY by <see cref="Activate"/> and never
    /// rebased, so <see cref="LastActiveDuration"/> reports the whole sitting even when the Emergency
    /// Exit sent them back halfway through (45 min + sendback + 45 min is a 90-minute lockdown, and
    /// the throw_away_the_key achievement has to be able to see that).</summary>
    private DateTime _startedAt;
    private TimeSpan _duration;
    private Timer? _countdownTimer;
    private bool _preStrictLock;
    private bool _prePanicKeyEnabled;
    private bool _isDisposed;

    private static string RecoveryFilePath =>
        Path.Combine(CorePaths.UserData, "lockdown_recovery.json");

    private sealed class RecoveryState
    {
        public bool StrictLockEnabled { get; set; }
        public bool PanicKeyEnabled { get; set; }
    }

    public event Action? LockdownActivated;
    public event Action? LockdownDeactivated;
    public event Action<TimeSpan>? CountdownTick;

    /// <summary>
    /// Tripwire: something tried to leave / interrupt while lockdown was active (Alt+F4, the X,
    /// minimize, a suppressed system key, Stop, a wrong secret phrase...). The Possession layer
    /// reacts; Lockdown itself only counts. See Services/Possession/POSSESSION.md - Tripwires.
    /// </summary>
    public event Action<EscapeAttempt>? EscapeAttempted;

    /// <summary>
    /// The Emergency Exit sent the user back in with a FULL timer (Services/EmergencyExit/EMERGENCY_EXIT.md).
    /// Raised on the UI thread AFTER the clock was rewound; the Possession layer resets its ladder
    /// (rung -> Settle, rung barks re-armed, live ghosts undone) and the card repaints the timer.
    /// Argument = the reason string passed to <see cref="RestartTimer"/> (e.g. "labyrinth", "password").
    /// </summary>
    public event Action<string>? TimerRestarted;

    /// <summary>How many times <see cref="RestartTimer"/> rewound the clock during THIS lockdown.</summary>
    public int RestartCount { get; private set; }

    private readonly Dictionary<string, int> _escapeRepeats = new(StringComparer.OrdinalIgnoreCase);
    private int _escapeTotal;
    private DateTime _lastSysKeyAttempt = DateTime.MinValue;

    /// <summary>Total duration of the running lockdown (TimeSpan.Zero when inactive).</summary>
    public TimeSpan Duration => _isActive ? _duration : TimeSpan.Zero;

    /// <summary>0..1 fraction of the lockdown already elapsed (0 when inactive). Drives the Possession ladder.</summary>
    public double ElapsedFraction
    {
        get
        {
            if (!_isActive || _duration <= TimeSpan.Zero) return 0;
            return LockdownExitRule.ElapsedFraction(_activatedAt, _duration, UtcNow());
        }
    }

    /// <summary>
    /// Call from every interception point (window close, minimize, suppressed system key, Stop,
    /// wrong phrase, greyed safety toggle). No-op when lockdown is inactive or tripwires are off.
    /// System-key attempts are throttled to one per 2 s so a held key cannot spam the scare.
    /// Kinds: <see cref="EscapeKinds"/>. Raises <see cref="EscapeAttempted"/> on the UI thread.
    /// </summary>
    public void NotifyEscapeAttempt(string kind)
    {
        if (!_isActive || string.IsNullOrWhiteSpace(kind)) return;
        if (!CoreSettings.Current.LockdownTripwiresEnabled) return;
        var now = DateTime.Now;
        if (string.Equals(kind, EscapeKinds.SystemKey, StringComparison.OrdinalIgnoreCase))
        {
            if ((now - _lastSysKeyAttempt).TotalSeconds < 2) return;
            _lastSysKeyAttempt = now;
        }
        _escapeRepeats.TryGetValue(kind, out var rep);
        rep++;
        _escapeRepeats[kind] = rep;
        _escapeTotal++;
        var attempt = new EscapeAttempt(kind, rep, _escapeTotal, now);
        Log.Debug("Lockdown tripwire: {Kind} x{Repeat} (total {Total})", kind, rep, _escapeTotal);
        CoreDispatch.Post(() =>
        {
            try { EscapeAttempted?.Invoke(attempt); }
            catch (Exception ex) { Log.Warning("Lockdown tripwire handler failed: {Error}", ex.Message); }
        });
    }

    public bool IsActive => _isActive;

    /// <summary>While active: the strict lock value Lockdown recorded as the user's own (it puts it
    /// back on Deactivate).</summary>
    public bool RecordedStrictLock => _preStrictLock;

    /// <summary>While active: the panic key value Lockdown recorded as the user's own (it puts it back on
    /// Deactivate).</summary>
    public bool RecordedPanicKey => _prePanicKeyEnabled;

    /// <summary>While active: Lockdown switched strict lock on itself (the Safeties toggle).</summary>
    public bool ForcedStrictLock { get; private set; }

    /// <summary>While active: Lockdown switched the panic key off itself (the Safeties toggle). A remote
    /// session ending leaves it off until this Lockdown ends (owner, 2026-10-22).</summary>
    public bool DisabledPanicKey { get; private set; }

    /// <summary>
    /// A Remote Control session ended while this Lockdown runs and the strict lock Lockdown recorded
    /// as the user's own was really the controller's (owner, 2026-10-22). Corrects the record (and
    /// the recovery file) so Deactivate puts the wearer's real value back. The live switch stays
    /// Lockdown's. No-op when inactive.
    /// </summary>
    public void CorrectRecordedStrictLock(bool wearersOwn)
    {
        if (!_isActive || _preStrictLock == wearersOwn) return;
        _preStrictLock = wearersOwn;
        WriteRecoveryFile(_preStrictLock, _prePanicKeyEnabled);
        Log.Information("Lockdown: recorded strict lock corrected to the wearer's own ({Value})", wearersOwn);
    }

    /// <summary>
    /// How long the most recently ended lockdown stayed active (set on Deactivate).
    /// This is the single source of truth for "how long did the user sit through a
    /// lockdown" — gamification reads this instead of tracking its own start time, so
    /// the value can't desync from the service. TimeSpan.Zero before the first lockdown.
    /// Measured from <see cref="_startedAt"/>, so a sendback does not erase the time already served.
    /// </summary>
    public TimeSpan LastActiveDuration { get; private set; }

    public TimeSpan Remaining
    {
        get
        {
            if (!_isActive) return TimeSpan.Zero;
            // UTC, never local time: a local clock jumps an hour at the daylight-saving change.
            return LockdownExitRule.Remaining(_activatedAt, _duration, UtcNow());
        }
    }

    public void Activate(TimeSpan duration)
    {
        if (_isActive) return;

        var settings = CoreSettings.Current;

        // Save current settings (so we can restore on deactivate)
        _preStrictLock = settings.StrictLockEnabled;
        _prePanicKeyEnabled = settings.PanicKeyEnabled;

        // Persist pre-lockdown values to a recovery file BEFORE overriding. If the app
        // crashes / is killed mid-lockdown, App.OnStartup -> RecoverIfNeeded() restores
        // these so the panic key isn't stuck off forever.
        // No record on disk, nothing borrowed (review HB2, the rule the Lockdown dose follows): a failed write
        // leaves the panic key and Strict Lock alone, as the Safeties toggles switched off do; the Lockdown runs.
        var recorded = RecoveryWriter(_preStrictLock, _prePanicKeyEnabled);
        if (!recorded)
            Log.Information("Lockdown: runs without its safeties, the panic key and Strict Lock are left as they are");

        // Force lockdown settings — do NOT call Save() so these are never persisted. Since the
        // Possession rework these are the default-on "Safeties" toggles on the Lockdown card; a
        // toggle the user switched off leaves the real value alone (and restore is then a no-op).
        ForcedStrictLock = recorded && settings.LockdownForceStrictLock;
        DisabledPanicKey = recorded && settings.LockdownDisablePanicKey;
        if (ForcedStrictLock) settings.StrictLockEnabled = true;
        if (DisabledPanicKey) settings.PanicKeyEnabled = false;
        // Move the keyboard hook and the Settings ▸ Devices checkbox with the flag. Without this
        // the hook stays armed (the panic key still works during lockdown) and the stale checkbox
        // is what SaveSettings used to read back on START, undoing the lockdown.
        SyncPanicKeyUi();

        _duration = duration;
        _activatedAt = UtcNow();
        _startedAt = _activatedAt;
        _isActive = true;
        RaiseRunningChanged(true);   // panel chrome stands down (#1808): WPF MotionFx.SetLockdownRunning
        _escapeRepeats.Clear();
        _escapeTotal = 0;
        // The syskey tripwire is throttled to one per 2 s. Without this reset, a lockdown started
        // within 2 s of the previous one's end swallows its own FIRST system-key attempt.
        _lastSysKeyAttempt = DateTime.MinValue;
        RestartCount = 0;

        // Start countdown timer (ticks every second, on the UI thread as the DispatcherTimer did)
        _countdownTimer = new Timer(_ => CoreDispatch.Post(() => OnCountdownTick(null, EventArgs.Empty)),
            null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));

        Log.Information("Lockdown activated for {Duration} minutes", duration.TotalMinutes);
        LockdownActivated?.Invoke();
    }

    public void Deactivate()
    {
        if (!_isActive) return;

        // Freeze hunt (#1747 #1748 #1760 #1721): one line with each step's ms when the end is slow.
        var trace = Services.Diagnostics.CoreStopTrace.Begin("lockdown end");

        // Stop timer
        _countdownTimer?.Dispose();
        _countdownTimer = null;

        // Restore saved settings. Some other code path may have already called
        // settings.Save() while lockdown was active (persisting the false PanicKeyEnabled),
        // so we explicitly Save here to overwrite that on disk with the real values.
        var settings = CoreSettings.Current;
        settings.StrictLockEnabled = _preStrictLock;
        settings.PanicKeyEnabled = _prePanicKeyEnabled;
        CoreSettings.SaveImmediate();
        trace.Mark("settings save");
        SyncPanicKeyUi();

        DeleteRecoveryFile();
        trace.Mark("panic key ui + recovery file");

        // Capture how long this lockdown ran BEFORE clearing _isActive, so gamification
        // (throw_away_the_key, "60+ minute lockdown") reads an authoritative duration
        // straight from the service rather than maintaining its own start timestamp.
        // From _startedAt, NOT _activatedAt: RestartTimer rebases _activatedAt, so measuring from
        // it would report only the time since the last sendback and no amount of sitting through
        // Emergency Exit restarts could ever earn the long-lockdown achievement.
        LastActiveDuration = UtcNow() - _startedAt;
        _isActive = false;
        RaiseRunningChanged(false);

        Log.Information("Lockdown deactivated after {Minutes:F1} minutes", LastActiveDuration.TotalMinutes);
        RaiseEach(LockdownDeactivated, trace);
        trace.Finish();
    }

    /// <summary>
    /// Calls every subscriber on its own. A plain multicast Invoke stops at the first handler that
    /// throws, and the quest credit (ccp-bugs #1388) subscribes after the Possession, dose and audio
    /// layers, so one bad teardown would silently cost the player the Lockdown quest.
    /// </summary>
    internal static void RaiseEach(Action? handlers, Services.Diagnostics.IStopTrace? trace = null)
    {
        if (handlers == null) return;
        foreach (var d in handlers.GetInvocationList())
        {
            try { ((Action)d)(); }
            catch (Exception ex) { Log.Warning("Lockdown: a deactivation handler failed: {Error}", ex.Message); }
            trace?.Mark(Services.Diagnostics.CoreStopTrace.HandlerName(d));
        }
    }

    /// <summary>
    /// Called once at app startup. If the recovery file exists, the previous run was
    /// killed/crashed mid-lockdown — restore the user's real PanicKeyEnabled / StrictLock
    /// values so the panic key isn't permanently stuck off.
    /// </summary>
    public static void RecoverIfNeeded()
    {
        try
        {
            if (!File.Exists(RecoveryFilePath)) return;

            RecoveryState? state;
            try { state = JsonConvert.DeserializeObject<RecoveryState>(File.ReadAllText(RecoveryFilePath)); }
            catch (Exception ex)
            {
                Log.Warning("Lockdown recovery file unreadable: {Error}", ex.Message);
                state = null;
            }
            // An empty or broken file (a kill mid-write) still means a lockdown was interrupted, and
            // the settings on disk may carry its panic-off. Fail OPEN (WPF 605c451ae): panic on, strict off.
            if (state == null)
            {
                var (strict, panic) = LockdownExitRule.UnreadableRecovery;
                state = new RecoveryState { StrictLockEnabled = strict, PanicKeyEnabled = panic };
            }
            {
                CoreSettings.Current.StrictLockEnabled = state.StrictLockEnabled;
                CoreSettings.Current.PanicKeyEnabled = state.PanicKeyEnabled;
                CoreSettings.SaveImmediate();
                SyncPanicKeyUi();
                Log.Information(
                    "Lockdown recovery: restored PanicKeyEnabled={Panic}, StrictLockEnabled={Strict} from prior interrupted lockdown",
                    state.PanicKeyEnabled, state.StrictLockEnabled);
            }
        }
        catch (Exception ex)
        {
            Log.Warning("Lockdown recovery failed: {Error}", ex.Message);
        }
        finally
        {
            DeleteRecoveryFile();
        }
    }

    /// <summary>
    /// Pushes a PanicKeyEnabled change made from here into the UI layer through
    /// <see cref="PanicKeyUiSync"/>, on the UI thread; a no-op before the head sets it (startup recovery).
    /// </summary>
    private static void SyncPanicKeyUi()
    {
        CoreDispatch.Post(() =>
        {
            try { PanicKeyUiSync?.Invoke(); }
            catch (Exception ex) { Log.Warning("Lockdown panic-key UI sync failed: {Error}", ex.Message); }
        });
    }

    /// <summary>Writes the recovery file; tests swap it for one that fails. True when the file is on disk.</summary>
    internal Func<bool, bool, bool> RecoveryWriter { get; set; } = (strict, panic) => WriteRecoveryFile(strict, panic);

    /// <summary>True when the recovery file reached the disk (flushed as <see cref="Haptics.LockdownDoseRecovery"/>
    /// does). <paramref name="path"/> is for tests; null is the real file.</summary>
    internal static bool WriteRecoveryFile(bool strictLock, bool panicKey, string? path = null)
    {
        path ??= RecoveryFilePath;
        string? tmp = null;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var json = JsonConvert.SerializeObject(new RecoveryState
            {
                StrictLockEnabled = strictLock,
                PanicKeyEnabled = panicKey
            });
            // Temp file + move: a kill between File.WriteAllText's truncate and its write left an
            // EMPTY recovery file, which the next launch could not read.
            tmp = path + ".tmp";
            using (var stream = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream, new System.Text.UTF8Encoding(false)))
            {
                writer.Write(json);
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }
            File.Move(tmp, path, overwrite: true);
            return true;
        }
        catch (Exception ex)
        {
            if (tmp != null) try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            Log.Warning("Lockdown: failed to write recovery file: {Error}", ex.Message);
            return false;
        }
    }

    /// <summary>
    /// Forget the pre-lockdown values for good. The leash cut (Services/Leash/LeashCutSafety.cs)
    /// ends Lockdown and then forces Strict Lock off and the panic key on; a recovery file left on
    /// disk would let the next launch's <see cref="RecoverIfNeeded"/> put the old values back.
    /// <see cref="Deactivate"/> already deletes it, this is the belt for a file that outlived it.
    /// </summary>
    public static void DiscardRecovery() => DeleteRecoveryFile();

    private static void DeleteRecoveryFile()
    {
        try { if (File.Exists(RecoveryFilePath)) File.Delete(RecoveryFilePath); }
        catch { }
    }

    /// <summary>
    /// Rewind the running lockdown to its FULL duration (the Emergency Exit's "you always come back"
    /// verdict). Escape-attempt counters are kept (friction escalates), safeties untouched, the same
    /// countdown timer keeps ticking. No-op when inactive. Raises <see cref="TimerRestarted"/>.
    ///
    /// <para>Only <see cref="_activatedAt"/> is rebased: the Possession ladder NEEDS the rewind (rung
    /// back to Settle), while <see cref="_startedAt"/> keeps the time already served so
    /// <see cref="LastActiveDuration"/> survives a sendback.</para>
    /// </summary>
    public void RestartTimer(string reason)
    {
        if (!_isActive) return;
        _activatedAt = UtcNow();
        RestartCount++;
        Log.Information("Lockdown timer restarted to {Minutes} minutes (reason {Reason}, restart #{Count})",
            _duration.TotalMinutes, reason, RestartCount);
        CoreDispatch.Post(() =>
        {
            // TimerRestarted FIRST. The elapsed fraction is already back at ~0, so a CountdownTick
            // raised ahead of it makes the Possession director walk its ladder down to Settle and
            // bark it, and OnTimerRestarted then resets and barks the same rung a second time.
            // The restart is the news; the tick is only the repaint that follows it.
            try { TimerRestarted?.Invoke(reason ?? ""); }
            catch (Exception ex) { Log.Warning("Lockdown TimerRestarted handler failed: {Error}", ex.Message); }
            try { CountdownTick?.Invoke(Remaining); } catch { }
        });
    }

    /// <summary>
    /// Secret exit mechanism. Returns true if phrase matches and lockdown was deactivated.
    /// </summary>
    public bool TryExitWithPhrase(string phrase)
    {
        if (!_isActive) return false;

        if (LockdownExitRule.PhraseMatches(phrase))
        {
            Log.Information("Lockdown deactivated via secret exit phrase");
            Deactivate();
            return true;
        }

        return false;
    }

    private void OnCountdownTick(object? sender, EventArgs e)
    {
        if (!_isActive) return;   // a tick queued before Deactivate disposed the timer
        var remaining = Remaining;

        if (remaining <= TimeSpan.Zero)
        {
            // The expiry tick is NOT a live tick, so it does not get raised as one. Raising it first
            // handed every listener a lockdown that still said IsActive while it had in fact just
            // ended, and the Dose keeper answers a tick by conscripting features and restarting the
            // engine - all of which Deactivate tore down inside the same second. Nothing is left
            // un-painted by skipping it either: Deactivate collapses the active panel, the badge and
            // the rail countdown in the same dispatcher turn, so there is no surface for a final
            // 0:00 to land on.
            Deactivate();
            return;
        }

        CountdownTick?.Invoke(remaining);
    }

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;

        if (_isActive)
        {
            Deactivate();
        }

        _countdownTimer?.Dispose();
    }
}
