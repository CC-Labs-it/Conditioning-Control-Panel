using System;
using System.Collections.Generic;
using ConditioningControlPanel;
using ConditioningControlPanel.Services.Audio;
using Xunit;

namespace CCP.Core.Tests;

public sealed class DuckLeaseTableTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void OverlappingLeasesUseMaxStrengthAndStepBackCleanly()
    {
        var table = new DuckLeaseTable();

        var first = table.Acquire(30, "FlashOverlay.Play", T0);
        Assert.True(first.StartedDucking);
        Assert.Equal(30, first.EffectiveStrength);
        Assert.True(table.IsDucked);

        var second = table.Acquire(80, "MandatoryVideoOverlay.Start", T0.AddSeconds(1));
        Assert.False(second.StartedDucking);
        Assert.True(second.StrengthChanged);
        Assert.Equal(30, second.PreviousStrength);
        Assert.Equal(80, second.EffectiveStrength);

        // A weaker third lease does not lower the active max strength.
        var third = table.Acquire(50, "Whisper.Play", T0.AddSeconds(2));
        Assert.False(third.StrengthChanged);
        Assert.Equal(80, third.EffectiveStrength);

        // Releasing 80% steps back to 50% (the remaining max).
        var afterSecond = table.Release(second.LeaseId);
        Assert.True(afterSecond.StrengthChanged);
        Assert.False(afterSecond.StoppedDucking);
        Assert.Equal(80, afterSecond.PreviousStrength);
        Assert.Equal(50, afterSecond.EffectiveStrength);

        // Releasing 50% steps back to 30%.
        var afterThird = table.Release(third.LeaseId);
        Assert.True(afterThird.StrengthChanged);
        Assert.Equal(50, afterThird.PreviousStrength);
        Assert.Equal(30, afterThird.EffectiveStrength);

        // Releasing the final lease restores to 0%.
        var afterFirst = table.Release(first.LeaseId);
        Assert.True(afterFirst.StoppedDucking);
        Assert.Equal(30, afterFirst.PreviousStrength);
        Assert.Equal(0, afterFirst.EffectiveStrength);
        Assert.False(table.IsDucked);
        Assert.Equal(0, table.ActiveCount);
    }

    [Fact]
    public void ClampsStrengthAndTreatsZeroOrNegativeAsNoop()
    {
        var table = new DuckLeaseTable();

        var zero = table.Acquire(0, "Zero", T0);
        Assert.Equal(0, zero.LeaseId);
        Assert.False(zero.StrengthChanged);
        Assert.False(table.IsDucked);

        var negative = table.Acquire(-25, "Neg", T0);
        Assert.Equal(0, negative.LeaseId);
        Assert.False(table.IsDucked);

        var over = table.Acquire(150, "Over", T0);
        Assert.True(over.LeaseId > 0);
        Assert.Equal(100, over.EffectiveStrength);
    }

    [Fact]
    public void DoubleReleaseAndUnknownLeaseIdsAreNoops()
    {
        var table = new DuckLeaseTable();

        var a = table.Acquire(40, "OwnerA", T0);
        var b = table.Acquire(75, "OwnerB", T0);

        var firstRelease = table.Release(b.LeaseId);
        Assert.Equal(40, firstRelease.EffectiveStrength);

        // Double-releasing b or releasing unknown/zero IDs never touches a.
        var dup = table.Release(b.LeaseId);
        Assert.False(dup.StrengthChanged);
        Assert.Equal(40, table.EffectiveStrength);
        Assert.Equal(1, table.ActiveCount);

        Assert.False(table.Release(0).StrengthChanged);
        Assert.False(table.Release(-1).StrengthChanged);
        Assert.False(table.Release(9999).StrengthChanged);
        Assert.Equal(40, table.EffectiveStrength);
        Assert.Equal(1, table.ActiveCount);

        var finalRelease = table.Release(a.LeaseId);
        Assert.True(finalRelease.StoppedDucking);
        Assert.False(table.IsDucked);
    }

    [Fact]
    public void ForceReleaseAllAdvancesGenerationAndInvalidatesStaleLeases()
    {
        var table = new DuckLeaseTable();

        var stale = table.Acquire(80, "PrePanic", T0);
        Assert.Equal(0, stale.Generation);

        var forced = table.ForceReleaseAll();
        Assert.True(forced.StoppedDucking);
        Assert.Equal(1, forced.Generation);
        Assert.False(table.IsDucked);

        var postPanic = table.Acquire(60, "PostPanic", T0.AddSeconds(5));
        Assert.Equal(1, postPanic.Generation);
        Assert.Equal(60, table.EffectiveStrength);

        // Stale pre-panic lease release cannot disrupt the post-panic lease.
        var staleRelease = table.Release(stale.LeaseId);
        Assert.False(staleRelease.StrengthChanged);
        Assert.Equal(60, table.EffectiveStrength);
        Assert.True(table.IsDucked);

        // Stale legacy unduck for generation 0 is also ignored.
        var staleLegacy = table.ReleaseLegacy(0);
        Assert.False(staleLegacy.StrengthChanged);
        Assert.Equal(60, table.EffectiveStrength);
    }

    [Fact]
    public void StrayLegacyUnduckNeverRevokesHandleBasedLeases()
    {
        var table = new DuckLeaseTable();

        var handleLease = table.Acquire(80, "Video", T0, isLegacy: false);
        var legacyLease = table.Acquire(40, "Legacy", T0, isLegacy: true);
        Assert.True(legacyLease.LeaseId > 0);
        Assert.Equal(80, table.EffectiveStrength);

        // First legacy Unduck(-1) releases only the legacy lease.
        var first = table.ReleaseLegacy(-1);
        Assert.Equal(legacyLease.LeaseId, first.LeaseId);
        Assert.Equal(80, table.EffectiveStrength);
        Assert.Equal(1, table.ActiveCount);

        // A second stray legacy Unduck(-1) is a no-op and leaves the handle lease intact.
        var stray = table.ReleaseLegacy(-1);
        Assert.Equal(0, stray.LeaseId);
        Assert.Equal(80, table.EffectiveStrength);
        Assert.Equal(1, table.ActiveCount);

        Assert.True(table.Release(handleLease.LeaseId).StoppedDucking);
    }

    [Fact]
    public void WatchdogPrunesDeadLeasesWhilePreservingLiveConcurrentOwners()
    {
        var table = new DuckLeaseTable();
        var videoAlive = true;
        var leakedAlive = false;

        table.Acquire(80, "MandatoryVideo", T0, isAlive: () => videoAlive);
        table.Acquire(95, "LeakedSurrender", T0, isAlive: () => leakedAlive);
        table.Acquire(60, "ThrowingOwner", T0, isAlive: () => throw new InvalidOperationException("boom"));
        Assert.Equal(95, table.EffectiveStrength);

        var firstTick = table.PruneWatchdog(T0.AddMinutes(5), TimeSpan.FromMinutes(5), fallbackOwnerAlive: () => false);
        Assert.Equal(DuckWatchdogStep.Rearm, firstTick.Step);
        Assert.Equal(2, firstTick.PrunedCount);
        Assert.True(firstTick.Change.StrengthChanged);
        Assert.Equal(95, firstTick.Change.PreviousStrength);
        Assert.Equal(80, firstTick.Change.EffectiveStrength);
        Assert.Equal(1, table.ActiveCount);
        Assert.Equal(0, table.Generation);

        // Once the live video owner ends, the next watchdog tick force-restores and bumps generation.
        videoAlive = false;
        var secondTick = table.PruneWatchdog(T0.AddMinutes(10), TimeSpan.FromMinutes(5), fallbackOwnerAlive: () => false);
        Assert.Equal(DuckWatchdogStep.ForceRestore, secondTick.Step);
        Assert.Equal(1, secondTick.PrunedCount);
        Assert.True(secondTick.Change.StoppedDucking);
        Assert.Equal(0, table.EffectiveStrength);
        Assert.Equal(1, table.Generation);

        // Tick when nothing is ducked retires the watchdog.
        var idleTick = table.PruneWatchdog(T0.AddMinutes(15), TimeSpan.FromMinutes(5), fallbackOwnerAlive: () => false);
        Assert.Equal(DuckWatchdogStep.Retire, idleTick.Step);
    }

    [Fact]
    public void WatchdogKeepsFreshUnannotatedLeaseWhileAnotherOwnerIsAliveUntilThreshold()
    {
        var table = new DuckLeaseTable();
        table.Acquire(70, "Video", T0, isAlive: () => true);
        table.Acquire(90, "RecentShortClip", T0.AddMinutes(4).AddSeconds(50), isAlive: null);

        // At t=5:00, the short clip is only 10 seconds old (< 5 min threshold): keep both.
        var at5Min = table.PruneWatchdog(T0.AddMinutes(5), TimeSpan.FromMinutes(5), fallbackOwnerAlive: () => false);
        Assert.Equal(DuckWatchdogStep.Rearm, at5Min.Step);
        Assert.Equal(0, at5Min.PrunedCount);
        Assert.Equal(90, table.EffectiveStrength);

        // At t=10:00, the unannotated lease is now 5m10s old (>= 5 min): prune it, keep live video at 70%.
        var at10Min = table.PruneWatchdog(T0.AddMinutes(10), TimeSpan.FromMinutes(5), fallbackOwnerAlive: () => false);
        Assert.Equal(DuckWatchdogStep.Rearm, at10Min.Step);
        Assert.Equal(1, at10Min.PrunedCount);
        Assert.Equal(70, at10Min.Change.EffectiveStrength);
        Assert.Equal(1, table.ActiveCount);
    }

    [Fact]
    public void CoreAudioAcquireDuckUsesPairedBackendAndFallsBackWhenMocked()
    {
        var saved = (CoreAudio.DuckProvider, CoreAudio.UnduckProvider, CoreAudio.ForceUnduckProvider,
            CoreAudio.DuckGenerationProvider, CoreAudio.AcquireDuckProvider);
        try
        {
            var backendAcquires = new List<int>();
            var backendDisposes = 0;
            CoreAudio.SetDuckBackend(
                duck: _ => { },
                unduck: _ => { },
                forceUnduck: () => { },
                generation: () => 1,
                acquire: (strength, _) =>
                {
                    backendAcquires.Add(strength);
                    return new CallbackDisposable(() => backendDisposes++);
                });

            using (var lease = CoreAudio.AcquireDuck(75))
            {
                Assert.Equal(new[] { 75 }, backendAcquires);
            }
            Assert.Equal(1, backendDisposes);

            // When a test overrides DuckProvider/UnduckProvider directly, AcquireDuck falls back to them.
            var mockDucks = new List<int>();
            var mockUnducks = new List<long>();
            CoreAudio.DuckProvider = mockDucks.Add;
            CoreAudio.UnduckProvider = mockUnducks.Add;
            CoreAudio.DuckGenerationProvider = () => 42;

            var fallbackLease = CoreAudio.AcquireDuck(65);
            Assert.Equal(new[] { 65 }, mockDucks);
            Assert.Single(backendAcquires); // backend was bypassed cleanly
            fallbackLease.Dispose();
            fallbackLease.Dispose(); // double-dispose is a no-op
            Assert.Equal(new long[] { 42 }, mockUnducks);
        }
        finally
        {
            (CoreAudio.DuckProvider, CoreAudio.UnduckProvider, CoreAudio.ForceUnduckProvider,
                CoreAudio.DuckGenerationProvider, CoreAudio.AcquireDuckProvider) = saved;
        }
    }

    private sealed class CallbackDisposable(Action onDispose) : IDisposable
    {
        public void Dispose() => onDispose();
    }
}
