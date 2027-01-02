using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Platform;
using Device = ConditioningControlPanel.Avalonia.Platform.LibVlcAudio.OutputDevice;
using Xunit;

namespace CCP.Avalonia.Tests;

// No native player, audio device or system volume changes in this fixture.
public sealed class MacVideoRouteTests
{
    private static readonly Device Wanted = new("mac-auhal:17", "Test output");
    private static readonly Device Default = new("", "Default");

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    public Task DiscoveryLeavesTheUiFreeAndOnlyTheCurrentPlayerFinishes(bool live, bool changed, bool removed)
        => AvaloniaTestDispatcher.RunAsync(async () =>
        {
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var release = new ManualResetEventSlim();
            bool sawUi = true;
            var route = new MacVideoRoute(Wanted, () =>
            {
                sawUi = Dispatcher.UIThread.CheckAccess();
                started.TrySetResult();
                release.Wait(TimeSpan.FromSeconds(5));
                return removed ? [Default] : [Default, Wanted];
            });
            var events = new List<string>();
            var current = true;
            var settings = Wanted;
            int volume = 65;
            var routedOnUi = false;
            Task Play() => route.FinishAsync(() => current, () => settings,
                id => { routedOnUi = Dispatcher.UIThread.CheckAccess(); events.Add(id); },
                () => events.Add("volume-" + volume));
            var first = Play();
            try
            {
                await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.False(sawUi);
                Assert.Empty(events);
                volume = 0;
                current = live;
                if (changed) settings = new Device(Wanted.Id, "Another device");
            }
            finally { release.Set(); }
            await first;
            if (!live) { Assert.Empty(events); return; }
            if (changed || removed) Assert.Equal(["volume-0"], events);
            else
            {
                Assert.True(routedOnUi);
                Assert.Equal(["17", "volume-0"], events);
                await Play();
                Assert.Equal(["17", "volume-0", "volume-0"], events);
            }
        });

    [Fact]
    public Task DeviceFailureDoesNotStrandPlaybackOrRetryOnResume() =>
        AvaloniaTestDispatcher.RunAsync(async () =>
        {
            int lists = 0, selections = 0, resumed = 0;
            var route = new MacVideoRoute(Wanted, () => { lists++; throw new InvalidOperationException(); });
            for (int i = 0; i < 2; i++)
                await route.FinishAsync(() => true, () => Wanted, _ => selections++, () => resumed++);
            Assert.Equal((1, 0, 2), (lists, selections, resumed));
        });

    [Fact]
    public Task RetirementDuringSelectionDoesNotReleaseTheOldPlayer() =>
        AvaloniaTestDispatcher.RunAsync(async () =>
        {
            bool current = true;
            int resumed = 0;
            var route = new MacVideoRoute(Wanted, () => [Wanted]);
            await route.FinishAsync(() => current, () => Wanted, _ => current = false, () => resumed++);
            Assert.False(current);
            Assert.Equal(0, resumed);
        });
}
