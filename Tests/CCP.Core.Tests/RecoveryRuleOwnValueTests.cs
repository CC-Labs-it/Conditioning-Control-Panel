using System;
using System.IO;
using ConditioningControlPanel;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Leash;
using ConditioningControlPanel.Services.Remote;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>
/// Row B145 (third read, points 9 and 10): the Lockdown records the member's OWN Strict Lock and two flags for what it
/// really forced, keeps both present fields under their present names, and restores only forced fields, at its end
/// and at the next launch. Every test ends with the next launch's view: a FRESH settings service over the same file.
/// </summary>
[Collection(SessionStatics.Name)]
public sealed class RecoveryRuleOwnValueTests : IDisposable
{
    private readonly RecoveryRuleKit _kit = new("ccp-recovery-own-");
    private readonly Func<SettingsService?>? _oldProvider = CoreSettings.ServiceProvider;
    private readonly string? _oldPath = LockdownService.RecoveryPathForTests;
    private readonly LockdownService? _oldCurrent = LockdownService.Current;
    private readonly Func<string> _oldRemoteDir = RemoteWearer.Dir;
    private readonly System.Collections.Generic.List<LockdownService> _made = new();

    public RecoveryRuleOwnValueTests()
    {
        CoreSettings.ServiceProvider = () => _kit.Service;
        LockdownService.RecoveryPathForTests = Record;
        RemoteWearer.Drop();
        RemoteWearer.Dir = () => _kit.Dir;
    }

    public void Dispose()
    {
        foreach (var ld in _made) ld.Dispose();
        RemoteWearer.Drop();
        RemoteWearer.Dir = _oldRemoteDir;
        CoreSettings.ServiceProvider = _oldProvider;
        LockdownService.RecoveryPathForTests = _oldPath;
        LockdownService.Current = _oldCurrent;
        _kit.Dispose();
    }

    private string Record => _kit.PathOf("lockdown_recovery.json");
    private AppSettings S => _kit.Service.Current;

    private void MemberOwns(bool strict, bool panic, bool forceStrict = true, bool holdPanic = true)
    {
        (S.StrictLockEnabled, S.PanicKeyEnabled, S.LockdownForceStrictLock, S.LockdownDisablePanicKey) = (strict, panic, forceStrict, holdPanic);
        Assert.True(_kit.Service.TrySaveImmediate());
    }

    private LockdownService Start()
    {
        var ld = LockdownService.Current = new LockdownService();
        _made.Add(ld);
        ld.Activate(TimeSpan.FromMinutes(30));
        return ld;
    }

    private AppSettings CrashThenLaunch()
    {
        _kit.Relaunch();
        LockdownService.RecoverIfNeeded(Record, _kit.Service);
        RemoteHoldings.HealOnLaunch(_kit.Dir, _kit.Service);
        return _kit.Reload();
    }

    /// <summary>The 7.4.9 / 7.4.7 reader: the class those builds parse the file into (no flags, no panic default).</summary>
    private sealed class OldRecoveryState
    {
        public bool StrictLockEnabled { get; set; }
        public bool PanicKeyEnabled { get; set; }
    }

    // Ordering 1: a Full controller holds Strict Lock ON (the member's own is OFF), a Lockdown starts, the controller
    // leaves, and a correction of the record could not reach disk; crash. The record now holds the member's own OFF from
    // the start, so no correction is needed and the next launch leaves Strict Lock off.
    [Fact]
    public void Ordering1_a_lockdown_started_under_a_controller_records_the_members_own_strict_lock()
    {
        MemberOwns(strict: false, panic: true);
        RemoteWearer.Take();
        RemoteWearer.NoteWrite(RemoteHeld.StrictLock, 1);
        S.StrictLockEnabled = true;                     // the controller's write lands
        Assert.True(_kit.Service.TrySaveImmediate());
        Start();
        Assert.False(JObject.Parse(File.ReadAllText(Record)).Value<bool>("StrictLockEnabled"));

        File.SetAttributes(Record, FileAttributes.ReadOnly);   // any correction of the record fails to reach disk
        try
        {
            RemoteWearer.ReleaseSafetyState();            // the controller leaves mid-Lockdown
            Assert.True(_kit.Service.TrySaveImmediate()); // the Lockdown's values on disk
        }
        finally { File.SetAttributes(Record, FileAttributes.Normal); }

        var disk = CrashThenLaunch();
        Assert.False(disk.StrictLockEnabled);
        Assert.True(disk.PanicKeyEnabled);
    }

    // Ordering 13: a Lockdown that forced nothing; the member switches Strict Lock ON during it. Neither its end nor a
    // crash undoes that choice.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Ordering13_a_strict_lock_the_member_chose_during_a_lockdown_that_forced_nothing_stays(bool crash)
    {
        MemberOwns(strict: false, panic: true, forceStrict: false, holdPanic: false);
        var ld = Start();
        S.StrictLockEnabled = true;                     // the member's own choice
        Assert.True(_kit.Service.TrySaveImmediate());
        var disk = crash ? CrashThenLaunch() : EndThenReload(ld);
        Assert.True(disk.StrictLockEnabled);
        Assert.True(disk.PanicKeyEnabled);
        Assert.False(File.Exists(Record));
    }

    // Ordering 14: a Lockdown that did not hold the panic key, the member's own is OFF and they switch it ON during the
    // Lockdown. Neither its end nor a crash puts the older OFF back.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Ordering14_a_panic_key_the_member_switched_on_during_a_lockdown_that_did_not_hold_it_stays_on(bool crash)
    {
        MemberOwns(strict: false, panic: false, forceStrict: true, holdPanic: false);
        var ld = Start();
        Assert.True(S.StrictLockEnabled);
        S.PanicKeyEnabled = true;                       // the member's own choice
        Assert.True(_kit.Service.TrySaveImmediate());
        var disk = crash ? CrashThenLaunch() : EndThenReload(ld);
        Assert.True(disk.PanicKeyEnabled);
        Assert.False(disk.StrictLockEnabled);           // the forced field still comes back
        Assert.False(File.Exists(Record));
    }

    private AppSettings EndThenReload(LockdownService ld)
    {
        ld.Deactivate();
        return _kit.Reload();
    }

    // A file a 7.4.9 build left (no flags): both fields come back, as before.
    [Fact]
    public void A_record_from_7_4_9_restores_both_fields()
    {
        MemberOwns(strict: true, panic: false);
        File.WriteAllText(Record, "{\"StrictLockEnabled\":false,\"PanicKeyEnabled\":true}");
        var disk = CrashThenLaunch();
        Assert.False(disk.StrictLockEnabled);
        Assert.True(disk.PanicKeyEnabled);
        Assert.False(File.Exists(Record));
    }

    // The format: a new record read the OLD way (7.4.9 and 7.4.7 parse into two plain bools and ignore unknown members)
    // gives the member's own values for every combination of the flags.
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void A_new_record_read_the_old_way_gives_the_members_own_values(bool forceStrict, bool holdPanic)
    {
        MemberOwns(strict: false, panic: true, forceStrict, holdPanic);
        Start();
        var json = File.ReadAllText(Record);
        var o = JObject.Parse(json);
        Assert.NotNull(o.Property("StrictLockEnabled"));
        Assert.NotNull(o.Property("PanicKeyEnabled"));
        Assert.Equal(forceStrict, o.Value<bool>("ForcedStrictLock"));
        Assert.Equal(holdPanic, o.Value<bool>("DisabledPanicKey"));
        var old = JsonConvert.DeserializeObject<OldRecoveryState>(json)!;
        Assert.False(old.StrictLockEnabled);
        Assert.True(old.PanicKeyEnabled);
    }

    // Row C44: the correction the old head still calls rewrites the record with the flags this Lockdown really forced:
    // Strict Lock not forced, the panic key held, the member's own Strict Lock ON after the correction.
    [Fact]
    public void A_corrected_strict_lock_record_keeps_what_the_lockdown_really_forced()
    {
        MemberOwns(strict: false, panic: true, forceStrict: false, holdPanic: true);
        var ld = Start();
        ld.CorrectRecordedStrictLock(true);
        var o = JObject.Parse(File.ReadAllText(Record));
        Assert.True(o.Value<bool>("StrictLockEnabled"));
        Assert.True(o.Value<bool>("PanicKeyEnabled"));
        Assert.False(o.Value<bool>("ForcedStrictLock"));
        Assert.True(o.Value<bool>("DisabledPanicKey"));
    }

    // Point 9: the leash cut's record carries BOTH flags true, so the next launch restores "Strict off, panic key on".
    [Fact]
    public void The_cut_record_carries_both_flags()
    {
        MemberOwns(strict: true, panic: false);
        var ld = Start();
        Assert.True(_kit.Service.TrySaveImmediate());
        _kit.FailSaves = true;
        ld.Deactivate();
        LockdownService.DiscardRecovery();
        var o = JObject.Parse(File.ReadAllText(Record));
        Assert.True(o.Value<bool>("ForcedStrictLock"));
        Assert.True(o.Value<bool>("DisabledPanicKey"));
        Assert.False(o.Value<bool>("StrictLockEnabled"));
        Assert.True(o.Value<bool>("PanicKeyEnabled"));
        _kit.FailSaves = false;
        var disk = CrashThenLaunch();
        Assert.False(disk.StrictLockEnabled);
        Assert.True(disk.PanicKeyEnabled);
    }

    // Point 10: a Lockdown that ends while the controller still holds Strict Lock puts the controller's value back, as
    // before (it recorded the live value then); the controller's leave then gives the member's own back.
    [Fact]
    public void A_lockdown_ending_with_the_controller_still_connected_keeps_the_controllers_strict_lock()
    {
        MemberOwns(strict: false, panic: true);
        RemoteWearer.Take();
        RemoteWearer.NoteWrite(RemoteHeld.StrictLock, 1);
        S.StrictLockEnabled = true;
        var ld = Start();
        ld.Deactivate();
        Assert.True(S.StrictLockEnabled);
        Assert.True(S.PanicKeyEnabled);
        RemoteWearer.ReleaseSafetyState();
        Assert.False(S.StrictLockEnabled);
        Assert.True(_kit.Service.TrySaveImmediate());
        var disk = CrashThenLaunch();
        Assert.False(disk.StrictLockEnabled);
        Assert.True(disk.PanicKeyEnabled);
    }

    // Row C43: after the end, what the Lockdown forced is gone, so the recorded-value accessors answer the live values
    // (the member's own choices made after the Lockdown), not the last Lockdown's record.
    [Fact]
    public void After_the_end_the_recorded_values_answer_the_live_ones()
    {
        MemberOwns(strict: false, panic: true);
        var ld = Start();
        Assert.True(ld.ForcedStrictLock);
        Assert.True(ld.DisabledPanicKey);
        ld.Deactivate();
        (S.StrictLockEnabled, S.PanicKeyEnabled) = (true, false);   // the member's choices after the end
        Assert.False(ld.ForcedStrictLock);
        Assert.False(ld.DisabledPanicKey);
        Assert.Equal(S.StrictLockEnabled, ld.RecordedStrictLock);
        Assert.Equal(S.PanicKeyEnabled, ld.RecordedPanicKey);
    }

    // C9 and the accessors: a Lockdown that forced nothing reports the live values as the member's own, so a preset
    // saved during it and a controller's write both read the member's current choice.
    [Fact]
    public void The_recorded_values_answer_the_live_ones_for_what_the_lockdown_did_not_force()
    {
        MemberOwns(strict: false, panic: true, forceStrict: false, holdPanic: false);
        var ld = Start();
        (S.StrictLockEnabled, S.PanicKeyEnabled) = (true, false);
        Assert.True(ld.RecordedStrictLock);
        Assert.False(ld.RecordedPanicKey);
        var preset = Preset.FromSettings(S, "mid-Lockdown");
        Assert.True(preset.StrictLockEnabled);
        Assert.False(preset.PanicKeyEnabled);
        Assert.Equal(1, RemoteHoldings.StrictBefore(true, lockdownActive: true, lockdownForcedStrict: false, lockdownRecorded: false));
        Assert.Equal(0, RemoteHoldings.StrictBefore(true, lockdownActive: true, lockdownForcedStrict: true, lockdownRecorded: false));
        ld.Deactivate();
        var disk = _kit.Reload();
        Assert.True(disk.StrictLockEnabled);
        Assert.False(disk.PanicKeyEnabled);
    }
}
