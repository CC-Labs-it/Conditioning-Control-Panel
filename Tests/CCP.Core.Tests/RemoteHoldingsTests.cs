using System;
using System.IO;
using System.Linq;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Remote;
using Xunit;

namespace ConditioningControlPanel.Tests;

/// <summary>
/// Owner, 2026-10-22: the wearer's own strict lock / spiral / pink / opacities / Melt are snapshotted
/// when a Remote Control session starts and handed back at every end, crash included; a Lockdown keeps
/// the strict lock it forced. RemoteHoldings is the rule, the source scans pin the wiring.
/// </summary>
public class RemoteHoldingsTests
{
    private static RemoteHoldings TakeFrom(AppSettings s) => RemoteHoldings.Take(f => RemoteHoldings.Read(s, f), 1);

    private static void ControllerWrites(RemoteHoldings h, AppSettings s, RemoteHeld f, int v)
    {
        h.NoteWrite(f, RemoteHoldings.Read(s, f), v);
        RemoteHoldings.Write(s, f, v);
    }

    [Theory]
    [InlineData(RemoteHeld.Spiral, 1, 0)]       // the wearer had the spiral on, the controller stopped it
    [InlineData(RemoteHeld.Spiral, 0, 1)]
    [InlineData(RemoteHeld.Pink, 1, 0)]
    [InlineData(RemoteHeld.Pink, 0, 1)]
    [InlineData(RemoteHeld.SpiralOpacity, 40, 90)]
    [InlineData(RemoteHeld.PinkOpacity, 12, 50)]
    [InlineData(RemoteHeld.BrainDrain, 0, 1)]
    [InlineData(RemoteHeld.BrainDrain, 1, 0)]
    [InlineData(RemoteHeld.StrictLock, 1, 0)]   // the wearer's own strict lock comes back too
    [InlineData(RemoteHeld.StrictLock, 0, 1)]
    public void The_end_gives_the_wearers_own_value_back(RemoteHeld field, int own, int controller)
    {
        var s = new AppSettings();
        RemoteHoldings.Write(s, field, own);
        var h = TakeFrom(s);
        ControllerWrites(h, s, field, controller);
        Assert.Equal(own, h.HandBack(field, RemoteHoldings.Read(s, field)));
        Assert.False(h.Holds(field));
        Assert.Null(h.HandBack(field, controller));   // once
    }

    [Fact]
    public void What_the_wearer_changed_stays_theirs_and_unwritten_fields_are_left_alone()
    {
        var s = new AppSettings { SpiralEnabled = false, PinkFilterEnabled = true, SpiralOpacity = 30 };
        var h = TakeFrom(s);
        ControllerWrites(h, s, RemoteHeld.Spiral, 1);
        s.SpiralEnabled = false;                                 // the wearer switched it off again
        s.PinkFilterEnabled = false;                             // never the controller's
        ControllerWrites(h, s, RemoteHeld.SpiralOpacity, 80);
        s.SpiralOpacity = 55;                                    // the wearer moved the slider
        ControllerWrites(h, s, RemoteHeld.SpiralOpacity, 20);    // Easy / a new ask
        Assert.Equal(1, h.HandBackAllButStrict(s));
        Assert.False(s.SpiralEnabled);
        Assert.False(s.PinkFilterEnabled);
        Assert.Equal(55, s.SpiralOpacity);
    }

    // own, controller wrote, live now, lockdown active, lockdown forced, lockdown recorded -> live, recorded
    [Theory]
    [InlineData(false, true, true, false, false, false, false, null)]   // no Lockdown: the controller's lock goes
    [InlineData(true, false, false, false, false, false, true, null)]   // no Lockdown: the wearer's own lock comes back
    [InlineData(false, true, true, true, true, true, null, false)]      // set BEFORE a forced Lockdown: live stays, record fixed
    [InlineData(false, true, true, true, false, true, false, false)]    // set before an unforced Lockdown: both go back
    [InlineData(false, true, true, true, true, false, null, null)]      // set during a forced Lockdown: nothing to fix
    [InlineData(true, true, true, true, true, true, null, null)]        // the wearer's own lock all along
    public void Strict_lock_hand_back_respects_a_running_lockdown(bool own, bool controller, bool live,
        bool active, bool forced, bool recorded, bool? wantLive, bool? wantRecorded)
    {
        var h = RemoteHoldings.Take(f => f == RemoteHeld.StrictLock ? (own ? 1 : 0) : 0, 1);
        h.NoteWrite(RemoteHeld.StrictLock, own ? 1 : 0, controller ? 1 : 0);
        var back = h.HandBackStrict(live, active, forced, recorded);
        Assert.Equal(wantLive, back.Live);
        Assert.Equal(wantRecorded, back.LockdownRecorded);
        Assert.Equal(new StrictHandBack(null, null), RemoteHoldings.Take(_ => 0, 1).HandBackStrict(true, active, forced, recorded));
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    public void Disable_strict_lock_is_refused_only_over_a_lockdowns_forced_lock(bool active, bool forced, bool refused)
        => Assert.Equal(refused, RemoteHoldings.RefusesStrictOff(active, forced));

    [Theory]
    [InlineData(true, false, false, 1)]
    [InlineData(true, true, false, 0)]   // live is Lockdown's forced lock; the wearer's own was off
    [InlineData(false, true, true, 1)]
    public void A_strict_write_under_lockdown_replaces_lockdowns_record(bool current, bool active, bool recorded, int before)
        => Assert.Equal(before, RemoteHoldings.StrictBefore(current, active, recorded));

    // panic on now, remote disabled it, lockdown active, lockdown switched panic off -> turn it back on
    [Theory]
    [InlineData(false, false, false, false, true)]   // no Lockdown: panic always comes back
    [InlineData(false, true, false, false, true)]
    [InlineData(false, false, true, false, true)]    // a Lockdown that left panic alone: comes back
    [InlineData(false, false, true, true, false)]    // a Lockdown holding panic off keeps it off
    [InlineData(false, true, true, true, false)]
    [InlineData(true, false, true, true, false)]
    [InlineData(true, false, false, false, false)]   // already on: nothing to do
    public void Panic_comes_back_on_except_while_a_lockdown_holds_it_off(bool on, bool remoteOff, bool active, bool ldOff, bool turnsOn)
        => Assert.Equal(turnsOn, RemoteHoldings.TurnsPanicBackOn(on, remoteOff, active, ldOff));


    [Fact]
    public void A_crash_mid_session_heals_at_the_next_launch_and_the_file_goes()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ccp-remote-holdings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var s = new AppSettings { SpiralEnabled = true, PinkFilterEnabled = false, SpiralOpacity = 35, StrictLockEnabled = false };
            var h = TakeFrom(s);
            ControllerWrites(h, s, RemoteHeld.Spiral, 0);
            ControllerWrites(h, s, RemoteHeld.Pink, 1);
            ControllerWrites(h, s, RemoteHeld.SpiralOpacity, 90);
            ControllerWrites(h, s, RemoteHeld.StrictLock, 1);
            RemoteHoldings.Save(dir, h);

            var onDisk = new AppSettings { SpiralEnabled = false, PinkFilterEnabled = true, SpiralOpacity = 90, StrictLockEnabled = true };
            Assert.Equal(4, RemoteHoldings.HealOnLaunch(dir, onDisk));
            Assert.True(onDisk.SpiralEnabled);
            Assert.False(onDisk.PinkFilterEnabled);
            Assert.Equal(35, onDisk.SpiralOpacity);
            Assert.False(onDisk.StrictLockEnabled);
            Assert.False(File.Exists(Path.Combine(dir, RemoteHoldings.FileName)));

            File.WriteAllText(Path.Combine(dir, RemoteHoldings.FileName), "{not json");
            Assert.Equal(0, RemoteHoldings.HealOnLaunch(dir, onDisk));
            Assert.False(File.Exists(Path.Combine(dir, RemoteHoldings.FileName)));
        }
        finally { Directory.Delete(dir, true); }
    }

    // Review finding HB3 (row B43, owner call 41): an unreadable hand-back file fails open, as Lockdown's does. Row
    // B144: the fail-open value is saved and the file goes with that save; the reload from disk proves it.
    [Theory]
    [InlineData("{not json")]
    [InlineData("")]
    [InlineData("null")]
    public void An_unreadable_hand_back_file_switches_strict_lock_off(string content)
    {
        using var kit = new global::CCP.Core.Tests.RecoveryRuleKit("ccp-remote-holdings-");
        var path = kit.PathOf(RemoteHoldings.FileName);
        (kit.Service.Current.StrictLockEnabled, kit.Service.Current.SpiralEnabled, kit.Service.Current.PanicKeyEnabled) = (true, true, true);
        Assert.True(kit.Service.TrySaveImmediate());
        File.WriteAllText(path, content);
        Assert.Equal(1, RemoteHoldings.HealOnLaunch(kit.Dir, kit.Service));
        var disk = kit.Reload();
        Assert.False(disk.StrictLockEnabled);
        Assert.True(disk.SpiralEnabled);       // nothing else is guessed at
        Assert.True(disk.PanicKeyEnabled);
        Assert.False(File.Exists(path));
    }

    // Row C13: a file that cannot be READ (held by another process here) is left for the next launch and changes
    // nothing on disk. Only a file read and not parsed fails open (theory above). Row B146 (point 13) re-bases it: after
    // three tries the new app runs with Strict Lock OFF in memory (not saved by the heal), spiral untouched.
    [Fact]
    public void A_hand_back_file_that_cannot_be_read_is_left_and_changes_nothing()
    {
        using var kit = new global::CCP.Core.Tests.RecoveryRuleKit("ccp-remote-holdings-");
        var s = new AppSettings { SpiralEnabled = true };
        var h = TakeFrom(s);
        ControllerWrites(h, s, RemoteHeld.Spiral, 0);
        RemoteHoldings.Save(kit.Dir, h);
        var path = kit.PathOf(RemoteHoldings.FileName);
        (kit.Service.Current.StrictLockEnabled, kit.Service.Current.SpiralEnabled, kit.Service.Current.PanicKeyEnabled) = (true, false, true);
        Assert.True(kit.Service.TrySaveImmediate());
        var saves = kit.Service.LastWrittenSaveSequence;
        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.Equal(1, RemoteHoldings.HealOnLaunch(kit.Dir, kit.Service));
        Assert.False(kit.Service.Current.StrictLockEnabled);   // row B146: fail-open in memory for this run
        Assert.False(kit.Service.Current.SpiralEnabled);
        Assert.Equal(saves, kit.Service.LastWrittenSaveSequence);
        Assert.True(File.Exists(path));
        Assert.True(kit.Reload().StrictLockEnabled);          // nothing on disk moved
        // The next launch, with the file free again, hands spiral back as usual.
        kit.Relaunch();
        Assert.Equal(1, RemoteHoldings.HealOnLaunch(kit.Dir, kit.Service));
        var disk = kit.Reload();
        Assert.True(disk.SpiralEnabled);
        Assert.True(disk.StrictLockEnabled);
        Assert.False(File.Exists(path));
    }

    // Review finding HB3 (row B43): the healed values are saved at once. Row B144 replaces row C11's timer: the file
    // goes only with a save issued after the heal that reached disk, and stays for the next launch while none did.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_launch_heal_keeps_the_file_until_a_save_reached_disk(bool saveFails)
    {
        using var kit = new global::CCP.Core.Tests.RecoveryRuleKit("ccp-remote-holdings-");
        var path = kit.PathOf(RemoteHoldings.FileName);
        var s = new AppSettings { SpiralEnabled = true };
        var h = TakeFrom(s);
        ControllerWrites(h, s, RemoteHeld.Spiral, 0);
        RemoteHoldings.Save(kit.Dir, h);
        Assert.False(File.Exists(path + ".tmp"));
        kit.Service.Current.SpiralEnabled = false;   // the controller's value, on disk when the app died
        Assert.True(kit.Service.TrySaveImmediate());

        kit.FailSaves = saveFails;
        Assert.Equal(1, RemoteHoldings.HealOnLaunch(kit.Dir, kit.Service));
        Assert.True(kit.Service.Current.SpiralEnabled);   // live in memory at once, either way
        Assert.Equal(saveFails, File.Exists(path));
        Assert.Equal(!saveFails, kit.Reload().SpiralEnabled);

        // The first later save that reaches disk lets the file go.
        kit.FailSaves = false;
        Assert.True(kit.Service.TrySaveImmediate());
        Assert.False(File.Exists(path));
        Assert.True(kit.Reload().SpiralEnabled);
    }

    private static readonly System.ComponentModel.PropertyChangedEventHandler ThrowOnSpiral = (_, e) =>
    {
        if (e.PropertyName == nameof(AppSettings.SpiralEnabled)) throw new InvalidOperationException("stand-in subscriber");
    };

    // Row C71: a spiral subscriber that throws during the launch heal skipped the Strict Lock hand-back and the record
    // was deleted, so the controller's Strict Lock stayed with nothing left to heal from. Now Strict Lock is the member's
    // live at once, and the record goes only with a save of the handed-back values that reached disk.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void C71_a_throw_in_the_launch_heal_still_hands_strict_lock_back_and_keeps_the_record(bool saveFails)
    {
        using var kit = new global::CCP.Core.Tests.RecoveryRuleKit("ccp-remote-holdings-");
        var path = kit.PathOf(RemoteHoldings.FileName);
        var s = new AppSettings { SpiralEnabled = true, StrictLockEnabled = false };
        var h = TakeFrom(s);
        ControllerWrites(h, s, RemoteHeld.Spiral, 0);
        ControllerWrites(h, s, RemoteHeld.StrictLock, 1);
        RemoteHoldings.Save(kit.Dir, h);
        (kit.Service.Current.SpiralEnabled, kit.Service.Current.StrictLockEnabled) = (false, true);   // the controller's, on disk
        Assert.True(kit.Service.TrySaveImmediate());

        kit.FailSaves = saveFails;
        var settings = kit.Service.Current;
        settings.PropertyChanged += ThrowOnSpiral;
        try { Assert.True(RemoteHoldings.HealOnLaunch(kit.Dir, kit.Service) >= 1); }
        finally { settings.PropertyChanged -= ThrowOnSpiral; }
        Assert.False(settings.StrictLockEnabled);           // the member's own, live at once
        Assert.True(settings.SpiralEnabled);                // the value landed before its subscriber threw
        Assert.Equal(saveFails, File.Exists(path));
        Assert.Equal(saveFails, kit.Reload().StrictLockEnabled);

        // A crash before any save reached disk: the next launch heals from the kept record.
        kit.FailSaves = false;
        kit.Crash();
        RemoteHoldings.HealOnLaunch(kit.Dir, kit.Service);
        var disk = kit.Reload();
        Assert.False(disk.StrictLockEnabled);
        Assert.True(disk.SpiralEnabled);
        Assert.False(File.Exists(path));
    }

    private static readonly System.ComponentModel.PropertyChangedEventHandler ThrowOnStrict = (_, e) =>
    {
        if (e.PropertyName == nameof(AppSettings.StrictLockEnabled)) throw new InvalidOperationException("stand-in subscriber");
    };

    // Row C83 d (rows C71 and C83): Strict Lock's own subscriber throws during the launch heal. The member's Strict Lock
    // is live at once (the value landed before its subscriber threw), the other fields are back, the heal counts and
    // saves, and the record goes only with a save that reached disk.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void C83d_a_throwing_strict_lock_subscriber_in_the_launch_heal_still_saves_and_keeps_the_record(bool saveFails)
    {
        using var kit = new global::CCP.Core.Tests.RecoveryRuleKit("ccp-remote-holdings-");
        var path = kit.PathOf(RemoteHoldings.FileName);
        var s = new AppSettings { SpiralEnabled = true, StrictLockEnabled = false };
        var h = TakeFrom(s);
        ControllerWrites(h, s, RemoteHeld.Spiral, 0);
        ControllerWrites(h, s, RemoteHeld.StrictLock, 1);
        RemoteHoldings.Save(kit.Dir, h);
        (kit.Service.Current.SpiralEnabled, kit.Service.Current.StrictLockEnabled) = (false, true);   // the controller's, on disk
        Assert.True(kit.Service.TrySaveImmediate());

        kit.FailSaves = saveFails;
        var settings = kit.Service.Current;
        settings.PropertyChanged += ThrowOnStrict;
        try { Assert.True(RemoteHoldings.HealOnLaunch(kit.Dir, kit.Service) >= 1); }
        finally { settings.PropertyChanged -= ThrowOnStrict; }
        Assert.False(settings.StrictLockEnabled);           // the member's own, live at once
        Assert.True(settings.SpiralEnabled);
        Assert.Equal(saveFails, File.Exists(path));
        Assert.Equal(saveFails, kit.Reload().StrictLockEnabled);
    }

    // Row C83 g (rows C71 and C83): the old WPF head heals through the settings-only overload and saves only when the
    // count is above zero (App.xaml.cs, the launch heal), and that overload deletes the record. A held spiral whose
    // subscriber throws, with nothing else held, must still count, or the old head would skip its save while the record
    // that could heal the spiral is gone.
    [Fact]
    public void C83g_a_throw_in_the_old_heads_heal_still_counts_so_that_head_saves()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ccp-remote-holdings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var s = new AppSettings { SpiralEnabled = true, StrictLockEnabled = false };
            var h = TakeFrom(s);
            ControllerWrites(h, s, RemoteHeld.Spiral, 0);
            RemoteHoldings.Save(dir, h);

            var onDisk = new AppSettings { SpiralEnabled = false, StrictLockEnabled = false };
            onDisk.PropertyChanged += ThrowOnSpiral;
            int healed;
            try { healed = RemoteHoldings.HealOnLaunch(dir, onDisk); }
            finally { onDisk.PropertyChanged -= ThrowOnSpiral; }
            Assert.True(healed > 0);                      // the old head saves
            Assert.True(onDisk.SpiralEnabled);            // the member's own value landed before its subscriber threw
            Assert.False(File.Exists(Path.Combine(dir, RemoteHoldings.FileName)));
        }
        finally { Directory.Delete(dir, true); }
    }

    // Row B144: with no save reaching disk the file outlives the launch, and the next launch heals from it again.
    [Fact]
    public void A_heal_whose_saves_never_reach_disk_heals_again_at_the_next_launch()
    {
        using var kit = new global::CCP.Core.Tests.RecoveryRuleKit("ccp-remote-holdings-");
        var path = kit.PathOf(RemoteHoldings.FileName);
        var s = new AppSettings { StrictLockEnabled = false };
        var h = TakeFrom(s);
        ControllerWrites(h, s, RemoteHeld.StrictLock, 1);
        RemoteHoldings.Save(kit.Dir, h);
        kit.Service.Current.StrictLockEnabled = true;   // the controller's Strict Lock, on disk
        Assert.True(kit.Service.TrySaveImmediate());

        kit.FailSaves = true;
        Assert.Equal(1, RemoteHoldings.HealOnLaunch(kit.Dir, kit.Service));
        Assert.False(kit.Service.Current.StrictLockEnabled);
        Assert.False(kit.Service.TrySaveImmediate());   // ordinary saves keep failing all run
        Assert.True(File.Exists(path));
        Assert.True(kit.Reload().StrictLockEnabled);

        // Crash. The next launch:
        kit.FailSaves = false;
        kit.Relaunch();
        Assert.Equal(1, RemoteHoldings.HealOnLaunch(kit.Dir, kit.Service));
        Assert.False(File.Exists(path));
        Assert.False(kit.Reload().StrictLockEnabled);
    }
}
