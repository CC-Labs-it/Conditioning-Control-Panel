using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services.UI;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Audit d2 item 3 (WPF Windows/LockCardWindow.xaml.cs:1663-1677, :64-66, :155, :1259-1261): while a display layout or
/// DPI change settles (DisplayChangeCoordinator.SpawnsSuppressed) a lock card show is deferred 900 ms and retried, at most
/// six times, so the card always appears; the pending show counts as open, and "stop everything" cancels it.
/// </summary>
public sealed class LockCardDisplayChangeDeferTests
{
    private static void EnsureApp()
    {
        if (Application.Current == null)
            ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
    }

    // Awaited, so the dispatcher loop runs between polls and its timers fire.
    private static async Task<bool> WaitUntil(Func<bool> done, int ms = 5000)
    {
        for (var sw = System.Diagnostics.Stopwatch.StartNew(); sw.ElapsedMilliseconds < ms; await Task.Delay(20))
        {
            Dispatcher.UIThread.RunJobs();
            if (done()) return true;
        }
        return done();
    }

    [Fact]
    public Task ADisplayChangeDefersTheCardWhichStillShowsAfterwards() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        EnsureApp();
        try
        {
            DisplayChangeCoordinator.NotifyDisplayChange("test");
            LockCardWindow.ShowOnAllMonitors("obey", 1, strictMode: false, isTest: true);
            Assert.Empty(LockCardWindow.OpenCards);          // nothing realised while the layout settles
            Assert.True(LockCardWindow.HasDeferredShow);
            Assert.True(LockCardWindow.IsAnyOpen());         // WPF :155: a deferred show counts as open

            DisplayChangeCoordinator.ResetForTests();          // the change has settled
            Assert.True(await WaitUntil(() => LockCardWindow.OpenCards.Count > 0));
            Assert.False(LockCardWindow.HasDeferredShow);
            Assert.Equal("obey", LockCardWindow.Primary!.PhraseShown);
        }
        finally
        {
            LockCardWindow.ForceCloseAll();
            DisplayChangeCoordinator.ResetForTests();
            Dispatcher.UIThread.RunJobs();
        }
    });

    [Fact]
    public void TheRetriesAreBoundedSoTheCardAlwaysAppears() => AvaloniaTestDispatcher.Run(() =>
    {
        EnsureApp();
        try
        {
            for (var i = 0; i < LockCardWindow.DeferMaxAttempts; i++)
            {
                DisplayChangeCoordinator.NotifyDisplayChange("test");   // changes keep firing
                LockCardWindow.ShowOnAllMonitors("obey", 1, strictMode: false, isTest: true);
                Assert.Empty(LockCardWindow.OpenCards);
            }
            DisplayChangeCoordinator.NotifyDisplayChange("test");
            LockCardWindow.ShowOnAllMonitors("obey", 1, strictMode: false, isTest: true);   // attempt 7 shows
            Assert.NotEmpty(LockCardWindow.OpenCards);
            Assert.False(LockCardWindow.HasDeferredShow);
        }
        finally
        {
            LockCardWindow.ForceCloseAll();
            DisplayChangeCoordinator.ResetForTests();
            Dispatcher.UIThread.RunJobs();
        }
    });

    [Fact]
    public Task StopEverythingCancelsADeferredCard() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        EnsureApp();
        try
        {
            DisplayChangeCoordinator.NotifyDisplayChange("test");
            LockCardWindow.ShowOnAllMonitors("obey", 1, strictMode: true, isTest: true);
            Assert.True(LockCardWindow.IsAnyOpen());

            LockCardWindow.ForceCloseAll();                    // panic / engine stop (WPF DismissAll :1259-1261)
            Assert.False(LockCardWindow.HasDeferredShow);
            Assert.False(LockCardWindow.IsAnyOpen());

            DisplayChangeCoordinator.ResetForTests();
            Assert.False(await WaitUntil(() => LockCardWindow.OpenCards.Count > 0, 1500));   // the card never pops up later
        }
        finally
        {
            LockCardWindow.ForceCloseAll();
            DisplayChangeCoordinator.ResetForTests();
            Dispatcher.UIThread.RunJobs();
        }
    });
}
