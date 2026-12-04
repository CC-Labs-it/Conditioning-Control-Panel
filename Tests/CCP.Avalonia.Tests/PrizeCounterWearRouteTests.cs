using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.PieceByPiece;
using ConditioningControlPanel.Services.PrizeCounter;
using Newtonsoft.Json.Linq;
using Xunit;
using AvApp = ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;

/// <summary>Row pc-1124-76: Prize Counter Wear routes all five chess finishes and every shop family
/// across Core rules, PBP wardrobe, EmiDesk items, Glassroad garage return, and GameWindow.PrizeCounter.</summary>
public sealed class PrizeCounterWearRouteTests
{
    private static void Platform()
    {
        if (Application.Current is null)
            AppBuilder.Configure<AvApp>()
                .WithInterFont().With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
    }

    private sealed class EquipWire(string reply = "{\"ok\":true}") : HttpMessageHandler
    {
        internal readonly List<(HttpMethod Method, string Url, string Body)> Calls = new();
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            var body = r.Content == null ? "" : await r.Content.ReadAsStringAsync(ct);
            lock (Calls) Calls.Add((r.Method, r.RequestUri!.ToString(), body));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(reply) };
        }
    }

    [Fact]
    public void RouteWear_DispatchesEveryFamily_AndKartAwayFromGarageReturnsGarage() => AvaloniaTestDispatcher.Run(() =>
    {
        Platform();
        var (oldDesk, oldChess, oldProfile, oldRain) = (
            GameWindow.CounterWearDesk, GameWindow.CounterWearChess,
            GameWindow.CounterWearProfile, GameWindow.CounterOpenRainWardrobe);
        var seen = new List<string>();
        try
        {
            GameWindow.CounterWearDesk = id => { seen.Add("desk:" + id); return true; };
            GameWindow.CounterWearChess = id => { seen.Add("chess:" + id); return true; };
            GameWindow.CounterWearProfile = id => { seen.Add("profile:" + id); return false; };
            GameWindow.CounterOpenRainWardrobe = id => { seen.Add("rain:" + id); return true; };

            Assert.Equal("desk", GameWindow.RouteWear("desk.hat.party", "wallet"));
            Assert.Equal("chess", GameWindow.RouteWear("chess.banner.crest", "wallet"));
            foreach (var finish in new[] { "chess.finish.polka", "chess.finish.marble", "chess.finish.contour", "chess.finish.opal", "chess.finish.kintsugi" })
                Assert.Equal("chess", GameWindow.RouteWear(finish, "wallet"));
            Assert.Equal("chess", GameWindow.RouteWear("chess.board.arcade", "wallet"));
            Assert.Equal("chess", GameWindow.RouteWear("chess.companion.emi", "wallet"));
            Assert.Equal("refused", GameWindow.RouteWear("profile.frame.gilt", "wallet"));
            Assert.Equal("garage", GameWindow.RouteWear("kart.outfit.pit-crew", "wallet"));
            Assert.Equal("refused", GameWindow.RouteWear("rain.dress.rose-flare", "wallet")); // RainV2Gate.On is false
            Assert.Equal("refused", GameWindow.RouteWear("jackpot_remix", "wallet"));
            Assert.Null(GameWindow.CounterWornItem);
            Assert.Equal(new[]
            {
                "desk:desk.hat.party", "chess:chess.banner.crest",
                "chess:chess.finish.polka", "chess:chess.finish.marble", "chess:chess.finish.contour",
                "chess:chess.finish.opal", "chess:chess.finish.kintsugi",
                "chess:chess.board.arcade", "chess:chess.companion.emi", "profile:profile.frame.gilt",
            }, seen);

            Assert.Equal("kart", GameWindow.RouteWear("kart.outfit.ballerina", "glassroad"));
            Assert.Equal("kart.outfit.ballerina", GameWindow.CounterWornItem);
        }
        finally
        {
            GameWindow.RouteWear(null, "wallet");
            (GameWindow.CounterWearDesk, GameWindow.CounterWearChess, GameWindow.CounterWearProfile, GameWindow.CounterOpenRainWardrobe) =
                (oldDesk, oldChess, oldProfile, oldRain);
        }
    });

    [Fact]
    public void WearChessFromCounter_UpdatesOwnedFinish_RefusesUnowned_AndNotifiesOpenBoard() => AvaloniaTestDispatcher.Run(() =>
    {
        Platform();
        var root = Directory.CreateTempSubdirectory("pbp-wear-").FullName;
        var server = new WebAssetServer(root);
        var oldProvider = CoreSettings.ServiceProvider;
        var (oldServer, oldAccount, oldPbpBase, oldPbpHttp, oldSecret) = (
            GameWindow.Server, CoreAccount.UnifiedUserId, GameWindow.PbpServerBase, GameWindow.PbpHttpClient, CoreSecrets.RetrieveProvider);
        var wire = new EquipWire();
        try
        {
            var settings = new SettingsService();
            CoreSettings.ServiceProvider = () => settings;
            settings.Current.UnifiedId = "chess-wear-acct";
            CoreAccount.UnifiedUserId = "chess-wear-acct";
            CoreSecrets.RetrieveProvider = n => n == CoreSecrets.AuthToken ? "tok" : null;
            GameWindow.Server = () => server;
            GameWindow.PbpServerBase = () => "http://pbp.test";
            GameWindow.PbpHttpClient = () => new HttpClient(wire);

            PrizeOwnership.ResetHeld();
            PrizeOwnership.ApplySnapshot("chess-wear-acct", 1, new[] { "cos.chess.finish.opal", "cos.chess.set.royal-capes" });

            var board = GameWindow.Launch(GameWindow.PbpId)!;
            var boardFrames = new List<JObject>();
            board.Posted += json => boardFrames.Add(JObject.Parse(json));
            board.PbpOsAnimations = () => Task.FromResult(true);
            board.HandleMessage("{\"type\":\"ready\"}");
            Dispatcher.UIThread.RunJobs();
            boardFrames.Clear();

            Assert.True(GameWindow.WearChessFromCounter("chess.finish.opal"));
            Assert.Equal("chess.finish.opal", PbpLookRules.Read(settings.Current.ChessLook).Look.Finish);
            Assert.Equal("chess.finish.opal", (string?)boardFrames.Last(f => (string?)f["type"] == PbpLookRules.LookType)["look"]!["finish"]);
            Assert.False(GameWindow.WearChessFromCounter("chess.finish.kintsugi"));
            Assert.Equal("chess.finish.opal", PbpLookRules.Read(settings.Current.ChessLook).Look.Finish);
            Assert.False(GameWindow.WearChessFromCounter("desk.hat.party"));

            for (var until = DateTime.UtcNow.AddSeconds(5); DateTime.UtcNow < until; Thread.Sleep(10), Dispatcher.UIThread.RunJobs())
                lock (wire.Calls) if (wire.Calls.Any(c => c.Method == HttpMethod.Put && c.Url.EndsWith("/v2/equip"))) break;
            lock (wire.Calls) Assert.Contains(wire.Calls, c => c.Method == HttpMethod.Put && c.Url.EndsWith("/v2/equip") && c.Body.Contains("chess.finish.opal"));
        }
        finally
        {
            GameWindow.CloseAllForPanic();
            PrizeOwnership.ResetHeld();
            CoreSettings.ServiceProvider = oldProvider;
            (GameWindow.Server, CoreAccount.UnifiedUserId, GameWindow.PbpServerBase, GameWindow.PbpHttpClient, CoreSecrets.RetrieveProvider) =
                (oldServer, oldAccount, oldPbpBase, oldPbpHttp, oldSecret);
            server.Dispose();
            try { Directory.Delete(root, true); } catch { }
        }
    });

    [Fact]
    public void WearDeskFromCounter_UpdatesOwnedHatAndToy_RefusesUnowned_AndSettlesPutEquip() => AvaloniaTestDispatcher.Run(() =>
    {
        Platform();
        var oldProvider = CoreSettings.ServiceProvider;
        var (oldAccount, oldSecret, oldBase, oldHttp) = (
            CoreAccount.UnifiedUserId, CoreSecrets.RetrieveProvider, EmiDeskWindow.DeskEquipBaseUrl, EmiDeskWindow.DeskEquipHttp);
        var wire = new EquipWire("{\"ok\":true,\"equip\":{\"desk\":{\"hat\":\"desk.hat.party\",\"toy\":\"desk.toy.snow-globe\"},\"updatedAt\":12345}}");
        using var http = new HttpClient(wire);
        try
        {
            var settings = new SettingsService();
            CoreSettings.ServiceProvider = () => settings;
            settings.Current.UnifiedId = "desk-wear-acct";
            CoreAccount.UnifiedUserId = "desk-wear-acct";
            CoreSecrets.RetrieveProvider = n => n == CoreSecrets.AuthToken ? "tok" : null;
            EmiDeskWindow.DeskEquipBaseUrl = () => null;

            PrizeOwnership.ResetHeld();
            PrizeOwnership.ApplySnapshot("desk-wear-acct", 1, new[] { "cos.desk.hat.party", "cos.desk.toy.snow-globe" });

            Assert.True(EmiDeskWindow.WearDeskFromCounter("desk.hat.party"));
            Assert.Equal("desk.hat.party", settings.Current.EmiDeskHat);
            Assert.True(settings.Current.EmiDeskEquipPushOwed);
            Assert.False(EmiDeskWindow.WearDeskFromCounter("desk.hat.top-hat"));
            Assert.False(EmiDeskWindow.WearDeskFromCounter("chess.finish.opal"));

            // Non-null DeskEquipBaseUrl: PUT /v2/equip fires and settles EmiDeskEquipPushOwed before sync disposal.
            EmiDeskWindow.DeskEquipBaseUrl = () => "http://desk.test";
            EmiDeskWindow.DeskEquipHttp = () => http;
            Assert.True(EmiDeskWindow.WearDeskFromCounter("desk.toy.snow-globe"));
            Assert.Equal(("desk.hat.party", "desk.toy.snow-globe"), (settings.Current.EmiDeskHat, settings.Current.EmiDeskToy));
            for (var until = DateTime.UtcNow.AddSeconds(5); DateTime.UtcNow < until; Thread.Sleep(10), Dispatcher.UIThread.RunJobs())
                if (!settings.Current.EmiDeskEquipPushOwed) break;
            Dispatcher.UIThread.RunJobs();
            Assert.False(settings.Current.EmiDeskEquipPushOwed);
            lock (wire.Calls) Assert.Contains(wire.Calls, c => c.Method == HttpMethod.Put && c.Url == "http://desk.test/v2/equip" && c.Body.Contains("desk.toy.snow-globe"));
        }
        finally
        {
            PrizeOwnership.ResetHeld();
            CoreSettings.ServiceProvider = oldProvider;
            (CoreAccount.UnifiedUserId, CoreSecrets.RetrieveProvider, EmiDeskWindow.DeskEquipBaseUrl, EmiDeskWindow.DeskEquipHttp) =
                (oldAccount, oldSecret, oldBase, oldHttp);
        }
    });

    [Fact]
    public void CounterPage_InitWearsAndWearFrames_RouteChessDeskAndGlassroadKart() => AvaloniaTestDispatcher.Run(() =>
    {
        Platform();
        var root = Directory.CreateTempSubdirectory("counter-wear-").FullName;
        var server = new WebAssetServer(root);
        var oldProvider = CoreSettings.ServiceProvider;
        var (oldServer, oldHttp, oldBase, oldAccount, oldLoggedIn, oldSecret, oldLab, oldLinuxCard, oldChess, oldDesk) = (
            GameWindow.Server, GameWindow.CounterHttp, GameWindow.CounterServerBase,
            CoreAccount.UnifiedUserId, CoreAccount.IsLoggedInProvider, CoreSecrets.RetrieveProvider,
            CoreEntitlement.HasLabProvider, GameWindow.UseLinuxRaceCard,
            GameWindow.CounterWearChess, GameWindow.CounterWearDesk);
        try
        {
            var settings = new SettingsService();
            CoreSettings.ServiceProvider = () => settings;
            settings.Current.UnifiedId = "counter-wear-acct";
            CoreAccount.UnifiedUserId = "counter-wear-acct";
            CoreAccount.IsLoggedInProvider = () => true;
            CoreSecrets.RetrieveProvider = n => n == CoreSecrets.AuthToken ? "tok" : null;
            CoreEntitlement.HasLabProvider = () => true;
            GameWindow.UseLinuxRaceCard = () => false;
            GameWindow.Server = () => server;
            GameWindow.CounterHttp = () => new HttpClient(new EquipWire());
            GameWindow.CounterServerBase = () => "http://shop.test";

            // 1. Wallet door: init.wears excludes kart and rain; chess & desk Wear reply with worn frames.
            var calls = new List<string>();
            GameWindow.CounterWearChess = id => { calls.Add("chess:" + id); return id == "chess.finish.marble"; };
            GameWindow.CounterWearDesk = id => { calls.Add("desk:" + id); return true; };

            var sent = new List<JObject>();
            var counter = GameWindow.LaunchPrizeCounter("wallet")!;
            counter.Posted += json => sent.Add(JObject.Parse(json));
            counter.HandleMessage("{\"type\":\"ready\",\"protocol\":1}");
            Assert.Equal(new[] { "desk", "chess", "profile" }, ((JArray)sent.Single(m => (string?)m["type"] == "init")["wears"]!).Values<string>());

            counter.HandleMessage("{\"type\":\"wear\",\"id\":\"chess.finish.marble\"}");
            counter.HandleMessage("{\"type\":\"wear\",\"id\":\"chess.finish.polka\"}");
            counter.HandleMessage("{\"type\":\"wear\",\"id\":\"desk.hat.party\"}");
            Dispatcher.UIThread.RunJobs();

            var worns = sent.Where(m => (string?)m["type"] == "worn").ToList();
            Assert.Equal(3, worns.Count);
            Assert.Equal(("chess.finish.marble", true), ((string?)worns[0]["id"], (bool)worns[0]["ok"]!));
            Assert.Equal(("chess.finish.polka", false), ((string?)worns[1]["id"], (bool)worns[1]["ok"]!));
            Assert.Equal(("desk.hat.party", true), ((string?)worns[2]["id"], (bool)worns[2]["ok"]!));
            Assert.Equal(new[] { "chess:chess.finish.marble", "chess:chess.finish.polka", "desk:desk.hat.party" }, calls);
            counter.CloseFor(PrizeCounterRules.CloseBack);
            Dispatcher.UIThread.RunJobs();

            // 2. Glassroad door: init.wears includes kart; kart Wear closes counter with CloseWear and sends owned+wear to Glassroad.
            Assert.Equal((true, true), GlassroadHostRules.CounterReturn(PrizeCounterRules.CloseWear, kartWorn: true));
            Assert.Equal((true, false), GlassroadHostRules.CounterReturn(PrizeCounterRules.CloseWear));
            Assert.Equal("kart.outfit.ballerina", (string?)GlassroadHostRules.OwnedFrame(new[] { "cos.kart.outfit.ballerina" }, "kart.outfit.ballerina")["wear"]);
            Assert.Null(GlassroadHostRules.OwnedFrame(null)["wear"]);

            PrizeOwnership.ResetHeld();
            PrizeOwnership.ApplySnapshot("counter-wear-acct", 1, new[] { "cos.kart.outfit.ballerina" });

            var race = GameWindow.Launch(GameWindow.GlassroadId)!;
            var raceFrames = new List<JObject>();
            race.Posted += json => raceFrames.Add(JObject.Parse(json));
            race.HandleMessage("{\"type\":\"ready\"}");
            raceFrames.Clear();
            race.HandleMessage("{\"type\":\"open-prize-counter\"}");
            Dispatcher.UIThread.RunJobs();

            var shopFromRace = GameWindow.OpenForTests(GameWindow.PrizeCounterId)!;
            var shopFrames = new List<JObject>();
            shopFromRace.Posted += json => shopFrames.Add(JObject.Parse(json));
            shopFromRace.HandleMessage("{\"type\":\"ready\",\"protocol\":1}");
            Assert.Equal(new[] { "desk", "chess", "profile", "kart" }, ((JArray)shopFrames.Single(m => (string?)m["type"] == "init")["wears"]!).Values<string>());

            shopFromRace.HandleMessage("{\"type\":\"wear\",\"id\":\"kart.outfit.ballerina\"}");
            Dispatcher.UIThread.RunJobs();

            Assert.Null(GameWindow.OpenForTests(GameWindow.PrizeCounterId));
            var owned = raceFrames.Single(m => (string?)m["type"] == "owned");
            Assert.Equal("kart.outfit.ballerina", (string?)owned["wear"]);
            Assert.Contains("cos.kart.outfit.ballerina", ((JArray)owned["grants"]!).Values<string>());
        }
        finally
        {
            GameWindow.CloseAllForPanic();
            GameWindow.RouteWear(null, "wallet");
            PrizeOwnership.ResetHeld();
            CoreSettings.ServiceProvider = oldProvider;
            (GameWindow.Server, GameWindow.CounterHttp, GameWindow.CounterServerBase,
                CoreAccount.UnifiedUserId, CoreAccount.IsLoggedInProvider, CoreSecrets.RetrieveProvider,
                CoreEntitlement.HasLabProvider, GameWindow.UseLinuxRaceCard,
                GameWindow.CounterWearChess, GameWindow.CounterWearDesk) =
                (oldServer, oldHttp, oldBase, oldAccount, oldLoggedIn, oldSecret, oldLab, oldLinuxCard, oldChess, oldDesk);
            server.Dispose();
            try { Directory.Delete(root, true); } catch { }
        }
    });
}
