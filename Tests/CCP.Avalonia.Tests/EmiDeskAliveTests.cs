using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Controls;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk;
using ConditioningControlPanel.Services.EmiDesk;
using Xunit;

namespace CCP.Avalonia.Tests;

public class EmiDeskAliveTests
{
    [Fact]
    public Task GazeFollowsPointerYieldsToChainAndResetsOnHide() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var desk = new EmiDeskWindow { AliveWaylandOverride = false };
        try
        {
            desk.Show(); Dispatcher.UIThread.RunJobs();
            var body = desk.BodyScreenRect;
            desk.AlivePointer = () => new PixelPoint((int)(body.X - 200), (int)(body.Y + body.Height / 2));
            desk.PollGaze();
            double lean = desk.AliveGazeX;
            Assert.True(lean < 0);
            Assert.True(Math.Abs(lean) <= EmiAlive.GazeMaxDip * EmiAlive.GazeScale(desk.BodyWidth));
            desk.AlivePointer = () => null;
            desk.PollGaze();
            Assert.Equal(EmiAlive.Ease(lean, 0, EmiAlive.GazeEasePerPoll), desk.AliveGazeX, 8);
            desk.AlivePointer = () => new PixelPoint((int)(body.X - 200), (int)body.Y);
            desk.PlayChain("glance");
            desk.PollGaze();
            Assert.True(Math.Abs(desk.AliveGazeX) < Math.Abs(lean));
            desk.Hide(); Dispatcher.UIThread.RunJobs();
            Assert.Equal(0, desk.AliveGazeX);
        }
        finally { desk.ShutDown(); }
        return Task.CompletedTask;
    });
    [Fact]
    public Task WaylandSurfacePointerOverridesStaleGlobalAndExpiresOnExit() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var desk = new EmiDeskWindow { AliveWaylandOverride = true, AliveX11Override = true };
        try
        {
            desk.Show(); Dispatcher.UIThread.RunJobs();
            var body = desk.FindControl<Grid>("BodyRoot")!;
            var stale = desk.BodyScreenRect;
            desk.AliveXPointer = () => (new PixelPoint((int)(stale.Right + 300), (int)stale.Y), false);
            var left = body.TranslatePoint(new Point(body.Bounds.Width * .2, body.Bounds.Height * .4), desk)!.Value;
            desk.MouseMove(left); Dispatcher.UIThread.RunJobs();
            desk.CancelChain(); // clear any approach perk from surface entry before measuring gaze exit
            desk.PollGaze();
            Assert.True(desk.AliveGazeX < 0);
            desk.CancelChain();
            desk.MouseMove(new Point(-100, -100)); Dispatcher.UIThread.RunJobs();
            var before = desk.AliveGazeX;
            desk.PollGaze();
            // With no chain, accepting the stale X position would lean the other way.
            Assert.Equal(EmiAlive.Ease(before, 0, EmiAlive.GazeEasePerPoll), desk.AliveGazeX, 8);
            before = desk.AliveGazeX;
            desk.PlayChain("glance");
            Assert.True(desk.ChainLive);
            desk.PollGaze();
            Assert.Equal(EmiAlive.Ease(before, 0, EmiAlive.GazeEasePerPoll), desk.AliveGazeX, 8);
            desk.Hide(); desk.Show(); Dispatcher.UIThread.RunJobs();
            desk.PollGaze();
            Assert.Equal(0, desk.AliveGazeX); // a previous surface position cannot survive hide
        }
        finally { desk.ShutDown(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task WaylandAcceptsConfirmedXPointerOnlyForX11Desk() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var desk = new EmiDeskWindow { AliveWaylandOverride = true, AliveX11Override = true };
        try
        {
            desk.Show(); Dispatcher.UIThread.RunJobs();
            var body = desk.BodyScreenRect;
            desk.AliveXPointer = () => (new PixelPoint((int)(body.X - 200), (int)body.Y), true);
            desk.PollGaze();
            Assert.True(desk.AliveGazeX < 0);
            desk.Hide(); desk.Show(); Dispatcher.UIThread.RunJobs();
            desk.AliveX11Override = false;
            desk.PollGaze();
            Assert.Equal(0, desk.AliveGazeX); // native Wayland has no comparable screen origin
            desk.AliveX11Override = true;
            desk.AliveXPointer = () => null;
            desk.PollGaze();
            Assert.Equal(0, desk.AliveGazeX);
        }
        finally { desk.ShutDown(); }
        return Task.CompletedTask;
    });

    private static EmiDeskWindow ShowDesk(out Rect body)
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var desk = new EmiDeskWindow { AliveWaylandOverride = false, AlivePointer = () => null };
        desk.Show(); Dispatcher.UIThread.RunJobs();
        desk.FidgetDue = desk.StretchDue = DateTime.MaxValue;
        body = desk.BodyScreenRect;
        return desk;
    }

    [Fact]
    public Task SlowApproachPerksRespectsCooldownAndFastApproachGlances() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var now = new DateTime(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);
        var desk = ShowDesk(out var body);
        desk.AliveUtcNow = () => now;
        void Step(PixelPoint? p, int ms) { now = now.AddMilliseconds(ms); desk.AlivePointer = () => p; desk.PollGaze(); }
        try
        {
            var far = new PixelPoint((int)(body.X - 240), (int)(body.Y + body.Height / 2));
            var near = new PixelPoint((int)(body.X - 60), (int)(body.Y + body.Height / 2));
            Step(far, 0);
            Assert.False(desk.ChainLive);

            // Slow approach (180 DIP / 1000 ms = 0.18 DIP/ms <= 1.2) plays PerkChain.
            Step(near, 1000);
            Assert.Equal("perk", desk.ChainPlayer.Current?.Id);
            Assert.Equal(EmiAlive.PerkFace, desk.Face);
            desk.ChainPlayer.ElapsePendingHold();

            // Inside 30 s cooldown stays quiet, even across hide/show (WPF Alive.cs:155-184).
            Step(far, 5000);
            desk.Hide(); desk.Show(); Dispatcher.UIThread.RunJobs();
            desk.FidgetDue = desk.StretchDue = DateTime.MaxValue;
            Step(near, 10000);
            Assert.False(desk.ChainLive);

            // After 30 s cooldown, fast approach (180 DIP / 100 ms = 1.8 DIP/ms > 1.2) plays glance.
            Step(far, 20000);
            Step(near, 100);
            Assert.Equal("glance", desk.ChainPlayer.Current?.Id);
        }
        finally { desk.ShutDown(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task ApproachYieldsToSafetyHoldAskAndChain() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        using var scope = new EmiTestScope();
        var now = new DateTime(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);
        var desk = ShowDesk(out var body);
        desk.AliveUtcNow = () => now;
        void Step(PixelPoint? p, int ms) { now = now.AddMilliseconds(ms); desk.AlivePointer = () => p; desk.PollGaze(); }
        try
        {
            var far = new PixelPoint((int)(body.X - 240), (int)(body.Y + body.Height / 2));
            var near = new PixelPoint((int)(body.X - 60), (int)(body.Y + body.Height / 2));
            Step(far, 0);

            // Safety hold suppresses perk and still stamps 30 s cooldown (WPF Alive.cs:283,377-379).
            EmiLineEngine.Instance.Draw("intakeRunning");
            Assert.True(EmiLineEngine.Instance.HoldActive);
            Step(near, 500);
            Assert.False(desk.ChainLive);

            EmiLineEngine.Instance.ResetForTests();
            Assert.False(EmiLineEngine.Instance.HoldActive);
            Step(far, 1000); Step(near, 1000);
            Assert.False(desk.ChainLive);

            // After cooldown with hold clear, approach perks.
            Step(far, 31000); Step(near, 500);
            Assert.Equal("perk", desk.ChainPlayer.Current?.Id);
            desk.CancelChain();

            // AskLive suppresses perk.
            var reply = new LineDraw("r", "p", "", "^_^", null, 1, false, 0);
            desk.ShowAsk(new AskDraw("a", "m", "q?", "^_^", new[] { "yes", "no" }, reply, reply, "", null),
                EmiLineEngine.Instance);
            Assert.True(desk.AskLive);
            Step(far, 31000); Step(near, 500);
            Assert.False(desk.ChainLive);
            desk.CancelAsk();

            // Active chain is not replaced by approach.
            Step(far, 31000);
            desk.PlayChain("wake");
            Step(near, 500);
            Assert.Equal("wake", desk.ChainPlayer.Current?.Id);
        }
        finally { desk.ShutDown(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task HoverLingerPlaysExpectantThenLookAwayResetsOnLeaveAndYieldsToPat() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        using var scope = new EmiTestScope();
        var now = new DateTime(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);
        var desk = ShowDesk(out var body);
        desk.AliveUtcNow = () => now;
        void Step(PixelPoint? p, int ms) { now = now.AddMilliseconds(ms); desk.AlivePointer = () => p; desk.PollGaze(); }
        try
        {
            var onBody = new PixelPoint((int)(body.X + body.Width / 2), (int)(body.Y + body.Height / 2));
            Step(onBody, 0);
            desk.CancelChain(); // clear initial approach perk

            Step(onBody, 1900);
            Assert.False(desk.ChainLive);
            Step(onBody, 100); // 2000 ms -> LingerChain
            Assert.Equal("linger", desk.ChainPlayer.Current?.Id);
            Assert.Equal(EmiAlive.LingerFace, desk.Face);
            desk.ChainPlayer.ElapsePendingHold();

            Step(onBody, 2000); // 4000 ms -> LingerAwayChain
            Assert.Equal("lingerAway", desk.ChainPlayer.Current?.Id);
            Assert.Equal(EmiAlive.LingerAwayFace, desk.Face);
            desk.ChainPlayer.ElapsePendingHold();

            // Null cursor (Wayland pointer exit) resets linger; first pat arms cooldown so second pat exercises NoteAlivePoke.
            Step(null, 200);
            desk.PetFromClick(); desk.CancelChain();
            int petsBefore = EmiState.Current.PetsTotal;

            Step(onBody, 200); desk.CancelChain();
            Step(onBody, 2000);
            Assert.Equal("linger", desk.ChainPlayer.Current?.Id);
            desk.ChainPlayer.ElapsePendingHold();

            desk.PetFromClick(); desk.CancelChain();
            Assert.Equal(petsBefore, EmiState.Current.PetsTotal);
            Step(onBody, 2000);
            Assert.False(desk.ChainLive);
        }
        finally { desk.ShutDown(); }
        return Task.CompletedTask;
    });
}
