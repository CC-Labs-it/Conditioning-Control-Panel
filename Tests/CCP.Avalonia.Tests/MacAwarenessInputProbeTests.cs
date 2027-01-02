using System;
using ConditioningControlPanel.Avalonia.Platform;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class MacAwarenessInputProbeTests
{
    [Fact]
    public void MissingPermissionKeepsOnlyAnonymousIdleAgeAndNeverReadsTheCounter()
    {
        int calls = 0;
        using var source = new MacAwarenessInputProbe(() => 182, () => false, () => (uint)++calls);
        Assert.Equal(-1, source.IdleSeconds);
        source.Start();
        for (int i = 0; i < 20; i++) source.Sample();
        Assert.Equal(0, calls);
        Assert.False(source.IsTypingBurst);
        Assert.Equal(182, source.IdleSeconds);
    }

    [Fact]
    public void BusyQuartersCountOnlyOnceAndAgeOut()
    {
        uint count = 0;
        using var source = new MacAwarenessInputProbe(() => null, () => true, () => count);
        source.Start();
        Assert.Equal(-1, source.IdleSeconds);
        for (int i = 0; i < 7; i++) { count += 50; source.Sample(); }
        Assert.False(source.IsTypingBurst);
        count++;
        source.Sample();
        Assert.True(source.IsTypingBurst);
        for (int i = 0; i < 9; i++) source.Sample();
        Assert.False(source.IsTypingBurst);
    }

    [Fact]
    public void ABlockedOrFailedReadClearsTheWholeBurst()
    {
        uint count = 0;
        bool granted = true, fail = false, revoke = false;
        using var source = new MacAwarenessInputProbe(() => 0, () => granted, () =>
        {
            if (revoke) granted = false;
            return fail ? throw new InvalidOperationException() : ++count;
        });
        source.Start();
        for (int i = 0; i < 8; i++) source.Sample();
        Assert.True(source.IsTypingBurst);
        revoke = true;
        source.Sample();
        granted = true;
        revoke = false;
        Assert.False(source.IsTypingBurst);
        for (int i = 0; i < 9; i++) source.Sample();
        Assert.True(source.IsTypingBurst);
        fail = true;
        source.Sample();
        Assert.False(source.IsTypingBurst);
    }

    [Fact]
    public void DisabledObserverClearsTheWindowWithoutWaitingForStop()
    {
        bool enabled = true;
        int reads = 0;
        using var source = new MacAwarenessInputProbe(() => ++reads, () => true,
            () => (uint)++reads, enabled: () => enabled);
        source.Start();
        for (int i = 0; i < 8; i++) source.Sample();
        Assert.True(source.IsTypingBurst);
        enabled = false;
        source.Sample();
        Assert.Equal(-1, source.IdleSeconds);
        Assert.False(source.IsTypingBurst);
        Assert.Equal(9, reads);
        enabled = true;
        source.Sample();
        Assert.False(source.IsTypingBurst);
        Assert.Equal(10, reads);
    }

    [Fact]
    public void StopAndDisposeInvalidateOldSamples()
    {
        uint count = 0;
        var source = new MacAwarenessInputProbe(() => 1, () => true, () => ++count);
        source.Start();
        for (int i = 0; i < 8; i++) source.Sample();
        Assert.True(source.IsTypingBurst);
        source.Stop();
        Assert.Equal(-1, source.IdleSeconds);
        source.Start();
        for (int i = 0; i < 8; i++) source.Sample(1);
        Assert.False(source.IsTypingBurst);
        source.Dispose();
        source.Start();
        source.Sample();
        Assert.Equal(10u, count);
        Assert.Equal(-1, source.IdleSeconds);
    }
}
