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
using ConditioningControlPanel.Services;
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
            lock (Asked) Asked.Add($"{request.RequestUri!.AbsolutePath} {body["unified_id"]} [{string.Join(",",body["slots"]!)}] {request.Headers.GetValues("X-Auth-Token").Single()}");
            if (Before.Count > 0 && Before.Dequeue()() is { } first) return first;
            if (!On) return Json("{\"ok\":false,\"reason\":\"disabled\"}");
            var credits = new JArray();
            foreach (int slot in body["slots"]!.Values<int>().Order())
                if (Claimed.Add(slot))
                {
                    int amount = 30 + 20 * (slot / 6);
                    Sparkles += amount;
                    credits.Add(new JObject { ["slot"]=slot, ["amount"]=amount, ["credited"]=amount });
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
        await DiscoveryRewards.EarnAsync(book,"u_me",0);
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
        Assert.Equal(100,Wallet);
        _server.On = true;
        await DiscoveryRewards.SettleAsync(book,"u_me");
        Assert.Equal(130,Wallet);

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
        Assert.Equal(30,DiscoveryRewards.Pending(local,0));
        local.Complete(0);
        Assert.Equal(30,await DiscoveryRewards.EarnAsync(local,"",0));
        Assert.Equal((30,100),(DiscoveryRewards.Balance(local),Wallet)); // kept for the sign-in, not in the wallet
        Assert.Empty(_server.Asked);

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
        await Task.WhenAll(DiscoveryRewards.EarnAsync(book,"u_me",1),DiscoveryRewards.EarnAsync(book,"u_me",2));
        Assert.Equal([0,1,2],_server.Claimed.Order());
        Assert.Equal(190,_server.Sparkles);
        Assert.Empty(book.Owed);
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
