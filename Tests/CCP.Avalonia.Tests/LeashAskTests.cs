using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using ConditioningControlPanel.Models;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Views.Controls.Leash;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Leash;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF LeashDrawerSection offer row -> LeashSurfaces.ShowAsk -> LeashAskCard, from the Leash page.</summary>
[Collection(RunsAloneCollection.Name)]
public sealed class LeashAskTests
{
    private const string OfferId = "0123456789abcdef";
    private sealed class FrozenClock : TimeProvider
    {
        public override long GetTimestamp() => 0;
    }

    private sealed class Wire : ILeashApi
    {
        public readonly List<(string Op, JObject Body)> Calls = new();
        public JObject Reply = new() { ["ok"] = true, ["status"] = "on" };
        public Task<JObject?> CallAsync(string op, JObject body, CancellationToken ct = default)
        {
            Calls.Add((op, (JObject)body.DeepClone()));
            return Task.FromResult<JObject?>(op == "answer" ? Reply : new JObject { ["ok"] = true });
        }
    }

    private static void Run(Action<MainShellWindow, LeashTabView, Wire, List<string>> body) =>
        AvaloniaTestDispatcher.Run(() =>
        {
            if (Application.Current is null)
                global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
            LeashGateCardTests.Run(false, (shell, _, _) =>
            {
                var wire = new Wire();
                var seen = new List<string>();
                var svc = new LeashService(wire, () => "u_me", cutSafety: () => { }, reportSeen: seen.Add);
                var at = DateTimeOffset.UtcNow.AddMinutes(-5);
                svc.ApplyBlock(new JObject
                {
                    ["me"] = null, ["holding"] = new JArray(), ["events"] = new JArray(),
                    ["offers"] = new JArray { new JObject
                    {
                        ["id"] = OfferId, ["from"] = new JObject { ["id"] = "u_juno", ["name"] = "Juno", ["avatar"] = null },
                        ["at"] = at.ToString("o"), ["expires_at"] = at.AddDays(7).ToString("o"),
                    } },
                });
                LeashHead.Service = svc;
                shell.RebindLeashAsks(); // The shell was built with the gate test's service.
                CoreSettings.Current.LeashIntroSeenLeashed = false;
                var display = Environment.GetEnvironmentVariable("WAYLAND_DISPLAY");
                var session = Environment.GetEnvironmentVariable("XDG_SESSION_TYPE");
                try
                {
                    Environment.SetEnvironmentVariable("WAYLAND_DISPLAY", null);
                    Environment.SetEnvironmentVariable("XDG_SESSION_TYPE", null);
                    shell.Show(); shell.ShowTab("leash"); Dispatcher.UIThread.RunJobs();
                    body(shell, shell.Named<LeashTabView>("LeashTab")!, wire, seen);
                }
                finally
                {
                    Environment.SetEnvironmentVariable("WAYLAND_DISPLAY", display);
                    Environment.SetEnvironmentVariable("XDG_SESSION_TYPE", session);
                    LeashAskWindow.CloseCurrent();
                }
            });
        });

    private static T Tagged<T>(Control root, string tag) where T : Control =>
        root.GetLogicalDescendants().OfType<T>().Single(c => c.Tag as string == tag);

    [Fact] // WPF LeashDrawerSection.cs:175,183 and LeashLook.cs:55,64-100.
    public void OfferRowShowsTheSendersLookAndGoldButton() =>
        Run((_, page, _, _) =>
        {
            var avatarId = ConditioningControlPanel.Services.ShopCosmeticsRegistry.Avatars.First().Id;
            var frameId = ConditioningControlPanel.Services.ShopCosmeticsRegistry.Frames.First().Id;
            Assert.NotNull(ModArt.AvatarPreset(avatarId));
            Assert.NotNull(ModArt.ShopFrame(frameId));
            var at = DateTimeOffset.UtcNow;
            var svc = Assert.IsType<LeashService>(LeashHead.Service);
            var payload = new JObject
            {
                ["me"] = null, ["holding"] = new JArray(), ["events"] = new JArray(),
                ["offers"] = new JArray { new JObject
                {
                    ["id"] = OfferId, ["from"] = new JObject { ["id"] = "u_juno", ["name"] = "Juno", ["avatar"] = null,
                        ["cosmetics"] = new JObject { ["avatar_id"] = avatarId, ["frame_id"] = frameId } },
                    ["at"] = at.ToString("o"), ["expires_at"] = at.AddDays(7).ToString("o"),
                } },
            };
            svc.ApplyBlock(payload);
            var row = Tagged<Border>(page, "leash-offer-row:u_juno");
            Assert.Contains(row.GetLogicalDescendants().OfType<Image>(), image => image.Tag as string == "friends-frame");
            Assert.Contains(row.GetLogicalDescendants().OfType<Border>(), disc => disc.Background is ImageBrush);
            var button = Tagged<Button>(row, "leash-offer-look");
            var brush = Assert.IsAssignableFrom<ILinearGradientBrush>(button.Background);
            Assert.Equal(Color.Parse("#FFE3A0"), brush.GradientStops[0].Color);
            Assert.Equal(Color.Parse("#FFCF6B"), brush.GradientStops[1].Color);
            Assert.Equal(Color.Parse("#33FFFFFF"), Assert.IsAssignableFrom<ISolidColorBrush>(button.BorderBrush).Color);
            var glow = Tagged<Border>(row, "leash-offer-look-glow");
            Assert.Same(button.Parent, glow.Parent);
            Assert.False(glow.IsHitTestVisible);
            Assert.Null(button.Effect);
            Assert.Equal(1, glow.BoxShadow.Count);
            Assert.Equal(Color.FromArgb(89, 0xFF, 0xCF, 0x6B), glow.BoxShadow[0].Color);
            Assert.Equal(12, glow.BoxShadow[0].Blur);
            Assert.Equal(0, glow.BoxShadow[0].OffsetX);
            Assert.Equal(0, glow.BoxShadow[0].OffsetY);
            // WPF reserves the disc for a supplied photo, even if it has not loaded.
            var oldFetch = ConditioningControlPanel.Avalonia.Views.Overlays.KnockCard.FetchPicture;
            ConditioningControlPanel.Avalonia.Views.Overlays.KnockCard.FetchPicture =
                _ => Task.FromException<byte[]>(new InvalidOperationException("offline"));
            try
            {
                payload["offers"]![0]!["from"]!["avatar"] = "/picture.png";
                svc.ApplyBlock(payload);
                row = Tagged<Border>(page, "leash-offer-row:u_juno");
                Assert.Contains(row.GetLogicalDescendants().OfType<Image>(), image => image.Tag as string == "friends-frame");
                Assert.DoesNotContain(row.GetLogicalDescendants().OfType<Border>(), disc => disc.Background is ImageBrush);
            }
            finally { ConditioningControlPanel.Avalonia.Views.Overlays.KnockCard.FetchPicture = oldFetch; }
        });

    [Fact]
    public void AskAndSnapUseChunkyGradientsAndMintCutRecap() =>
        Run((shell, page, wire, seen) =>
        {
            var ask = new LeashAskCard();
            var snap = new LeashSnapCard();
            static void Gradient(IBrush? background, string top, string bottom)
            {
                var brush = Assert.IsAssignableFrom<ILinearGradientBrush>(background);
                Assert.Equal(Color.Parse(top), brush.GradientStops[0].Color);
                Assert.Equal(Color.Parse(bottom), brush.GradientStops[1].Color);
            }
            Gradient(Tagged<Button>(ask, "leash-ask-no").Background, "#2E2046", "#261A3C");
            Gradient(Tagged<Button>(ask, "leash-ask-yes").Background, "#FFE3A0", "#FFCF6B");
            Gradient(Tagged<Button>(snap, "leash-snap-ok").Background, "#FF8CC6", "#FF5FB4");
            var cut = Tagged<Border>(snap, "leash-snap-leashed");
            Gradient(cut.Background, "#1F3A33", "#172A26");
            Assert.Equal(Color.Parse("#285D4F"), Assert.IsAssignableFrom<ISolidColorBrush>(cut.BorderBrush).Color);
            Assert.Equal(new Thickness(1), cut.BorderThickness);
            // Lane y46 (z18 note), WPF LeashSnapCard.cs:59-62: the chain is centred in its clip, 6 px either side.
            var chain = Tagged<Canvas>(snap, "leash-snap-chain");
            Assert.Equal(new Thickness(6, 0, 6, 0), chain.Margin);
            Assert.Equal(global::Avalonia.Layout.HorizontalAlignment.Center, chain.HorizontalAlignment);
            Assert.Equal(global::Avalonia.Layout.VerticalAlignment.Center, chain.VerticalAlignment);
            if (FriendsDrawerStills.Dir != null)
            {
                var sw = new Window { Width = 420, SizeToContent = SizeToContent.Height, Content = snap, Background = new SolidColorBrush(Color.FromRgb(0x14, 0x0C, 0x24)) };
                sw.Show();
                Dispatcher.UIThread.RunJobs();
                FriendsDrawerStills.Save(sw, null, "y46-snap-card.png");
                sw.Close();
            }
        });

    [Fact]
    public void OfferRowLookOpensTheAskWhichWaitsForTheReadClockThenPutsItOn() =>
        Run((shell, page, wire, seen) =>
        {
            Assert.False(page.ShowingEmpty);
            Tagged<Border>(page, "leash-offer-row:u_juno");
            Assert.Equal(new[] { OfferId }, seen); // The row on screen is the offer seen.
            LeashLevelHelp.Open = false;
            CoreSettings.Current.PanicKey = "F10";

            LeashGateCardTests.Click(Tagged<Button>(page, "leash-offer-look"));
            var ask = LeashAskWindow.Current!;
            Assert.True(ask.IsVisible);
            var card = ask.Card;
            Assert.Equal(new[] { OfferId }, seen); // Seen once, however many surfaces show it.
            Assert.Equal(Loc.GetF("leash_explain_leashed_cut", "F10"), Tagged<Grid>(card, "leash-explain-line:cut").Children.OfType<TextBlock>().Single().Text);
            // WPF LeashExplainCard.cs:127-128: the bullets carry the drawn eye and scissors glyphs (LeashExplainArt.cs:174-191).
            Assert.Contains(Tagged<Grid>(card, "leash-explain-line:see").Children, c => (string?)c.Tag == "leash-explain-glyph:eye");
            Assert.Contains(Tagged<Grid>(card, "leash-explain-line:cut").Children, c => (string?)c.Tag == "leash-explain-glyph:scissors");
            SaveStill(ask, "leash-ask-explainer-bullets.png");
            Assert.Equal(Loc.Get(LeashLevelGuide.TaglineKey(LeashIntensity.Standard)), Tagged<TextBlock>(card, "leash-guide-tagline").Text);
            Assert.False(Tagged<ScrollViewer>(card, "leash-guide-table").IsVisible);
            LeashGateCardTests.Click(Tagged<Button>(card, "leash-guide-toggle"));
            Assert.True(Tagged<ScrollViewer>(card, "leash-guide-table").IsVisible);
            Assert.Equal(220, Tagged<ScrollViewer>(card, "leash-guide-table").MaxHeight);
            Assert.Equal(Loc.GetF(LeashLevelGuide.LimitsKey, LeashLevelGuide.PunishmentsPerDay, LeashLevelGuide.ExpiresAfterHours), Tagged<TextBlock>(card, "leash-guide-limits").Text);
            Assert.False(card.PutItOnButton.IsEnabled); // First ask: read the explainer first.
            Assert.Equal(4, card.GetLogicalDescendants().OfType<Border>().Count(b => (b.Tag as string)?.StartsWith("leash-explain-panel:") == true));
            card.IsVisible = false;
            card.ReadTick(TimeSpan.FromSeconds(10));
            Assert.False(card.PutItOnButton.IsEnabled);
            card.IsVisible = true;
            Assert.Equal(Loc.Get("leash_explain_read_first"), ToolTip.GetTip(card.PutItOnButton));
            card.ReadTick(TimeSpan.FromMilliseconds(LeashIntroRule.AskReadMs - 1000)); // margin for a real 100 ms tick under load
            Assert.False(card.PutItOnButton.IsEnabled);
            card.ReadTick(TimeSpan.FromMilliseconds(1000));
            Assert.True(card.PutItOnButton.IsEnabled);

            LeashGateCardTests.Click(Tagged<Button>(card, "leash-ask-level:2"));
            Assert.Equal(LeashIntensity.Strict, card.Level);
            Assert.Equal(Loc.Get(LeashLevelGuide.TaglineKey(LeashIntensity.Strict)), Tagged<TextBlock>(card, "leash-guide-tagline").Text);
            Assert.True(Tagged<ScrollViewer>(card, "leash-guide-table").IsVisible);
            Assert.Contains(card.GetLogicalDescendants().OfType<Border>(), b => b.Tag as string == "leash-allow:chaster:on");
            LeashGateCardTests.Click(card.PutItOnButton);
            var (op, sent) = wire.Calls.Last();
            Assert.Equal("answer", op);
            Assert.Equal("u_juno", (string?)sent["from"]);
            Assert.True((bool?)sent["accept"]);
            Assert.Equal("strict", (string?)sent["intensity"]);
            // WPF LeashSurfaces.ShowAsk :205-209: the accept swaps the ask for the snap in the one overlay slot.
            Assert.Equal("Juno", Assert.IsType<LeashSnapCard>(LeashAskWindow.Current!.Body).Holder.Name);
            Assert.False(ask.IsVisible);
            Assert.True(CoreSettings.Current.LeashIntroSeenLeashed);
        });

    /// <summary>Lane z25 (row Z18-R): a headless still when CCP_TEST_EVIDENCE_DIR is set, for the eye.</summary>
    internal static void SaveStill(global::Avalonia.Controls.Window window, string name)
    {
        if (Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is not { Length: > 0 } dir) return;
        System.IO.Directory.CreateDirectory(dir);
        HeadlessRendering.RenderLiveTree(window);
        using var frame = global::Avalonia.Headless.HeadlessWindowExtensions.CaptureRenderedFrame(window);
        frame?.Save(System.IO.Path.Combine(dir, name));
    }

    [Fact]
    public void AskHelpOpensTheLeashedExplainer() =>
        Run((_, page, _, _) =>
        {
            LeashGateCardTests.Click(Tagged<Button>(page, "leash-offer-look"));
            var ask = LeashAskWindow.Current!;
            LeashGateCardTests.Click(Tagged<Button>(ask.Card, "leash-help:ask"));
            var explain = Assert.Single(ask.OwnedWindows.OfType<LeashExplainWindow>());
            try
            {
                Assert.True(explain.IsVisible);
                Assert.Equal(4, explain.GetLogicalDescendants().OfType<Border>().Count(b => (b.Tag as string)?.StartsWith("leash-explain-panel:") == true));
            }
            finally { explain.Close(); }
        });

    [Fact]
    public void ManualLookBeforeServiceRebindDoesNotReopenTheSameOffer() =>
        Run((shell, page, wire, _) =>
        {
            var service = LeashHead.Service;
            LeashHead.Service = null;
            shell.RebindLeashAsks();
            LeashHead.Service = service;
            LeashGateCardTests.Click(Tagged<Button>(page, "leash-offer-look"));
            var ask = LeashAskWindow.Current!;
            shell.RebindLeashAsks(); // the timer binds after the manual Look
            wire.Reply = new JObject { ["ok"] = true, ["status"] = "gone" };
            LeashGateCardTests.Click(Tagged<Button>(ask.Card, "leash-ask-no"));
            Assert.NotNull(LeashAskWindow.Current);
            LeashGateCardTests.Click(Tagged<Button>(ask.Card, "leash-ask-no"));
            Assert.Null(LeashAskWindow.Current);
        });

    [Fact]
    public void AnAnswerThatDidNotGoThroughKeepsTheCardOpenAndSaysWhy() =>
        Run((shell, page, wire, _) =>
        {
            shell.RebindLeashAsks();
            CoreSettings.Current.LeashIntroSeenLeashed = true;
            LeashGateCardTests.Click(Tagged<Button>(page, "leash-offer-look"));
            var card = LeashAskWindow.Current!.Card;
            Assert.True(card.PutItOnButton.IsEnabled); // Seen before: no read clock.

            wire.Reply = new JObject { ["ok"] = false };
            LeashGateCardTests.Click(card.PutItOnButton);
            Assert.Equal(Loc.Get("leash_ask_err_failed"), card.ErrorShown);
            Assert.NotNull(LeashAskWindow.Current);
            wire.Reply = new JObject { ["ok"] = false, ["reason"] = "off" };
            LeashGateCardTests.Click(card.PutItOnButton);
            Assert.Equal(Loc.Get("leash_ask_err_off"), card.ErrorShown);
            Assert.NotNull(LeashAskWindow.Current);
            Assert.True(card.PutItOnButton.IsEnabled);

            wire.Reply = new JObject { ["ok"] = true, ["status"] = "gone" };
            LeashGateCardTests.Click(Tagged<Button>(card, "leash-ask-no"));
            Assert.Equal(Loc.GetF("leash_ask_err_gone", "Juno"), card.ErrorShown);
            Assert.False(card.PutItOnButton.IsEnabled);
            Assert.NotNull(LeashAskWindow.Current);
            LeashGateCardTests.Click(Tagged<Button>(card, "leash-ask-no")); // Gone: "Not now" is a plain close.
            Assert.Null(LeashAskWindow.Current);
            Assert.Equal(3, wire.Calls.Count(c => c.Op == "answer"));
        });

    // WPF LeashOverlayWindow Loaded (:308-311): the ask lands from 1.08 (half under Reduced, none with motion off).
    [Theory]
    [InlineData(MotionLevel.Full, 1.08)]
    [InlineData(MotionLevel.Reduced, 1.04)]
    [InlineData(MotionLevel.Off, 1.0)]
    public void OpenedAskThudsUnlessMotionIsOff(MotionLevel motion, double start) =>
        Run((_, page, _, _) =>
        {
            var settings = CoreSettings.Current;
            var old = (settings.MotionLevel, settings.PerformanceMode, settings.AutoPerformanceMode, settings.GentleVisuals);
            var oldClock = BeatLoop.Time;
            try
            {
                BeatLoop.Time = new FrozenClock();
                settings.MotionLevel = motion; settings.AutoPerformanceMode = false; settings.GentleVisuals = false;
                settings.PerformanceMode = false;
                var look = Tagged<Button>(page, "leash-offer-look");
                Assert.True(look.IsEffectivelyEnabled);
                // Inspect the initial frame before the real-time thud reaches its overshoot.
                look.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                var ask = LeashAskWindow.Current!;
                var scale = ask.Card.RenderTransform as ScaleTransform;
                Assert.Equal(motion != MotionLevel.Off, scale != null);   // the open started it; the clock is held at the first frame
                Assert.InRange(scale?.ScaleX ?? 1, 1, start + 1e-9);
                ask.AdvanceThud(0);   // the landing starts from 1.08 (half under Reduced)
                Assert.Equal(start, scale?.ScaleX ?? 1, 3);
                Assert.Equal(start, scale?.ScaleY ?? 1, 3);
                ask.AdvanceThud(340);
                Assert.Equal(1, scale?.ScaleX ?? 1, 3);
                Assert.Equal(1, scale?.ScaleY ?? 1, 3);
                Assert.False(ask.ThudActive);
            }
            finally { BeatLoop.Time = oldClock; (settings.MotionLevel, settings.PerformanceMode, settings.AutoPerformanceMode, settings.GentleVisuals) = old; }
        });

    [Fact]
    public void ManualLookBeforeServiceRebindDoesNotQueueTheSameOffer() =>
        Run((shell, page, _, _) =>
        {
            LeashGateCardTests.Click(Tagged<Button>(page, "leash-offer-look"));
            var ask = LeashAskWindow.Current!;
            shell.RebindLeashAsks(); // The shell's periodic bind arrives after the manual Look.
            ask.Card.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            Dispatcher.UIThread.RunJobs();
            Assert.Null(LeashAskWindow.Current);
        });

    [Fact]
    public void ManualLookBeforeServiceRebindDoesNotQueueTheSameOfferAfterDismissal() =>
        Run((shell, page, _, _) =>
        {
            var service = LeashHead.Service;
            LeashHead.Service = null;
            shell.RebindLeashAsks();
            LeashHead.Service = service;
            LeashGateCardTests.Click(Tagged<Button>(page, "leash-offer-look"));
            var ask = LeashAskWindow.Current!;
            shell.RebindLeashAsks();
            ask.Card.Dismiss();
            Dispatcher.UIThread.RunJobs();
            Assert.Null(LeashAskWindow.Current);
        });

    [Fact]
    public void ManualLookBeforeServiceRebindDoesNotQueueTheSameOfferAgain() =>
        Run((shell, page, _, _) =>
        {
            var service = LeashHead.Service;
            LeashHead.Service = null;
            shell.RebindLeashAsks();
            LeashAskWindow.CloseCurrent();
            Dispatcher.UIThread.RunJobs();
            LeashHead.Service = service;

            LeashGateCardTests.Click(Tagged<Button>(page, "leash-offer-look"));
            var ask = Assert.IsType<LeashAskWindow>(LeashAskWindow.Current);
            shell.RebindLeashAsks();
            ask.Card.Dismiss();
            Dispatcher.UIThread.RunJobs();
            Assert.Null(LeashAskWindow.Current);
        });

    [Fact]
    public void EscapeClosesTheAskAndTheOfferStays() =>
        Run((shell, page, wire, _) =>
        {
            // Bind before Look so the timer cannot enqueue this offer after the card opens.
            shell.RebindLeashAsks();
            LeashGateCardTests.Click(Tagged<Button>(page, "leash-offer-look"));
            var previous = LeashAskWindow.Current!;
            LeashGateCardTests.Click(Tagged<Button>(page, "leash-offer-look"));
            var ask = LeashAskWindow.Current!;
            Assert.False(previous.IsVisible);
            Assert.NotSame(previous, ask);
            ask.Card.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            Dispatcher.UIThread.RunJobs();
            Assert.Null(LeashAskWindow.Current);
            Assert.DoesNotContain(wire.Calls, c => c.Op == "answer");
            Tagged<Border>(page, "leash-offer-row:u_juno");
        });
    [Fact]
    public void AskDismissesOnEscapeBeforeTheFocusedControlCanHandleIt() =>
        Run((_, page, wire, _) =>
        {
            LeashGateCardTests.Click(Tagged<Button>(page, "leash-offer-look"));
            var ask = Assert.IsType<LeashAskWindow>(LeashAskWindow.Current);
            var later = Tagged<Button>(ask.Card, "leash-ask-no");
            var childKeys = new List<Key>();
            later.AddHandler(InputElement.KeyDownEvent, (_, e) =>
            {
                childKeys.Add(e.Key);
                if (e.Key == Key.Escape) e.Handled = true;
            }, RoutingStrategies.Tunnel);

            later.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.F9 });
            Assert.Same(ask, LeashAskWindow.Current);

            var escape = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape };
            later.RaiseEvent(escape);
            Assert.Null(LeashAskWindow.Current);
            Assert.True(escape.Handled);
            Assert.Equal(new[] { Key.F9 }, childKeys);
            Assert.DoesNotContain(wire.Calls, c => c.Op == "answer");
            Tagged<Border>(page, "leash-offer-row:u_juno");
        });

    // WPF consumes a shown offer: a rebind while it is open must not queue it again (Escape: #5368's
    // ManualLookBeforeServiceRebindDoesNotReopenTheOffer).
    [Fact]
    public void RebindingWhileAnOfferIsOpenDoesNotReopenItAfterDecline() =>
        Run((shell, page, wire, _) =>
        {
            var service = LeashHead.Service;
            LeashHead.Service = null;
            shell.RebindLeashAsks();
            LeashHead.Service = service;
            page.OnShown();
            wire.Reply = new JObject { ["ok"] = true, ["status"] = "declined" };
            var look = Tagged<Button>(page, "leash-offer-look");
            Assert.True(look.IsEffectivelyEnabled);
            look.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            var ask = LeashAskWindow.Current!;
            shell.RebindLeashAsks();
            LeashGateCardTests.Click(Tagged<Button>(ask.Card, "leash-ask-no"));
            Assert.False(ask.IsVisible);
            Assert.False((bool?)wire.Calls.Last().Body["accept"]);
            Dispatcher.UIThread.RunJobs();
            Assert.Null(LeashAskWindow.Current);
            Assert.Single(wire.Calls.Where(c => c.Op == "answer"));
        });

    // Look can open the offer before the shell's two-second rebind binds the service; that rebind (or a late
    // snapshot) must not queue the offer again, or it reopens as soon as Escape closes it.
    [Fact]
    public void ManualLookBeforeServiceRebindDoesNotReopenTheOffer() =>
        Run((shell, page, wire, _) =>
        {
            var service = LeashHead.Service!;
            LeashHead.Service = null;
            shell.RebindLeashAsks();
            LeashHead.Service = service;
            var offer = Assert.Single(service.Snapshot.Offers);
            var ask = Assert.IsType<LeashAskWindow>(LeashAskWindow.Open(offer, () => service, shell)); // no jobs run: the timer cannot bind first
            shell.RebindLeashAsks(); // the periodic rebind lands while the ask is open
            ask.Card.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            Dispatcher.UIThread.RunJobs();
            Assert.Null(LeashAskWindow.Current);
            Assert.DoesNotContain(wire.Calls, c => c.Op == "answer");
            Tagged<Border>(page, "leash-offer-row:u_juno");
        });

    [Fact]
    public void SnapshotArrivingAfterManualAskDoesNotRequeueIt() =>
        LeashGateCardTests.Run(false, (shell, _, svc) =>
        {
            var at = DateTimeOffset.UtcNow.AddMinutes(-5);
            var offer = new LeashOffer(new LeashPerson("u_juno", "Juno", null), at, at.AddDays(7));
            shell.Show();
            var ask = Assert.IsType<LeashAskWindow>(LeashAskWindow.Open(offer, () => svc, shell));
            svc.ApplyBlock(new JObject
            {
                ["me"] = null, ["holding"] = new JArray(), ["events"] = new JArray(),
                ["offers"] = new JArray { new JObject
                {
                    ["id"] = OfferId, ["from"] = new JObject { ["id"] = "u_juno", ["name"] = "Juno" },
                    ["at"] = at.ToString("o"), ["expires_at"] = at.AddDays(7).ToString("o"),
                } },
            });
            ask.Card.Dismiss();
            Dispatcher.UIThread.RunJobs();
            Assert.Null(LeashAskWindow.Current);
        });

    [Fact]
    public void ManualAskIsNotRequeuedWhenServiceBindsAfterLook() =>
        Run((shell, page, wire, _) =>
        {
            var service = LeashHead.Service;
            LeashHead.Service = null;
            shell.RebindLeashAsks();
            LeashHead.Service = service;
            LeashGateCardTests.Click(Tagged<Button>(page, "leash-offer-look"));
            var ask = LeashAskWindow.Current!;
            shell.RebindLeashAsks(); // The timer binds the service after the manual Look.
            ask.Card.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            Dispatcher.UIThread.RunJobs();
            Assert.False(ask.IsVisible);
            Assert.Null(LeashAskWindow.Current);
            Assert.DoesNotContain(wire.Calls, c => c.Op == "answer");
            Tagged<Border>(page, "leash-offer-row:u_juno");
        });

    [Fact]
    public void ManualLookBeforeServiceRebindThenDeclineDoesNotQueueTheSameOffer() =>
        Run((shell, page, wire, _) =>
        {
            wire.Reply = new JObject { ["ok"] = true, ["status"] = "declined" };
            var service = LeashHead.Service;
            LeashHead.Service = null;
            shell.RebindLeashAsks();
            LeashHead.Service = service;
            LeashGateCardTests.Click(Tagged<Button>(page, "leash-offer-look"));
            shell.RebindLeashAsks();
            LeashGateCardTests.Click(Tagged<Button>(LeashAskWindow.Current!.Card, "leash-ask-no"));
            Assert.Null(LeashAskWindow.Current);
        });

    [Fact]
    public void NotNowDeclinesWithoutWaitingForTheReadClock() =>
        Run((shell, page, wire, _) =>
        {
            shell.RebindLeashAsks();
            wire.Reply = new JObject { ["ok"] = true, ["status"] = "declined" };
            LeashGateCardTests.Click(Tagged<Button>(page, "leash-offer-look"));
            var card = LeashAskWindow.Current!.Card;
            Assert.False(card.PutItOnButton.IsEnabled);
            LeashGateCardTests.Click(Tagged<Button>(card, "leash-ask-no"));
            Assert.False((bool?)wire.Calls.Last().Body["accept"]);
            Assert.Null(LeashAskWindow.Current);
            Assert.True(CoreSettings.Current.LeashIntroSeenLeashed);
        });

}
