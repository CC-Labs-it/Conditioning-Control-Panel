// WPF Services/Haptics/LockdownDoseKeeper.cs:191-515: a lockdown refuses to run empty.
// The census and the picker are Core LockdownDoseRules (shared with WPF); the record that gives borrowed
// features back after a kill is Core LockdownDoseRecovery.
using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Threading;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Haptics;
using ConditioningControlPanel.Services.Possession;
using ConditioningControlPanel.Services.Safety;
using ConditioningControlPanel.Services.Video;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Windows;

public partial class MainShellWindow
{
    private bool _doseEngineArmed, _doseEngineWasRunning, _doseEngineRequested, _doseEngineStarted;
    private bool _doseWasEmpty, _doseSnapshotFromSession, _dosePendingSettle;
    private int _doseEngineIdle, _doseEngineGeneration, _doseIdle, _doseRound;
    private DispatcherTimer? _doseEngineKickoff;
    private HashSet<string> _doseSnapshotOn = new();
    /// <summary>Features the keeper switched on that the user did not have on: owed back.</summary>
    private readonly HashSet<string> _doseBorrowed = new();
    /// <summary>Display names of the last picks, until the bark names them.</summary>
    private string? _dosePicked;

    private void InitializeLockdownDoseEngine()
    {
        if (LockdownService.Current is not { } ld) return;
        void OnUi(Action action)
        {
            if (Dispatcher.UIThread.CheckAccess()) action();
            else Dispatcher.UIThread.Post(action);
        }
        void Activate() => OnUi(() =>
        {
            if (!ld.IsActive || !CoreSettings.Current.LockdownDoseKeeperEnabled) return;
            GiveBackLockdownDose();
            if (!IsSessionFeatureLockActive && !_dosePendingSettle && LockdownDoseRecovery.HasRecord)
                LockdownDoseRecovery.RecoverIfNeeded();
            // Refuse to arm while any debt or unrecovered launch journal remains on disk (failed save, corrupt record, or active session).
            if (_doseBorrowed.Count > 0 || _dosePendingSettle || LockdownDoseRecovery.HasRecord) return;
            _doseEngineArmed = true;
            _doseEngineWasRunning = CoreEngine.IsRunning;
            _doseEngineRequested = false;
            _doseEngineStarted = false;
            _doseEngineIdle = _doseIdle = _doseRound = 0;
            _dosePicked = null;
            TakeLockdownDoseSnapshot();
            _doseSnapshotFromSession = IsSessionFeatureLockActive;
            _doseWasEmpty = !HasLockdownDose();
            // WPF DoseKeeper:246-247: switching Lockdown on is the user's own act, so an old panic no longer holds the engine.
            PanicAftermath.ReleaseEngineHold();
            _doseEngineKickoff?.Stop();
            // A background-priority timer can be starved by a busy UI after its deadline.
            _doseEngineKickoff = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(2) };
            _doseEngineKickoff.Tick += (_, _) =>
            {
                _doseEngineKickoff?.Stop();
                EnforceLockdownDoseEngine(atActivation: true);
            };
            _doseEngineKickoff.Start();
        });
        void Tick(TimeSpan _) => OnUi(() => EnforceLockdownDoseEngine(atActivation: false));
        void Deactivate() => OnUi(() =>
        {
            _doseEngineKickoff?.Stop();
            _dosePicked = null;
            if (!_doseEngineArmed) return;
            _doseEngineArmed = false;
            GiveBackLockdownDose();
            // Stop also invalidates a start waiting for the Wayland portal (StartStop.cs).
            if (!_doseEngineWasRunning && !IsSessionFeatureLockActive
                && _pendingUserEngineGen != _engineGen
                && ((_doseEngineStarted && CoreEngine.IsRunning) || (_doseEngineRequested && !CoreEngine.IsRunning && _engineGen == _doseEngineGeneration)))
                StopEngine();
        });
        // A lockdown that ended inside a session still owes its features: the session's own restore just put them back on.
        void SessionStopped(Models.Session _, bool __) => OnUi(() => { if (!_doseEngineArmed) GiveBackLockdownDose(); });
        var sessions = App.Sessions;
        ld.LockdownActivated += Activate;
        ld.CountdownTick += Tick;
        ld.LockdownDeactivated += Deactivate;
        if (sessions != null) sessions.Stopped += SessionStopped;
        Closed += (_, _) =>
        {
            _doseEngineKickoff?.Stop();
            ld.LockdownActivated -= Activate;
            ld.CountdownTick -= Tick;
            ld.LockdownDeactivated -= Deactivate;
            if (sessions != null) sessions.Stopped -= SessionStopped;
        };
    }

    // WPF DoseKeeper:81-90,107-116 through the shared Core census (wall flags + the off-wall dose).
    private bool HasLockdownDose() => !LockdownDoseRules.DoseIsEmpty(CoreSettings.Current, Autonomy.IsEnabled);

    private void TakeLockdownDoseSnapshot() =>
        _doseSnapshotOn = LockdownDoseRules.KeysOn(CoreSettings.Current).Where(k => !_doseBorrowed.Contains(k)).ToHashSet();

    // A pending user start or remote session start owns the portal request until it runs or Stop invalidates it.
    private bool CanStartLockdownDoseEngine() => _doseEngineArmed && LockdownActive
        && _pendingUserEngineGen != _engineGen
        && CoreSettings.Current.LockdownDoseKeeperEnabled && !IsSessionFeatureLockActive
        && !PanicAftermath.HoldsEngineRestart && HasLockdownDose();

    internal void EnforceLockdownDoseEngine(bool atActivation)
    {
        if (!_doseEngineArmed || !LockdownActive || !CoreSettings.Current.LockdownDoseKeeperEnabled) return;
        // A session owns the dose. _doseWasEmpty is left alone, so the empty edge still fires after it (WPF :297-310).
        if (IsSessionFeatureLockActive) { _doseEngineIdle = _doseIdle = 0; return; }
        // Lockdown began inside a session: that snapshot held the session's features, not the user's own.
        if (_doseSnapshotFromSession) { _doseSnapshotFromSession = false; TakeLockdownDoseSnapshot(); }
        var empty = !HasLockdownDose();
        // Only the user's START undoes a panic: until then nothing is picked, started or answered, engine on or off.
        if (PanicAftermath.HoldsEngineRestart)
        {
            _doseEngineIdle = _doseIdle = 0;
            _doseWasEmpty = empty;
            _dosePicked = null;
            return;
        }
        // Switching the last feature off is the dose's reach for the X (WPF :314-320).
        if (empty && !_doseWasEmpty && !atActivation) LockdownService.Current?.NotifyEscapeAttempt(EscapeKinds.Starve);
        _doseWasEmpty = empty;

        if (!CoreEngine.IsRunning)
        {
            if (_pendingUserEngineGen == _engineGen) { _doseEngineIdle = 0; return; }
            // WPF DoseKeeper:141-142,322-335: a stopped engine gets EngineGraceSeconds ticks before the restart.
            if (!atActivation && ++_doseEngineIdle < LockdownDoseRules.EngineGraceSeconds) return;
            _doseEngineIdle = _doseIdle = 0;
            _dosePicked = null;
            if (empty) ConscriptLockdownDose();
            if (!CanStartLockdownDoseEngine()) return;
            _doseEngineRequested = true;
            StartEngine(systemInitiated: true, lockdownDose: true);   // barks once it really starts (StartStop.cs)
            _doseEngineGeneration = _engineGen;
            return;
        }
        _doseEngineIdle = 0;
        if (!empty) { _doseIdle = 0; return; }
        if (!atActivation && ++_doseIdle < LockdownDoseRules.DoseGraceFor(_doseRound)) return;
        _doseIdle = 0;
        if (ConscriptLockdownDose()) BarkLockdownDose(engineStarted: false);
    }

    /// <summary>WPF Conscript (:357-392): switches the next batch of features on.</summary>
    private bool ConscriptLockdownDose()
    {
        string[] Tier(int tier) => LockdownDoseRules.Catalog.Where(f => f.Tier == tier).Select(f => f.Key).ToArray();
        var picks = LockdownDoseRules.PickConscripts(_doseRound + 1, _doseSnapshotOn, Tier(0),
            HasLockdownDoseVideos() ? Tier(1) : Array.Empty<string>(), LockdownDoseRules.KeysOn(CoreSettings.Current), Random.Shared);
        var owed = _doseBorrowed.Union(picks.Where(k => !_doseSnapshotOn.Contains(k))).ToArray();
        if (picks.Count == 0 || (owed.Length > 0 && !LockdownDoseRecovery.Write(owed))) return false;
        _doseRound++;
        _doseBorrowed.UnionWith(owed);
        foreach (var key in picks) SetWallFeature(key, true);
        var names = picks.Select(k => LockdownDoseRules.Catalog.First(f => f.Key == k).Name).ToArray();
        _dosePicked = names.Length == 1 ? names[0] : string.Join(", ", names[..^1]) + " and " + names[^1];
        Log.Information("Lockdown dose: round {Round} conscripted {Keys}", _doseRound, string.Join(",", picks));
        Director?.PulseEdges(0.8);   // WPF :390: the room did that; silent unless haunting
        return true;
    }

    // WPF AssetsExistFor (:425-441), through the library the video feature itself plays from.
    private static bool HasLockdownDoseVideos()
    {
        try { return MandatoryVideoScheduler.LocalLibrary().Count > 0; }
        catch (Exception ex) { Log.Debug(ex, "Lockdown dose: video library not readable"); return false; }
    }

    /// <summary>WPF Restore (:467-515): borrowed features go off again, and the record is dropped only once that
    /// reached disk. A running session owns the toggles, so the debt waits for its end.</summary>
    private void GiveBackLockdownDose()
    {
        if (IsSessionFeatureLockActive) return;
        if (_doseBorrowed.Count > 0)
        {
            foreach (var key in _doseBorrowed) SetWallFeature(key, false);
            Log.Information("Lockdown dose: gave back {Keys}", string.Join(",", _doseBorrowed));
            _doseBorrowed.Clear();
            _dosePendingSettle = true;
        }
        if (_dosePendingSettle && LockdownDoseRecovery.Settle())
            _dosePendingSettle = false;
    }

    /// <summary>WPF BarkService.NotifyLockdownConscript (:418-422).</summary>
    private void BarkLockdownDose(bool engineStarted)
    {
        var features = _dosePicked ?? "something";
        _dosePicked = null;
        try
        {
            Platform.BarkHead.Engine?.Raise(PossessionBarkTriggers.Conscript, c => c.Set("features", features)
                .Set("round", (double)_doseRound).Set("engine", engineStarted ? 1.0 : 0.0));
        }
        catch (Exception ex) { Log.Debug(ex, "Lockdown dose bark failed"); }
    }
}
