using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Prizes;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Tutorial Sparkles on a real account, against a stand-in server that keeps the contract. No network.</summary>
[Collection(RunsAloneCollection.Name)]
public sealed class DiscoveryClaimTests : IDisposable
{
    private sealed class Server : HttpMessageHandler
    {
        public readonly HashSet<int> Claimed = [];
        public readonly List<string> Asked = [];
        public readonly Queue<Func<HttpResponseMessage?>> Before = new();
        public int Sparkles = 100;
        public bool On = true;
        public Func<Task>? Landing;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = JObject.Parse(await request.Content!.ReadAsStringAsync(ct));
            string token = request.Headers.TryGetValues("X-Auth-Token",out var sent) ? sent.Single() : "-";
            lock (Asked) Asked.Add($"{request.RequestUri!.AbsolutePath} {body["unified_id"]} [{string.Join(",",body["slots"]!)}] {token}");
            if (Before.Count > 0 && Before.Dequeue()() is { } first) return first;
            if (!On) return Json("{\"ok\":false,\"reason\":\"disabled\"}");
            if (body["unified_id"] == null) return Json("{\"ok\":false,\"reason\":\"signin\"}");
            var credits = new JArray();
            foreach (int slot in body["slots"]!.Values<int>().Order())
                if (Claimed.Add(slot))
                {
                    int amount = 30 + 20 * (slot / 6);
                    int credited = Math.Min(amount,SparklePoints.Cap-Sparkles);
                    if (credited == 0) { Claimed.Remove(slot); continue; }
                    Sparkles += credited;
                    credits.Add(new JObject { ["slot"]=slot, ["amount"]=amount, ["credited"]=credited });
                }
            if (Landing != null) await Landing();
            return Json(new JObject { ["ok"]=true, ["credits"]=credits, ["claimed"]=new JArray(Claimed.Order()), ["sparkles"]=Sparkles }.ToString());
        }
        internal static HttpResponseMessage Json(string text, HttpStatusCode code = HttpStatusCode.OK) => new(code) { Content = new StringContent(text) };
    }

    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("ccp-claim-");
    private readonly Func<SettingsService?>? _provider = CoreSettings.ServiceProvider;
    private readonly string? _signedIn = CoreAccount.UnifiedUserId;
    private readonly DiscoveryClaimApi _api = DiscoveryRewards.Api;
    private readonly SettingsService _settings;
    private readonly Server _server = new();
    private (string, string)? _who = ("u_me","token");

    public DiscoveryClaimTests()
    {
        _settings = new SettingsService(Path.Combine(_dir.FullName,"settings.json"));
        CoreSettings.ServiceProvider = () => _settings;
        CoreSettings.Current.SkillPoints = 100;
        CoreAccount.UnifiedUserId = "u_me";
        DiscoveryRewards.LiveForTests = true;
        DiscoveryRewards.Api = new DiscoveryClaimApi(new HttpClient(_server),() => _who,"https://pay.test",TimeSpan.Zero);
    }

    public void Dispose()
    {
        DiscoveryRewards.LiveForTests = false;
        DiscoveryRewards.Api = _api;
        CoreAccount.UnifiedUserId = _signedIn;
        _settings.TrySaveImmediate(suppressCloudBackup: true);
        CoreSettings.ServiceProvider = _provider;
        _dir.Delete(recursive: true);
    }

    private DiscoveryBook Book(string name = "me") => DiscoveryBook.Load(Path.Combine(_dir.FullName,name+".json"));
    private static int Wallet => CoreSettings.Current.SkillPoints;

    [Fact]
    public async Task EachStepIsPaidOnceAndTheNumbersShowOnlyWhereTheServerPays()
    {
        var book = Book();
        Assert.Equal(0,DiscoveryRewards.Pending(book,0)); // nothing is promised before the server said it pays
        await DiscoveryRewards.SettleAsync(book,"u_me");
        Assert.Equal("/v2/user/discoveries/claim u_me [] token",Assert.Single(_server.Asked));
        Assert.Equal([30,50,70,90,110],Enumerable.Range(0,5).Select(c => DiscoveryRewards.Pending(book,c*6)));
        Assert.Equal(100,Wallet);

        Assert.Equal(50,await DiscoveryRewards.EarnAsync(book,"u_me",7));
        Assert.Equal(150,Wallet);
        Assert.Equal(0,DiscoveryRewards.Pending(book,7));
        Assert.Equal(0,await DiscoveryRewards.EarnAsync(book,"u_me",7));
        Assert.Equal(150,Wallet);
        Assert.Equal(2,_server.Asked.Count);
        Assert.True(Book().IsClaimed(7)); // and after a restart
        Assert.Empty(Book().Owed);
    }

    [Fact]
    public async Task ALostAnswerIsSentAgainAndNeverPaidTwice()
    {
        var book = Book();
        // The payment lands, the answer does not.
        _server.Before.Enqueue(() => { _server.Claimed.Add(0); _server.Sparkles += 30; return Server.Json("{}",HttpStatusCode.BadGateway); });
        Assert.Equal(30,await DiscoveryRewards.EarnAsync(book,"u_me",0));
        Assert.Equal(2,_server.Asked.Count);
        Assert.Equal(130,Wallet);
        Assert.Empty(book.Owed);

        // Off the net altogether: the step waits, also across a restart.
        _server.Before.Enqueue(() => throw new HttpRequestException("down"));
        _server.Before.Enqueue(() => throw new HttpRequestException("down"));
        Assert.Equal(0,await DiscoveryRewards.EarnAsync(book,"u_me",1));
        Assert.Equal(130,Wallet);
        book = Book();
        Assert.Equal([1],book.Owed);
        Assert.Equal(0,DiscoveryRewards.Pending(book,1)); // done, so not offered a second time
        await DiscoveryRewards.SettleAsync(book,"u_me");
        Assert.Equal(160,Wallet);
        Assert.Empty(book.Owed);
    }

    [Fact]
    public async Task SwitchedOffShowsNothingAndForgetsNothing()
    {
        var book = Book();
        book.Settle([]);
        _server.On = false;
        Assert.Equal(0,await DiscoveryRewards.EarnAsync(book,"u_me",3));
        Assert.All(Enumerable.Range(0,30),i => Assert.Equal(0,DiscoveryRewards.Pending(book,i)));
        Assert.All(Enumerable.Range(0,30),i => Assert.Equal(0,DiscoveryRewards.Worth(book,i))); // the map names no amount either
        Assert.All(Enumerable.Range(0,30),i => Assert.False(DiscoveryRewards.Paid(book,i)));
        Assert.Equal(100,Wallet);
        _server.On = true;
        await DiscoveryRewards.SettleAsync(book,"u_me");
        Assert.Equal(130,Wallet);
        Assert.Equal(30,DiscoveryRewards.Worth(book,3));

        // A server that does not know the route yet counts as off too.
        _server.Before.Enqueue(() => Server.Json("nope",HttpStatusCode.NotFound));
        await DiscoveryRewards.EarnAsync(book,"u_me",4);
        Assert.False(book.Paying);
        Assert.Equal([4],book.Owed);
    }

    [Fact]
    public async Task StepsDoneSignedOutGoToTheFirstAccountOnly()
    {
        CoreAccount.UnifiedUserId = null;
        _who = null;
        var local = Book("local");
        // Nothing is promised until the server said that it pays, and the question carries no name.
        Assert.Equal(0,DiscoveryRewards.Pending(local,0));
        _server.On = false;
        Assert.True((await DiscoveryRewards.SettleAsync(local,"")).Answered);
        Assert.Equal((0,false),(DiscoveryRewards.Pending(local,0),DiscoveryRewards.PaysAtSignIn(local)));
        _server.On = true;
        await DiscoveryRewards.SettleAsync(local,"");
        Assert.All(_server.Asked,x => Assert.Equal("/v2/user/discoveries/claim  [] -",x));
        Assert.Equal((30,true),(DiscoveryRewards.Pending(local,0),DiscoveryRewards.PaysAtSignIn(local)));
        CoreSettings.Current.OfflineMode = true;
        Assert.Equal((0,false),(DiscoveryRewards.Pending(local,0),DiscoveryRewards.PaysAtSignIn(local)));
        Assert.False((await DiscoveryRewards.SettleAsync(local,"")).Answered);
        CoreSettings.Current.OfflineMode = false;
        Assert.Equal(2,_server.Asked.Count);
        local.Complete(0);
        Assert.Equal(30,await DiscoveryRewards.EarnAsync(local,"",0));
        Assert.Equal((30,100),(DiscoveryRewards.Balance(local),Wallet)); // kept for the sign-in, not in the wallet
        Assert.Equal(2,_server.Asked.Count);

        CoreAccount.UnifiedUserId = "u_me";
        _who = ("u_me","token");
        var mine = Book();
        mine.TakeOver(Book("local"));
        Assert.True(mine.IsComplete(0));
        await DiscoveryRewards.SettleAsync(mine,"u_me");
        Assert.Equal(130,Wallet);

        var other = Book("other");
        other.TakeOver(Book("local"));
        Assert.Empty(other.Owed);
        Assert.False(other.IsComplete(0));

        // Signed out again, the same step is not offered or kept a second time.
        CoreAccount.UnifiedUserId = null;
        local = Book("local");
        Assert.Equal(0,DiscoveryRewards.Pending(local,0));
        Assert.Equal(0,await DiscoveryRewards.EarnAsync(local,"",0));
        Assert.Empty(local.Owed);
    }

    [Fact]
    public async Task ASignInWhileTheQuestionIsOnItsWayBringsNothingBack()
    {
        CoreAccount.UnifiedUserId = null;
        _who = null;
        var local = Book("local");
        local.Complete(0); local.Owe(0);
        _server.Before.Enqueue(() =>
        {
            CoreAccount.UnifiedUserId = "u_me";
            Book().TakeOver(Book("local"));
            return Server.Json("{\"ok\":false,\"reason\":\"signin\"}");
        });
        await DiscoveryRewards.SettleAsync(local,"");
        Assert.Equal([0],Book().Owed);
        Assert.Empty(Book("local").Owed);
        Assert.True(Book("local").IsClaimed(0));
    }

    [Fact]
    public async Task AnAnswerForSomebodyElseIsDropped()
    {
        var book = Book();
        _server.Landing = () => { _who = ("u_other","token2"); return Task.CompletedTask; };
        Assert.Equal(0,await DiscoveryRewards.EarnAsync(book,"u_me",0));
        Assert.Equal(100,Wallet);
        Assert.Equal([0],book.Owed); // still u_me's, sent again next time
        // A book that is not the signed-in account's never asks.
        int asked = _server.Asked.Count;
        await DiscoveryRewards.SettleAsync(book,"u_me");
        Assert.Equal(asked,_server.Asked.Count);
    }

    [Fact]
    public async Task AnAnswerOnlyEverRaisesTheWallet()
    {
        var book = Book();
        CoreSettings.Current.SkillPoints = 500; // points the server has not booked yet
        Assert.Equal(30,await DiscoveryRewards.EarnAsync(book,"u_me",0));
        Assert.Equal(500,Wallet);
        int[] both = await Task.WhenAll(DiscoveryRewards.EarnAsync(book,"u_me",1),DiscoveryRewards.EarnAsync(book,"u_me",2));
        Assert.Equal([30,30],both);
        Assert.Equal([0,1,2],_server.Claimed.Order());
        Assert.Equal(190,_server.Sparkles);
        Assert.Empty(book.Owed);
    }

    [Fact]
    public async Task OnlyWhatTheStepsBroughtIsCelebrated()
    {
        var news = new List<int>();
        void Heard(object? _, SparklePointAward award) => news.Add(award.Amount);
        var flights = new List<string>();
        void Moved(object? _, SparkleChange c) => flights.Add($"{c.Before}>{c.Balance} {c.Source}");
        SparklePointRewards.Awarded += Heard;
        SparklesLedger.Changed += Moved;
        try
        {
            var book = Book();
            _server.Sparkles = 4000; // earned elsewhere
            Assert.True((await DiscoveryRewards.SettleAsync(book,"u_me")).Answered);
            Assert.Equal(4000,Wallet);
            Assert.Empty(news);
            _server.Sparkles = 5000;
            await DiscoveryRewards.EarnAsync(book,"u_me",29);
            Assert.Equal(5110,Wallet);
            Assert.Equal([110],news);
            Assert.Equal(["100>4000 Synced","4000>5000 Synced","5000>5110 Discovery"],flights);
        }
        finally { SparklePointRewards.Awarded -= Heard; SparklesLedger.Changed -= Moved; }
    }

    [Fact]
    public async Task AFullWalletKeepsTheStepForLater()
    {
        var book = Book();
        _server.Sparkles = CoreSettings.Current.SkillPoints = SparklePoints.Cap - 10;
        book.Settle([]);
        Assert.Equal(10,DiscoveryRewards.Pending(book,0));
        Assert.Equal(10,await DiscoveryRewards.EarnAsync(book,"u_me",0));
        Assert.Equal(0,await DiscoveryRewards.EarnAsync(book,"u_me",1));
        Assert.Equal([1],book.Owed);
        Assert.Equal(SparklePoints.Cap,Wallet);
    }

    [Fact]
    public async Task WithoutAUsableSignInNothingIsPromisedAndTheStepWaits()
    {
        var book = Book();
        book.Settle([]);
        _who = null; // the id is there, the token ran out
        Assert.Equal(0,DiscoveryRewards.Pending(book,0));
        Assert.Equal(0,await DiscoveryRewards.EarnAsync(book,"u_me",0));
        Assert.False((await DiscoveryRewards.SettleAsync(book,"u_me")).Answered);
        Assert.Equal([0],book.Owed);
        _who = ("u_me","token");
        _server.Before.Enqueue(() => Server.Json("{\"error\":\"no\"}",HttpStatusCode.Unauthorized));
        Assert.Equal((0,false),await DiscoveryRewards.SettleAsync(book,"u_me"));
        await DiscoveryRewards.SettleAsync(book,"u_me");
        Assert.Equal(130,Wallet);
    }

    [Fact]
    public async Task APaymentThatVanishedFromTheServerIsAskedForAgain()
    {
        var book = Book();
        await DiscoveryRewards.EarnAsync(book,"u_me",0);
        _server.Claimed.Clear(); // an older copy of the account was written back
        _server.Sparkles = 100;
        await DiscoveryRewards.SettleAsync(book,"u_me");
        Assert.Equal([0],book.Owed);
        await DiscoveryRewards.SettleAsync(book,"u_me");
        Assert.Equal((130,130),(Wallet,_server.Sparkles));
        Assert.Empty(book.Owed);
    }

    [Fact]
    public void AMergedAccountKeepsItsStepsAndAnInterruptedSignInHasOneHeir()
    {
        string a = "u_"+Guid.NewGuid().ToString("N")[..12], b = "u_"+Guid.NewGuid().ToString("N")[..12];
        var old = DiscoveryBook.Load(DiscoveryBook.PathFor(a));
        old.Complete(3); old.Owe(3); old.Complete(4); old.Settle([4]);
        var kept = DiscoveryBook.Load(DiscoveryBook.PathFor(b));
        kept.Complete(9); kept.Owe(4);
        for (int i = 0; i < 30; i++) old.Complete(i);
        old.OnHome = true; // all done, and asked back
        DiscoveryBook.Merge(a,b);
        var merged = DiscoveryBook.Load(DiscoveryBook.PathFor(b));
        Assert.Equal((true,true,true),(merged.IsComplete(3),merged.IsComplete(4),merged.IsComplete(9)));
        Assert.True(merged.OnHome);
        Assert.Equal([3],merged.Owed);
        Assert.True(merged.IsClaimed(4));

        // The app died after the name was written: only that account gets them.
        var local = Book("local");
        local.Complete(0); local.Owe(0);
        string path = Path.Combine(_dir.FullName,"local.json");
        File.WriteAllText(path,File.ReadAllText(path).Replace("\"Heirs\":null","\"Heirs\":{\"me.json\":1}"));
        local = Book("local");
        local.Complete(1); local.Owe(1); // done later, so free for whoever comes
        var other = Book("other");
        other.TakeOver(Book("local"));
        Assert.Equal([1],other.Owed);
        var mine = Book();
        mine.TakeOver(Book("local"));
        Assert.Equal([0],mine.Owed);
        Assert.Empty(Book("local").Owed);
    }

    [Theory]
    [InlineData("{\"ok\":true}")]
    [InlineData("{\"ok\":true,\"claimed\":[0],\"sparkles\":-5}")]
    [InlineData("{\"ok\":\"yes\",\"claimed\":[0],\"sparkles\":5000}")]
    [InlineData("[1]")]
    public async Task ABrokenAnswerChangesNothing(string answer)
    {
        var book = Book();
        _server.Before.Enqueue(() => Server.Json(answer));
        Assert.Equal(0,await DiscoveryRewards.EarnAsync(book,"u_me",0));
        Assert.Equal(100,Wallet);
        Assert.Equal([0],book.Owed);
    }
}
