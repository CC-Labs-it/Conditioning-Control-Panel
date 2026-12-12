using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Services.Chaster;
using Newtonsoft.Json.Linq;
using Xunit;

namespace ConditioningControlPanel.Tests;

/// <summary>
/// The link flow against its real loopback listener: the browser's bounce links the account, a
/// knock with the wrong state cannot end a real attempt, a refusal links nothing, and only one
/// flow runs at a time. The "browser" here is an HttpClient; the broker is a fake handler.
/// </summary>
public class ChasterLinkTests : IDisposable
{
    private sealed class MemoryStore : IChasterTokenStore
    {
        public ChasterStoredTokens? Tokens;
        public ChasterStoredTokens? Read() => Tokens;
        public void Write(ChasterStoredTokens tokens) => Tokens = tokens;
        public void Clear() => Tokens = null;
    }

    private sealed class Broker : HttpMessageHandler
    {
        public readonly List<string> Bodies = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Bodies.Add(r.Content == null ? "" : await r.Content.ReadAsStringAsync(ct));
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"access_token\":\"AT\",\"refresh_token\":\"RT\",\"expires_in\":300,\"refresh_expires_in\":0}"),
            };
        }
    }

    private static readonly string Callback = $"http://localhost:{ChasterService.LoopbackPort}/callback/";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ccp-chaster-link-" + Guid.NewGuid().ToString("N"));
    private readonly Broker _broker = new();
    private readonly MemoryStore _store = new();
    private readonly HttpClient _browser = new(new HttpClientHandler { UseProxy = false });
    private readonly ChasterService _service;

    public ChasterLinkTests()
    {
        Directory.CreateDirectory(_dir);
        _service = new ChasterService(new ChasterClient(_broker), _store, Path.Combine(_dir, "tab.json"), () => ChasterOptions.Off);
    }

    public void Dispose()
    {
        _service.Dispose();
        _browser.Dispose();
        try { Directory.Delete(_dir, true); } catch (IOException) { } // swallow: temp dir, best effort
    }

    // The listener is up and the consent url is out before LinkAsync first yields.
    private (Task<LinkOutcome> Flow, string State) Start() => Start(out _);

    private (Task<LinkOutcome> Flow, string State) Start(out string challenge)
    {
        string? url = null;
        var flow = _service.LinkAsync(u => url = u);
        Assert.NotNull(url);
        var query = System.Web.HttpUtility.ParseQueryString(new Uri(url!).Query);
        challenge = query["code_challenge"]!;
        return (flow, query["state"]!);
    }

    [Fact]
    public async Task The_bounce_with_the_right_state_links_the_account()
    {
        var (flow, state) = Start(out var challenge);
        var changed = 0;
        _service.LinkChanged += () => changed++;

        var page = await _browser.GetStringAsync(Callback + "?code=the-code&state=" + state);

        Assert.Equal(LinkOutcome.Linked, await flow);
        Assert.Contains("Linked", page);
        Assert.True(_service.IsLinked);
        Assert.Equal(1, changed);
        // The code goes back with the verifier that matches the challenge the flow opened with.
        // (A new link then asks for the profile, a GET with no body, which may land here too.)
        var sent = JObject.Parse(Assert.Single(_broker.Bodies, b => b.Length > 0));
        Assert.Equal("the-code", sent["code"]!.Value<string>());
        Assert.Equal(challenge, ChasterClient.Challenge(sent["code_verifier"]!.Value<string>()!));
        Assert.Null(sent["state"]);
        Assert.False(_service.IsLinking);
    }

    [Fact]
    public async Task A_knock_with_the_wrong_state_cannot_end_a_real_attempt()
    {
        var (flow, state) = Start();

        var stray = await _browser.GetStringAsync(Callback + "?code=stolen&state=" + new string('0', 32));
        Assert.Contains("Not linked", stray);
        Assert.False(flow.IsCompleted);
        Assert.Empty(_broker.Bodies);

        await _browser.GetStringAsync(Callback + "?code=the-code&state=" + state);
        Assert.Equal(LinkOutcome.Linked, await flow);
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("[::1]")]
    public async Task Both_loopback_addresses_survive_rejected_states_and_deliver_the_final_page(string address)
    {
        var (flow, state) = Start();
        async Task<string> Send(string query)
        {
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Parse(address.Trim('[', ']')), ChasterService.LoopbackPort)
                .WaitAsync(TimeSpan.FromSeconds(5));
            var stream = client.GetStream();
            var request = Encoding.ASCII.GetBytes($"GET /callback/?{query} HTTP/1.1\r\nHost: localhost:{ChasterService.LoopbackPort}\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(request);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var response = await reader.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.StartsWith("HTTP/1.1 200", response);
            return response;
        }
        Assert.Contains("Not linked", await Send("code=stolen&state=wrong"));
        Assert.Contains("Not linked", await Send("code=stolen&state=stillwrong"));
        Assert.False(flow.IsCompleted);
        Assert.Contains("Linked", await Send("code=the-code&state=" + state));
        Assert.Equal(LinkOutcome.Linked, await flow);
    }

    [Fact]
    public async Task Concurrent_stray_callbacks_do_not_steal_the_real_callback()
    {
        var (flow, state) = Start();
        // An idle browser pre-connect must not block other connections on the same loopback.
        using var silent = new TcpClient();
        await silent.ConnectAsync(IPAddress.Loopback, ChasterService.LoopbackPort);
        var requests = new Task<string>[8];
        for (int i = 0; i < requests.Length; i++)
            requests[i] = _browser.GetStringAsync(Callback + "?code=stolen&state=" + new string('0', 32));
        var pages = await Task.WhenAll(requests).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.All(pages, page => Assert.Contains("Not linked", page));
        Assert.False(flow.IsCompleted);
        Assert.Empty(_broker.Bodies);

        var linked = await _browser.GetStringAsync(Callback + "?code=the-code&state=" + state);
        Assert.Contains("Linked", linked);
        Assert.Equal(LinkOutcome.Linked, await flow);
    }

    [Fact]
    public async Task A_bounce_with_no_code_links_nothing()
    {
        var (flow, state) = Start();

        using var response = await _browser.GetAsync(Callback + "?state=" + state, HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();
        Assert.True(response.Headers.ConnectionClose);
        Assert.Equal(LinkOutcome.Failed, await flow);
        var page = await response.Content.ReadAsStringAsync();
        Assert.Contains("Not linked", page);
        Assert.Empty(_broker.Bodies);
    }

    [Fact]
    public async Task A_refusal_on_the_consent_page_links_nothing()
    {
        var (flow, state) = Start();

        using var response = await _browser.GetAsync(Callback + "?error=denied&state=" + state);
        response.EnsureSuccessStatusCode();
        var page = await response.Content.ReadAsStringAsync();

        Assert.True(response.Headers.ConnectionClose, "The one-shot callback must close the browser connection gracefully.");
        Assert.Contains("Not linked", page);
        Assert.Equal(LinkOutcome.Denied, await flow);
        Assert.False(_service.IsLinked);
        Assert.Empty(_broker.Bodies);
    }

    [Fact]
    public async Task A_refusal_delivers_a_complete_page_on_a_closed_connection()
    {
        var (flow, state) = Start();
        using var response = await _browser.GetAsync(Callback + "?error=denied&state=" + state,
            HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.ConnectionClose);
        var body = await response.Content.ReadAsByteArrayAsync();
        Assert.Equal(response.Content.Headers.ContentLength, body.LongLength);
        var page = System.Text.Encoding.UTF8.GetString(body);
        Assert.Contains("Not linked", page);
        Assert.EndsWith("</html>", page);
        Assert.Equal(LinkOutcome.Denied, await flow);
        Assert.False(_service.IsLinked);
        Assert.Empty(_broker.Bodies);
    }

    [Fact]
    public async Task Completed_callbacks_remain_readable_after_listener_teardown()
    {
        // A headers-only browser can read the body after LinkAsync has disposed the listener.
        // Repeat with one pooled client so a connection from a completed flow cannot be reused.
        for (var i = 0; i < 32; i++)
        {
            var (flow, state) = Start();
            using var request = new HttpRequestMessage(HttpMethod.Get, Callback + "?error=denied&state=" + state);
            using var response = await _browser.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
            Assert.Equal(LinkOutcome.Denied, await flow);
            Assert.False(_service.IsLinking);
            response.EnsureSuccessStatusCode();
            Assert.True(response.Headers.ConnectionClose, "a completed callback must close its connection before listener teardown");
            var page = await response.Content.ReadAsStringAsync();
            Assert.Contains("Not linked", page);
            Assert.EndsWith("</body></html>", page);
            Assert.False(_service.IsLinked);
            Assert.Empty(_broker.Bodies);
        }
    }

    [Fact]
    public async Task One_flow_at_a_time_and_a_cancel_reads_as_a_cancel()
    {
        var (flow, _) = Start();

        Assert.Equal(LinkOutcome.Failed, await _service.LinkAsync(_ => { }));
        Assert.True(_service.IsLinking);

        _service.CancelLink();
        Assert.Equal(LinkOutcome.Cancelled, await flow);
        Assert.False(_service.IsLinked);
    }
}
