using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Leash;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>
/// Row B144, the recovery rule for the Lockdown's record (REVIEW-749 section RECOVERY-RULE, HOTFIX-7410 second read
/// H1 to H10, third read points 1 to 8): the member's own values are live in memory at once, and
/// <c>lockdown_recovery.json</c> goes only with a settings save that reached disk after they were put back. Every
/// test ends with the next launch's view: a FRESH settings service over the same file, and the record on disk.
/// </summary>
[Collection(SessionStatics.Name)]
public sealed class RecoveryRuleLockdownTests : IDisposable
{
    private readonly RecoveryRuleKit _kit = new("ccp-recovery-rule-");
    private readonly Func<SettingsService?>? _oldProvider = CoreSettings.ServiceProvider;
    private readonly string? _oldPath = LockdownService.RecoveryPathForTests;
    private readonly LockdownService? _oldCurrent = LockdownService.Current;
    private readonly Action<string> _oldDelete = KeptRecord.DeleteFile;
    private readonly Func<string> _oldRemoteDir = ConditioningControlPanel.Services.Remote.RemoteWearer.Dir;

    public RecoveryRuleLockdownTests()
    {
        CoreSettings.ServiceProvider = () => _kit.Service;
        LockdownService.RecoveryPathForTests = Record;
        ConditioningControlPanel.Services.Remote.RemoteWearer.Drop();
        ConditioningControlPanel.Services.Remote.RemoteWearer.Dir = () => _kit.Dir;
    }

    private readonly System.Collections.Generic.List<LockdownService> _made = new();

    private LockdownService Track(LockdownService ld) { _made.Add(ld); return ld; }

    public void Dispose()
    {
        // A "crashed" Lockdown still has its countdown timer: end it here, after the assertions, into this test's folder.
        foreach (var ld in _made) ld.Dispose();
        ConditioningControlPanel.Services.Remote.RemoteWearer.Drop();
        ConditioningControlPanel.Services.Remote.RemoteWearer.Dir = _oldRemoteDir;
        KeptRecord.DeleteFile = _oldDelete;
        CoreSettings.ServiceProvider = _oldProvider;
        LockdownService.RecoveryPathForTests = _oldPath;
        LockdownService.Current = _oldCurrent;
        _kit.Dispose();
    }

    private string Record => _kit.PathOf("lockdown_recovery.json");

    /// <summary>The member's own values on disk, and both Lockdown safeties on.</summary>
    private void MemberOwns(bool strict, bool panic)
    {
        var s = _kit.Service.Current;
        (s.StrictLockEnabled, s.PanicKeyEnabled, s.LockdownForceStrictLock, s.LockdownDisablePanicKey) = (strict, panic, true, true);
        Assert.True(_kit.Service.TrySaveImmediate());
    }

    /// <summary>A Lockdown starts and some ordinary save during it puts its forced values on disk.</summary>
    private LockdownService LockdownWithForcedValuesOnDisk()
    {
        var ld = Track(LockdownService.Current = new LockdownService());
        ld.Activate(TimeSpan.FromMinutes(30));
        Assert.True(File.Exists(Record));
        Assert.True(_kit.Service.TrySaveImmediate());
        var disk = _kit.Reload();
        Assert.True(disk.StrictLockEnabled);
        Assert.False(disk.PanicKeyEnabled);
        return ld;
    }

    /// <summary>The crash and the next launch: a fresh service, the launch recovery, then the disk.</summary>
    private AppSettings CrashThenLaunch(bool launchSaveFails = false)
    {
        _kit.Relaunch();
        _kit.FailSaves = launchSaveFails;
        LockdownService.RecoverIfNeeded(Record, _kit.Service);
        return _kit.Reload();
    }

    [Fact]
    public void A_normal_end_puts_the_own_values_on_disk_and_the_record_goes()
    {
        MemberOwns(strict: false, panic: true);
        var ld = LockdownWithForcedValuesOnDisk();
        ld.Deactivate();
        Assert.False(File.Exists(Record));
        var disk = _kit.Reload();
        Assert.True(disk.PanicKeyEnabled);
        Assert.False(disk.StrictLockEnabled);
    }

    // Ordering 2: the end's save fails (it used to be swallowed and the file deleted), then a crash before any good
    // save. The own values are live at once; the record is kept, and the next launch heals from it.
    [Fact]
    public void Ordering2_an_end_whose_save_fails_keeps_the_record_for_the_next_launch()
    {
        MemberOwns(strict: false, panic: true);
        var ld = LockdownWithForcedValuesOnDisk();
        _kit.FailSaves = true;
        ld.Deactivate();
        Assert.True(_kit.Service.Current.PanicKeyEnabled);    // live in memory at once
        Assert.False(_kit.Service.Current.StrictLockEnabled);
        Assert.True(File.Exists(Record));
        Assert.False(_kit.Reload().PanicKeyEnabled);           // the disk still has the Lockdown's values

        var disk = CrashThenLaunch();
        Assert.True(disk.PanicKeyEnabled);
        Assert.False(disk.StrictLockEnabled);
        Assert.False(File.Exists(Record));
    }

    // Ordering 3: a crash mid-Lockdown, the launch recovery's save fails, a crash again. The record is no longer
    // deleted in a finally: the launch after heals again.
    [Fact]
    public void Ordering3_a_recovery_whose_save_fails_keeps_the_record_for_the_launch_after()
    {
        MemberOwns(strict: false, panic: true);
        LockdownWithForcedValuesOnDisk();   // crash: no Deactivate

        var disk = CrashThenLaunch(launchSaveFails: true);
        Assert.True(_kit.Service.Current.PanicKeyEnabled);    // live in memory for that run
        Assert.False(disk.PanicKeyEnabled);
        Assert.True(File.Exists(Record));

        disk = CrashThenLaunch();
        Assert.True(disk.PanicKeyEnabled);
        Assert.False(disk.StrictLockEnabled);
        Assert.False(File.Exists(Record));
    }

    // Ordering 4: a leash cut during a Lockdown. The cut's discard used to delete the record before its own save,
    // whose failure was swallowed: a crash left the panic key off.
    [Fact]
    public void Ordering4_a_leash_cut_during_a_lockdown_whose_saves_fail_leaves_the_panic_key_on()
    {
        MemberOwns(strict: true, panic: false);   // the member's own: Strict on, panic key off
        var ld = LockdownWithForcedValuesOnDisk();
        _kit.FailSaves = true;
        LeashCutSafety.Apply(new CutTargets(ld));
        Assert.True(_kit.Service.Current.PanicKeyEnabled);
        Assert.False(_kit.Service.Current.StrictLockEnabled);
        Assert.True(File.Exists(Record));

        var disk = CrashThenLaunch();
        Assert.True(disk.PanicKeyEnabled);       // the cut's own rule, not the member's older values
        Assert.False(disk.StrictLockEnabled);
        Assert.False(File.Exists(Record));
    }

    // H2: a Lockdown ended with a failed save (its record kept), then a leash cut with NO Lockdown running deletes it
    // and the cut's save fails too. The discard now overwrites the kept record with "Strict off, panic key on".
    [Fact]
    public void H2_a_cut_with_no_lockdown_overwrites_a_kept_record_instead_of_deleting_it()
    {
        MemberOwns(strict: true, panic: false);
        var ld = LockdownWithForcedValuesOnDisk();
        _kit.FailSaves = true;
        ld.Deactivate();
        Assert.True(File.Exists(Record));
        LeashCutSafety.Apply(new CutTargets(ld));
        Assert.True(File.Exists(Record));

        var disk = CrashThenLaunch();
        Assert.True(disk.PanicKeyEnabled);
        Assert.False(disk.StrictLockEnabled);
        Assert.False(File.Exists(Record));
    }

    // A cut when nothing was kept writes no record.
    [Fact]
    public void A_cut_with_no_record_writes_none()
    {
        MemberOwns(strict: false, panic: true);
        LockdownService.DiscardRecovery();
        Assert.False(File.Exists(Record));
    }

    // H1 and point 1 of the third read: a save ISSUED before the own values were put back (a stale snapshot with the
    // Lockdown's values) is held at the publish while the end runs, lands after the put-back and answers true. It
    // must not remove the record: only a save issued after the put-back can.
    [Fact]
    public async Task H1_a_stale_save_that_lands_after_the_put_back_never_removes_the_record()
    {
        MemberOwns(strict: false, panic: true);
        var ld = LockdownWithForcedValuesOnDisk();
        var service = _kit.Service;
        using var held = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        var publishes = 0;
        service.BeforeAtomicPublishForTests = _ =>
        {
            var n = Interlocked.Increment(ref publishes);
            if (n == 1) { held.Set(); Assert.True(release.Wait(TimeSpan.FromSeconds(20))); }   // the stale save
            else throw new IOException("held by a scanner (test)");                          // the end's own save
        };
        var stale = Task.Run(() => service.TrySaveImmediate());       // serialised with Strict on, panic key off
        Assert.True(held.Wait(TimeSpan.FromSeconds(20)));
        var staleNumber = service.IssuedSaveSequence;

        var end = Task.Run(ld.Deactivate);                              // put back, arm, its own save waits for the lock
        Assert.True(SpinWait.SpinUntil(() => service.IssuedSaveSequence > staleNumber, TimeSpan.FromSeconds(20)));
        release.Set();
        Assert.True(await stale);                                       // the stale save reached disk
        await end;
        Assert.True(File.Exists(Record));                               // ...and did not remove the record
        Assert.False(_kit.Reload().PanicKeyEnabled);

        var disk = CrashThenLaunch();
        Assert.True(disk.PanicKeyEnabled);
        Assert.False(disk.StrictLockEnabled);
    }

    // H4: the removal is not one-shot. A delete that fails (a scanner holds the record) stays armed and the next save
    // that reaches disk removes it; until then a crash heals from it.
    [Fact]
    public void H4_a_delete_that_fails_once_stays_armed()
    {
        MemberOwns(strict: false, panic: true);
        var ld = LockdownWithForcedValuesOnDisk();
        var tries = 0;
        KeptRecord.DeleteFile = p => { if (++tries == 1) throw new IOException("held by a scanner (test)"); File.Delete(p); };
        ld.Deactivate();
        Assert.Equal(1, tries);
        Assert.True(File.Exists(Record));
        Assert.True(_kit.Service.TrySaveImmediate());
        Assert.Equal(2, tries);
        Assert.False(File.Exists(Record));
        var disk = _kit.Reload();
        Assert.True(disk.PanicKeyEnabled);
        Assert.False(disk.StrictLockEnabled);
    }

    // H3 and H5: the removal armed for one record never deletes a NEWER record written in its place (a second
    // Lockdown started before the first one's removal fired); the generation is the file's, not "a Lockdown started".
    [Fact]
    public void H5_a_newer_record_is_never_removed_by_an_older_arm()
    {
        MemberOwns(strict: false, panic: true);
        var first = LockdownWithForcedValuesOnDisk();
        _kit.FailSaves = true;
        first.Deactivate();                                  // first record kept and armed
        var second = Track(LockdownService.Current = new LockdownService());
        second.Activate(TimeSpan.FromMinutes(30));           // writes its own record over it
        _kit.FailSaves = false;
        Assert.True(_kit.Service.TrySaveImmediate());        // a save with the second Lockdown's forced values
        Assert.True(File.Exists(Record));                    // the second record stays
        Assert.False(_kit.Reload().PanicKeyEnabled);

        var disk = CrashThenLaunch();
        Assert.True(disk.PanicKeyEnabled);
        Assert.False(disk.StrictLockEnabled);
    }

    // H5: a second Lockdown whose own write FAILED borrowed nothing, so the first record is still the one to remove.
    [Fact]
    public void H5_a_second_lockdown_whose_write_failed_leaves_the_first_removal_armed()
    {
        MemberOwns(strict: false, panic: true);
        var first = LockdownWithForcedValuesOnDisk();
        _kit.FailSaves = true;
        first.Deactivate();
        var second = Track(LockdownService.Current = new LockdownService { RecoveryWriter = (_, _) => false });
        second.Activate(TimeSpan.FromMinutes(30));
        Assert.True(_kit.Service.Current.PanicKeyEnabled);   // it borrowed nothing
        _kit.FailSaves = false;
        Assert.True(_kit.Service.TrySaveImmediate());
        Assert.False(File.Exists(Record));
        var disk = _kit.Reload();
        Assert.True(disk.PanicKeyEnabled);
        Assert.False(disk.StrictLockEnabled);
    }

    // H10: a record without the panic key field (an older or hand-cut file) never reads as "panic key off".
    [Fact]
    public void H10_a_record_without_the_panic_field_reads_panic_on()
    {
        MemberOwns(strict: true, panic: false);
        File.WriteAllText(Record, "{\"StrictLockEnabled\":false}");
        var disk = CrashThenLaunch();
        Assert.True(disk.PanicKeyEnabled);
        Assert.False(disk.StrictLockEnabled);
        Assert.False(File.Exists(Record));
    }

    // Point 3 of the third read: a record that is read and does not parse takes today's fail-open values and is then
    // removed by the confirmed save, like any other.
    [Theory]
    [InlineData("")]
    [InlineData("{\"StrictLockEnabled\":tr")]
    [InlineData("null")]
    public void A_record_that_does_not_parse_fails_open_and_goes_with_the_save(string content)
    {
        MemberOwns(strict: true, panic: false);
        File.WriteAllText(Record, content);
        var disk = CrashThenLaunch();
        Assert.True(disk.PanicKeyEnabled);
        Assert.False(disk.StrictLockEnabled);
        Assert.False(File.Exists(Record));
    }

    // H9: a record that could not be READ (held open by another program) is never removed, by the launch or by any
    // later save; its fail-open values are live for that run, and the first launch that can read it heals from it.
    [Fact]
    public void H9_a_record_that_could_not_be_read_is_never_removed()
    {
        MemberOwns(strict: false, panic: true);
        LockdownWithForcedValuesOnDisk();   // crash
        _kit.Relaunch();
        using (new FileStream(Record, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            LockdownService.RecoverIfNeeded(Record, _kit.Service);
        Assert.True(_kit.Service.Current.PanicKeyEnabled);
        Assert.False(_kit.Service.Current.StrictLockEnabled);
        Assert.True(_kit.Service.TrySaveImmediate());
        Assert.True(File.Exists(Record));

        var disk = CrashThenLaunch();
        Assert.True(disk.PanicKeyEnabled);
        Assert.False(disk.StrictLockEnabled);
        Assert.False(File.Exists(Record));
    }

    // Point 2 of the third read: a save issued after the put-back that lands BEFORE the removal is armed still counts.
    [Fact]
    public void A_later_save_that_landed_before_the_arm_still_removes_the_record()
    {
        MemberOwns(strict: false, panic: true);
        File.WriteAllText(Record, "{\"StrictLockEnabled\":false,\"PanicKeyEnabled\":true}");
        var after = _kit.Service.IssuedSaveSequence;
        Assert.True(_kit.Service.TrySaveImmediate());
        KeptRecord.RemoveAfterSave(Record, _kit.Service, after);
        Assert.False(File.Exists(Record));
        Assert.False(KeptRecord.IsArmed(Record));
    }

    private static readonly System.ComponentModel.PropertyChangedEventHandler ThrowOnStrict = (_, e) =>
    {
        if (e.PropertyName == nameof(AppSettings.StrictLockEnabled)) throw new InvalidOperationException("stand-in subscriber");
    };

    // Row B217 (part 10): a subscriber throws on Strict Lock's change at the Lockdown's end. The end still ends: not
    // active, the panic key back on, and the record gone with the end's save, which reached disk.
    [Fact]
    public void B217_an_end_whose_strict_lock_subscriber_throws_still_ends_and_gives_the_panic_key_back()
    {
        MemberOwns(strict: false, panic: true);
        var ld = LockdownWithForcedValuesOnDisk();
        var settings = _kit.Service.Current;
        settings.PropertyChanged += ThrowOnStrict;
        try { ld.Deactivate(); }
        finally { settings.PropertyChanged -= ThrowOnStrict; }
        Assert.False(ld.IsActive);
        Assert.True(settings.PanicKeyEnabled);
        Assert.False(settings.StrictLockEnabled);
        Assert.False(File.Exists(Record));
        var disk = _kit.Reload();
        Assert.True(disk.PanicKeyEnabled);
        Assert.False(disk.StrictLockEnabled);
    }

    // Row B217 (part 10): the same subscriber at the start. The start goes on with both safeties (no rollback), and
    // its end gives both values back.
    [Fact]
    public void B217_a_start_whose_strict_lock_subscriber_throws_still_runs_with_both_safeties()
    {
        MemberOwns(strict: false, panic: true);
        var settings = _kit.Service.Current;
        var ld = Track(LockdownService.Current = new LockdownService());
        settings.PropertyChanged += ThrowOnStrict;
        try
        {
            ld.Activate(TimeSpan.FromMinutes(30));
            Assert.True(ld.IsActive);
            Assert.True(settings.StrictLockEnabled);
            Assert.False(settings.PanicKeyEnabled);
            Assert.True(File.Exists(Record));
            ld.Deactivate();
        }
        finally { settings.PropertyChanged -= ThrowOnStrict; }
        Assert.False(ld.IsActive);
        Assert.True(settings.PanicKeyEnabled);
        Assert.False(settings.StrictLockEnabled);
    }

    // Row B219: an activated subscriber that throws no longer skips the subscribers after it, nor escapes the start.
    [Fact]
    public void B219_a_throwing_activated_subscriber_never_skips_a_later_one()
    {
        MemberOwns(strict: false, panic: true);
        var ld = Track(LockdownService.Current = new LockdownService());
        var later = 0;
        ld.LockdownActivated += () => throw new InvalidOperationException("stand-in subscriber");
        ld.LockdownActivated += () => later++;
        ld.Activate(TimeSpan.FromMinutes(30));
        Assert.True(ld.IsActive);
        Assert.Equal(1, later);
        ld.Deactivate();
    }

    /// <summary>The live targets of both heads, against this test's Lockdown (LeashHead.Targets, LeashCutSafetyApp).</summary>
    private sealed class CutTargets(LockdownService ld) : LeashCutSafety.ITargets
    {
        public bool LockdownActive => ld.IsActive;
        public void EndLockdown() => ld.Deactivate();
        public void DiscardLockdownRecovery() => LockdownService.DiscardRecovery();
        public bool RemoteActive => false;
        public void EndRemote() { }
        public bool StrictVideoRunning => false;
        public void StopVideo() { }
        public void ReleaseSafetySettings()
        {
            var s = CoreSettings.Current;
            s.StrictLockEnabled = false;
            s.PanicKeyEnabled = true;
            CoreSettings.SaveImmediate();
        }
        public bool DropUnpushedLeashBookings() => false;
    }
}
