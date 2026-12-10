using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Avalonia.Views.Windows;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Audit d2 item 4 (WPF Windows/LockCardWindow.xaml.cs:1060-1064): a voice card that stood the wake/PTT loop down waits
/// up to 24 x 25 ms for that capture to let the mic go before its first listen, and stops waiting as soon as it does.
/// </summary>
public sealed class LockCardMicReleaseTests
{
    [Fact]
    public async Task AHeldMicIsWaitedOnTwentyFourStepsOfTwentyFiveMs()
    {
        var delays = new List<int>();
        var steps = await LockCardWindow.WaitForMicReleaseAsync(() => true,
            d => { delays.Add(d); return Task.CompletedTask; }, CancellationToken.None);
        Assert.Equal(24, steps);
        Assert.Equal(24, delays.Count);
        Assert.All(delays, d => Assert.Equal(25, d));
    }

    [Fact]
    public async Task TheWaitEndsWhenTheMicIsReleased()
    {
        var held = 3;
        var steps = await LockCardWindow.WaitForMicReleaseAsync(() => held-- > 0,
            _ => Task.CompletedTask, CancellationToken.None);
        Assert.Equal(3, steps);
        Assert.Equal(0, await LockCardWindow.WaitForMicReleaseAsync(() => false, _ => Task.CompletedTask, CancellationToken.None));
    }

    [Fact]
    public async Task AClosedCardStopsWaiting()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Equal(0, await LockCardWindow.WaitForMicReleaseAsync(() => true, _ => Task.CompletedTask, cts.Token));
    }
}
