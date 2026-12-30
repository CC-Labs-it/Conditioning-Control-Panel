using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls.Leash;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Preview bug 41 (ccp-bugs #1881): the bouncing text raised the shared effect window over an open lock card
/// every 0.5 s and only the 5 s forced pass raised the card back, so the card flashed. Every raise now ends with the
/// protected surfaces (lock cards, then the leash hold ring, then Lockdown's emergency exit) back on top.</summary>
public sealed class LockCardKeptOnTopTests
{
    private static void EnsureApp()
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
    }

    private static Window Shown(bool topmost = true)
    {
        var w = new Window { Width = 40, Height = 30, Topmost = topmost, ShowActivated = false };
        w.Show();
        return w;
    }

    [Fact]
    public Task An_effect_raise_ends_with_the_card_then_the_exit_on_top() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        var (prevKept, prevObserve) = (X11Overlay.KeptOnTop, X11Overlay.RaiseRequestedForTests);
        Window effect = Shown(), card = Shown(), exit = Shown(), hidden = Shown(), plain = Shown(topmost: false);
        hidden.Hide();
        var raised = new List<TopLevel>();
        try
        {
            X11Overlay.RaiseRequestedForTests = raised.Add;
            X11Overlay.KeptOnTop = () => new TopLevel[] { card, hidden, plain, exit };

            X11Overlay.Raise(effect);
            Assert.Equal(new TopLevel[] { effect, card, exit }, raised);   // never a hidden or non-topmost surface

            raised.Clear();
            X11Overlay.Raise(exit);                                        // the exit itself: nothing lifted over it
            Assert.Equal(new TopLevel[] { exit }, raised);

            raised.Clear();
            X11Overlay.Raise(card);
            Assert.Equal(new TopLevel[] { card }, raised);

            raised.Clear();
            X11Overlay.KeptOnTop = () => Array.Empty<TopLevel>();          // no card open: one raise, as before
            X11Overlay.Raise(effect);
            Assert.Equal(new TopLevel[] { effect }, raised);
        }
        finally
        {
            (X11Overlay.KeptOnTop, X11Overlay.RaiseRequestedForTests) = (prevKept, prevObserve);
            foreach (var w in new[] { effect, card, exit, hidden, plain }) w.Close();
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task The_bouncing_text_stage_raise_and_a_fresh_stage_leave_the_card_on_top() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        var prev = (X11Overlay.KeptOnTop, X11Overlay.RaiseRequestedForTests, SharedOverlayHost.Configure,
            SharedOverlayHost.LiveVideos, SharedOverlayHost.HeldRound, SharedOverlayHost.StagePlaced);
        var card = Shown();
        Window? stage = null;
        SharedOverlayHost.Lease? lease = null;
        var raised = new List<TopLevel>();
        try
        {
            X11Overlay.RaiseRequestedForTests = raised.Add;
            X11Overlay.KeptOnTop = () => new TopLevel[] { card };
            SharedOverlayHost.Configure = (w, b) => { stage = w; w.Width = 300; w.Height = 200; return true; };
            SharedOverlayHost.LiveVideos = () => Array.Empty<Window>();
            SharedOverlayHost.HeldRound = () => Array.Empty<Window>();
            SharedOverlayHost.StagePlaced = () => { };

            // A fresh stage maps on top without a raise: the card goes back over it at once.
            lease = SharedOverlayHost.Acquire(new PixelRect(9001, 9001, 300, 200), syncTint: false);
            Assert.NotNull(lease);
            Assert.NotNull(stage);
            Assert.Same(card, raised.Last());

            // BouncingTextOverlay.RaiseAll's 0.5 s path (RaiseStage -> Lease.Raise -> Seat): the card ends on top.
            raised.Clear();
            lease!.Raise(syncTint: false);
            Assert.Contains(stage!, raised);
            Assert.Same(card, raised.Last());
            Assert.True(raised.IndexOf(stage!) < raised.LastIndexOf(card));

            // The 5 s recovery timer's path too.
            raised.Clear();
            SharedOverlayHost.RecoverPinnedStages();
            Assert.Same(card, raised.Last());
        }
        finally
        {
            lease?.Dispose();
            (X11Overlay.KeptOnTop, X11Overlay.RaiseRequestedForTests, SharedOverlayHost.Configure,
                SharedOverlayHost.LiveVideos, SharedOverlayHost.HeldRound, SharedOverlayHost.StagePlaced) = prev;
            card.Close();
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task RaiseAboveVideosLiftsCardAboveVideoWhileKeepingEmergencyExitOnTop() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        var prevRaise = LockCardWindow.RaiseCardWindowForTests;
        var prevQuery = ScreenList.QueryOverride;
        var raised = new List<Window>();
        using var lockdown = new LockdownService();
        LockCardWindow.RaiseCardWindowForTests = raised.Add;
        try
        {
            LockCardWindow.ShowOnAllMonitors("obey", 1, strictMode: false, isTest: true);
            var primary = LockCardWindow.Primary!;
            LeashHoldRing.ShowHeld(TimeSpan.FromSeconds(2));
            var ring = LeashHoldRing.Current!;
            lockdown.Activate(TimeSpan.FromMinutes(10));
            EmergencyExitWindow.Open(null, lockdown);
            var exit = EmergencyExitWindow.Current!;
            exit.Topmost = true;
            Dispatcher.UIThread.RunJobs();

            raised.Clear();
            primary.RaiseAboveVideos();

            Assert.Equal(new Window[] { primary, ring, exit }, raised);
        }
        finally
        {
            EmergencyExitWindow.Current?.Close();
            lockdown.Deactivate();
            LeashHoldRing.Dismiss();
            LockCardWindow.ForceCloseAll();
            LockCardWindow.RaiseCardWindowForTests = prevRaise;
            ScreenList.QueryOverride = prevQuery;
        }
        return Task.CompletedTask;
    });
}
