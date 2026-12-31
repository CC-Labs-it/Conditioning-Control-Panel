using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Services.Chaos;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>The Prize Counter on the shared GameWindow (WPF PrizeCounterHostService).</summary>
public sealed partial class GameWindowTests
{
    private sealed class ShopWire : HttpMessageHandler
    {
        internal readonly List<string> Urls = new();
        internal bool Ok = true;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            lock (Urls) Urls.Add(r.RequestUri!.ToString() + " " + string.Join(",", r.Headers.GetValues("X-Auth-Token")));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(
                (Ok ? "{\"ok\":true,\"tabs\":[{\"id\":\"rain-clothes\"},{\"id\":\"kart\",\"shelves\":[{\"rows\":[{\"id\":\"rain.x\"},{\"id\":\"kart.y\"}]}]}]}" : "{\"ok\":false,\"reason\":\"owned\"}")) });
        }
    }

    private static void RunCounter(Action<ConditioningControlPanel.Avalonia.Views.Windows.MainShellWindow, ShopWire, List<JObject>> body) => Run((shell, launcher) =>
    {
        var s = CoreSettings.Current;
        var (oldHttp, oldBase, oldSignIn, oldSecret, oldProbe) = (GameWindow.CounterHttp, GameWindow.CounterServerBase, GameWindow.CounterSignIn, CoreSecrets.RetrieveProvider, UiMotionPreference.OsProbe);
        var (oldId, oldKey, oldEnabled) = (s.UnifiedId, s.PanicKey, s.PanicKeyEnabled);
        var wire = new ShopWire();
        launcher.Hide();
        try
        {
            GameWindow.CounterHttp = () => new HttpClient(wire);   // no network in tests
            GameWindow.CounterServerBase = () => "http://shop.test";
            CoreSecrets.RetrieveProvider = n => n == CoreSecrets.AuthToken ? "tok" : null;   // P02: never the keyring
            GameWindow.CounterSignIn = _ => throw new InvalidOperationException("no dialog in this test");
            body(shell, wire, new List<JObject>());
        }
        finally
        {
            (GameWindow.CounterHttp, GameWindow.CounterServerBase, GameWindow.CounterSignIn, CoreSecrets.RetrieveProvider, UiMotionPreference.OsProbe) = (oldHttp, oldBase, oldSignIn, oldSecret, oldProbe);
            UiMotionPreference.CacheStamp = long.MinValue;   // drop a cached probe from this test
            (s.UnifiedId, s.PanicKey, s.PanicKeyEnabled) = (oldId, oldKey, oldEnabled);
        }
    });

    private static JObject AwaitReply(List<JObject> sent, string reqId)
    {
        for (var until = DateTime.UtcNow.AddSeconds(10); DateTime.UtcNow < until; Thread.Sleep(10), Dispatcher.UIThread.RunJobs())
            if (sent.FirstOrDefault(o => (string?)o["type"] == "reply" && (string?)o["reqId"] == reqId) is { } r) return (JObject)r["body"]!;
        throw new TimeoutException("no reply for " + reqId);
    }

    private static GameWindow OpenCounter(List<JObject> sent, Action<string>? onClosed = null, string? tab = null)
    {
        var w = GameWindow.LaunchPrizeCounter("glassroad", tab, onClosed)!;
        w.Posted += json => sent.Add(JObject.Parse(json));
        w.Activate();
        Dispatcher.UIThread.RunJobs();   // IsActive lands on the next frame
        w.HandleMessage("{\"type\":\"ready\",\"protocol\":1}");
        return w;
    }

    [Fact]
    public void PrizeCounter_ProfileWearSavesRefusesAndStopsOnPanic() => RunCounter((shell, _, sent) =>
    {
        var s = CoreSettings.Current;
        var oldLook = s.ProfileCosmetics;
        var oldAccount = CoreAccount.UnifiedUserId;
        var oldWear = GameWindow.CounterWearProfile;
        try
        {
            s.UnifiedId = "counter-profile";
            GameWindow.CounterWearProfile = shell.WearProfileItemFromCounter;
            CoreAccount.UnifiedUserId = s.UnifiedId;
            s.ProfileCosmetics = new ConditioningControlPanel.Models.ProfileCosmetics();
            PrizeOwnership.ResetHeld();
            PrizeOwnership.ApplySnapshot(s.UnifiedId, 1, new[] { "cos.prime.frame.room-host", "cos.profile.avatar.emi-pixel", "cos.profile.frame.gilt" });
            var w = OpenCounter(sent);
            Assert.Equal(new[] { "desk", "chess", "profile", "kart" }, ((JArray)sent.Single(x => (string?)x["type"] == "init")["wears"]!).Values<string>());
            w.HandleMessage("{\"type\":\"wear\",\"id\":\"prime.frame.room-host\"}");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("prime.frame.room-host", s.ProfileCosmetics.FrameId);
            Assert.True((bool)sent.Last(x => (string?)x["type"] == "worn")["ok"]!);
            w.HandleMessage("{\"type\":\"wear\",\"id\":\"profile.frame.lace\"}");
            Dispatcher.UIThread.RunJobs();
            var refused = sent.Last(x => (string?)x["type"] == "worn");
            Assert.Equal("profile.frame.lace", (string?)refused["id"]);
            Assert.False((bool)refused["ok"]!);
            Assert.Equal("prime.frame.room-host", s.ProfileCosmetics.FrameId);
            w.HandleMessage("{\"type\":\"wear\",\"id\":\"profile.avatar.emi-pixel\"}");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("profile.avatar.emi-pixel", s.ProfileCosmetics.AvatarId);
            Assert.True((bool)sent.Last(x => (string?)x["type"] == "worn")["ok"]!);
            w.HandleMessage("{\"type\":\"wear\",\"id\":\"profile.frame.gilt\"}");
            GameWindow.CloseAllForPanic();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("prime.frame.room-host", s.ProfileCosmetics.FrameId);
            Assert.False(w.IsVisible);
        }
        finally
        {
            s.ProfileCosmetics = oldLook;
            CoreAccount.UnifiedUserId = oldAccount;
            GameWindow.CounterWearProfile = oldWear;
            PrizeOwnership.ResetHeld();
        }
    });

    /// <summary>WPF BuildInit (:617-626, :659, WornNow :671-686): the init carries what the account wears now in the
    /// in-place families (profile frame and picture, EMI's desk hat and toy, owned only), the active mod's Disco hues and
    /// the colour the pink filter draws (the player's pick first, else the mod's filter colour).</summary>
    [Fact]
    public void PrizeCounter_InitCarriesWornDiscoAndFogColour() => RunCounter((shell, _, sent) =>
    {
        var s = CoreSettings.Current;
        var (oldLook, oldAccount, oldHat, oldToy, oldPink) = (s.ProfileCosmetics, CoreAccount.UnifiedUserId, s.EmiDeskHat, s.EmiDeskToy, s.PinkFilterColor);
        var (oldDisco, oldRgb) = (PrizeCounterSession.DiscoPaletteNow, PrizeCounterSession.FilterRgbNow);
        try
        {
            s.UnifiedId = "counter-worn";
            CoreAccount.UnifiedUserId = s.UnifiedId;
            PrizeOwnership.ResetHeld();
            PrizeOwnership.ApplySnapshot(s.UnifiedId, 1, new[] { "cos.prime.frame.room-host", "cos.profile.avatar.emi-pixel", "cos.desk.hat.party" });
            s.ProfileCosmetics = new ConditioningControlPanel.Models.ProfileCosmetics { FrameId = "prime.frame.room-host", AvatarId = "profile.avatar.emi-pixel" };
            // An unowned toy is never reported as worn (WPF Clamp against the known grants).
            (s.EmiDeskHat, s.EmiDeskToy) = ("desk.hat.party", "desk.toy.rubber-duck");
            PrizeCounterSession.DiscoPaletteNow = () => new ConditioningControlPanel.BubbleCore.DiscoPalette(0x112233, 0xAABBCC);
            PrizeCounterSession.FilterRgbNow = () => ((byte)0x10, (byte)0x20, (byte)0x30);
            s.PinkFilterColor = "#00FF7F";

            var w = OpenCounter(sent);
            var init = sent.Single(o => (string?)o["type"] == "init");
            Assert.Equal(new[] { "prime.frame.room-host", "profile.avatar.emi-pixel", "desk.hat.party" }, ((JArray)init["worn"]!).Values<string>());
            Assert.Equal(new[] { "#112233", "#aabbcc" }, ((JArray)init["disco"]!).Values<string>());
            Assert.Equal("#00ff7f", (string?)init["fogColour"]);

            // No pick of the player's own: the mod's filter colour; a later wear shows in the next init.
            s.PinkFilterColor = "";
            s.EmiDeskHat = null;
            sent.Clear(); w.HandleMessage("{\"type\":\"ready\"}");
            var again = sent.Single(o => (string?)o["type"] == "init");
            Assert.Equal("#102030", (string?)again["fogColour"]);
            Assert.Equal(new[] { "prime.frame.room-host", "profile.avatar.emi-pixel" }, ((JArray)again["worn"]!).Values<string>());
            w.CloseFor("back");
            Dispatcher.UIThread.RunJobs();
        }
        finally
        {
            (s.ProfileCosmetics, CoreAccount.UnifiedUserId, s.EmiDeskHat, s.EmiDeskToy, s.PinkFilterColor) = (oldLook, oldAccount, oldHat, oldToy, oldPink);
            (PrizeCounterSession.DiscoPaletteNow, PrizeCounterSession.FilterRgbNow) = (oldDisco, oldRgb);
            PrizeOwnership.ResetHeld();
        }
    });

    /// <summary>WPF PrizeCounterHostService.AdoptOnUi (:767-774): the counter's wallet write goes through the ledger once,
    /// with the buy or sync source, the balance lands exactly, an unchanged or other-account reply writes nothing.</summary>
    [Fact]
    public void PrizeCounter_WalletAdoptionWritesLedgerOnce() => Run((_, _) =>
    {
        var s = CoreSettings.Current;
        var (oldId, oldSecret, oldOff, oldSp) = (s.UnifiedId, CoreSecrets.RetrieveProvider, s.OfflineMode, s.SkillPoints);
        var seen = new List<ConditioningControlPanel.Services.Prizes.SparkleChange>();
        EventHandler<ConditioningControlPanel.Services.Prizes.SparkleChange> h = (o, c) => { if (ReferenceEquals(o, s)) seen.Add(c); };
        ConditioningControlPanel.Services.Prizes.SparklesLedger.Changed += h;
        try
        {
            CoreSecrets.RetrieveProvider = n => n == CoreSecrets.AuthToken ? "tok" : null;   // never the keyring
            (s.UnifiedId, s.OfflineMode, s.SkillPoints) = ("acct-1", false, 100);
            V2PurchaseHead.AdoptSp("acct-1", true, 40);    // a receipt settles down
            V2PurchaseHead.AdoptSp("acct-1", true, 40);    // the same receipt again moves nothing
            V2PurchaseHead.AdoptSp("acct-1", false, 30);   // a stale read never lowers
            V2PurchaseHead.AdoptSp("acct-2", true, 999);   // somebody else's reply never lands
            V2PurchaseHead.AdoptSp("acct-1", false, 55);   // a newer read raises
            Assert.Equal(55, s.SkillPoints);
            Assert.Equal(new[] { (-60, 100, 40, ConditioningControlPanel.Services.Prizes.SparkleSource.CounterBuy), (15, 40, 55, ConditioningControlPanel.Services.Prizes.SparkleSource.Synced) },
                seen.Select(c => (c.Amount, c.Before, c.Balance, c.Source)));
        }
        finally
        {
            ConditioningControlPanel.Services.Prizes.SparklesLedger.Changed -= h;
            (s.UnifiedId, CoreSecrets.RetrieveProvider, s.OfflineMode, s.SkillPoints) = (oldId, oldSecret, oldOff, oldSp);
        }
    });

    /// <summary>WPF BuildInit / OnPageMessage: init never carries the token; a state read goes out with the door and
    /// comes back with Rain hidden (RainV2Gate off); a Rain buy is refused and never relayed.</summary>
    [Fact]
    public void PrizeCounter_InitRelayAndRainGate() => RunCounter((_, wire, sent) =>
    {
        CoreSettings.Current.UnifiedId = "acct-1";
        var w = OpenCounter(sent, tab: "kart");
        var init = sent.Single(o => (string?)o["type"] == "init");
        Assert.Equal("acct-1", (string?)init["identity"]!["unifiedId"]);
        Assert.Equal(("kart", "glassroad"), ((string?)init["tab"], (string?)init["from"]));
        Assert.NotNull(init["goes"]);
        Assert.Empty((JArray)init["goes"]!);
        Assert.Equal("Prize Counter", (string?)init["lexicon"]!["shop_title"]);
        Assert.Equal(new[] { "desk", "chess", "profile", "kart" }, ((JArray)init["wears"]!).Values<string>()); Assert.False((bool)init["reducedMotion"]!);
        Assert.DoesNotContain("tok", init.ToString());

        w.HandleMessage("{\"type\":\"request\",\"reqId\":\"r1\",\"op\":\"shop-state\"}");
        var state = AwaitReply(sent, "r1");
        Assert.Equal("http://shop.test/v2/shop/state?unified_id=acct-1&caps=" + ConditioningControlPanel.Services.PrizeCounter.PrizeCounterRelay.Caps + " tok", Assert.Single(wire.Urls));
        var tab = Assert.Single((JArray)state["tabs"]!);                   // the Rain tab gone, its row a hole
        Assert.Equal(("kart", JTokenType.Null), ((string?)tab["id"], tab["shelves"]![0]!["rows"]![0]!.Type));

        w.HandleMessage("{\"type\":\"request\",\"reqId\":\"r2\",\"op\":\"shop-buy\",\"idem\":\"i1\",\"body\":{\"itemId\":\"rain.x\"}}");
        Assert.Equal("unavailable", (string?)AwaitReply(sent, "r2")["reason"]);
        Assert.Single(wire.Urls);

        Assert.Same(w, GameWindow.LaunchPrizeCounter("", "chess"));   // another tab reloads; a blank door keeps the source (WPF :320)
        UiMotionPreference.OsProbe = () => false; UiMotionPreference.CacheStamp = long.MinValue;   // OS animations off (WPF :535)
        sent.Clear(); w.HandleMessage("{\"type\":\"ready\"}");
        var again = sent.Single(o => (string?)o["type"] == "init");
        Assert.Equal(("chess", "glassroad", true), ((string?)again["tab"], (string?)again["from"], (bool)again["reducedMotion"]!));
    });

    [Fact]
    public void PrizeCounter_GoRefusesGameDoorAndQueuesProfile() => RunCounter((_, _, sent) =>
    {
        var w = OpenCounter(sent);
        w.HandleMessage("{\"type\":\"go\",\"place\":\"profile\"}");
        Dispatcher.UIThread.RunJobs();
        Assert.True(w.IsVisible);
        w.CloseFor("back");
        var reasons = new List<string>();
        w = GameWindow.LaunchPrizeCounter("launcher", onClosed: reasons.Add)!;
        w.HandleMessage("{\"type\":\"go\",\"place\":\"unknown\"}");
        Dispatcher.UIThread.RunJobs();
        Assert.True(w.IsVisible);
        w.HandleMessage("{\"type\":\"go\",\"place\":\"profile\"}");
        Assert.True(w.IsVisible);
        Dispatcher.UIThread.RunJobs();
        Assert.False(w.IsVisible);
        Assert.Equal(new[] { "back" }, reasons);
    });

    [Fact]
    public void PrizeCounter_BuyReceiptNotesShopOnce() => RunCounter((_, wire, sent) =>
    {
        var old = GameWindow.CounterNoteEvent;
        var events = new List<string>();
        try
        {
            GameWindow.CounterNoteEvent = events.Add;
            CoreSettings.Current.UnifiedId = "acct-1";
            var w = OpenCounter(sent);
            w.HandleMessage("{\"type\":\"request\",\"reqId\":\"b1\",\"op\":\"shop-buy\",\"idem\":\"i1\",\"body\":{\"itemId\":\"kart.y\"}}");
            Assert.True((bool)AwaitReply(sent, "b1")["ok"]!);
            Assert.Equal(new[] { "e_shop" }, events);
            wire.Ok = false;
            w.HandleMessage("{\"type\":\"request\",\"reqId\":\"b2\",\"op\":\"shop-buy\",\"idem\":\"i2\",\"body\":{\"itemId\":\"kart.y\"}}");
            Assert.False((bool)AwaitReply(sent, "b2")["ok"]!);
            Assert.Equal(new[] { "e_shop" }, events);
        }
        finally { GameWindow.CounterNoteEvent = old; }
    });

    /// <summary>WPF SignInFromPage: signed out answers signed_out; signin opens the sign-in, then pins and reloads.</summary>
    [Fact]
    public void PrizeCounter_SignInFromThePage_PinsTheAccountAndReloads() => RunCounter((_, wire, sent) =>
    {
        CoreSettings.Current.UnifiedId = null;
        var w = OpenCounter(sent);
        w.HandleMessage("{\"type\":\"request\",\"reqId\":\"r1\",\"op\":\"shop-state\"}");
        Assert.Equal("signed_out", (string?)AwaitReply(sent, "r1")["reason"]);
        Assert.Empty(wire.Urls);

        int dialogs = 0;
        GameWindow.CounterSignIn = _ => { dialogs++; CoreSettings.Current.UnifiedId = "acct-2"; return Task.CompletedTask; };
        w.HandleMessage("{\"type\":\"signin\"}"); Dispatcher.UIThread.RunJobs();
        Assert.Equal((1, false), (dialogs, w.IsReady));                      // the page loads again
        sent.Clear();
        w.HandleMessage("{\"type\":\"ready\"}");
        Assert.Equal("acct-2", (string?)sent.Single(o => (string?)o["type"] == "init")["identity"]!["unifiedId"]);
        w.HandleMessage("{\"type\":\"request\",\"reqId\":\"r2\",\"op\":\"shop-state\"}");
        Assert.True((bool)AwaitReply(sent, "r2")["ok"]!);
        Assert.Equal("http://shop.test/v2/shop/state?unified_id=acct-2&caps=" + ConditioningControlPanel.Services.PrizeCounter.PrizeCounterRelay.Caps + " tok", Assert.Single(wire.Urls));
    });

    /// <summary>WPF CloseFor / NotifyOpeners: each opener hears back, panic or app-exit once; a throwing one starves none.</summary>
    [Fact]
    public void PrizeCounter_OpenersHearBackPanicAndAppExit() => RunCounter((shell, _, sent) =>
    {
        var heard = new List<string>();
        OpenCounter(sent, r => heard.Add("a:" + r));
        GameWindow.LaunchPrizeCounter("piecebypiece", null, _ => throw new InvalidOperationException("bad opener"));
        GameWindow.LaunchPrizeCounter("piecebypiece", null, r => heard.Add("b:" + r));
        GameWindow.OpenForTests(GameWindow.PrizeCounterId)!.HandleMessage("{\"type\":\"close\",\"reason\":\"back\"}"); Dispatcher.UIThread.RunJobs();
        Assert.Equal(new[] { "a:back", "b:back" }, heard);
        heard.Clear();
        OpenCounter(sent, r => heard.Add(r));
        GameWindow.CloseAllForPanic(); Dispatcher.UIThread.RunJobs();
        OpenCounter(sent, r => heard.Add(r));
        GameWindow.CloseCounterForExit(); Dispatcher.UIThread.RunJobs();
        Assert.Equal(new[] { "panic", "app-exit" }, heard);
        Assert.False(GameWindow.IsAnyOpen());
    });

    [Fact]
    public void PrizeCounter_ClosesBeforeChaosPanicHandoff() => RunCounter((shell, _, sent) =>
    {
        var s = CoreSettings.Current;
        var oldOverride = s.PanicOverridesAll;
        var metaProperty = typeof(ChaosMeta).GetProperty(nameof(ChaosMeta.State))!;
        var oldMeta = ChaosMeta.State;
        var heard = new List<(string reason, bool held)>();
        try
        {
            metaProperty.SetValue(null, new ChaosMetaState());
            s.PanicKey = "F8"; s.PanicKeyEnabled = true; s.PanicOverridesAll = false;
            ConditioningControlPanel.Avalonia.Views.Chaos.ChaosRunHost.StartRun(new() { DurationSec = 60, WaveCount = 3, BoonDraftEnabled = false });
            ConditioningControlPanel.Avalonia.Views.Chaos.ChaosRunHost.Overlay!.FinishCountdown();
            ConditioningControlPanel.Avalonia.Views.Chaos.ChaosRunHost.StopTimerForTests();
            void OpenShop() => OpenCounter(sent, reason => heard.Add((reason, ConditioningControlPanel.Avalonia.Views.Chaos.ChaosRunHost.IsManuallyPaused)));
            OpenShop();
            shell.HandlePanicKeyPress(DateTime.UtcNow);
            Assert.Equal(("panic", false), Assert.Single(heard));
            Assert.Null(GameWindow.OpenForTests(GameWindow.PrizeCounterId));
            Assert.True(ConditioningControlPanel.Avalonia.Views.Chaos.ChaosRunHost.IsManuallyPaused);
            OpenShop();
            shell.HandlePanicKeyPress(DateTime.UtcNow);
            Assert.Equal(("panic", true), heard[1]);
            Assert.Equal(2, heard.Count);
            Assert.Null(GameWindow.OpenForTests(GameWindow.PrizeCounterId));
            Assert.False(ConditioningControlPanel.Avalonia.Views.Chaos.ChaosRunHost.IsDescending);
            Assert.True(ConditioningControlPanel.Avalonia.Views.Chaos.ChaosRunHost.IsActive);
        }
        finally
        {
            try
            {
                ConditioningControlPanel.Avalonia.Views.Chaos.ChaosRunHost.ForceShutdown();
                s.PanicOverridesAll = oldOverride;
            }
            finally { metaProperty.SetValue(null, oldMeta); }
        }
    });

    [Theory]
    [InlineData(GameWindow.DtrhId, false)]
    [InlineData("breakoutdemo", true)]
    [InlineData(GameWindow.FypId, false)]
    public void PrizeCounter_ClosesBeforeTheLegacyPanicHandOff(string gameId, bool gameSuspends) => RunCounter((shell, _, sent) =>
    {
        var settings = CoreSettings.Current;
        settings.PanicKey = "F8";
        settings.PanicKeyEnabled = true;
        settings.PanicOverridesAll = false;
        var events = new List<string>();
        var game = new GameWindow(GameWindow.Games[gameId]);
        game.Show();
        game.Closed += (_, _) => events.Add("game closed");
        game.Posted += json =>
        {
            if ((string?)JObject.Parse(json)["type"] == "suspend") events.Add("game suspended");
        };
        var counter = OpenCounter(sent, reason => events.Add("counter " + reason));

        shell.HandlePanicKeyPress(new DateTime(2026, 12, 2));
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(new[] { "counter panic", gameSuspends ? "game suspended" : "game closed" }, events);
        Assert.False(counter.IsVisible);
        Assert.Equal(gameSuspends, game.IsVisible);
        Assert.Equal(0, shell.PanicPressCountForTest);
    });

    /// <summary>WPF TryRacePauseOnEscape: a first Escape is the counter's back, a second inside 2 s a full panic.</summary>
    [Fact]
    public void PrizeCounter_EscapeIsItsBack_ASecondEscapeIsAPanic() => RunCounter((shell, _, sent) =>
    {
        var s = CoreSettings.Current;
        (s.PanicKey, s.PanicKeyEnabled) = ("Escape", true);
        var heard = new List<string>();
        var w = OpenCounter(sent, r => heard.Add(r));
        Assert.Same(w, GameWindow.EscapePauseInFront());
        sent.Clear();
        var t0 = new DateTime(2026, 1, 1, 12, 0, 0);
        shell.HandlePanicKeyPress(t0); Dispatcher.UIThread.RunJobs();
        Assert.Equal(("kept-escape", true), ((string?)Assert.Single(sent)["type"], GameWindow.IsAnyOpen()));
        shell.HandlePanicKeyPress(t0.AddSeconds(1)); Dispatcher.UIThread.RunJobs();
        Assert.Equal((false, "panic"), (GameWindow.IsAnyOpen(), Assert.Single(heard)));
    });

    /// <summary>WPF PrizeCounterHostService.RouteWear (:219) + DeskEquipSync.WearFromCounter (:85):
    /// desk wear persists owned hats/toys, refreshes a live EMI desk, refuses unowned/unknown items,
    /// and panic cancels a queued wear.</summary>
    [Fact]
    public void PrizeCounter_DeskWearSavesRefreshesLiveDeskRefusesUnownedAndStopsOnPanic() => RunCounter((_, _, sent) =>
    {
        var s = CoreSettings.Current;
        var (oldAccount, oldHat, oldToy, oldStamp, oldOwed) = (CoreAccount.UnifiedUserId, s.EmiDeskHat, s.EmiDeskToy, s.EmiDeskEquipUpdatedMs, s.EmiDeskEquipPushOwed);
        ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk.EmiDeskWindow? desk = null;
        try
        {
            s.UnifiedId = "counter-desk";
            CoreAccount.UnifiedUserId = s.UnifiedId;
            (s.EmiDeskHat, s.EmiDeskToy, s.EmiDeskEquipPushOwed) = (null, null, false);
            PrizeOwnership.ResetHeld();
            PrizeOwnership.ApplySnapshot(s.UnifiedId, 1, new[] { "cos.desk.hat.party", "cos.desk.toy.rubber-duck", "cos.desk.toy.snow-globe" });
            desk = new ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk.EmiDeskWindow();

            var w = GameWindow.LaunchPrizeCounter("wallet", "desk")!;
            w.Posted += json => sent.Add(JObject.Parse(json));
            w.HandleMessage("{\"type\":\"ready\",\"protocol\":1}");
            Assert.Equal(new[] { "desk", "chess", "profile" }, ((JArray)sent.Single(x => (string?)x["type"] == "init")["wears"]!).Values<string>());

            w.HandleMessage("{\"type\":\"wear\",\"id\":\"desk.hat.party\"}");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("desk.hat.party", s.EmiDeskHat);
            Assert.Equal("desk.hat.party", desk.DeskItems.Hat);
            Assert.True(s.EmiDeskEquipPushOwed);
            Assert.True((bool)sent.Last(x => (string?)x["type"] == "worn")["ok"]!);

            // Unowned desk item is refused and leaves the worn hat untouched.
            w.HandleMessage("{\"type\":\"wear\",\"id\":\"desk.hat.top-hat\"}");
            Dispatcher.UIThread.RunJobs();
            var refused = sent.Last(x => (string?)x["type"] == "worn");
            Assert.Equal("desk.hat.top-hat", (string?)refused["id"]);
            Assert.False((bool)refused["ok"]!);
            Assert.Equal("desk.hat.party", s.EmiDeskHat);

            w.HandleMessage("{\"type\":\"wear\",\"id\":\"desk.toy.rubber-duck\"}");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("desk.toy.rubber-duck", s.EmiDeskToy);
            Assert.Equal("desk.toy.rubber-duck", desk.DeskItems.Toy);
            Assert.True((bool)sent.Last(x => (string?)x["type"] == "worn")["ok"]!);

            // Queued desk wear is cancelled on panic.
            w.HandleMessage("{\"type\":\"wear\",\"id\":\"desk.toy.snow-globe\"}");
            GameWindow.CloseAllForPanic();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("desk.toy.rubber-duck", s.EmiDeskToy);
            Assert.False(w.IsVisible);
        }
        finally
        {
            desk?.Close();
            CoreAccount.UnifiedUserId = oldAccount;
            (s.EmiDeskHat, s.EmiDeskToy, s.EmiDeskEquipUpdatedMs, s.EmiDeskEquipPushOwed) = (oldHat, oldToy, oldStamp, oldOwed);
            PrizeOwnership.ResetHeld();
        }
    });

    /// <summary>WPF PrizeCounterHostService.RouteWear (:220) + PieceByPieceHostService.WearFromCounter (:85):
    /// chess wear clamps to grants, saves with owed flag, refreshes an open Piece by Piece board, refuses unowned,
    /// and panic cancels a queued wear.</summary>
    [Fact]
    public void PrizeCounter_ChessWearSavesUpdatesLiveBoardRefusesUnownedAndStopsOnPanic() => RunCounter((_, _, sent) =>
    {
        var s = CoreSettings.Current;
        var (oldAccount, oldLook, oldPbpBase) = (CoreAccount.UnifiedUserId, s.ChessLook, GameWindow.PbpServerBase);
        try
        {
            GameWindow.PbpServerBase = () => null;
            s.UnifiedId = "counter-chess";
            CoreAccount.UnifiedUserId = s.UnifiedId;
            s.ChessLook = null;
            PrizeOwnership.ResetHeld();
            PrizeOwnership.ApplySnapshot(s.UnifiedId, 1, new[] { "cos.chess.set.royal-capes", "cos.prime.banner.arena", "cos.chess.insignia.star" });

            var board = GameWindow.Launch(GameWindow.PbpId)!;
            board.PbpOsAnimations = () => Task.FromResult(true);
            var boardSent = new List<JObject>();
            board.Posted += json => boardSent.Add(JObject.Parse(json));
            board.HandleMessage("{\"type\":\"ready\"}");
            Dispatcher.UIThread.RunJobs();
            boardSent.Clear();

            // The board is up: its door slides the sheet down inside the board's window (WPF GameCounterSheet).
            Assert.Null(GameWindow.LaunchPrizeCounter("piecebypiece", "chess"));
            var w = CounterUnderTest.Now()!;
            Assert.True(w.IsSheetOver(board));
            sent = w.Sent;   // the sheet's page frames
            w.Ready();
            Assert.Equal(new[] { "desk", "chess", "profile" }, ((JArray)sent.Single(x => (string?)x["type"] == "init")["wears"]!).Values<string>());

            w.HandleMessage("{\"type\":\"wear\",\"id\":\"chess.set.royal-capes\"}");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("chess.set.royal-capes", ConditioningControlPanel.Services.PieceByPiece.PbpLookRules.Read(s.ChessLook).Look.Set);
            Assert.True(ConditioningControlPanel.Services.PieceByPiece.PbpLookRules.IsOwed(s.ChessLook));
            Assert.True((bool)sent.Last(x => (string?)x["type"] == "worn")["ok"]!);
            Assert.Equal("chess.set.royal-capes", (string?)boardSent.Last(x => (string?)x["type"] == "pbp:look")["look"]!["set"]);

            w.HandleMessage("{\"type\":\"wear\",\"id\":\"prime.banner.arena\"}");
            Dispatcher.UIThread.RunJobs();
            var look = ConditioningControlPanel.Services.PieceByPiece.PbpLookRules.Read(s.ChessLook).Look;
            Assert.Equal(("chess.set.royal-capes", "prime.banner.arena"), (look.Set, look.Banner));
            Assert.True((bool)sent.Last(x => (string?)x["type"] == "worn")["ok"]!);

            // Unowned chess item is refused and leaves the look untouched.
            w.HandleMessage("{\"type\":\"wear\",\"id\":\"chess.insignia.heart\"}");
            Dispatcher.UIThread.RunJobs();
            var refused = sent.Last(x => (string?)x["type"] == "worn");
            Assert.Equal("chess.insignia.heart", (string?)refused["id"]);
            Assert.False((bool)refused["ok"]!);
            Assert.Null(ConditioningControlPanel.Services.PieceByPiece.PbpLookRules.Read(s.ChessLook).Look.Insignia);

            // Queued chess wear is cancelled on panic.
            w.HandleMessage("{\"type\":\"wear\",\"id\":\"chess.insignia.star\"}");
            GameWindow.CloseAllForPanic();
            Dispatcher.UIThread.RunJobs();
            Assert.Null(ConditioningControlPanel.Services.PieceByPiece.PbpLookRules.Read(s.ChessLook).Look.Insignia);
            Assert.Null(CounterUnderTest.Now());
        }
        finally
        {
            GameWindow.PbpServerBase = oldPbpBase;
            CoreAccount.UnifiedUserId = oldAccount;
            s.ChessLook = oldLook;
            PrizeOwnership.ResetHeld();
        }
    });

    /// <summary>WPF PrizeCounterHostService.RouteWear (:214) + GlassroadHostService.OnCounterClosed (:343):
    /// a kart is listed and worn only from Glassroad (closing with wear and handing the item to the garage's
    /// owned frame with focus); elsewhere it stays open; panic cancels a queued kart wear.</summary>
    [Fact]
    public void PrizeCounter_KartWearFromGarageClosesWithWornItemAndElsewhereStaysOpen() => RunGlassroad((_, _, _) =>
    {
        var oldAccount = CoreAccount.UnifiedUserId;
        try
        {
            CoreSettings.Current.UnifiedId = "counter-kart";
            CoreAccount.UnifiedUserId = "counter-kart";
            PrizeOwnership.ResetHeld();
            PrizeOwnership.ApplySnapshot("counter-kart", 1, new[] { "cos.kart.outfit.ballerina", "cos.prime.paint.host-gold" });

            // Outside the garage: kart is not advertised and wear leaves the counter open with no worn reply.
            var walletCounter = GameWindow.LaunchPrizeCounter("wallet", "kart")!;
            var walletSent = new List<JObject>();
            walletCounter.Posted += json => walletSent.Add(JObject.Parse(json));
            walletCounter.HandleMessage("{\"type\":\"ready\",\"protocol\":1}");
            Assert.DoesNotContain("kart", ((JArray)walletSent.Single(x => (string?)x["type"] == "init")["wears"]!).Values<string>());
            walletCounter.HandleMessage("{\"type\":\"wear\",\"id\":\"kart.outfit.ballerina\"}");
            Dispatcher.UIThread.RunJobs();
            Assert.True(walletCounter.IsVisible);
            Assert.DoesNotContain(walletSent, x => (string?)x["type"] == "worn");
            walletCounter.CloseFor("back");
            Dispatcher.UIThread.RunJobs();

            // From Glassroad: kart is advertised, wear closes back to the garage with owned.wear and focus.
            var race = GameWindow.Launch(GameWindow.GlassroadId)!;
            var raceSent = new List<JObject>();
            race.Posted += json => raceSent.Add(JObject.Parse(json));
            race.HandleMessage("{\"type\":\"ready\"}");
            raceSent.Clear();
            race.HandleMessage("{\"type\":\"open-prize-counter\"}");
            Dispatcher.UIThread.RunJobs();

            var counter = CounterUnderTest.Now()!;
            Assert.True(counter.IsSheetOver(race));   // WPF GameCounterSheet: the sheet inside the race's window
            var shopSent = counter.Sent;
            counter.Ready();
            Assert.Equal(new[] { "desk", "chess", "profile", "kart" }, ((JArray)shopSent.Single(x => (string?)x["type"] == "init")["wears"]!).Values<string>());

            raceSent.Clear();
            counter.HandleMessage("{\"type\":\"wear\",\"id\":\"kart.outfit.ballerina\"}");
            Dispatcher.UIThread.RunJobs();
            Assert.Null(CounterUnderTest.Now());
            var owned = raceSent.Single(x => (string?)x["type"] == "owned");
            Assert.Equal("kart.outfit.ballerina", (string?)owned["wear"]);
            Assert.Contains("cos.kart.outfit.ballerina", ((JArray)owned["grants"]!).Values<string>());

            // Queued kart wear is cancelled on panic and Glassroad receives no owned frame.
            race.HandleMessage("{\"type\":\"open-prize-counter\"}");
            Dispatcher.UIThread.RunJobs();
            var counter2 = CounterUnderTest.Now()!;
            raceSent.Clear();
            counter2.HandleMessage("{\"type\":\"wear\",\"id\":\"prime.paint.host-gold\"}");
            GameWindow.CloseAllForPanic();
            Dispatcher.UIThread.RunJobs();
            Assert.False(GameWindow.IsAnyOpen());
            Assert.DoesNotContain(raceSent, x => (string?)x["type"] == "owned");
        }
        finally
        {
            CoreAccount.UnifiedUserId = oldAccount;
            PrizeOwnership.ResetHeld();
        }
    });

    private static Task RunCounterAsync(Func<ConditioningControlPanel.Avalonia.Views.Windows.MainShellWindow, List<JObject>, Task> body) =>
        CCP.Avalonia.Testing.AvaloniaTestDispatcher.RunAsync(async () =>
        {
            if (Application.Current is null)
                global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            var root = System.IO.Directory.CreateTempSubdirectory("prize-pulse-").FullName;
            var oldProvider = CoreSettings.ServiceProvider;
            var (oldServer, oldHttp, oldBase, oldSignIn, oldSecret, oldProbe) =
                (GameWindow.Server, GameWindow.CounterHttp, GameWindow.CounterServerBase, GameWindow.CounterSignIn, CoreSecrets.RetrieveProvider, UiMotionPreference.OsProbe);
            var lifetimeField = typeof(global::Avalonia.Application).GetField("_applicationLifetime", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            var oldLifetime = lifetimeField.GetValue(global::Avalonia.Application.Current);
            ConditioningControlPanel.Services.SettingsService? service = null;
            WebAssetServer? server = null;
            ConditioningControlPanel.Avalonia.Views.Windows.MainShellWindow? shell = null;
            try
            {
                service = new ConditioningControlPanel.Services.SettingsService(System.IO.Path.Combine(root, "settings.json"));
                CoreSettings.ServiceProvider = () => service;
                var s = service.Current;
                s.Welcomed = true;
                s.FirstRunAssetsPromptShown = true;
                s.HasAcceptedAgeVerification = true;
                s.LastSeenVersion = CoreReleaseContent.AppVersion;
                s.WhatMovedCardShown = 1;
                s.LauncherSoundEnabled = false;
                s.GentleVisuals = false;
                s.MotionLevel = ConditioningControlPanel.Models.MotionLevel.Full;
                s.SeenFeatureIntros.Clear();
                s.SeenFeatureIntros.AddRange(ConditioningControlPanel.Avalonia.Views.Windows.FeatureIntros.All.Keys);
                StartupLadder.ResetForTests();
                ConditioningControlPanel.Avalonia.Views.Windows.FeatureIntroPopup.ResetForTests();
                server = new WebAssetServer(root);
                shell = new ConditioningControlPanel.Avalonia.Views.Windows.MainShellWindow();
                shell.Opened -= shell.OnUpgradeShellOpened;
                lifetimeField.SetValue(global::Avalonia.Application.Current,
                    new global::Avalonia.Controls.ApplicationLifetimes.ClassicDesktopStyleApplicationLifetime { MainWindow = shell, ShutdownMode = ShutdownMode.OnExplicitShutdown });
                GameWindow.Server = () => server;
                GameWindow.CounterHttp = () => new HttpClient(new ShopWire());
                GameWindow.CounterServerBase = () => "http://shop.test";
                CoreSecrets.RetrieveProvider = n => n == CoreSecrets.AuthToken ? "tok" : null;
                GameWindow.CounterSignIn = _ => throw new InvalidOperationException("no dialog in this test");
                UiMotionPreference.OsProbe = () => true;
                UiMotionPreference.CacheStamp = long.MinValue;
                shell.Show();
                Dispatcher.UIThread.RunJobs();
                await body(shell, new List<JObject>());
            }
            finally
            {
                if (shell != null)
                {
                    foreach (var w in shell.OwnedWindows.ToArray()) w.Close();
                    shell.StopOwnAvatarPulse();
                    shell.Close();
                }
                GameWindow.CloseAllForPanic();
                ConditioningControlPanel.Services.Safety.PanicAftermath.EndQuiet();
                lifetimeField.SetValue(global::Avalonia.Application.Current, oldLifetime);
                (GameWindow.Server, GameWindow.CounterHttp, GameWindow.CounterServerBase, GameWindow.CounterSignIn, CoreSecrets.RetrieveProvider, UiMotionPreference.OsProbe) =
                    (oldServer, oldHttp, oldBase, oldSignIn, oldSecret, oldProbe);
                UiMotionPreference.CacheStamp = long.MinValue;
                service?.TrySaveImmediate(suppressCloudBackup: true);
                service?.SealForReset();
                CoreSettings.ServiceProvider = oldProvider;
                StartupLadder.ResetForTests();
                ConditioningControlPanel.Avalonia.Views.Windows.FeatureIntroPopup.ResetForTests();
                server?.Dispose();
                Dispatcher.UIThread.RunJobs();
                try { System.IO.Directory.Delete(root, true); } catch { }
            }
        });

    /// <summary>WPF PrizeCounterHostService.GoTo (:752) + MainWindow.ProfileCosmetics.PulseOwnAvatarSoon (:496):
    /// "go profile" from the counter switches to the Profile tab and pulses the own avatar once.</summary>
    [Fact]
    public Task PrizeCounter_GoProfilePulsesOwnAvatarOnce() => RunCounterAsync(async (shell, sent) =>
    {
        shell.AvatarPulseDelay = TimeSpan.FromMilliseconds(20);
        shell.ShowTab("home");
        Dispatcher.UIThread.RunJobs();
        var profile = shell.ProfilePage!;
        Assert.Equal(0, profile.ProfileHeroAvatar.PulseStartCount);

        var w = GameWindow.LaunchPrizeCounter("wallet", "profile", _ => { })!;
        w.Posted += json => sent.Add(JObject.Parse(json));
        w.HandleMessage("{\"type\":\"ready\",\"protocol\":1}");
        Assert.Contains("profile", ((JArray)sent.Single(x => (string?)x["type"] == "init")["goes"]!).Values<string>());

        w.HandleMessage("{\"type\":\"go\",\"place\":\"profile\"}");
        Dispatcher.UIThread.RunJobs();
        Assert.False(w.IsVisible);
        Assert.True(shell.ProfilePage.IsVisible);

        for (var until = DateTime.UtcNow.AddSeconds(2); DateTime.UtcNow < until && shell.AvatarPulsePending; await Task.Delay(15)) { }
        var avatar = profile.MemberPlate.Portrait;
        Assert.NotNull(avatar);
        Assert.True(avatar.IsEffectivelyVisible);
        Assert.Equal(0, profile.ProfileHeroAvatar.PulseStartCount);
        Assert.Equal(1, avatar.PulseStartCount);
        Assert.True(avatar.IsPulsing);

        // Only pulses once (never repeats).
        await Task.Delay(60);
        Assert.Equal(1, avatar.PulseStartCount);
        shell.StopOwnAvatarPulse();
        Assert.False(avatar.IsPulsing);
    });

    /// <summary>PulseOwnAvatarSoon respects MotionLevel.Off, mid-flight Panic, hidden shell, and Window.Close().</summary>
    [Fact]
    public Task PrizeCounter_GoProfileRespectsMotionOffPanicHideAndClose() => RunCounterAsync(async (shell, _) =>
    {
        static async Task WaitWhilePendingAsync(ConditioningControlPanel.Avalonia.Views.Windows.MainShellWindow panel)
        {
            for (var until = DateTime.UtcNow.AddSeconds(2); DateTime.UtcNow < until && panel.AvatarPulsePending; await Task.Delay(15)) { }
        }

        var s = CoreSettings.Current;
        shell.ShowTab("home");
        Dispatcher.UIThread.RunJobs();
        shell.AvatarPulseDelay = TimeSpan.FromMilliseconds(20);
        var avatar = shell.ProfilePage!.ProfileHeroAvatar;

        // Motion Off: no pulse timer is armed at all, and an already-armed timer is cancelled.
        shell.AvatarPulseDelay = TimeSpan.FromSeconds(5);
        shell.PulseOwnAvatarSoon();
        Assert.True(shell.AvatarPulsePending);
        s.MotionLevel = ConditioningControlPanel.Models.MotionLevel.Off;
        GameWindow.CounterGoTo("profile");
        Dispatcher.UIThread.RunJobs();
        Assert.True(shell.ProfilePage.IsVisible);
        Assert.False(shell.AvatarPulsePending);
        Assert.Equal(0, avatar.PulseStartCount);
        shell.AvatarPulseDelay = TimeSpan.FromMilliseconds(20);

        // Mid-flight Panic cancels the pending pulse before it fires.
        s.MotionLevel = ConditioningControlPanel.Models.MotionLevel.Full;
        shell.PulseOwnAvatarSoon();
        Assert.True(shell.AvatarPulsePending);
        ConditioningControlPanel.Services.Safety.PanicAftermath.ArmQuiet(Environment.TickCount64);
        await WaitWhilePendingAsync(shell);
        Assert.False(shell.AvatarPulsePending);
        Assert.Equal(0, avatar.PulseStartCount);
        ConditioningControlPanel.Services.Safety.PanicAftermath.EndQuiet();

        // Hidden shell: timer ticks without pulsing or crashing.
        shell.PulseOwnAvatarSoon();
        Assert.True(shell.AvatarPulsePending);
        shell.Hide();
        await WaitWhilePendingAsync(shell);
        Assert.False(shell.AvatarPulsePending);
        Assert.Equal(0, avatar.PulseStartCount);

        // Calling Pulse twice replaces cleanly, leaving one active ring.
        shell.Show();
        shell.ShowTab("discord");
        Dispatcher.UIThread.RunJobs();
        var plan = ConditioningControlPanel.Services.OwnAvatarPulse.For(ConditioningControlPanel.Models.MotionLevel.Full, false)!.Value;
        avatar.Pulse(plan);
        Assert.True(avatar.IsPulsing);
        var startsBeforeReplace = avatar.PulseStartCount;
        avatar.Pulse(plan);
        Assert.True(avatar.IsPulsing);
        Assert.Equal(startsBeforeReplace + 1, avatar.PulseStartCount);
        Assert.Single(
            global::Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(avatar).OfType<global::Avalonia.Controls.Shapes.Ellipse>(),
            e => Equals(e.Tag, "avatar-pulse"));

        // PanicSurfaces.StopAll immediately cancels both active pulse and any pending delay timer.
        shell.AvatarPulseDelay = TimeSpan.FromSeconds(5);
        shell.PulseOwnAvatarSoon();
        Assert.True(shell.AvatarPulsePending);
        Assert.True(avatar.IsPulsing);
        ConditioningControlPanel.Avalonia.Views.Windows.PanicSurfaces.StopAll("prize-counter-pulse-test", shell);
        Assert.False(avatar.IsPulsing);
        Assert.False(shell.AvatarPulsePending);
        ConditioningControlPanel.Services.Safety.PanicAftermath.EndQuiet();

        // Window.Close() immediately stops any active pulse and pending timer; Pulse/CounterGoTo on a closed shell bail cleanly.
        avatar.Pulse(plan);
        Assert.True(avatar.IsPulsing);
        shell.AvatarPulseDelay = TimeSpan.FromSeconds(5);
        shell.PulseOwnAvatarSoon();
        Assert.True(shell.AvatarPulsePending);
        shell.Close();
        Assert.False(avatar.IsPulsing);
        Assert.False(shell.AvatarPulsePending);
        Dispatcher.UIThread.RunJobs();
        var startsAfterClose = avatar.PulseStartCount;
        avatar.Pulse(plan);
        Assert.False(avatar.IsPulsing);
        Assert.Equal(startsAfterClose, avatar.PulseStartCount);
        GameWindow.CounterGoTo("profile");
        shell.PulseOwnAvatarSoon();
        Assert.False(shell.AvatarPulsePending);
        Assert.Equal(startsAfterClose, avatar.PulseStartCount);
    });
}
