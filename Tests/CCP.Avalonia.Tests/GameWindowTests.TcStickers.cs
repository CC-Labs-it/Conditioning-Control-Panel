using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Services.Sparkles.Claims;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>T&amp;C sticker Sparkles on this head (WPF TcHostService.Stickers.cs, 7.4.5): the page's <c>achievement {id}</c>
/// becomes one sticker claim (signed in only, one at a time, an id once a window); a credited receipt comes back as the
/// same <c>sparkles-receipt</c> slip the ending posts, to the window that earned it; a quiet answer posts nothing; the wallet
/// is only ever raised by the claim service (AGENTS.md "Wallet rule").</summary>
public sealed partial class GameWindowTests
{
    private static string StickerReceipt(string id, int credited, bool shadow = false, int sp = 540) =>
        "{\"ok\":true,\"receipt\":{\"kind\":\"place\",\"game\":\"tc\",\"mode\":\"sticker\"," +
        "\"result\":{\"kind\":\"sticker\",\"id\":\"" + id + "\",\"tier\":\"hard\"},\"base\":40,\"online\":1,\"taper\":1," +
        "\"fee\":false,\"paid\":" + credited + ",\"credited\":" + credited + ",\"reason\":null,\"sp\":" + sp + ",\"shadow\":" + (shadow ? "true" : "false") + "}}";

    private sealed class StickerWire : HttpMessageHandler
    {
        internal readonly List<JObject> Bodies = new();
        internal Func<JObject, string> Answer = _ => "{}";
        internal Func<Task>? Hold;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            var body = JObject.Parse(await req.Content!.ReadAsStringAsync(ct));
            lock (Bodies) Bodies.Add(body);
            if (Hold != null) await Hold();
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Answer(body)) };
        }
    }

    private static void RunTcStickers(Action<GameWindow, List<JObject>, StickerWire> body, string? account = "account")
    {
        var (oldService, oldUid, oldDelay) = (SparklesHead.Service, CoreAccount.UnifiedUserId, GameWindow.TcStickerDelay);
        var wire = new StickerWire();
        using var http = new HttpClient(wire);
        try
        {
            GameWindow.ResetTcStickerRun();
            GameWindow.TcStickerDelay = _ => Task.CompletedTask;   // the 1.1 s gap is the queue's own test (CCP.Core)
            SparklesHead.Service = new SparklesClaimService(http, () => ("account", "test-token"), "http://localhost",
                adoptSp: (_, sp) => SparklesHead.AdoptSp("account", sp));
            CoreAccount.UnifiedUserId = account;
            RunTc("full", (_, w, sent) => body(w, sent, wire));
        }
        finally
        {
            (SparklesHead.Service, CoreAccount.UnifiedUserId, GameWindow.TcStickerDelay) = (oldService, oldUid, oldDelay);
            GameWindow.ResetTcStickerRun();
        }
    }

    private static void PumpStickers(Func<bool> done)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!done() && DateTime.UtcNow < deadline) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
        GameWindow.TcStickers.WhenIdle.Wait(TimeSpan.FromSeconds(10));
        Dispatcher.UIThread.RunJobs();
    }

    [Fact]
    public void Tc_AStickerIsClaimedOnce_AndACreditedReceiptReachesThePage() => RunTcStickers((w, sent, wire) =>
    {
        CoreSettings.Current.SkillPoints = 1000;
        wire.Answer = b => StickerReceipt((string)b["result"]!["id"]!, 40);
        w.HandleMessage("{\"type\":\"ready\"}");
        w.HandleMessage("{\"type\":\"achievement\",\"id\":\"ac_5k\"}");
        w.HandleMessage("{\"type\":\"achievement\",\"id\":\"ac_5k\"}");   // the same id again this window: dropped
        PumpStickers(() => sent.Any(f => (string?)f["type"] == "sparkles-receipt"));
        PumpStickers(() => w.SparklesPending.IsCompleted);
        var claim = Assert.Single(wire.Bodies);
        Assert.Equal("tc", (string?)claim["game"]);
        Assert.Equal("sticker", (string?)claim["mode"]);
        Assert.Equal("ac_5k", (string?)claim["result"]!["id"]);
        var slip = Assert.Single(sent, f => (string?)f["type"] == "sparkles-receipt");
        Assert.Equal(1000, (int)slip["sp"]!);   // the chip shows the higher local balance
        Assert.Equal(1000, CoreSettings.Current.SkillPoints);   // a lower server balance never lowers the wallet
    });

    [Theory]
    [InlineData(0, false)]    // already / zero: quiet
    [InlineData(40, true)]    // shadow: quiet
    public void Tc_AQuietStickerAnswerPostsNothing(int credited, bool shadow) => RunTcStickers((w, sent, wire) =>
    {
        wire.Answer = b => StickerReceipt((string)b["result"]!["id"]!, credited, shadow);
        w.HandleMessage("{\"type\":\"achievement\",\"id\":\"ac_quiet\"}");
        PumpStickers(() => wire.Bodies.Count > 0);
        Assert.Single(wire.Bodies);
        Assert.DoesNotContain(sent, f => (string?)f["type"] == "sparkles-receipt");
    });

    [Fact]
    public void Tc_SignedOutStickersClaimNothing() => RunTcStickers((w, sent, wire) =>
    {
        w.HandleMessage("{\"type\":\"achievement\",\"id\":\"ac_5k\"}");
        Thread.Sleep(100);
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(wire.Bodies);
        Assert.DoesNotContain(sent, f => (string?)f["type"] == "sparkles-receipt");
    }, account: null);

    [Fact]
    public void Tc_AStickerReceiptNeverReachesAClosedWindow() => RunTcStickers((w, sent, wire) =>
    {
        var release = new TaskCompletionSource();
        wire.Hold = () => release.Task;
        wire.Answer = b => StickerReceipt((string)b["result"]!["id"]!, 40);
        w.HandleMessage("{\"type\":\"achievement\",\"id\":\"ac_late\"}");
        PumpStickers(() => wire.Bodies.Count > 0);
        w.Close();
        Dispatcher.UIThread.RunJobs();
        release.SetResult();
        PumpStickers(() => w.SparklesPending.IsCompleted);
        Assert.DoesNotContain(sent, f => (string?)f["type"] == "sparkles-receipt");
    });

    [Fact]
    public void Tc_AnAchievementWithABadIdIsRefusedByTheGate() => RunTcStickers((w, sent, wire) =>
    {
        w.HandleMessage("{\"type\":\"achievement\",\"id\":\"../../x\"}");
        w.HandleMessage("{\"type\":\"achievement\"}");
        Thread.Sleep(100);
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(wire.Bodies);
    });

    /// <summary>WPF TcHostService.cs:123,131: the page's save is its localStorage, so T&amp;C keeps its own profile, and its
    /// sound starts without a click (Windows; one argument string per profile folder, as WebView2 requires).</summary>
    [Fact]
    public void Tc_KeepsItsOwnProfileAndAutoplays() => RunTc("small", (_, w, _) =>
    {
        Assert.Equal(GameWindow.TcBrowserArguments, w.Web.WindowsBrowserArguments);
        Assert.Contains("--autoplay-policy=no-user-gesture-required", w.Web.WindowsBrowserArguments);
        Assert.Equal(Path.Combine(CorePaths.UserData, GameWindow.TcProfileFolder), w.Web.WindowsUserDataFolder);
    });
}
