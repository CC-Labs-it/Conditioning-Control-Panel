using System;
using System.IO;
using ConditioningControlPanel;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>Review finding HB2 (row B42): a Lockdown whose recovery file could not be written borrows nothing, so a
/// crash can never leave the panic key off with no record to heal it from.</summary>
[Collection(SessionStatics.Name)]
public sealed class LockdownRecoveryWriteTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFailedRecoveryWriteLeavesThePanicKeyAndStrictLockAlone(bool strictOwn)
    {
        var (oldProvider, oldLockdown) = (CoreSettings.ServiceProvider, LockdownService.Current);
        // Row C29: a settings file of this test's own, never the shared sandbox file (it left Strict Lock on there).
        using var kit = new RecoveryRuleKit("ccp-lockdown-write-");
        var service = kit.Service;
        CoreSettings.ServiceProvider = () => service;
        var s = service.Current;
        var ld = LockdownService.Current = new LockdownService { RecoveryWriter = (_, _) => false };
        try
        {
            (s.StrictLockEnabled, s.PanicKeyEnabled, s.LockdownForceStrictLock, s.LockdownDisablePanicKey) = (strictOwn, true, true, true);
            ld.Activate(TimeSpan.FromMinutes(30));
            Assert.True(ld.IsActive);                 // the Lockdown still runs
            Assert.True(s.PanicKeyEnabled);
            Assert.Equal(strictOwn, s.StrictLockEnabled);
            Assert.False(ld.ForcedStrictLock);
            Assert.False(ld.DisabledPanicKey);

            ld.Deactivate();
            Assert.True(s.PanicKeyEnabled);           // the end restores nothing
            Assert.Equal(strictOwn, s.StrictLockEnabled);
        }
        finally
        {
            ld.Dispose();
            (CoreSettings.ServiceProvider, LockdownService.Current) = (oldProvider, oldLockdown);
        }
    }

    [Fact]
    public void AWrittenRecoveryFileStillLetsTheLockdownBorrow()
    {
        var (oldProvider, oldLockdown) = (CoreSettings.ServiceProvider, LockdownService.Current);
        // Row C29: a settings file of this test's own, never the shared sandbox file (it left Strict Lock on there).
        using var kit = new RecoveryRuleKit("ccp-lockdown-write-");
        var service = kit.Service;
        CoreSettings.ServiceProvider = () => service;
        var s = service.Current;
        var ld = LockdownService.Current = new LockdownService { RecoveryWriter = (_, _) => true };
        try
        {
            (s.StrictLockEnabled, s.PanicKeyEnabled, s.LockdownForceStrictLock, s.LockdownDisablePanicKey) = (false, true, true, true);
            ld.Activate(TimeSpan.FromMinutes(30));
            Assert.False(s.PanicKeyEnabled);
            Assert.True(s.StrictLockEnabled);
            Assert.True(ld.ForcedStrictLock && ld.DisabledPanicKey);
            ld.Deactivate();
            Assert.True(s.PanicKeyEnabled);
            Assert.False(s.StrictLockEnabled);
        }
        finally
        {
            ld.Dispose();
            (CoreSettings.ServiceProvider, LockdownService.Current) = (oldProvider, oldLockdown);
        }
    }

    /// <summary>Row C8: the panel's Strict Lock hold reads what the Lockdown really forced, so a Lockdown that
    /// could not write its recovery file (and so forced nothing) does not show or refuse a hold it never made.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheStrictHoldFollowsWhatTheLockdownReallyForced(bool written)
    {
        var (oldProvider, oldLockdown) = (CoreSettings.ServiceProvider, LockdownService.Current);
        // Row C29: a settings file of this test's own, never the shared sandbox file (it left Strict Lock on there).
        using var kit = new RecoveryRuleKit("ccp-lockdown-write-");
        var service = kit.Service;
        CoreSettings.ServiceProvider = () => service;
        var s = service.Current;
        var ld = LockdownService.Current = new LockdownService { RecoveryWriter = (_, _) => written };
        try
        {
            (s.StrictLockEnabled, s.PanicKeyEnabled, s.LockdownForceStrictLock, s.LockdownDisablePanicKey) = (false, true, true, true);
            Assert.False(LockdownStrictHold.HoldsNow);
            ld.Activate(TimeSpan.FromMinutes(30));
            Assert.Equal(written, LockdownStrictHold.HoldsNow);
            Assert.Equal(written, LockdownStrictHold.RefusesNow(turningOn: false));
            Assert.False(LockdownStrictHold.RefusesNow(turningOn: true));
            ld.Deactivate();
            Assert.False(LockdownStrictHold.HoldsNow);
        }
        finally
        {
            ld.Dispose();
            (CoreSettings.ServiceProvider, LockdownService.Current) = (oldProvider, oldLockdown);
        }
    }

    [Fact]
    public void TheWriterAnswersWhetherTheFileIsOnDisk()
    {
        var dir = Directory.CreateTempSubdirectory("ccp-lockdown-recovery-").FullName;
        try
        {
            var good = Path.Combine(dir, "lockdown_recovery.json");
            Assert.True(LockdownService.WriteRecoveryFile(true, false, good));
            Assert.Contains("\"PanicKeyEnabled\":false", File.ReadAllText(good));
            Assert.False(File.Exists(good + ".tmp"));

            var blocker = Path.Combine(dir, "a-file");
            File.WriteAllText(blocker, "x");
            Assert.False(LockdownService.WriteRecoveryFile(true, false, Path.Combine(blocker, "lockdown_recovery.json")));
        }
        finally { Directory.Delete(dir, true); }
    }
}
