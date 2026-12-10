using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls.Leash;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Leash;
using ConditioningControlPanel.Services.UI;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

[Collection(RunsAloneCollection.Name)]
public sealed class LeashIncomingAskTests
{
    private const string First = "0123456789abcdef", Second = "fedcba9876543210";
    private static readonly DateTimeOffset At = DateTimeOffset.Parse("2026-09-28T12:00:00Z");

    private static JObject Block(params (string Id, string From)[] offers) => new()
    {
        ["me"] = null, ["holding"] = new JArray(), ["events"] = new JArray(),
        ["offers"] = new JArray(offers.Select(o => new JObject
        {
            ["id"] = o.Id, ["from"] = new JObject { ["id"] = o.From, ["name"] = o.From },
            ["at"] = At.ToString("o"), ["expires_at"] = At.AddDays(7).ToString("o"),
        })),
    };

    [Fact]
    public void IncomingOffersWaitForAVisibleOwnerThenShowOnceInOrderAndReportSeen() =>
        LeashGateCardTests.Run(false, (shell, launcher, _) =>
        {
            var seen = new List<string>();
            var svc = new LeashService(new LeashHeadTests.NoLeashWire(), () => "u_me", reportSeen: seen.Add);
            LeashHead.Service = svc;
            shell.RebindLeashAsks();
            try
            {
                svc.ApplyBlock(Block((First, "juno"), (Second, "vex")));
                Assert.Null(LeashAskWindow.Current); // Both windows are hidden.
                Assert.Empty(seen);
                launcher.Show();
                shell.RebindLeashAsks(); // The same two-second retry as the gate timer.
                var first = Assert.IsType<LeashAskWindow>(LeashAskWindow.Current);
                Assert.Same(launcher, first.Owner);
                Assert.Equal("leash-ask:juno", first.Card.Tag);
                Assert.Equal(new[] { First }, seen);
                svc.ApplyBlock(Block((First, "juno"), (Second, "vex"))); // A poll must not duplicate the queue.
                first.Card.Dismiss();
                Dispatcher.UIThread.RunJobs();
                var second = Assert.IsType<LeashAskWindow>(LeashAskWindow.Current);
                Assert.Equal("leash-ask:vex", second.Card.Tag);
                Assert.Equal(new[] { First, Second }, seen);
                second.Card.Dismiss();
                Dispatcher.UIThread.RunJobs();
                shell.RebindLeashAsks();
                Assert.Null(LeashAskWindow.Current);
            }
            finally
            {
                LeashHead.Service = null;
                shell.RebindLeashAsks();
                LeashAskWindow.CloseCurrent();
                Dispatcher.UIThread.RunJobs();
            }
        });

    [Fact]
    public void SignOutWhileAwayDropsTheQueuedOfferBeforeTheNextTickShowsIt() =>
        LeashGateCardTests.Run(false, (shell, launcher, _) =>
        {
            string? account = "u_me";
            var svc = new LeashService(new LeashHeadTests.NoLeashWire(), () => account);
            LeashHead.Service = svc;
            shell.RebindLeashAsks();
            try
            {
                svc.ApplyBlock(Block((First, "juno")));
                Assert.Null(LeashAskWindow.Current); // Queued: both windows are hidden.
                account = null;
                launcher.Show();
                shell.LeashGateTick();
                Dispatcher.UIThread.RunJobs();
                Assert.Null(LeashAskWindow.Current);
                Assert.Empty(svc.Snapshot.Offers);
            }
            finally
            {
                LeashHead.Service = null;
                shell.RebindLeashAsks();
                LeashAskWindow.CloseCurrent();
                Dispatcher.UIThread.RunJobs();
            }
        });

    [Fact]
    public void TwoShellsDoNotRequeueAnOfferAlreadyShownByAnotherShell() =>
        LeashGateCardTests.Run(false, (shell, launcher, _) =>
        {
            var seen = new List<string>();
            var stale = new MainShellWindow();
            var svc = new LeashService(new LeashHeadTests.NoLeashWire(), () => "u_me", reportSeen: seen.Add);
            LeashHead.Service = svc;
            shell.RebindLeashAsks();
            var other = new MainShellWindow();
            bool otherClosed = false;
            other.Closed += (_, _) => otherClosed = true;
            try
            {
                other.Show();
                other.Hide();
                launcher.Show();
                svc.ApplyBlock(Block((First, "juno"), (Second, "vex")));
                var first = Assert.IsType<LeashAskWindow>(LeashAskWindow.Current);
                Assert.Equal("leash-ask:juno", first.Card.Tag);
                first.Card.Dismiss();
                Dispatcher.UIThread.RunJobs();
                var second = Assert.IsType<LeashAskWindow>(LeashAskWindow.Current);
                Assert.Equal("leash-ask:vex", second.Card.Tag);
                second.Card.Dismiss();
                Dispatcher.UIThread.RunJobs();
                Assert.Null(LeashAskWindow.Current);
                stale.Show(); // A newly active shell must not ask the same offers again.
                stale.RebindLeashAsks();
                Dispatcher.UIThread.RunJobs();
                Assert.Null(LeashAskWindow.Current);
                Assert.Equal(new[] { First, Second }, seen);
            }
            finally
            {
                stale.Close();
                other.Close();
                LeashHead.Service = null;
                shell.RebindLeashAsks();
                LeashAskWindow.CloseCurrent();
                Dispatcher.UIThread.RunJobs();
            }
            Assert.True(otherClosed);
        });

    [Fact]
    public void AHiddenUnrelatedShellCannotReplayOffersOnTheLinkedLauncher() =>
        LeashGateCardTests.Run(false, (shell, launcher, _) =>
        {
            var other = new MainShellWindow();
            other.Show();
            other.Hide();
            try
            {
                var service = new LeashService(new LeashHeadTests.NoLeashWire(), () => "u_me");
                LeashHead.Service = service;
                shell.RebindLeashAsks();
                service.ApplyBlock(Block((First, "juno"), (Second, "vex")));
                launcher.Show();
                shell.RebindLeashAsks();
                LeashAskWindow.Current!.Card.Dismiss();
                Dispatcher.UIThread.RunJobs();
                LeashAskWindow.Current!.Card.Dismiss();
                Dispatcher.UIThread.RunJobs();
                Assert.Null(LeashAskWindow.Current);
                var fresh = new LeashService(new LeashHeadTests.NoLeashWire(), () => "u_me");
                fresh.ApplyBlock(Block((First, "juno"), (Second, "vex")));
                LeashHead.Service = fresh; // A new service makes the hidden shell queue offers it has not seen.
                other.RebindLeashAsks(); // Its delayed gate tick must not use another shell's launcher.
                Assert.Null(LeashAskWindow.Current);
            }
            finally
            {
                LeashHead.Service = null;
                other.MarkExitRequestedForTest();
                other.Close();
                shell.RebindLeashAsks();
                LeashAskWindow.CloseCurrent();
                Dispatcher.UIThread.RunJobs();
            }
        });

    [Fact]
    public void ReentrantRetryDuringOpeningKeepsOffersInOrder() =>
        LeashGateCardTests.Run(false, (shell, launcher, service) =>
        {
            var opened = new List<string>();
            bool retried = false;
            using var hook = Window.WindowOpenedEvent.AddClassHandler<LeashAskWindow>((w, _) =>
            {
                opened.Add((string)w.Card.Tag!);
                if (retried) return;
                retried = true;
                shell.RebindLeashAsks(); // A gate timer or snapshot can arrive while Show is opening.
            });
            try
            {
                service.ApplyBlock(Block((First, "juno"), (Second, "vex")));
                launcher.Show();
                shell.RebindLeashAsks();
                Assert.True(retried);
                Assert.Equal(new[] { "leash-ask:juno" }, opened);
                Assert.Equal("leash-ask:juno", LeashAskWindow.Current!.Card.Tag);
                LeashAskWindow.Current.Card.Dismiss();
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(new[] { "leash-ask:juno", "leash-ask:vex" }, opened);
                Assert.Equal("leash-ask:vex", LeashAskWindow.Current!.Card.Tag);
                LeashAskWindow.Current.Card.Dismiss();
                Dispatcher.UIThread.RunJobs();
                Assert.Null(LeashAskWindow.Current);
            }
            finally
            {
                LeashHead.Service = null;
                shell.RebindLeashAsks();
                LeashAskWindow.CloseCurrent();
                Dispatcher.UIThread.RunJobs();
            }
        });

    [Fact]
    public void NeverShownShellCannotReplayOffersFromTheActiveLauncher() =>
        LeashGateCardTests.Run(false, (shell, launcher, _) =>
        {
            var dormant = new MainShellWindow(); // A render-only shell was constructed, but never opened.
            var service = new LeashService(new LeashHeadTests.NoLeashWire(), () => "u_me");
            try
            {
                LeashHead.Service = service;
                shell.RebindLeashAsks();
                service.ApplyBlock(Block((First, "juno"), (Second, "vex")));
                launcher.Show();
                shell.RebindLeashAsks();
                Assert.Equal("leash-ask:juno", LeashAskWindow.Current!.Card.Tag);
                dormant.RebindLeashAsks(); // Simulate the dormant shell's two-second timer.
                LeashAskWindow.Current.Card.Dismiss();
                Dispatcher.UIThread.RunJobs();
                Assert.Equal("leash-ask:vex", LeashAskWindow.Current!.Card.Tag);
                LeashAskWindow.Current.Card.Dismiss();
                Dispatcher.UIThread.RunJobs();
                shell.RebindLeashAsks();
                Assert.Null(LeashAskWindow.Current);
            }
            finally
            {
                LeashHead.Service = null;
                shell.RebindLeashAsks();
                LeashAskWindow.CloseCurrent();
                dormant.Show(); // Ensure even the pre-fix window runs its Closed cleanup.
                dormant.Close();
                Dispatcher.UIThread.RunJobs();
            }
        });

    [Fact]
    public void UnopenedShellDoesNotQueueDuplicateIncomingOffers() =>
        LeashGateCardTests.Run(false, (shell, launcher, _) =>
        {
            var service = new LeashService(new LeashHeadTests.NoLeashWire(), () => "u_me");
            LeashHead.Service = service;
            shell.RebindLeashAsks();
            MainShellWindow? unopened = null;
            try
            {
                service.ApplyBlock(Block((First, "juno")));
                launcher.Show(); shell.RebindLeashAsks();
                var ask = Assert.IsType<LeashAskWindow>(LeashAskWindow.Current);
                Assert.Equal("leash-ask:juno", ask.Card.Tag);
                unopened = new MainShellWindow();
                ask.Card.Dismiss(); Dispatcher.UIThread.RunJobs();
                Assert.Null(LeashAskWindow.Current);
            }
            finally
            {
                unopened?.Close(); LeashHead.Service = null; shell.RebindLeashAsks();
                LeashAskWindow.CloseCurrent(); Dispatcher.UIThread.RunJobs();
            }
        });

    [Fact]
    public void ManualLookBeforeServiceRebindDoesNotReopenTheOffer() =>
        LeashGateCardTests.Run(false, (shell, _, _) =>
        {
            shell.Show();
            var service = new LeashService(new LeashHeadTests.NoLeashWire(), () => "u_me");
            service.ApplyBlock(Block((First, "juno")));
            LeashHead.Service = service;
            try
            {
                var ask = Assert.IsType<LeashAskWindow>(LeashAskWindow.Open(service.Snapshot.Offers.Single(), () => service, shell));
                shell.RebindLeashAsks();
                ask.Card.Dismiss(); Dispatcher.UIThread.RunJobs();
                Assert.Null(LeashAskWindow.Current);
            }
            finally
            {
                LeashHead.Service = null; shell.RebindLeashAsks();
                LeashAskWindow.CloseCurrent(); Dispatcher.UIThread.RunJobs();
            }
        });

    [Fact]
    public void WithdrawnOffersAndOldServiceCannotOpenAfterRebind() =>
        LeashGateCardTests.Run(false, (shell, _, oldService) =>
        {
            oldService.ApplyBlock(Block((First, "juno"), (Second, "vex")));
            oldService.ApplyBlock(Block((Second, "vex"))); // Juno withdrew while hidden.
            shell.Show();
            shell.RebindLeashAsks();
            try
            {
                Assert.Equal("leash-ask:vex", LeashAskWindow.Current!.Card.Tag);
                var replacement = new LeashService(new LeashHeadTests.NoLeashWire(), () => "u_me");
                LeashHead.Service = replacement;
                shell.RebindLeashAsks();
                LeashAskWindow.Current!.Card.Dismiss();
                Dispatcher.UIThread.RunJobs();
                oldService.ApplyBlock(Block((First, "juno")));
                Assert.Null(LeashAskWindow.Current);
                replacement.ApplyBlock(Block((First, "juno")));
                Assert.Equal("leash-ask:juno", LeashAskWindow.Current!.Card.Tag);
                Assert.Same(shell, LeashAskWindow.Current.Owner);
            }
            finally
            {
                LeashHead.Service = null;
                shell.RebindLeashAsks();
                LeashAskWindow.CloseCurrent();
                Dispatcher.UIThread.RunJobs();
            }
        });

    [Fact]
    public void QueuedOffersAreDiscardedWhenServiceIsRemoved() =>
        LeashGateCardTests.Run(false, (shell, _, service) =>
        {
            service.ApplyBlock(Block((First, "juno")));
            LeashHead.Service = null;
            shell.RebindLeashAsks();
            shell.Show();
            shell.RebindLeashAsks();
            Assert.Null(LeashAskWindow.Current);
        });

    [Fact]
    public void ManualLookBeforeServiceRebindDoesNotReopenTheSameOffer() =>
        LeashGateCardTests.Run(false, (shell, _, _) =>
        {
            var replacement = new LeashService(new LeashHeadTests.NoLeashWire(), () => "u_me");
            replacement.ApplyBlock(Block((First, "juno")));
            LeashHead.Service = replacement;
            shell.Show();
            try
            {
                var ask = LeashAskWindow.Open(replacement.Snapshot.Offers.Single(), () => replacement, shell)!;
                shell.RebindLeashAsks();
                ask.Card.Dismiss();
                Dispatcher.UIThread.RunJobs();
                Assert.Null(LeashAskWindow.Current);
            }
            finally
            {
                LeashHead.Service = null;
                shell.RebindLeashAsks();
                LeashAskWindow.CloseCurrent();
                Dispatcher.UIThread.RunJobs();
            }
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GateTimerPicksUpAReplacementServiceAndItsWaitingOffer(bool closeHidden) =>
        LeashGateCardTests.Run(false, (shell, _, _) =>
        {
            var replacement = new LeashService(new LeashHeadTests.NoLeashWire(), () => "u_me");
            replacement.ApplyBlock(Block((First, "juno")));
            var hidden = new MainShellWindow();
            hidden.Show();
            hidden.Hide();
            LeashHead.Service = replacement;
            hidden.RebindLeashAsks(); // An active, hidden shell queues the offer with no visible owner.
            if (closeHidden) hidden.Close();
            LeashHead.Service = null;
            shell.Show();
            try
            {
                Assert.Null(LeashAskWindow.Current);
                LeashHead.Service = replacement;
                // Pump the real two-second timer until it presents the offer, including a delayed tick.
                var deadline = System.Diagnostics.Stopwatch.StartNew();
                while (LeashAskWindow.Current == null && deadline.Elapsed < TimeSpan.FromSeconds(10))
                {
                    System.Threading.Thread.Sleep(10);
                    Dispatcher.UIThread.RunJobs();
                }
                var shown = Assert.IsType<LeashAskWindow>(LeashAskWindow.Current);
                Assert.Equal("leash-ask:juno", shown.Card.Tag);
                Assert.Same(shell, shown.Owner);
            }
            finally
            {
                hidden.Close();
                LeashHead.Service = null;
                shell.RebindLeashAsks();
                LeashAskWindow.CloseCurrent();
                Dispatcher.UIThread.RunJobs();
            }
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EscapeAfterServiceRebindDoesNotReopenManuallyViewedOffer(bool anotherWaiting) =>
        LeashGateCardTests.Run(false, (shell, _, _) =>
        {
            var replacement = new LeashService(new LeashHeadTests.NoLeashWire(), () => "u_me");
            replacement.ApplyBlock(anotherWaiting ? Block((First, "juno"), (Second, "vex")) : Block((First, "juno")));
            shell.Show();
            LeashHead.Service = null;
            shell.RebindLeashAsks(); // the shell has not yet bound the replacement
            LeashHead.Service = replacement;
            try
            {
                var offer = replacement.Snapshot.Offers.Single(o => o.From.Id == (anotherWaiting ? "vex" : "juno"));
                var manual = Assert.IsType<LeashAskWindow>(LeashAskWindow.Open(offer, () => replacement, shell));
                shell.RebindLeashAsks(); // the two-second timer catches up while Look is open
                Assert.Same(manual, LeashAskWindow.Current);
                manual.Card.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
                Dispatcher.UIThread.RunJobs();
                if (anotherWaiting)
                {
                    var next = Assert.IsType<LeashAskWindow>(LeashAskWindow.Current);
                    Assert.Equal("leash-ask:juno", next.Card.Tag);
                    next.Card.Dismiss();
                    Dispatcher.UIThread.RunJobs();
                }
                Assert.Null(LeashAskWindow.Current);
                Assert.Contains(replacement.Snapshot.Offers, o => o.Id == offer.Id); // Escape is not an answer
                var reopened = Assert.IsType<LeashAskWindow>(LeashAskWindow.Open(offer, () => replacement, shell));
                Assert.NotSame(manual, reopened); // Look can still open it deliberately
                reopened.Card.Dismiss();
                Dispatcher.UIThread.RunJobs();
                Assert.Null(LeashAskWindow.Current);
            }
            finally
            {
                LeashHead.Service = null;
                shell.RebindLeashAsks();
                LeashAskWindow.CloseCurrent();
                Dispatcher.UIThread.RunJobs();
            }
        });

    [Fact]
    public void ManualLookBeforeOfferSnapshotDoesNotReopenOnLaterPoll() =>
        LeashGateCardTests.Run(false, (shell, _, _) =>
        {
            var replacement = new LeashService(new LeashHeadTests.NoLeashWire(), () => "u_me");
            LeashHead.Service = replacement;
            shell.Show();
            shell.RebindLeashAsks(); // bound, but the offer has not reached its snapshot yet
            try
            {
                var offer = new LeashOffer(new LeashPerson("juno", "juno", null), At, At.AddDays(7)) { Id = First };
                var manual = Assert.IsType<LeashAskWindow>(LeashAskWindow.Open(offer, () => replacement, shell));
                replacement.ApplyBlock(Block((First, "juno")));
                Assert.Same(manual, LeashAskWindow.Current);
                manual.Card.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
                Dispatcher.UIThread.RunJobs();
                Assert.Null(LeashAskWindow.Current);
                Assert.Single(replacement.Snapshot.Offers);
            }
            finally
            {
                LeashHead.Service = null;
                shell.RebindLeashAsks();
                LeashAskWindow.CloseCurrent();
                Dispatcher.UIThread.RunJobs();
            }
        });

    [Fact]
    public void LookBeforeServiceRebindDoesNotRequeueTheShownOffer()
        => LeashGateCardTests.Run(false, (shell, _, _) =>
        {
            shell.Show();
            shell.RebindLeashAsks(); // Still bound to the old service.
            var replacement = new LeashService(new LeashHeadTests.NoLeashWire(), () => "u_me");
            replacement.ApplyBlock(Block((First, "juno"), (Second, "vex")));
            LeashHead.Service = replacement;
            try
            {
                var offer = replacement.Snapshot.Offers.Single(o => o.From.Id == "juno");
                var manual = LeashAskWindow.Open(offer, () => replacement, shell)!;
                shell.RebindLeashAsks(); // The timer sees the new snapshot while Look is open.
                manual.Card.Dismiss();
                Dispatcher.UIThread.RunJobs();
                Assert.Equal("leash-ask:vex", LeashAskWindow.Current!.Card.Tag);
                LeashAskWindow.Current.Card.Dismiss();
                Dispatcher.UIThread.RunJobs();
                shell.RebindLeashAsks();
                Assert.Null(LeashAskWindow.Current);
            }
            finally
            {
                LeashHead.Service = null;
                shell.RebindLeashAsks();
                LeashAskWindow.CloseCurrent();
                Dispatcher.UIThread.RunJobs();
            }
        });

    [Fact]
    public void LookBeforeSnapshotDoesNotRequeueTheShownOffer()
        => LeashGateCardTests.Run(false, (shell, _, service) =>
        {
            shell.Show();
            shell.RebindLeashAsks();
            var source = new LeashService(new LeashHeadTests.NoLeashWire(), () => "u_me");
            source.ApplyBlock(Block((First, "juno")));
            try
            {
                var manual = LeashAskWindow.Open(source.Snapshot.Offers.Single(), () => service, shell)!;
                service.ApplyBlock(Block((First, "juno"), (Second, "vex")));
                manual.Card.Dismiss();
                Dispatcher.UIThread.RunJobs();
                Assert.Equal("leash-ask:vex", LeashAskWindow.Current!.Card.Tag);
                LeashAskWindow.Current.Card.Dismiss();
                Dispatcher.UIThread.RunJobs();
                Assert.Null(LeashAskWindow.Current);
            }
            finally
            {
                service.ApplyBlock(Block());
                LeashAskWindow.CloseCurrent();
                Dispatcher.UIThread.RunJobs();
            }
        });

    [Fact]
    public void LookConsumesItsQueuedOfferAndEscapeAdvancesToTheOtherOffer() =>
        LeashGateCardTests.Run(false, (shell, _, service) =>
        {
            service.ApplyBlock(Block((First, "juno"), (Second, "vex"))); // Both windows are hidden.
            shell.Show();
            shell.ShowTab("leash");
            var page = shell.Named<LeashTabView>("LeashTab")!;
            try
            {
                var row = page.GetLogicalDescendants().OfType<Border>().Single(c => c.Tag as string == "leash-offer-row:vex");
                var look = row.GetLogicalDescendants().OfType<Button>().Single(c => c.Tag as string == "leash-offer-look");
                LeashGateCardTests.Click(look);
                var manual = Assert.IsType<LeashAskWindow>(LeashAskWindow.Current);
                Assert.Equal("leash-ask:vex", manual.Card.Tag);
                manual.Card.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
                Dispatcher.UIThread.RunJobs();
                var next = Assert.IsType<LeashAskWindow>(LeashAskWindow.Current);
                Assert.Equal("leash-ask:juno", next.Card.Tag); // The other offer still waits.
                next.Card.Dismiss();
                Dispatcher.UIThread.RunJobs();
                Assert.Null(LeashAskWindow.Current); // The offer opened by Look must not return.
                Assert.Contains(page.GetLogicalDescendants().OfType<Border>(), c => c.Tag as string == "leash-offer-row:vex");
            }
            finally
            {
                service.ApplyBlock(Block());
                LeashAskWindow.CloseCurrent();
                Dispatcher.UIThread.RunJobs();
            }
        });

    [Theory]
    [InlineData("wayland-test", null)]
    [InlineData(null, "wayland")]
    public void WaylandWithoutPortalShowsTheAvailableCutButtonOnTheOwnCard(string? display, string? session) =>
        LeashGateCardTests.Run(true, (shell, _, service) =>
        {
            var old = Environment.GetEnvironmentVariable("WAYLAND_DISPLAY");
            var oldSession = Environment.GetEnvironmentVariable("XDG_SESSION_TYPE");
            try
            {
                Environment.SetEnvironmentVariable("WAYLAND_DISPLAY", display);
                Environment.SetEnvironmentVariable("XDG_SESSION_TYPE", session);
                Assert.False(PortalPanicShortcut.IsBound);
                shell.Show();
                shell.ShowTab("leash");
                var page = shell.Named<LeashTabView>("LeashTab")!;
                var hint = page.GetLogicalDescendants().OfType<TextBlock>().Single(t => t.Tag as string == "leash-self-hold");
                var expected = OperatingSystem.IsLinux() ? Loc.Get("leash_self_cut_wayland")
                    : Loc.GetF("leash_self_hold_hint", LeashHoldToCut.KeyLabel(CoreSettings.Current.PanicKey));
                Assert.Equal(expected.ToUpperInvariant(), hint.Text);   // WPF LeashLook.Caption upper-cases (LeashSelfCard.cs:220)
                Assert.NotEqual("leash_self_cut_wayland", hint.Text);
                var cut = page.GetLogicalDescendants().OfType<Button>().Single(b => b.Tag as string == "leash-cut");
                LeashGateCardTests.Click(cut);
                Assert.Null(service.Snapshot.Me);
            }
            finally
            {
                Environment.SetEnvironmentVariable("WAYLAND_DISPLAY", old);
                Environment.SetEnvironmentVariable("XDG_SESSION_TYPE", oldSession);
            }
        });

    [Theory]
    [InlineData("wayland-test", null)]
    [InlineData(null, "wayland")]
    public void WaylandWithoutPortalExplainsTheAvailableCutRouteBeforeAccepting(string? display, string? session) =>
        LeashGateCardTests.Run(false, (_, _, _) =>
        {
            var old = Environment.GetEnvironmentVariable("WAYLAND_DISPLAY");
            var oldSession = Environment.GetEnvironmentVariable("XDG_SESSION_TYPE");
            try
            {
                Environment.SetEnvironmentVariable("WAYLAND_DISPLAY", display);
                Environment.SetEnvironmentVariable("XDG_SESSION_TYPE", session);
                Assert.False(PortalPanicShortcut.IsBound);
                var card = new LeashAskCard();
                var line = card.GetLogicalDescendants().OfType<Grid>().Single(c => c.Tag as string == "leash-explain-line:cut");
                var text = line.Children.OfType<TextBlock>().Single().Text;
                var expected = OperatingSystem.IsLinux() ? Loc.GetF("leash_explain_cut_wayland", Loc.Get("nav_tab_leash"))
                    : Loc.GetF("leash_explain_leashed_cut", LeashHoldToCut.KeyLabel(CoreSettings.Current.PanicKey));
                Assert.Equal(expected, text);
                Assert.NotEqual("leash_explain_cut_wayland", text);
            }
            finally
            {
                Environment.SetEnvironmentVariable("WAYLAND_DISPLAY", old);
                Environment.SetEnvironmentVariable("XDG_SESSION_TYPE", oldSession);
            }
        });

    [Theory]
    [InlineData("en")]
    [InlineData("zh-CN")]
    [InlineData("ja")]
    [InlineData("ko")]
    [InlineData("es")]
    [InlineData("pt-BR")]
    [InlineData("fr")]
    [InlineData("it")]
    [InlineData("de")]
    [InlineData("ru")]
    public void WaylandAskNamesTheActualNavigationTabInEveryLanguage(string language) =>
        AvaloniaTestDispatcher.Run(() =>
        {
            var loc = LocalizationManager.Instance;
            var oldLanguage = loc.CurrentLanguage;
            var display = Environment.GetEnvironmentVariable("WAYLAND_DISPLAY");
            var session = Environment.GetEnvironmentVariable("XDG_SESSION_TYPE");
            try
            {
                Environment.SetEnvironmentVariable("WAYLAND_DISPLAY", "wayland-test");
                Environment.SetEnvironmentVariable("XDG_SESSION_TYPE", null);
                loc.SetLanguage(language);
                var tab = NavSections.Find(NavSections.Social)!.Tabs.Single(t => t.Key == "leash");
                Assert.Equal("nav_tab_leash", tab.LabelKey);
                var label = Loc.Get(tab.LabelKey);
                Assert.NotEqual(tab.LabelKey, label);
                Assert.Contains("{0}", Loc.Get("leash_explain_cut_wayland"));
                var waylandText = Loc.GetF("leash_explain_cut_wayland", label);
                Assert.Contains(label, waylandText);
                var card = new LeashAskCard();
                var line = card.GetLogicalDescendants().OfType<Grid>().Single(c => c.Tag as string == "leash-explain-line:cut");
                var expected = OperatingSystem.IsLinux() ? waylandText
                    : Loc.GetF("leash_explain_leashed_cut", LeashHoldToCut.KeyLabel(CoreSettings.Current.PanicKey));
                Assert.Equal(expected, line.Children.OfType<TextBlock>().Single().Text);
            }
            finally
            {
                Environment.SetEnvironmentVariable("WAYLAND_DISPLAY", display);
                Environment.SetEnvironmentVariable("XDG_SESSION_TYPE", session);
                loc.SetLanguage(oldLanguage);
            }
        });

    [Theory]
    [InlineData("Escape", "Esc")]
    [InlineData("F10", "F10")]
    public void OwnCardShowsTheConfiguredHoldToCutKey(string key, string label) =>
        LeashGateCardTests.Run(true, (shell, _, _) =>
        {
            var display = Environment.GetEnvironmentVariable("WAYLAND_DISPLAY");
            var session = Environment.GetEnvironmentVariable("XDG_SESSION_TYPE");
            try
            {
                Environment.SetEnvironmentVariable("WAYLAND_DISPLAY", null);
                Environment.SetEnvironmentVariable("XDG_SESSION_TYPE", null);
                CoreSettings.Current.PanicKey = key;
                shell.ShowTab("leash");
                var page = shell.Named<LeashTabView>("LeashTab")!;
                var hint = page.GetLogicalDescendants().OfType<TextBlock>().Single(t => t.Tag as string == "leash-self-hold");
                Assert.Equal(Loc.GetF("leash_self_hold_hint", label).ToUpperInvariant(), hint.Text);   // WPF LeashLook.Caption upper-cases
            }
            finally
            {
                Environment.SetEnvironmentVariable("WAYLAND_DISPLAY", display);
                Environment.SetEnvironmentVariable("XDG_SESSION_TYPE", session);
            }
        });
}
