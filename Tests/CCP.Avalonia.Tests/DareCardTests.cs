using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Dialogs.Dares;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Dares;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF Dialogs/Dares/DareOfferCard.cs and DareDebtCard.cs: consent before any Lockdown, and every
/// stop route closes both cards and cancels a start on the wire.</summary>
public sealed class DareCardTests
{
    private const string Bet = """
        {"id":"b1","role":"to","type":"cant","state":"settled","deadline":"3h","friend":{"id":"f","name":"Fen"},
        "what":{"kind":"pics","target":100},"ends_at":"2026-11-18T13:00:00Z","at":"2026-11-18T09:00:00Z",
        "accepted_at":"2026-11-18T10:00:00Z","camera":false,"stakes":{"from":{"kind":"sp","amount":50},
        "to":{"kind":"lockdown","amount":10}},"dares":[],"winner":"from","counts":{"from":0,"to":0},"debt":{"state":"owed"}}
        """;
    private static readonly string Offer = Bet.Replace("\"settled\"", "\"sent\"").Replace("\"b1\"", "\"o1\"")
        .Replace("\"winner\":\"from\"", "\"winner\":null").Replace("\"debt\":{\"state\":\"owed\"}", "\"debt\":null");

    private sealed class Api : IDaresApi
    {
        internal readonly TaskCompletionSource<JObject?> Start = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly List<string> Ops = new();
        public Task<JObject?> CallAsync(string op, JObject body, CancellationToken ct = default)
        {
            Ops.Add(op);
            return op == "start" ? Start.Task
                : Task.FromResult<JObject?>(JObject.Parse("{\"ok\":true,\"me\":{},\"bets\":[" + Bet + "," + Offer + "]}"));
        }
    }

    private static Task Run(Func<Api, DarePanicTests.Host, DaresService, Task> body) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        PanicSurfacesTests.EnsureApp();
        Assert.Null(DareHead.Service);
        var api = new Api();
        var host = new DarePanicTests.Host();
        using var service = new DaresService(api, host, new DareMeter(), new DareLockdownKeeper(host, new DareLockdownKeeper.MemoryStore()));
        var settings = CoreSettings.Current;
        var saved = (DareDebtCard.RunsAtStartup, settings.LockdownDisablePanicKey, DareIntro.Seen, DareIntro.MarkSeen);
        DareHead.Service = service;
        DareDebtCard.RunsAtStartup = () => false;
        DareIntro.Seen = () => true;
        DareIntro.MarkSeen = () => { };
        try
        {
            await service.RefreshAsync();
            await body(api, host, service);
        }
        finally
        {
            DareDebtCard.CloseForPanic();
            DareOfferCard.CloseForPanic();
            api.Start.TrySetResult(null);
            DareHead.Service = null;
            DareHead.Resume();
            (DareDebtCard.RunsAtStartup, settings.LockdownDisablePanicKey, DareIntro.Seen, DareIntro.MarkSeen) = saved;
        }
    });

    private static DareDebtCard OpenDebt(DaresService service)
    {
        _ = DareDebtCard.ShowModal(null, service.Snapshot.Bets.Single(b => b.Id == "b1"));
        return DareDebtCard.Open!;
    }

    private static T Tagged<T>(Window w, string tag) where T : Control =>
        w.GetLogicalDescendants().OfType<T>().First(c => c.Tag as string == tag);

    private static void Press(Window w, string tag) => Tagged<Button>(w, tag).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    [Fact]
    public Task Lockdown_starts_only_after_the_consent_is_given() => Run(async (api, host, service) =>
    {
        var card = OpenDebt(service);
        Press(card, "dares-pay");
        Assert.DoesNotContain("start", api.Ops);
        Press(card, "dares-consent-no");   // Not now: back to the card, nothing sent
        Assert.DoesNotContain("start", api.Ops);
        Assert.Null(card.LastPay);
        Press(card, "dares-pay");
        Press(card, "dares-consent-yes");
        Assert.Contains("start", api.Ops);
        api.Start.SetResult(new JObject { ["ok"] = true, ["status"] = "serving" });
        Assert.Equal(DareActResult.Done, await card.LastPay!);
        Assert.True(host.Active);
        Assert.False(card.IsVisible);
    });

    private static bool Has(Window w, string tag) => w.GetLogicalDescendants().OfType<Control>().Any(c => c.Tag as string == tag);

    // WPF Dialogs/Dares/DareOfferCard.cs:174-187: a stake I cannot cover greys Accept, and Accept says why on hover.
    [Fact]
    public Task Short_offer_disables_accept_with_the_short_line_as_its_tooltip() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        PanicSurfacesTests.EnsureApp();
        var saved = (DareIntro.Seen, DareIntro.MarkSeen);
        (DareIntro.Seen, DareIntro.MarkSeen) = (() => true, () => { });
        try
        {
            var card = (DareOfferCard)Activator.CreateInstance(typeof(DareOfferCard), System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic,
                null, new object[] { new Broke(), DareRenderSample.Offer }, null)!;
            Assert.Equal(DareActResult.Short, await card.AnswerAsync(DareOp.Accept));
            var accept = Tagged<Button>(card, "dares-accept");
            Assert.False(accept.IsEnabled);
            Assert.True(ToolTip.GetShowOnDisabled(accept));
            Assert.Equal(Loc.Get(ConditioningControlPanel.Controls.Dares.DareCardRules.ActKey(DareActResult.Short)), ToolTip.GetTip(accept));
            card.Close();
        }
        finally { (DareIntro.Seen, DareIntro.MarkSeen) = saved; }
    });

    // Audit c36 #16-18: WPF DareOfferCard.cs ShortNote :178-179 (19, 16 above, wrapped), Swap :194-195 (21, 0,18,0,10,
    // wrapped) and DareLook.Close :1015 (the cross says "Close" on hover).
    [Fact]
    public Task Offer_lines_and_close_cross_carry_wpfs_numbers() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        PanicSurfacesTests.EnsureApp();
        var saved = (DareIntro.Seen, DareIntro.MarkSeen);
        (DareIntro.Seen, DareIntro.MarkSeen) = (() => true, () => { });
        try
        {
            var card = (DareOfferCard)Activator.CreateInstance(typeof(DareOfferCard), System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic,
                null, new object[] { new Broke(), DareRenderSample.Offer }, null)!;
            Assert.Equal(Loc.Get("dares_close"), ToolTip.GetTip(Tagged<Button>(card, "dares-close")));
            await card.AnswerAsync(DareOp.Accept);
            var shortLine = Tagged<TextBlock>(card, "dares-offer-short");
            Assert.Equal(19, shortLine.FontSize);
            Assert.Equal(new global::Avalonia.Thickness(0, 16, 0, 0), shortLine.Margin);
            Assert.Equal(global::Avalonia.Media.TextWrapping.Wrap, shortLine.TextWrapping);
            await card.AnswerAsync(DareOp.Pass);
            var result = Tagged<TextBlock>(card, "dares-offer-result");
            Assert.Equal(21, result.FontSize);
            Assert.Equal(new global::Avalonia.Thickness(0, 18, 0, 10), result.Margin);
            Assert.Equal(global::Avalonia.Media.TextWrapping.Wrap, result.TextWrapping);
            if (Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is { Length: > 0 } evidence)
            {
                System.IO.Directory.CreateDirectory(evidence);
                card.Show();
                Dispatcher.UIThread.RunJobs();
                using var frame = global::Avalonia.Headless.HeadlessWindowExtensions.CaptureRenderedFrame(card);
                frame?.Save(System.IO.Path.Combine(evidence, "c36-16-dare-offer-short-and-result.png"));
            }
            card.Close();
        }
        finally { (DareIntro.Seen, DareIntro.MarkSeen) = saved; }
    });

    private sealed class Broke : IDaresService
    {
        public event Action? Changed { add { } remove { } }
        public DaresSnapshot Snapshot { get; } = new(true, new DaresMe(null, true, true, 0), new[] { DareRenderSample.Offer });
        public bool IsPreview => true;
        public int? Sparkles => 10;   // the offer stakes 50
        public Task RefreshAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<DareCreateOutcome> CreateAsync(string friendId, DareSlip slip, CancellationToken ct = default) =>
            Task.FromResult(new DareCreateOutcome(DareCreateStatus.Off));
        public Task<DareActResult> ActAsync(string betId, DareOp op, CancellationToken ct = default) => Task.FromResult(DareActResult.Off);
    }

    // --render-all builds every view through a parameterless constructor (RenderProof.Construct).
    [Fact]
    public Task Render_constructors_draw_a_sample_card_that_is_never_the_open_one() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var debt = new DareDebtCard();
        var offer = new DareOfferCard();
        Assert.True(Has(debt, "dares-pay"));
        Assert.True(Has(offer, "dares-offer-buttons") || Has(offer, "dares-intro"));
        Assert.Null(DareDebtCard.Open);
        Assert.Null(DareOfferCard.Open);
        return Task.CompletedTask;
    });

    [Fact]
    public Task First_offer_shows_the_intro_once_before_the_slip() => Run((_, _, _) =>
    {
        var seen = false;
        DareIntro.Seen = () => seen;
        DareIntro.MarkSeen = () => seen = true;
        DareOfferCard.Present(null, "o1");
        var card = DareOfferCard.Open!;
        Assert.True(Has(card, "dares-intro"));
        Assert.False(Has(card, "dares-accept"));   // WPF DareOfferCard.cs:42-43: nothing to accept until the intro is done
        Press(card, "dares-intro-go");
        Assert.True(seen);
        Assert.False(Has(card, "dares-intro"));
        Assert.True(Has(card, "dares-accept"));
        DareOfferCard.Present(null, "o1");
        Assert.False(Has(DareOfferCard.Open!, "dares-intro"));
        return Task.CompletedTask;
    });

    [Fact]
    public Task Cards_wear_the_slip_and_lockcard_with_their_help() => Run((_, _, service) =>
    {
        DareOfferCard.Present(null, "o1");
        var offer = DareOfferCard.Open!;
        foreach (var tag in new[] { "dares-slip", "dares-help:dares_help_numbers", "dares-help:dares_help_lockdown", "dares-close" })
            Assert.True(Has(offer, tag), tag);
        var debt = OpenDebt(service);
        Assert.True(Has(debt, "dares-lockcard"));
        Assert.True(Has(debt, "dares-help:dares_help_renounce"));   // WPF DareDebtCard.cs:127-131
        Press(debt, "dares-pay");
        Assert.True(Has(debt, "dares-help:dares_help_lockdown"));   // WPF :166
        return Task.CompletedTask;
    });

    // WPF Dialogs/Dares/DareOfferCard.cs:76 and DareDebtCard.cs:100-106: the terms are read-only fill boxes.
    [Fact]
    public Task Offer_and_debt_show_their_terms_as_fill_boxes() => Run((_, _, service) =>
    {
        DareOfferCard.Present(null, "o1");
        var offer = DareOfferCard.Open!;
        Assert.True(Has(offer, "dares-sentence"));
        foreach (var tag in new[] { "dares-chip:Who", "dares-chip:Mine", "dares-chip:Theirs" })
            Assert.True(Has(offer, tag), tag);
        Assert.NotEmpty(Tagged<Control>(offer, "dares-chip:Mine").GetLogicalDescendants().OfType<IconGlyph>());
        var debt = OpenDebt(service);
        var stake = Tagged<Control>(debt, "dares-chip:Mine");
        Assert.NotEmpty(stake.GetLogicalDescendants().OfType<IconGlyph>());
        Assert.Contains(stake.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text!.Contains("10"));
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Consent_names_what_the_players_own_panic_setting_will_do(bool panicOff) => Run((_, _, service) =>
    {
        // The panic key never runs under any Lockdown (VoicePanicReach.PanicKeyRuns), so both settings show the no-panic line.
        CoreSettings.Current.LockdownDisablePanicKey = panicOff;
        var card = OpenDebt(service);
        Press(card, "dares-pay");
        // WPF DareDebtCard.cs:190-203: three bullets, each a 7 px ink disc beside the words at line height 30.
        var list = Tagged<StackPanel>(card, "dares-consent-lockdown");
        Assert.Equal(3, list.Children.Count);
        var first = (Grid)list.Children[0];
        Assert.Equal(7, first.Children.OfType<global::Avalonia.Controls.Shapes.Ellipse>().Single().Width);
        var words = first.Children.OfType<TextBlock>().Single();
        Assert.Equal(Loc.GetF("dares_ld_length", 10), words.Text);
        Assert.Equal(30, words.LineHeight);
        Assert.Equal(580, card.Width);   // WPF :50
        DareOfferCard.Present(null, "o1");
        Assert.Equal(Loc.GetF("dares_offer_consent", 10), Tagged<TextBlock>(DareOfferCard.Open!, "dares-offer-consent").Text);
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData("panic key")]
    [InlineData("tray")]
    [InlineData("safe word")]
    [InlineData("6-blink")]
    public Task Every_stop_route_closes_the_cards_and_cancels_a_pending_lockdown(string route) => Run(async (api, host, service) =>
    {
        var s = CoreSettings.Current;
        var old = (s.PanicKeyEnabled, s.PanicKey, s.BlinkRecalibrateShortcutEnabled, s.StrictLockEnabled);
        (s.PanicKeyEnabled, s.PanicKey, s.BlinkRecalibrateShortcutEnabled, s.StrictLockEnabled) = (true, "F8", true, false);
        var prev = PanicSurfaces.All;
        // Only the two Dares rows run for real; the rest of the pass is a no-op here.
        PanicSurfaces.All = prev.Select(x => x.Id is "dares-cards" or "dares" ? x : new PanicSurfaces.Surface(x.Id, _ => { })).ToArray();
        var shell = new MainShellWindow { BlinkRecalOfferForTests = () => Task.CompletedTask };
        shell.Show();
        DaresLanding.ResetForTests();   // the shell started the landing on this service; the test opens the cards itself
        StartupLadder.ResetForTests();
        try
        {
            DareOfferCard.Present(null, "o1");
            var offer = DareOfferCard.Open!;
            var card = OpenDebt(service);
            Press(card, "dares-pay");
            Press(card, "dares-consent-yes");
            Assert.Contains("start", api.Ops);
            var t = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
            Action stop = route switch
            {
                "panic key" => () => shell.HandlePanicKeyPress(new DateTime(2026, 1, 1)),
                "tray" => MainShellWindow.StopEverything,
                "safe word" => shell.VoicePanic,
                _ => () => { for (var i = 0; i < MainShellWindow.RapidBlinkRecalCount; i++) shell.OnRapidBlink(t = t.AddMilliseconds(500)); },
            };
            stop();
            Dispatcher.UIThread.RunJobs();   // one tick
            Assert.False(card.IsVisible, $"{route} left the debt card up");
            Assert.False(offer.IsVisible, $"{route} left the offer card up");
            Assert.Null(DareDebtCard.Open);
            api.Start.SetResult(new JObject { ["ok"] = true, ["status"] = "serving" });
            Assert.Equal(DareActResult.Refused, await card.LastPay!);
            Assert.False(host.Active);
        }
        finally
        {
            PanicSurfaces.All = prev;
            shell.Close();
            StartupLadder.ResetForTests();
            (s.PanicKeyEnabled, s.PanicKey, s.BlinkRecalibrateShortcutEnabled, s.StrictLockEnabled) = old;
        }
    });
}
