using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.Media;
using ConditioningControlPanel.Avalonia.Views.Controls.Leash;
using ConditioningControlPanel.Models;
using Avalonia.LogicalTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Friends;
using ConditioningControlPanel.Services.Leash;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

[Collection(RunsAloneCollection.Name)]
public sealed class FriendLeashOfferTests
{
    private sealed class Wire : ILeashApi
    {
        internal int Calls;
        internal bool Fail;
        internal string Status = "sent";
        internal TaskCompletionSource<JObject?>? Hold;
        public Task<JObject?> CallAsync(string op, JObject body, CancellationToken ct = default)
        {
            Calls++;
            if (Hold != null) return Hold.Task;
            return Task.FromResult<JObject?>(Fail ? null : new JObject { ["ok"] = true, ["status"] = Status, ["offer_id"] = "0123456789abcdef" });
        }
    }
    private static Button Button(Control root, string tag) => root.GetLogicalDescendants().OfType<Button>().Single(b => (string?)b.Tag == tag);
    private static void Click(Control root, string tag) => Button(root, tag).RaiseEvent(new RoutedEventArgs(global::Avalonia.Controls.Button.ClickEvent));
    private static Friend Friend(bool online = true) => new("friend", "Mia", null, 0, online, FriendPresence.None, false);
    private static void Setup()
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        LocalizationManager.Instance.SetLanguage("en");
        CoreSettings.Current.LeashIntroSeenHolder = false;
    }
    [Theory]
    [InlineData("sent", LeashCue.Sent)]
    [InlineData("too_fast", LeashCue.Denied)]
    [InlineData("dnd", LeashCue.Denied)]
    [InlineData("unknown", LeashCue.Denied)]
    public void OfferPlaysCueAndShowsLink(string status, LeashCue expected) => AvaloniaTestDispatcher.Run(() =>
    {
        Setup(); CoreSettings.Current.LeashIntroSeenHolder = true;
        var card = new FriendLeashOffer(Friend(), new LeashService(new Wire { Status = status }, () => "me"), new HashSet<string>());
        var played = new List<LeashCue>(); card.PlayCue = played.Add;
        Assert.Contains(Button(card, "leash-offer").GetLogicalDescendants().OfType<ConditioningControlPanel.Avalonia.Controls.IconGlyph>(), x => x.Kind == FluentIcons.Common.Symbol.Link);
        Click(card, "leash-offer");
        Assert.Equal(expected, Assert.Single(played));
    });
    [Fact]
    public void FirstOfferRequiresConfirmationAndRemembersIt() => AvaloniaTestDispatcher.Run(() =>
    {
        Setup();
        var wire = new Wire();
        var service = new LeashService(wire, () => "me");
        var sent = new HashSet<string>();
        var card = new FriendLeashOffer(Friend(), service, sent);
        Click(card, "leash-offer");
        Assert.Equal(0, wire.Calls);
        Click(card.Intro!, "leash-explain-not-now");
        Assert.False(CoreSettings.Current.LeashIntroSeenHolder);
        Assert.Equal(0, wire.Calls);
        Click(card, "leash-offer");
        Click(card.Intro!, "leash-explain-offer");
        Assert.True(CoreSettings.Current.LeashIntroSeenHolder);
        Assert.Equal(1, wire.Calls);
        Assert.Contains("friend", sent);
        var another = new FriendLeashOffer(Friend() with { Id = "other" }, service, sent);
        Click(another, "leash-offer");
        Assert.Equal(2, wire.Calls);
    });
    [Fact]
    public void UnavailableAndFailedOffersDoNotClaimSuccess() => AvaloniaTestDispatcher.Run(() =>
    {
        Setup();
        LeashHead.Service = null;
        Assert.Null(FriendLeashOffer.Create(Friend(), new HashSet<string>(), new HashSet<string>(), () => { }));
        var wire = new Wire { Fail = true };
        var service = new LeashService(wire, () => "me");
        var sent = new HashSet<string>();
        var stale = new FriendLeashOffer(Friend(false), service, sent);
        Assert.False(Button(stale, "leash-offer").IsEnabled);
        CoreSettings.Current.LeashIntroSeenHolder = true;
        var card = new FriendLeashOffer(Friend(), service, sent);
        Click(card, "leash-offer");
        Assert.Empty(sent);
        Assert.False(Button(card, "leash-offer").IsEnabled);
        Assert.Equal(Loc.Get("leash_res_failed"), Label(card).Text);
        // WPF LeashDrawerSection.cs:266-267: the refused tile keeps its name and fades as disabled (DareLook.Bare 0.45).
        Assert.Equal(0.45, Button(card, "leash-offer").Opacity);
        Assert.Equal(Loc.Get("leash_offer"), global::Avalonia.Automation.AutomationProperties.GetName(Button(card, "leash-offer")));
    });
    private static TextBlock Label(Control root) => root.GetLogicalDescendants().OfType<TextBlock>().Single(t => (string?)t.Tag == "leash-offer-label");
    [Fact]
    public void SentReceiptAndHoldingStatesAreShown() => AvaloniaTestDispatcher.Run(() =>
    {
        Setup();
        var service = new LeashService(new Wire(), () => "me");
        var sent = new HashSet<string> { "friend" };
        service.OfferAsync("friend").GetAwaiter().GetResult();
        service.ApplyReceipts(new[] { new LeashReceipt("0123456789abcdef", LeashItemKind.Offer, "friend", "Mia", LeashStep.Seen, DateTimeOffset.UtcNow) });
        var offered = new FriendLeashOffer(Friend(), service, sent);
        var step = Button(offered, "leash-offer").GetLogicalDescendants().OfType<TextBlock>().Single(t => (string?)t.Tag == "leash-offer-step:seen");
        Assert.Equal("  ·  " + Loc.Get("leash_step_seen"), step.Text);
        Assert.Equal(ConditioningControlPanel.Avalonia.Views.Controls.Dares.DareLook.PrintBrush, step.Foreground);   // WPF :238
        Assert.False(Button(offered, "leash-offer").IsEnabled);
        Assert.Equal(1, Button(offered, "leash-offer").Opacity);   // WPF :254: done sits pressed in at full strength
        var held = new JObject
        {
            ["who"] = new JObject { ["id"] = "friend", ["name"] = "Mia" }, ["online"] = true,
            ["intensity"] = "soft", ["since"] = DateTimeOffset.UtcNow.ToString("o"), ["day"] = 1,
            ["week"] = new JArray(), ["pending"] = new JArray(), ["punished_today"] = 0,
        };
        service.ApplyBlock(new JObject { ["holding"] = new JArray { held }, ["offers"] = new JArray(), ["events"] = new JArray() });
        var holding = new FriendLeashOffer(Friend(), service, sent);
        Assert.Equal(Loc.Get("leash_offer_holding"), Label(holding).Text);
        Assert.False(Button(holding, "leash-offer").IsEnabled);
        Assert.Equal(1, Button(holding, "leash-offer").Opacity);
    });

    [Fact]
    public void OfferPopSettlesAndMotionOffStaysStill() => AvaloniaTestDispatcher.Run(() =>
    {
        Setup(); var settings = CoreSettings.Current; var old = settings.MotionLevel;
        try
        {
            settings.MotionLevel = ConditioningControlPanel.Models.MotionLevel.Full;
            var card = new FriendLeashOffer(Friend(), new LeashService(new Wire(), () => "me"), new HashSet<string>());
            var chip = Button(card, "leash-offer"); Click(card, "leash-offer");
            card.AdvancePop(100); Assert.True(((ScaleTransform)chip.RenderTransform!).ScaleX > 1);
            card.AdvancePop(360); Assert.Equal(1, ((ScaleTransform)chip.RenderTransform!).ScaleX); card.Intro!.Close();
            settings.MotionLevel = ConditioningControlPanel.Models.MotionLevel.Off;
            var still = new FriendLeashOffer(Friend(), new LeashService(new Wire(), () => "me"), new HashSet<string>());
            var stillChip = Button(still, "leash-offer"); Click(still, "leash-offer"); still.AdvancePop(100);
            Assert.True(stillChip.RenderTransform is not ScaleTransform scale || scale.ScaleX == 1); still.Intro!.Close();
        }
        finally { settings.MotionLevel = old; }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ParkedOfferPopResetsScale(bool minimize) => AvaloniaTestDispatcher.Run(() =>
    {
        Setup(); var settings = CoreSettings.Current; var old = settings.MotionLevel;
        settings.MotionLevel = ConditioningControlPanel.Models.MotionLevel.Full;
        var card = new FriendLeashOffer(Friend(), new LeashService(new Wire(), () => "me"), new HashSet<string>());
        var window = new Window { Content = card };
        try
        {
            window.Show(); global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            var chip = Button(card, "leash-offer"); card.Pop(chip);
            card.AdvancePop(100);
            var scale = Assert.IsType<ScaleTransform>(card.PopScale);
            Assert.True(scale.ScaleX > 1); Assert.True(scale.ScaleY > 1);
            if (minimize) window.WindowState = WindowState.Minimized; else chip.IsVisible = false;
            Assert.Equal(1, scale.ScaleX); Assert.Equal(1, scale.ScaleY);
            if (minimize) window.WindowState = WindowState.Normal; else chip.IsVisible = true;
            Assert.Equal(1, scale.ScaleX); Assert.Equal(1, scale.ScaleY);
        }
        finally { card.Intro?.Close(); window.Close(); settings.MotionLevel = old; }
    });

    [Fact]
    public void OfferAppearanceAndHelpFollowState() => AvaloniaTestDispatcher.Run(() =>
    {
        Setup();
        var wire = new Wire(); var service = new LeashService(wire, () => "me");
        // WPF LeashDrawerSection.cs:218-279: a wide Dares press tile on a ledge of the state's hue (Tick sent, Camera Off
        // tone away too long, Gold otherwise), the link block in that hue, pressed in when done, and a square (?) tile in
        // the same hue joined on: no ovals.
        foreach (var (friend, sent, state, hue, on, enabled, word) in new[]
        {
            (Friend(), false, "offer", Color.FromRgb(0xB0, 0x7A, 0x00), false, true, "leash_offer"),
            (Friend(), true, "sent", Color.FromRgb(0x1F, 0xA8, 0x77), true, false, "leash_offer_sent"),
            (Friend(false), false, "greyed", Color.FromRgb(0x7A, 0x6A, 0x8F), false, false, "leash_offer"),
        })
        {
            var card = new FriendLeashOffer(friend, service, sent ? new HashSet<string> { "friend" } : new HashSet<string>());
            var chip = Button(card, "leash-offer");
            Assert.Equal(enabled, chip.IsEnabled);
            Assert.Equal(Loc.Get(word), Label(card).Text);
            Assert.Equal(Loc.Get(word), global::Avalonia.Automation.AutomationProperties.GetName(chip));
            var tile = (Grid)chip.Content!;
            var ledge = (Border)tile.Children[0];
            var face = (Border)tile.Children[1];
            Assert.Equal(hue, ((ISolidColorBrush)ledge.Background!).Color);
            Assert.Equal(7, face.CornerRadius.TopLeft);
            if (on) { Assert.Same(Brushes.White, face.Background); Assert.Same(ConditioningControlPanel.Avalonia.Views.Controls.Dares.DareLook.InkBrush, face.BorderBrush); }
            else Assert.NotSame(Brushes.White, face.Background);
            // The link block wears the same hue.
            Assert.Contains(chip.GetLogicalDescendants().OfType<Border>(), b => b.Background is ISolidColorBrush s && s.Color == hue && b.CornerRadius.TopLeft == 5);
            Assert.Contains(chip.GetLogicalDescendants().OfType<ConditioningControlPanel.Avalonia.Controls.IconGlyph>(), x => x.Kind == FluentIcons.Common.Symbol.Link);
            Assert.Equal(state == "greyed" ? Loc.Get("leash_offer_greyed") : null, ToolTip.GetTip(chip));
            Assert.Contains(card.GetLogicalDescendants().OfType<Grid>(), g => (string?)g.Tag == "leash-offer-chip:" + state);
            var help = Button(card, "leash-help:offer");
            Assert.True(help.IsEnabled);
            Assert.Equal(Loc.Get("leash_help"), ToolTip.GetTip(help));
            Assert.Equal(Loc.Get("leash_help"), global::Avalonia.Automation.AutomationProperties.GetName(help));
            Assert.Equal(hue, ((ISolidColorBrush)((Border)((Grid)help.Content!).Children[0]).Background!).Color);
            Assert.Equal("?", help.GetLogicalDescendants().OfType<TextBlock>().Single().Text);
            Click(card, "leash-help:offer"); Assert.NotNull(card.Intro); Assert.Equal(0, wire.Calls); card.Intro!.Close();
        }
    });

    /// <summary>Every state of the tile drawn on the drawer's card, side by side (stills into CCP_TEST_EVIDENCE_DIR when set):
    /// to offer, sent with its step, held, away too long, refused, someone else holds it, and waiting on the answer.</summary>
    [Fact]
    public Task EveryOfferStateDraws() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Setup(); CoreSettings.Current.LeashIntroSeenHolder = true;
        var receipts = new LeashService(new Wire(), () => "me");
        await receipts.OfferAsync("friend");
        receipts.ApplyReceipts(new[] { new LeashReceipt("0123456789abcdef", LeashItemKind.Offer, "friend", "Mia", LeashStep.Arrived, DateTimeOffset.UtcNow) });
        var holding = new LeashService(new Wire(), () => "me");
        holding.ApplyBlock(new JObject
        {
            ["holding"] = new JArray { new JObject { ["who"] = new JObject { ["id"] = "friend", ["name"] = "Mia" }, ["online"] = true, ["intensity"] = "soft",
                ["since"] = DateTimeOffset.UtcNow.ToString("o"), ["day"] = 1, ["week"] = new JArray(), ["pending"] = new JArray(), ["punished_today"] = 0 } },
            ["offers"] = new JArray(), ["events"] = new JArray(),
        });
        var waiting = new Wire { Hold = new TaskCompletionSource<JObject?>() };
        var cards = new List<(string Name, FriendLeashOffer Card)>
        {
            ("offer", new FriendLeashOffer(Friend(), new LeashService(new Wire(), () => "me"), new HashSet<string>())),
            ("sent", new FriendLeashOffer(Friend(), receipts, new HashSet<string> { "friend" })),
            ("held", new FriendLeashOffer(Friend(), holding, new HashSet<string>())),
            ("greyed", new FriendLeashOffer(Friend(false), new LeashService(new Wire(), () => "me"), new HashSet<string>())),
        };
        foreach (var (name, status) in new[] { ("refused", "refused"), ("leashed", "taken") })
        {
            var c = new FriendLeashOffer(Friend(), new LeashService(new Wire { Status = status }, () => "me"), new HashSet<string>());
            Click(c, "leash-offer");
            await FriendsDrawerTests.Until(() => !Label(c).Text!.Equals(Loc.Get("leash_offer")));
            cards.Add((name, c));
        }
        var sending = new FriendLeashOffer(Friend(), new LeashService(waiting, () => "me"), new HashSet<string>());
        Click(sending, "leash-offer");
        cards.Add(("disabled", sending));

        Assert.Equal(Loc.Get("leash_res_refused"), Label(cards.Single(c => c.Name == "refused").Card).Text);
        Assert.Equal(Loc.Get("leash_res_taken"), Label(cards.Single(c => c.Name == "leashed").Card).Text);
        Assert.Contains(cards.Single(c => c.Name == "sent").Card.GetLogicalDescendants().OfType<TextBlock>(), t => (string?)t.Tag == "leash-offer-step:arrived");
        foreach (var (name, card) in cards)
            Assert.Equal(name is "offer", Button(card, "leash-offer").IsEnabled);

        var stack = new StackPanel { Margin = new Thickness(14), Spacing = 6 };
        foreach (var (name, card) in cards)
            stack.Children.Add(new StackPanel { Spacing = 2, Children = { new TextBlock { Text = name, Foreground = Brushes.Gray, FontSize = 11 }, card } });
        var window = new Window { Width = 340, Height = 640, Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x14, 0x2E)), Content = stack };
        try
        {
            window.Show(); global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            foreach (var (_, card) in cards)
            {
                card.AdvancePop(360);   // a press's pop settles (it runs on the frame clock, which a still does not tick)
                var chip = Button(card, "leash-offer"); var help = Button(card, "leash-help:offer");
                Assert.True(chip.Bounds.Width > 3 * help.Bounds.Width);   // a wide tile
                Assert.Equal(chip.Bounds.Height, help.Bounds.Height, 1);  // the (?) joined on at the same height
            }
            if (Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is { Length: > 0 } dir)
            {
                System.IO.Directory.CreateDirectory(dir);
                HeadlessRendering.RenderLiveTree(window);
                global::Avalonia.Headless.HeadlessWindowExtensions.CaptureRenderedFrame(window)?.Save(System.IO.Path.Combine(dir, "leash-offer-states.png"));
            }
        }
        finally { window.Close(); waiting.Hold.TrySetResult(null); }
    });

    [Fact]
    public void PanicStopsOfferMotion() => AvaloniaTestDispatcher.Run(() =>
    {
        Setup(); var settings = CoreSettings.Current; var old = settings.MotionLevel;
        try
        {
            settings.MotionLevel = MotionLevel.Full;
            var card = new FriendLeashOffer(Friend(), new LeashService(new Wire(), () => "me"), new HashSet<string>());
            card.Pop(Button(card, "leash-offer")); card.AdvancePop(100);
            var scale = Assert.IsType<ScaleTransform>(card.PopScale); Assert.True(scale.ScaleX > 1);
            PanicSurfaces.All.Single(x => x.Id == "leash-task").Stop(null);
            Assert.Equal(1, scale.ScaleX); card.AdvancePop(100); Assert.Equal(1, scale.ScaleX);
        }
        finally { settings.MotionLevel = old; }
    });

    [Fact]
    public Task FriendCardHostsTheOffer() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Setup();
        var (friends, _) = FriendsDrawerTests.Service();
        await friends.RefreshAsync();
        LeashHead.Service = new LeashService(new Wire(), () => "me");
        var drawer = new FriendsDrawer(friends);
        drawer.Toggle("u_on");
        if (Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is { Length: > 0 } dir)
        {
            // The tile on the expanded friend card, under the four action tiles (WPF FriendsDrawer.cs:688).
            var window = new Window { Width = 380, Height = 560, Content = drawer };
            try
            {
                window.Show();
                HeadlessRendering.RenderLiveTree(window);
                System.IO.Directory.CreateDirectory(dir);
                global::Avalonia.Headless.HeadlessWindowExtensions.CaptureRenderedFrame(window)?.Save(System.IO.Path.Combine(dir, "leash-offer-friend-card.png"));
            }
            finally { window.Content = null; window.Close(); }
        }
        Click(drawer, "leash-offer");
        Assert.NotNull(drawer.GetLogicalDescendants().OfType<FriendLeashOffer>().Single().Intro);
        drawer.GetLogicalDescendants().OfType<FriendLeashOffer>().Single().Intro!.Close();
    });

    [Fact]
    public Task RepaintCannotSendTheSameOfferTwice() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Setup();
        CoreSettings.Current.LeashIntroSeenHolder = true;
        var wire = new Wire { Hold = new TaskCompletionSource<JObject?>() };
        var service = new LeashService(wire, () => "me");
        var sent = new HashSet<string>();
        var pending = new HashSet<string>();
        var first = new FriendLeashOffer(Friend(), service, sent, pending);
        Click(first, "leash-offer");
        var repainted = new FriendLeashOffer(Friend(), service, sent, pending);
        Assert.False(Button(repainted, "leash-offer").IsEnabled);
        Assert.Equal(1, wire.Calls);
        wire.Hold.SetResult(new JObject { ["ok"] = true, ["status"] = "sent" });
        await FriendsDrawerTests.Until(() => sent.Contains("friend"));
        Assert.Contains("friend", sent);
    });

    [Fact]
    public Task DrawersShareOffersAndAnswersPermitAnotherOffer() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Setup(); CoreSettings.Current.UnifiedId = "account-a"; CoreSettings.Current.LeashIntroSeenHolder = true;
        var (friends, _) = FriendsDrawerTests.Service(); await friends.RefreshAsync();
        var wire = new Wire(); var service = new LeashService(wire, () => "me"); LeashHead.Service = service;
        var first = new FriendsDrawer(friends); var second = new FriendsDrawer(friends, asPage: true);
        var window = new Window { Content = new StackPanel { Children = { first, second } } };
        window.Show(); first.Toggle("u_on"); second.Toggle("u_on");
        try
        {
            Click(first, "leash-offer");
            Assert.Equal(1, wire.Calls);
            Assert.False(Button(second, "leash-offer").IsEnabled);
            void Answer(string id, bool accepted) => service.ApplyBlock(new JObject
            {
                ["holding"] = new JArray(), ["offers"] = new JArray(), ["events"] = new JArray(new JObject
                { ["id"] = id, ["kind"] = "answered", ["from"] = new JObject { ["id"] = "u_on", ["name"] = "Mia" }, ["at"] = DateTimeOffset.UtcNow.ToString("o"), ["accepted"] = accepted })
            });
            Answer("declined", false);
            Assert.True(Button(second, "leash-offer").IsEnabled);
            Click(second, "leash-offer"); Assert.Equal(2, wire.Calls);
            Answer("accepted", true);
            Assert.True(Button(first, "leash-offer").IsEnabled);
            Click(first, "leash-offer"); Assert.Equal(3, wire.Calls);
            var held = new JObject { ["who"] = new JObject { ["id"] = "u_on", ["name"] = "Mia" }, ["online"] = true, ["intensity"] = "soft", ["since"] = DateTimeOffset.UtcNow.ToString("o"), ["day"] = 1, ["week"] = new JArray(), ["pending"] = new JArray() };
            service.ApplyBlock(new JObject { ["holding"] = new JArray { held }, ["events"] = new JArray() });
            Assert.False(Button(first, "leash-offer").IsEnabled);
            service.ApplyBlock(new JObject { ["holding"] = new JArray(), ["events"] = new JArray() });
            Assert.True(Button(second, "leash-offer").IsEnabled);
            Click(second, "leash-offer"); Assert.Equal(4, wire.Calls);
            CoreSettings.Current.UnifiedId = "account-b";
            LeashHead.CheckOfferAccount();
            Assert.True(Button(first, "leash-offer").IsEnabled);
        }
        finally { window.Close(); LeashHead.Service = null; }
    });

    [Fact]
    public void HelpShowsTheSameIllustratedExplanationWithoutSending() => AvaloniaTestDispatcher.Run(() =>
    {
        Setup(); var wire = new Wire(); var card = new FriendLeashOffer(Friend(), new LeashService(wire, () => "me"), new HashSet<string>());
        Click(card, "leash-offer");
        var intro = card.Intro!;
        Assert.Equal(Loc.GetF("leash_explain_offer_title", "Mia"), intro.Title);
        Assert.Equal(4, intro.GetLogicalDescendants().OfType<global::Avalonia.Controls.Shapes.Path>().Count(p => ((string?)p.Tag)?.StartsWith("leash-explain-art:") == true));
        Click(intro, "leash-explain-not-now"); Assert.Equal(0, wire.Calls); Assert.False(CoreSettings.Current.LeashIntroSeenHolder);
        Click(card, "leash-help:offer"); intro = card.Intro!;
        Assert.Equal(Loc.Get("leash_explain_title"), intro.Title);
        Assert.Null(intro.GetLogicalDescendants().OfType<Button>().FirstOrDefault(b => (string?)b.Tag == "leash-explain-offer"));
        Click(intro, "leash-explain-not-now"); Assert.Equal(0, wire.Calls);
    });

    [Fact]
    public void EscapeCancelsFirstOfferWithoutConsent() => AvaloniaTestDispatcher.Run(() =>
    {
        Setup(); var wire = new Wire(); var card = new FriendLeashOffer(Friend(), new LeashService(wire, () => "me"), new HashSet<string>());
        Click(card, "leash-offer"); var intro = card.Intro!;
        var key = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape };
        intro.RaiseEvent(key);
        Assert.True(key.Handled); Assert.Null(card.Intro); Assert.False(CoreSettings.Current.LeashIntroSeenHolder); Assert.Equal(0, wire.Calls);
    });

    [Fact]
    public void IntroMotionUsesPreferenceAndAnimatesTheActualParts() => AvaloniaTestDispatcher.Run(() =>
    {
        Setup(); var settings = CoreSettings.Current; var prior = settings.MotionLevel; var priorGentle = settings.GentleVisuals;
        try
        {
            settings.MotionLevel = MotionLevel.Off;
            var still = new LeashHolderIntro("Mia", null); still.Show();
            Assert.False(still.MotionActive);
            Assert.All(still.GetLogicalDescendants().OfType<Border>().Where(b => ((string?)b.Tag)?.StartsWith("leash-explain-panel:") == true), p => Assert.Equal(1, p.Opacity));
            still.Close();
            settings.MotionLevel = MotionLevel.Reduced;
            var reduced = new LeashHolderIntro("Mia", null); reduced.Show(); Assert.True(reduced.MotionActive);
            reduced.MotionFrame(1100); Assert.All(reduced.GetLogicalDescendants().OfType<global::Avalonia.Controls.Shapes.Ellipse>(), bit => Assert.False(bit.IsVisible)); reduced.Close();
            settings.MotionLevel = MotionLevel.Full;
            var moving = new LeashHolderIntro("Mia", null); moving.Show(); Assert.True(moving.MotionActive);
            var parts = moving.GetLogicalDescendants().OfType<global::Avalonia.Controls.Shapes.Path>().ToArray();
            T Transform<T>(string tag) where T : Transform => (T)parts.Single(p => (string?)p.Tag == tag).RenderTransform!;
            var panels = moving.GetLogicalDescendants().OfType<Border>().Where(b => ((string?)b.Tag)?.StartsWith("leash-explain-panel:") == true).ToArray();
            moving.MotionFrame(80); Assert.True(panels[0].Opacity > panels[3].Opacity);
            moving.MotionFrame(260); Assert.Equal(0.2, Transform<ScaleTransform>("leash-bar:0").ScaleY, 3);
            Assert.Equal(new RelativePoint(0.5, 53.0 / 70, RelativeUnit.Relative), parts.Single(p => (string?)p.Tag == "leash-bar:0").RenderTransformOrigin);
            moving.MotionFrame(630); Assert.Equal(0.1, Transform<ScaleTransform>("leash-eye").ScaleY, 3);
            moving.MotionFrame(920); Assert.Equal(-18, Transform<RotateTransform>("leash-blade-a").Angle, 3); Assert.Equal(18, Transform<RotateTransform>("leash-blade-b").Angle, 3);
            Assert.Equal(5, Transform<TranslateTransform>("leash-explain-art:4").X, 3); Assert.Equal(-5, Transform<TranslateTransform>("leash-cut-right").X, 3);
            moving.MotionFrame(1100); Assert.True(Transform<TranslateTransform>("leash-cut-right").X > -5);
            Assert.All(moving.GetLogicalDescendants().OfType<global::Avalonia.Controls.Shapes.Ellipse>(), bit => Assert.Equal(ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.AllowParticles, bit.IsVisible));
            moving.MotionFrame(2000); Assert.Equal(1, Transform<ScaleTransform>("leash-bar:0").ScaleY, 3); Assert.Equal(1, Transform<ScaleTransform>("leash-eye").ScaleY, 3); Assert.Equal(0, Transform<RotateTransform>("leash-blade-a").Angle, 3);
            moving.Close(); Assert.False(moving.MotionActive);
            // Gentle visuals: the sub-300 ms rise never plays, even at Full motion.
            settings.GentleVisuals = true;
            var gentle = new LeashHolderIntro("Mia", null); gentle.Show(); Assert.False(gentle.MotionActive); gentle.Close();
        }
        finally { settings.MotionLevel = prior; settings.GentleVisuals = priorGentle; }
    });

    [Fact]
    public void IntroDragStartsOnlyOnLeftPress() => AvaloniaTestDispatcher.Run(() =>
    {
        Setup(); var settings = CoreSettings.Current; var old = settings.MotionLevel; settings.MotionLevel = MotionLevel.Off;
        var calls = 0; var w = new LeashHolderIntro("Mia", null) { DragOverride = _ => calls++ };
        try
        {
            w.Show(); global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            var title = w.GetLogicalDescendants().OfType<TextBlock>().First(t => t.Text == Loc.Get("leash_explain_title"));
            var point = title.TranslatePoint(new Point(5, 5), w)!.Value;
            w.MouseDown(point, MouseButton.Right); w.MouseUp(point, MouseButton.Right); Assert.Equal(0, calls);
            w.MouseDown(point, MouseButton.Left); w.MouseUp(point, MouseButton.Left); Assert.Equal(1, calls);
        }
        finally { w.Close(); settings.MotionLevel = old; }
    });

}
