using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Games;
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
            Assert.Equal(new[] { "profile" }, ((JArray)sent.Single(x => (string?)x["type"] == "init")["wears"]!).Values<string>());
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

    /// <summary>WPF LauncherWindow WalletChip_Click (:250): the signed-in wallet opens the counter over the launcher
    /// (door "launcher"), the launcher stays up, a second click brings the same window forward, and panic closes it.</summary>
    [Fact]
    public void PrizeCounter_LauncherWalletOpensIt() => Run((shell, launcher) =>
    {
        var s = CoreSettings.Current;
        var (oldHttp, oldBase, oldSecret, oldIn, oldId, oldSp) = (GameWindow.CounterHttp, GameWindow.CounterServerBase, CoreSecrets.RetrieveProvider, CoreAccount.IsLoggedInProvider, s.UnifiedId, s.SkillPoints);
        try
        {
            GameWindow.CounterHttp = () => new HttpClient(new ShopWire());   // no network in tests
            GameWindow.CounterServerBase = () => "http://shop.test";
            CoreSecrets.RetrieveProvider = n => n == CoreSecrets.AuthToken ? "tok" : null;   // P02: never the keyring
            CoreAccount.IsLoggedInProvider = () => true;
            (s.UnifiedId, s.SkillPoints) = ("acct-1", 123);
            launcher.RefreshAccount();
            var chip = launcher.FindControl<global::Avalonia.Controls.Button>("SpChip")!;
            Assert.True(chip.IsVisible);
            chip.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(global::Avalonia.Controls.Button.ClickEvent));
            var w = GameWindow.LaunchPrizeCounter("", null)!;   // the open window, brought forward; a blank door keeps the source
            var sent = new List<JObject>();
            w.Posted += json => sent.Add(JObject.Parse(json));
            w.HandleMessage("{\"type\":\"ready\",\"protocol\":1}");
            Assert.Equal("launcher", (string?)sent.Single(o => (string?)o["type"] == "init")["from"]);
            Assert.True(launcher.IsVisible);
            chip.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(global::Avalonia.Controls.Button.ClickEvent));
            Assert.Same(w, GameWindow.LaunchPrizeCounter("", null));
            GameWindow.CloseAllForPanic();
            Assert.False(w.IsVisible);
            Assert.True(launcher.IsVisible);
        }
        finally
        {
            (GameWindow.CounterHttp, GameWindow.CounterServerBase, CoreSecrets.RetrieveProvider, CoreAccount.IsLoggedInProvider) = (oldHttp, oldBase, oldSecret, oldIn);
            (s.UnifiedId, s.SkillPoints) = (oldId, oldSp);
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
        Assert.Equal("Prize Counter", (string?)init["lexicon"]!["shop_title"]);
        Assert.Equal(new[] { "profile" }, ((JArray)init["wears"]!).Values<string>()); Assert.False((bool)init["reducedMotion"]!);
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
}
