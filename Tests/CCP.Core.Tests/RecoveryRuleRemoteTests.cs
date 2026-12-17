using System;
using System.IO;
using System.Threading;
using ConditioningControlPanel;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Remote;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>
/// Row B146 (third read, points 11 to 13; holes H6, H7, H8): the remote hand-back record. A controller's Strict Lock ON
/// lands only when the record reached disk; a hand-back frees the slot in memory at once and the record keeps it as
/// still held until a save of the member's value reached disk; an unread record is left alone for the run. Every test
/// ends with the next launch's view: a FRESH settings service over the same file.
/// </summary>
[Collection(SessionStatics.Name)]
public sealed class RecoveryRuleRemoteTests : IDisposable
{
    private readonly RecoveryRuleKit _kit = new("ccp-recovery-remote-");
    private readonly Func<SettingsService?>? _oldProvider = CoreSettings.ServiceProvider;
    private readonly string? _oldPath = LockdownService.RecoveryPathForTests;
    private readonly LockdownService? _oldCurrent = LockdownService.Current;
    private readonly Func<string> _oldRemoteDir = RemoteWearer.Dir;
    private readonly bool _oldUnread = RemoteWearer.UnreadRecord;
    private readonly bool _oldFailWrites = RemoteHoldings.FailWritesForTests;

    public RecoveryRuleRemoteTests()
    {
        CoreSettings.ServiceProvider = () => _kit.Service;
        LockdownService.RecoveryPathForTests = _kit.PathOf("lockdown_recovery.json");
        LockdownService.Current = null;
        RemoteWearer.Dir = () => _kit.Dir;
        RemoteWearer.ForgetForTests();
        // A debounced save lands only where a test waits for it (WaitForDebouncedSave), never by the clock.
        _kit.Service.SaveDebounceDueTimeMilliseconds = 600_000;
    }

    public void Dispose()
    {
        RemoteHoldings.FailWritesForTests = false;
        RemoteWearer.Drop();
        RemoteWearer.ForgetForTests();
        RemoteWearer.UnreadRecord = _oldUnread;
        RemoteHoldings.FailWritesForTests = _oldFailWrites;
        RemoteWearer.Dir = _oldRemoteDir;
        _kit.Service.SealForReset();   // no debounced save outlives the test
        CoreSettings.ServiceProvider = _oldProvider;
        LockdownService.RecoveryPathForTests = _oldPath;
        LockdownService.Current = _oldCurrent;
        _kit.Dispose();
    }

    private string Record => _kit.PathOf(RemoteHoldings.FileName);
    private AppSettings S => _kit.Service.Current;

    private static bool HeldOnDisk(string path, RemoteHeld field)
    {
        if (!File.Exists(path)) return false;
        var slot = JObject.Parse(File.ReadAllText(path))["slots"]?[field.ToString()];
        return slot?.Value<bool>("Written") == true;
    }

    /// <summary>The member's own Strict Lock OFF on disk; a Full controller's Strict Lock ON lands and is saved.</summary>
    private void ControllerHoldsStrict()
    {
        (S.StrictLockEnabled, S.PanicKeyEnabled) = (false, true);
        Assert.True(_kit.Service.TrySaveImmediate());
        RemoteWearer.Take();
        Assert.Null(RemoteCommands.Execute("enable_strict_lock", null));
        Assert.True(S.StrictLockEnabled);
        Assert.True(_kit.Service.TrySaveImmediate());   // the controller's ON is on disk
        Assert.True(HeldOnDisk(Record, RemoteHeld.StrictLock));
    }

    /// <summary>The app dies; the next launch runs the real launch sequence and its settings are read from disk.</summary>
    private AppSettings CrashThenLaunch()
    {
        _kit.Crash();
        RemoteWearer.ForgetForTests();
        LaunchSafetyRecovery.Run();
        return _kit.Reload();
    }

    /// <summary>Runs <paramref name="act"/> and waits until the debounced save it asked for has run.</summary>
    private bool WaitForDebouncedSave(Action act)
    {
        using var done = new ManualResetEventSlim();
        var saved = false;
        _kit.Service.DebouncedSaveCompletedForTest = ok => { saved = ok; done.Set(); };
        _kit.Service.SaveDebounceDueTimeMilliseconds = 1;
        try
        {
            act();
            Assert.True(done.Wait(TimeSpan.FromSeconds(10)), "the debounced save never ran");
            return saved;
        }
        finally { (_kit.Service.DebouncedSaveCompletedForTest, _kit.Service.SaveDebounceDueTimeMilliseconds) = (null, 600_000); }
    }

    // Ordering 5: the controller leaves (no Lockdown); the slot is freed and the member's value is live, the save waits
    // on the 500 ms debounce, and the app is killed in that window. The record still holds the slot, so the launch heals.
    [Fact]
    public void Ordering5_a_kill_before_the_leaves_save_still_heals_strict_lock()
    {
        ControllerHoldsStrict();
        RemoteWearer.ReleaseSafetyState();             // the leave
        Assert.False(S.StrictLockEnabled);              // live at once
        Assert.Null(RemoteWearer.ControllerStrictLock()); // freed in memory at once (H7)
        Assert.True(HeldOnDisk(Record, RemoteHeld.StrictLock));
        var disk = CrashThenLaunch();
        Assert.False(disk.StrictLockEnabled);
        Assert.True(disk.PanicKeyEnabled);
        Assert.False(File.Exists(Record));
    }

    // Point 11: a record write after the hand-back (another controller command) still writes the freed slot as held.
    [Fact]
    public void Point11_a_record_write_after_a_hand_back_keeps_the_slot_held_until_the_save()
    {
        ControllerHoldsStrict();
        RemoteWearer.ReleaseSafetyState();
        Assert.True(RemoteWearer.NoteWrite(RemoteHeld.Spiral, 1));   // show_spiral's record write (no overlay host here)
        S.SpiralEnabled = true;
        Assert.True(HeldOnDisk(Record, RemoteHeld.StrictLock));
        Assert.True(HeldOnDisk(Record, RemoteHeld.Spiral));
        var disk = CrashThenLaunch();
        Assert.False(disk.StrictLockEnabled);
        Assert.True(disk.PanicKeyEnabled);
    }

    // The ordinary path: the leave's debounced save reaches disk and the record is rewritten without the slot, while the
    // session goes on; the session end then removes it.
    [Fact]
    public void A_hand_back_whose_save_reached_disk_leaves_the_record_without_the_slot()
    {
        ControllerHoldsStrict();
        Assert.True(WaitForDebouncedSave(() => RemoteWearer.ReleaseSafetyState()));
        Assert.True(File.Exists(Record));
        Assert.False(HeldOnDisk(Record, RemoteHeld.StrictLock));
        RemoteWearer.Drop();
        Assert.False(File.Exists(Record));
        var disk = _kit.Reload();
        Assert.False(disk.StrictLockEnabled);
        Assert.True(disk.PanicKeyEnabled);
    }

    // Ordering 6: the session ends (or the app exits) with a controller's Strict Lock: the end hands back and drops the
    // session before the debounced save, or the exit save fails. The record outlives the drop; the launch heals.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Ordering6_a_session_end_or_exit_before_the_save_still_heals_strict_lock(bool exitSaveFails)
    {
        ControllerHoldsStrict();
        RemoteWearer.HandBackAllButStrict();
        RemoteWearer.ReleaseSafetyState();
        RemoteWearer.Drop();
        Assert.False(S.StrictLockEnabled);
        Assert.True(HeldOnDisk(Record, RemoteHeld.StrictLock));
        if (exitSaveFails)
        {
            _kit.FailSaves = true;
            Assert.False(_kit.Service.TrySaveImmediate());
            _kit.FailSaves = false;
        }
        var disk = CrashThenLaunch();
        Assert.False(disk.StrictLockEnabled);
        Assert.True(disk.PanicKeyEnabled);
        Assert.False(File.Exists(Record));
    }

    // Ordering 7 and H8: the record cannot be written; the controller's Strict Lock ON is refused (no new string: the
    // command answers the existing "error"), the slot is rolled back, and nothing switched on reaches disk.
    [Fact]
    public void Ordering7_a_strict_lock_on_whose_record_did_not_reach_disk_is_refused()
    {
        (S.StrictLockEnabled, S.PanicKeyEnabled) = (false, true);
        Assert.True(_kit.Service.TrySaveImmediate());
        RemoteWearer.Take();
        RemoteHoldings.FailWritesForTests = true;
        Assert.Equal("error", RemoteCommands.Execute("enable_strict_lock", null));
        Assert.False(S.StrictLockEnabled);
        Assert.Null(RemoteWearer.ControllerStrictLock());   // H8: rolled back
        Assert.Equal(0, RemoteWearer.OwnValue(RemoteHeld.StrictLock, 0));
        RemoteHoldings.FailWritesForTests = false;
        Assert.True(_kit.Service.TrySaveImmediate());
        var disk = CrashThenLaunch();
        Assert.False(disk.StrictLockEnabled);
        Assert.True(disk.PanicKeyEnabled);
    }

    // H6: a switch-off always lands, even when the record cannot be written.
    [Fact]
    public void H6_a_strict_lock_off_lands_when_the_record_cannot_be_written()
    {
        ControllerHoldsStrict();
        RemoteHoldings.FailWritesForTests = true;
        Assert.Null(RemoteCommands.Execute("disable_strict_lock", null));
        Assert.False(S.StrictLockEnabled);
        RemoteHoldings.FailWritesForTests = false;
        Assert.True(_kit.Service.TrySaveImmediate());
        var disk = CrashThenLaunch();
        Assert.False(disk.StrictLockEnabled);
        Assert.True(disk.PanicKeyEnabled);
    }

    // H7: three hand-backs in one session (leave, session end, exit) with a choice by hand between them: the member's
    // Strict Lock ON chosen after the leave survives the two later hand-backs, in memory and on disk.
    [Fact]
    public void H7_three_hand_backs_never_undo_a_choice_made_by_hand_between_them()
    {
        ControllerHoldsStrict();
        RemoteWearer.ReleaseSafetyState();                 // 1: the leave
        Assert.False(S.StrictLockEnabled);
        Assert.True(WaitForDebouncedSave(() =>             // the member's own choice, saved by the ordinary save
        {
            S.StrictLockEnabled = true;
            CoreSettings.Save();
        }));
        RemoteWearer.HandBackAllButStrict();               // 2: the session end
        RemoteWearer.ReleaseSafetyState();
        RemoteWearer.Drop();
        RemoteWearer.HandBackAllButStrict();               // 3: the exit
        RemoteWearer.ReleaseSafetyState();
        RemoteWearer.Drop();
        Assert.True(S.StrictLockEnabled);
        Assert.True(_kit.Service.TrySaveImmediate());
        Assert.False(File.Exists(Record));
        var disk = CrashThenLaunch();
        Assert.True(disk.StrictLockEnabled);
        Assert.True(disk.PanicKeyEnabled);
    }

    // Point 13: a record that cannot be read at launch (held by another process through three tries). Strict Lock is
    // OFF in memory for the run; a new session starts, writes nothing to the record and cannot switch Strict Lock on;
    // the session's end leaves the record; the first launch that can read it heals as usual.
    [Fact]
    public void Point13_an_unread_record_is_left_alone_for_the_run_and_refuses_strict_lock_on()
    {
        ControllerHoldsStrict();                           // the app dies with the controller's ON on disk
        _kit.Crash();
        RemoteWearer.ForgetForTests();
        var before = File.ReadAllBytes(Record);
        using (new FileStream(Record, FileMode.Open, FileAccess.Read, FileShare.None))
            LaunchSafetyRecovery.Run();
        Assert.True(RemoteWearer.UnreadRecord);
        Assert.False(S.StrictLockEnabled);                 // fail-open in memory for this run

        RemoteWearer.Take();                               // a new session starts
        Assert.Equal("error", RemoteCommands.Execute("enable_strict_lock", null));
        Assert.False(S.StrictLockEnabled);
        Assert.False(RemoteWearer.NoteWrite(RemoteHeld.Spiral, 1));  // show_spiral's record write: nothing written,
        S.SpiralEnabled = true;                                      // and the spiral lands unrecorded as before
        RemoteWearer.HandBackAllButStrict();
        RemoteWearer.ReleaseSafetyState();
        RemoteWearer.Drop();
        Assert.Equal(before, File.ReadAllBytes(Record));   // nothing wrote or removed it
        Assert.True(_kit.Service.TrySaveImmediate());

        var disk = CrashThenLaunch();                      // the file is free again
        Assert.False(RemoteWearer.UnreadRecord);
        Assert.False(disk.StrictLockEnabled);
        Assert.True(disk.PanicKeyEnabled);
        Assert.False(File.Exists(Record));
    }

    // The launch order: the Lockdown's recovery first, the remote heal after it. A Lockdown record an older build left
    // (no flags) recorded the controller's ON as the member's own; the remote heal that follows takes it back. Run
    // through the real launch sequence the app calls.
    [Fact]
    public void The_launch_runs_the_lockdown_recovery_before_the_remote_heal()
    {
        ControllerHoldsStrict();
        S.PanicKeyEnabled = false;                         // a Lockdown held the panic key off
        Assert.True(_kit.Service.TrySaveImmediate());
        File.WriteAllText(_kit.PathOf("lockdown_recovery.json"), "{\"StrictLockEnabled\":true,\"PanicKeyEnabled\":true}");
        var disk = CrashThenLaunch();
        Assert.False(disk.StrictLockEnabled);
        Assert.True(disk.PanicKeyEnabled);
        Assert.False(File.Exists(Record));
        Assert.False(File.Exists(_kit.PathOf("lockdown_recovery.json")));
    }

    private sealed class StartOnlyRelay : System.Net.Http.HttpMessageHandler
    {
        protected override System.Threading.Tasks.Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage r, CancellationToken ct) =>
            System.Threading.Tasks.Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new System.Net.Http.StringContent(r.RequestUri!.AbsolutePath == "/v2/remote/start" ? "{\"code\":\"ABC123\"}" : "{}"),
            });
    }

    /// <summary>A Full controller holds Strict Lock, the spiral and the pink filter, all saved to disk.</summary>
    private void ControllerHoldsStrictSpiralAndPink()
    {
        Assert.Null(RemoteCommands.Execute("enable_strict_lock", null));
        Assert.Null(RemoteCommands.Execute("show_spiral", null));
        Assert.Null(RemoteCommands.Execute("show_pink_filter", null));
        Assert.True(S.StrictLockEnabled && S.SpiralEnabled && S.PinkFilterEnabled);
        Assert.True(_kit.Service.TrySaveImmediate());
        Assert.True(HeldOnDisk(Record, RemoteHeld.Pink));
    }

    private static readonly System.ComponentModel.PropertyChangedEventHandler ThrowOnSpiral = (_, e) =>
    {
        if (e.PropertyName == nameof(AppSettings.SpiralEnabled)) throw new InvalidOperationException("stand-in subscriber");
    };

    // Row B213 (part 10): the hand-back itself throws (a subscriber of the spiral's change); the stop still hands the
    // member's Strict Lock back, because the safety release runs in a finally of the hand-back.
    [Fact]
    public void B213_a_hand_back_that_throws_still_hands_back_strict_lock()
    {
        var oldRefresh = RemoteCommands.RefreshOverlays;
        var settings = S;
        RemoteCommands.RefreshOverlays = () => { };
        try
        {
            (S.StrictLockEnabled, S.PanicKeyEnabled, S.SpiralEnabled, S.PinkFilterEnabled) = (false, true, false, false);
            Assert.True(_kit.Service.TrySaveImmediate());
            RemoteWearer.Take();
            ControllerHoldsStrictSpiralAndPink();
            settings.PropertyChanged += ThrowOnSpiral;
            Assert.Throws<InvalidOperationException>(() => RemoteCommands.StopEffects(force: false));
            Assert.False(S.StrictLockEnabled);   // the member's own, live at once
            Assert.True(S.PanicKeyEnabled);
        }
        finally
        {
            settings.PropertyChanged -= ThrowOnSpiral;
            RemoteCommands.RefreshOverlays = oldRefresh;
        }
    }

    // Row B213 (part 10): the session ends and its stop throws in the hand-back; the cleanup's own safety release puts
    // the member's Strict Lock back, and the drop leaves the record holding what the hand-back never reached, so a crash
    // before the next save still heals at launch.
    [Fact]
    public async System.Threading.Tasks.Task B213_the_session_end_after_a_throwing_hand_back_keeps_the_record_for_the_launch()
    {
        var oldRefresh = RemoteCommands.RefreshOverlays;
        var settings = S;
        RemoteCommands.RefreshOverlays = () => { };
        try
        {
            (S.StrictLockEnabled, S.PanicKeyEnabled, S.SpiralEnabled, S.PinkFilterEnabled) = (false, true, false, false);
            Assert.True(_kit.Service.TrySaveImmediate());
            using var relay = new RemoteRelay(() => "tok", () => "uid-1", "9.9.9", RemoteCommands.Execute,
                (force, leashCut, left) => RemoteCommands.StopEffects(force, leashCut, left), new StartOnlyRelay()) { AutoPoll = false };
            await relay.StartAsync("full");
            ControllerHoldsStrictSpiralAndPink();
            settings.PropertyChanged += ThrowOnSpiral;
            await relay.StopAsync();
            settings.PropertyChanged -= ThrowOnSpiral;
            Assert.False(S.StrictLockEnabled);                  // the member's own
            Assert.False(S.PinkFilterEnabled);                  // row C62: the fields after the throw go back at once too
            Assert.True(HeldOnDisk(Record, RemoteHeld.Pink));   // still recorded until a save of the member's value
            var launched = CrashThenLaunch();
            Assert.False(launched.StrictLockEnabled);
            Assert.False(launched.PinkFilterEnabled);
            Assert.False(launched.SpiralEnabled);               // row C62: the field whose subscriber threw heals too
        }
        finally
        {
            settings.PropertyChanged -= ThrowOnSpiral;
            RemoteCommands.RefreshOverlays = oldRefresh;
        }
    }

    private static readonly System.ComponentModel.PropertyChangedEventHandler ThrowOnStrict = (_, e) =>
    {
        if (e.PropertyName == nameof(AppSettings.StrictLockEnabled)) throw new InvalidOperationException("stand-in subscriber");
    };

    // Row C62: Strict Lock's own subscriber throws inside the safety release. The member's Strict Lock is live at once,
    // the panic key comes back on, and the record keeps Strict Lock held, so the drop does not delete it and a crash
    // before the next save still heals at launch.
    [Fact]
    public void C62_a_strict_lock_subscriber_that_throws_in_the_release_keeps_the_record()
    {
        var settings = S;
        ControllerHoldsStrict();
        S.PanicKeyEnabled = false;   // off, so the release's panic key step can be seen
        settings.PropertyChanged += ThrowOnStrict;
        try { Assert.Throws<InvalidOperationException>(() => RemoteWearer.ReleaseSafetyState()); }
        finally { settings.PropertyChanged -= ThrowOnStrict; }
        Assert.False(S.StrictLockEnabled);   // the member's own, live at once
        Assert.True(S.PanicKeyEnabled);
        RemoteWearer.Drop();
        Assert.True(HeldOnDisk(Record, RemoteHeld.StrictLock));
        Assert.False(CrashThenLaunch().StrictLockEnabled);
    }

    // Row C67 b: the hand-back throws (a spiral subscriber) after the controller started Brain Drain. Brain Drain's player
    // still follows the member's own value and the hand-back's save is still asked for before the error goes on.
    [Fact]
    public void C67b_a_throwing_hand_back_still_stops_brain_drain_and_saves()
    {
        var (oldStart, oldStop, oldRefresh) = (CoreEngine.StartBrainDrain, CoreEngine.StopBrainDrain, RemoteCommands.RefreshOverlays);
        var settings = S;
        int stops = 0;
        RemoteCommands.RefreshOverlays = () => { };
        try
        {
            (S.StrictLockEnabled, S.PanicKeyEnabled, S.SpiralEnabled, S.BrainDrainEnabled) = (false, true, false, false);
            Assert.True(_kit.Service.TrySaveImmediate());
            (CoreEngine.StartBrainDrain, CoreEngine.StopBrainDrain) = (() => { }, () => { });
            RemoteWearer.Take();
            Assert.Null(RemoteCommands.Execute("show_spiral", null));
            Assert.Null(RemoteCommands.Execute("start_brain_drain", null));
            Assert.True(S.BrainDrainEnabled);
            Assert.True(_kit.Service.TrySaveImmediate());
            CoreEngine.StopBrainDrain = () => stops++;
            settings.PropertyChanged += ThrowOnSpiral;
            Assert.True(WaitForDebouncedSave(() => Assert.Throws<InvalidOperationException>(() => RemoteWearer.HandBackAllButStrict())));
            Assert.False(S.BrainDrainEnabled);
            Assert.Equal(1, stops);
        }
        finally
        {
            settings.PropertyChanged -= ThrowOnSpiral;
            (CoreEngine.StartBrainDrain, CoreEngine.StopBrainDrain, RemoteCommands.RefreshOverlays) = (oldStart, oldStop, oldRefresh);
        }
    }

    // Row C67 b: the same throw inside a remote stop no longer skips the overlay repaint of the member's own values.
    [Fact]
    public void C67b_a_throwing_hand_back_in_a_stop_still_repaints_the_overlays()
    {
        var oldRefresh = RemoteCommands.RefreshOverlays;
        var settings = S;
        bool thrown = false;
        int repaintsAfterThrow = 0;
        System.ComponentModel.PropertyChangedEventHandler throwOnSpiral = (_, e) =>
        {
            if (e.PropertyName == nameof(AppSettings.SpiralEnabled)) { thrown = true; throw new InvalidOperationException("stand-in subscriber"); }
        };
        RemoteCommands.RefreshOverlays = () => { };
        try
        {
            (S.StrictLockEnabled, S.PanicKeyEnabled, S.SpiralEnabled, S.PinkFilterEnabled) = (false, true, false, false);
            Assert.True(_kit.Service.TrySaveImmediate());
            RemoteWearer.Take();
            ControllerHoldsStrictSpiralAndPink();
            // The full stop's own overlay stop repaints before the hand-back; only a repaint after the throw counts.
            RemoteCommands.RefreshOverlays = () => { if (thrown) repaintsAfterThrow++; };
            settings.PropertyChanged += throwOnSpiral;
            Assert.Throws<InvalidOperationException>(() => RemoteCommands.StopEffects(force: false));
            Assert.True(thrown);
            Assert.Equal(1, repaintsAfterThrow);
            Assert.False(S.PinkFilterEnabled);
            Assert.False(S.StrictLockEnabled);
        }
        finally
        {
            settings.PropertyChanged -= throwOnSpiral;
            RemoteCommands.RefreshOverlays = oldRefresh;
        }
    }

    // Row C67 b: Strict Lock's own subscriber throws inside the safety release; the release's save and the panic key's
    // repaint still run before the error goes on.
    [Fact]
    public void C67b_a_throwing_release_still_saves_and_repaints_the_panic_key()
    {
        var oldSync = LockdownService.PanicKeyUiSync;
        var settings = S;
        int syncs = 0;
        try
        {
            ControllerHoldsStrict();
            S.PanicKeyEnabled = false;
            LockdownService.PanicKeyUiSync = () => syncs++;
            settings.PropertyChanged += ThrowOnStrict;
            Assert.True(WaitForDebouncedSave(() => Assert.Throws<InvalidOperationException>(() => RemoteWearer.ReleaseSafetyState())));
            Assert.Equal(1, syncs);
            Assert.False(S.StrictLockEnabled);
            Assert.True(S.PanicKeyEnabled);
        }
        finally
        {
            settings.PropertyChanged -= ThrowOnStrict;
            LockdownService.PanicKeyUiSync = oldSync;
        }
    }

    // Row C83 e: the panic key's own subscriber throws in the safety release (the key comes back on, then the subscriber
    // throws). Strict Lock is the member's, the key is on, and the save and the panic key's repaint still run before the
    // error goes on.
    [Fact]
    public void C83e_a_throwing_panic_key_step_still_saves_and_repaints_the_panic_key()
    {
        var oldSync = LockdownService.PanicKeyUiSync;
        var settings = S;
        int syncs = 0;
        System.ComponentModel.PropertyChangedEventHandler throwOnPanic = (_, e) =>
        {
            if (e.PropertyName == nameof(AppSettings.PanicKeyEnabled)) throw new InvalidOperationException("stand-in subscriber");
        };
        try
        {
            ControllerHoldsStrict();
            S.PanicKeyEnabled = false;
            LockdownService.PanicKeyUiSync = () => syncs++;
            settings.PropertyChanged += throwOnPanic;
            Assert.True(WaitForDebouncedSave(() => Assert.Throws<InvalidOperationException>(() => RemoteWearer.ReleaseSafetyState())));
            Assert.Equal(1, syncs);
            Assert.False(S.StrictLockEnabled);
            Assert.True(S.PanicKeyEnabled);
        }
        finally
        {
            settings.PropertyChanged -= throwOnPanic;
            LockdownService.PanicKeyUiSync = oldSync;
        }
    }

    // Row C83 e: at a stop site both the hand-back (a spiral subscriber) and the safety release (a Strict Lock subscriber)
    // throw. The hand-back's error goes on; the member's Strict Lock, spiral and pink are back and the overlays repainted.
    [Fact]
    public void C83e_when_hand_back_and_release_both_throw_in_a_stop_the_hand_backs_error_goes_on()
    {
        var oldRefresh = RemoteCommands.RefreshOverlays;
        var settings = S;
        int repaints = 0;
        System.ComponentModel.PropertyChangedEventHandler throwing = (_, e) =>
        {
            if (e.PropertyName == nameof(AppSettings.SpiralEnabled)) throw new InvalidOperationException("hand-back");
            if (e.PropertyName == nameof(AppSettings.StrictLockEnabled)) throw new InvalidOperationException("release");
        };
        RemoteCommands.RefreshOverlays = () => { };
        try
        {
            (S.StrictLockEnabled, S.PanicKeyEnabled, S.SpiralEnabled, S.PinkFilterEnabled) = (false, true, false, false);
            Assert.True(_kit.Service.TrySaveImmediate());
            RemoteWearer.Take();
            ControllerHoldsStrictSpiralAndPink();
            RemoteCommands.RefreshOverlays = () => repaints++;
            settings.PropertyChanged += throwing;
            var error = Assert.Throws<InvalidOperationException>(() => RemoteCommands.HandBackAndRelease());
            settings.PropertyChanged -= throwing;
            Assert.Equal("hand-back", error.Message);
            Assert.False(S.StrictLockEnabled);
            Assert.False(S.SpiralEnabled);
            Assert.False(S.PinkFilterEnabled);
            Assert.Equal(1, repaints);
        }
        finally
        {
            settings.PropertyChanged -= throwing;
            RemoteCommands.RefreshOverlays = oldRefresh;
        }
    }
}
