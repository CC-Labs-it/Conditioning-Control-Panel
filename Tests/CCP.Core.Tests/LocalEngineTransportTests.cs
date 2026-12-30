using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.AIService;
using ConditioningControlPanel.Services.Companion.Brain;
using ConditioningControlPanel.Services.LocalLlm;
using ConditioningControlPanel.Services.Moderation;
using ConditioningControlPanel.Services.Quiz;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>AiProviderType.Local on CCP's own engine, against a fake server on 127.0.0.1.</summary>
[Collection(SessionStatics.Name)]
public sealed class LocalEngineTransportTests : IDisposable
{
    private const string Quiz = "Q: Pick one\nA: a | 1\nB: b | 2\nC: c | 3\nD: d | 4";
    private static readonly ChatMessage[] Hello = { ChatMessage.System("persona"), ChatMessage.User("hello") };

    private readonly Func<SettingsService?>? _settingsBefore = CoreSettings.ServiceProvider;
    private readonly Func<IModerationGuard?>? _guardBefore = CoreModerationLog.GuardProvider;
    private readonly LocalEndpointSource? _sharedBefore = LocalEndpointSource.Shared;
    private readonly ILogger _logBefore = Log.Logger;
    private readonly SettingsService _settings = new();
    private readonly HttpListener _listener = new();
    private readonly List<(string Path, string? Auth, string Body)> _hits = new();
    private readonly MeterSink _meter = new();
    private readonly string _baseUrl;
    private string _reply = Reply("good girl");
    private int _status = 200;
    private TaskCompletionSource? _hold;
    private LocalEndpoint? _endpoint;
    private int _timeouts;

    public LocalEngineTransportTests()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        _baseUrl = $"http://127.0.0.1:{((IPEndPoint)probe.LocalEndpoint).Port}";
        probe.Stop();
        _listener.Prefixes.Add(_baseUrl + "/");
        _listener.Start();
        _ = ServeAsync();

        _endpoint = new LocalEndpoint(new Uri(_baseUrl + "/v1"), "launch-key", "rp-12b", 16384);
        CoreSettings.ServiceProvider = () => _settings;
        CoreModerationLog.GuardProvider = () => new WordGuard();
        LocalEndpointSource.Shared = null;
        Log.Logger = new LoggerConfiguration().WriteTo.Sink(_meter).CreateLogger();
        var p = _settings.Current.CompanionPrompt;
        p.AiProvider = AiProviderType.Local;
        p.AiOllamaHost = _baseUrl + "/";
        // The member's own endpoint must not leak into the local engine.
        p.OpenAiCompatibleEndpoint = "http://127.0.0.1:1/v1";
        p.OpenAiCompatibleModel = "theirs";
        p.OpenAiCompatibleUseCustomSamplerSettings = true;
        p.OpenAiCompatibleTopK = 7;
        p.DailyRequestLimit = 1;
    }

    public void Dispose()
    {
        _hold?.TrySetResult();
        _listener.Close();
        CoreSettings.ServiceProvider = _settingsBefore;
        CoreModerationLog.GuardProvider = _guardBefore;
        LocalEndpointSource.Shared = _sharedBefore;
        Log.Logger = _logBefore;
    }

    private async Task ServeAsync()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext ctx;
            try { ctx = await _listener.GetContextAsync(); } catch { return; }
            _ = AnswerAsync(ctx);
        }
    }

    private async Task AnswerAsync(HttpListenerContext ctx)
    {
        try
        {
            using (var r = new StreamReader(ctx.Request.InputStream))
            {
                var body = await r.ReadToEndAsync();
                lock (_hits) _hits.Add((ctx.Request.Url!.AbsolutePath, ctx.Request.Headers["Authorization"], body));
            }
            if (_hold is { } hold) await hold.Task;
            var ollama = ctx.Request.Url!.AbsolutePath == "/api/chat";
            ctx.Response.StatusCode = _status;
            await ctx.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(ollama
                ? JsonSerializer.Serialize(new { message = new { content = "from ollama" } }) : _reply));
            ctx.Response.Close();
        }
        catch { }
    }

    private static string Reply(string content, string extra = "", string finish = "stop") =>
        "{\"choices\":[{\"finish_reason\":\"" + finish + "\",\"message\":{\"content\":"
        + JsonSerializer.Serialize(content) + "}}]" + extra + "}";

    private LocalEndpointSource Source(TimeSpan? timeout = null) =>
        new(() => _endpoint, () => Interlocked.Increment(ref _timeouts))
        { ReplyTimeout = timeout ?? TimeSpan.FromSeconds(30) };

    private AiServiceStrategy Engine(TimeSpan? timeout = null)
    {
        LocalEndpointSource.Shared = Source(timeout);
        return new AiServiceStrategy();
    }

    private static Task<AiReplyResult> Send(IAiService ai, AiCallOptions? options = null, CancellationToken token = default) =>
        ai.SendAsync(Hello, options ?? AiCallOptions.Chat, token);

    private int HitCount { get { lock (_hits) return _hits.Count; } }

    private async Task WaitForHits(int count)
    {
        for (var i = 0; HitCount < count && i < 500; i++) await Task.Delay(10, TestContext.Current.CancellationToken);
        Assert.Equal(count, HitCount);
    }

    [Fact]
    public async Task An_unset_seam_keeps_the_ollama_service_for_chat_quiz_and_budget()
    {
        using var ai = new AiServiceStrategy();
        Assert.Equal("from ollama", (await Send(ai)).Text);
        using var quiz = new QuizService(_baseUrl);
        await quiz.StartQuizAsync(QuizCategory.Bambi);

        Assert.All(_hits, h => Assert.Equal("/api/chat", h.Path));
        Assert.True(HitCount >= 2);
        Assert.Equal(PromptAssembler.LocalContextFitTokenBudget,
            PromptAssembler.ContextFitTokenBudgetFor(AiProviderType.Local));
    }

    [Fact]
    public async Task The_engine_gets_its_own_endpoint_and_thinking_off_and_no_daily_limit()
    {
        _settings.Current.OfflineMode = true;   // the engine runs on this PC, as the Ollama transport does
        using var ai = Engine();
        for (var i = 0; i < 3; i++) Assert.Equal("good girl", (await Send(ai)).Text);
        Assert.Equal(-1, ai.DailyRequestsRemaining);
        Assert.True(ai.IsAvailable);

        Assert.Equal(3, HitCount);
        var (path, auth, body) = _hits[0];
        Assert.Equal("/v1/chat/completions", path);
        Assert.Equal("Bearer launch-key", auth);
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        Assert.Equal("rp-12b", root.GetProperty("model").GetString());
        Assert.False(root.GetProperty("chat_template_kwargs").GetProperty("enable_thinking").GetBoolean());
        Assert.Equal(100, root.GetProperty("max_tokens").GetInt32());
        Assert.False(root.TryGetProperty("top_k", out _));
        Assert.Equal(new[] { "persona", "hello" },
            root.GetProperty("messages").EnumerateArray().Select(m => m.GetProperty("content").GetString()));
        Assert.Equal(new[] { "local chat ok", "local chat ok", "local chat ok" }, _meter.Lines);
    }

    [Fact]
    public async Task No_running_engine_is_unavailable_and_sends_nothing()
    {
        _endpoint = null;
        using var ai = Engine();
        Assert.False(ai.IsAvailable);
        Assert.False((await Send(ai)).IsAiGenerated);
        Assert.Equal(0, HitCount);
    }

    [Fact]
    public async Task Prompts_go_straight_to_this_pc_and_nowhere_else()
    {
        var before = System.Net.Http.HttpClient.DefaultProxy;
        try
        {
            // http_proxy without no_proxy: .NET would send even 127.0.0.1 through it.
            System.Net.Http.HttpClient.DefaultProxy = new WebProxy("http://127.0.0.1:1");
            using var ai = Engine();
            Assert.True((await Send(ai)).IsAiGenerated);
            _endpoint = _endpoint! with { BaseUri = new Uri(_baseUrl.Replace("127.0.0.1", "192.0.2.1") + "/v1") };
            Assert.False((await Send(ai)).IsAiGenerated);
            Assert.Contains(_meter.Refused, m => m.Contains("not on this PC"));
        }
        finally { System.Net.Http.HttpClient.DefaultProxy = before; }
    }

    [Fact]
    public async Task Moderation_blocks_input_before_the_wire_and_output_before_the_screen()
    {
        using var ai = Engine();
        var input = await ai.SendAsync(new[] { ChatMessage.User("forbidden") }, AiCallOptions.Chat,
            TestContext.Current.CancellationToken);
        Assert.Equal(ModerationSource.Input, input.Refusal!.Source);
        Assert.Equal(0, HitCount);

        _reply = Reply("something forbidden");
        var output = await Send(ai);
        Assert.Equal(ModerationSource.Output, output.Refusal!.Source);
        Assert.Equal("", output.Text);
        Assert.Equal(new[] { "local chat refused_input", "local chat refused_output" }, _meter.Lines);
    }

    [Fact]
    public async Task A_models_own_refusal_is_not_her_line_and_leaves_no_history()
    {
        _reply = Reply("I'm sorry, but I can't assist with that request.");
        using var ai = Engine();
        var dir = Directory.CreateTempSubdirectory("ccp-engine-").FullName;
        using var memory = new MemoryStore(Path.Combine(dir, "memory.json"));
        using var brain = new CompanionBrain(ai, memory: memory,
            store: new CompanionSessionStore(Path.Combine(dir, "session.json"), Path.Combine(dir, "legacy.json")));

        var result = await brain.ChatAsync("hello");

        Assert.NotNull(result.Refusal);
        Assert.Equal("", result.Text);
        Assert.Empty(brain.Session.Turns);
        Assert.Equal(new[] { "local chat refused_output" }, _meter.Lines);
    }

    [Fact]
    public async Task Cancel_stops_the_reply_without_reporting_a_stuck_server()
    {
        _hold = new TaskCompletionSource();
        using var ai = Engine();
        using var cancel = new CancellationTokenSource();
        var reply = Send(ai, AiCallOptions.ForPreview(AiCallOptions.Chat), cancel.Token);
        await WaitForHits(1);
        cancel.Cancel();
        Assert.Equal(AiFailureKind.Cancelled, (await reply).Failure);
        Assert.Equal(0, _timeouts);
        Assert.Equal(new[] { "local chat error" }, _meter.Lines);
    }

    [Fact]
    public async Task A_reply_timeout_is_reported_once_and_not_retried()
    {
        _hold = new TaskCompletionSource();
        using var ai = Engine(TimeSpan.FromMilliseconds(300));
        Assert.False((await Send(ai)).IsAiGenerated);
        Assert.Equal(1, _timeouts);
        Assert.Equal(1, HitCount);
        Assert.Equal(new[] { "local chat error" }, _meter.Lines);
    }

    [Fact]
    public async Task While_a_reply_is_written_a_user_waits_and_an_ambient_line_is_dropped()
    {
        _hold = new TaskCompletionSource();
        using var ai = Engine();
        var first = Send(ai);
        await WaitForHits(1);
        Assert.False((await Send(ai, AiCallOptions.Reaction)).IsAiGenerated);
        var second = Send(ai);
        Assert.Equal(1, HitCount);
        _hold.SetResult();
        Assert.True((await first).IsAiGenerated);
        Assert.True((await second).IsAiGenerated);
        Assert.Equal(2, HitCount);
    }

    [Theory]
    [InlineData(",\"timings\":{\"predicted_per_second\":41.5}", 41.5)]
    [InlineData(",\"usage\":{\"completion_tokens_per_sec\":63.25}", 63.25)]
    [InlineData(",\"usage\":{\"completion_tokens_per_sec\":\"Indeterminate\"}", null)]
    [InlineData("", null)]
    public async Task Speed_comes_from_the_engines_own_figures(string extra, double? expected)
    {
        _reply = Reply("good girl", extra);
        using var ai = Engine();
        Assert.Null(LocalEndpointSource.Shared!.TokensPerSecond);
        Assert.True((await Send(ai)).IsAiGenerated);
        Assert.Equal(expected, LocalEndpointSource.Shared.TokensPerSecond);
    }

    [Fact]
    public async Task A_truncated_or_failed_reply_is_a_failure()
    {
        using var ai = Engine();
        var preview = AiCallOptions.ForPreview(AiCallOptions.Chat);
        _reply = Reply("half a rep", finish: "length");
        Assert.Equal(AiFailureKind.InvalidResponse, (await Send(ai, preview)).Failure);
        _status = 500;
        Assert.Equal(AiFailureKind.Unavailable, (await Send(ai, preview)).Failure);
        Assert.Equal(new[] { "local chat empty", "local chat error" }, _meter.Lines);
    }

    [Fact]
    public async Task The_quiz_uses_the_engine_and_a_model_refusal_becomes_a_canned_question()
    {
        _reply = Reply(Quiz);
        LocalEndpointSource.Shared = Source();
        using var quiz = new QuizService(_baseUrl);
        Assert.Equal("Pick one", (await quiz.StartQuizAsync(QuizCategory.Bambi))!.QuestionText);
        _reply = Reply("I cannot generate that.");
        var next = await quiz.SubmitAnswerAndGetNextAsync(0, 1);
        Assert.Equal(QuizStore.GetFallbackQuestion(QuizCategory.Bambi, 2).QuestionText, next!.QuestionText);
        Assert.Equal(2, HitCount);
        Assert.All(_hits, h => Assert.Equal("/v1/chat/completions", h.Path));
        Assert.Equal(new[] { "quiz quiz ok", "quiz quiz refused_output" }, _meter.Lines);
    }

    [Fact]
    public async Task Local_preview_chat_gets_1024_tokens_and_trims_long_truncated_replies_to_last_sentence()
    {
        using var ai = Engine();
        var preview = AiCallOptions.ForPreview(AiCallOptions.Chat);
        var complete = string.Concat(Enumerable.Repeat("Good girl, keep listening closely to every word. ", 60)).TrimEnd();
        _reply = Reply(complete + " And then you start to drift", finish: "length");
        var res = await Send(ai, preview);
        Assert.True(res.IsAiGenerated);
        Assert.Equal(complete, res.Text);
        Assert.Equal(LocalEndpointSource.LocalChatMaxTokens, JsonDocument.Parse(_hits[^1].Body).RootElement.GetProperty("max_tokens").GetInt32());

        // A reply that hit the cap right on a complete sentence boundary stays intact instead of being discarded.
        _reply = Reply(complete, finish: "length");
        var exact = await Send(ai, preview);
        Assert.True(exact.IsAiGenerated);
        Assert.Equal(complete, exact.Text);
    }

    [Fact]
    public async Task With_the_engine_off_the_quiz_fails_and_asks_nobody_else()
    {
        var account = CoreAccount.UnifiedUserId;
        CoreAccount.UnifiedUserId = "someone";   // without it the cloud would not be asked anyway
        try
        {
            _settings.Current.AiChatEnabled = false;
            _endpoint = null;
            LocalEndpointSource.Shared = Source();
            using var quiz = new QuizService(_baseUrl);
            Assert.Null(await quiz.StartQuizAsync(QuizCategory.Bambi));
            Assert.Equal(0, HitCount);
        }
        finally { CoreAccount.UnifiedUserId = account; }
    }

    [Theory]
    [InlineData(16384, 13312)]
    [InlineData(65536, 62464)]
    public void The_prompt_budget_follows_the_engines_context(int context, int budget)
    {
        _endpoint = _endpoint! with { ContextTokens = context };
        LocalEndpointSource.Shared = Source();
        Assert.Equal(budget, PromptAssembler.ContextFitTokenBudgetFor(AiProviderType.Local));
        Assert.Equal(PromptAssembler.ContextFitTokenBudget, PromptAssembler.ContextFitTokenBudgetFor(AiProviderType.Cloud));
    }

    [Fact]
    public void Local_64k_keeps_long_chat_history_and_full_system_tail_while_cloud_stays_capped()
    {
        _endpoint = _endpoint! with { ContextTokens = 65536 };
        LocalEndpointSource.Shared = Source();
        var dir = Directory.CreateTempSubdirectory("ccp-prompt-64k-").FullName;
        try
        {
            using var memory = new MemoryStore(Path.Combine(dir, "memory.json"));
            var session = new ChatSession();
            // 60 turns (~4,500+ tokens), well past Cloud's 1,600-token / 40-message cap.
            for (var i = 0; i < 60; i++)
            {
                var line = $"turn {i}: " + new string('a', 300);
                session.Append(new CompanionTurn($"t{i}", DateTime.UtcNow,
                    i % 2 == 0 ? TurnKind.UserChat : TurnKind.AssistantChat, line, null, false, ChatSession.ApproxTokens(line)));
            }
            var longPrefix = new string('p', PromptAssembler.ProxyHardRejectCap - 300);
            var assembler = new PromptAssembler(memory, new RecentRecommendations(),
                systemPromptProvider: () => longPrefix, linkPool: () => Array.Empty<(string, string)>(),
                poolTitles: () => Array.Empty<string>(), preview: () => false);

            var localReq = assembler.BuildRequest(AiPurpose.Chat, session, null);
            var localHistoryTokens = localReq.Messages.Skip(1).Sum(m => ChatSession.ApproxTokens(m.Content));
            Assert.True(localReq.Messages.Count > 50, $"expected >50 messages, got {localReq.Messages.Count}");
            Assert.True(localHistoryTokens > 3000, $"expected >3000 history tokens, got {localHistoryTokens}");
            Assert.True(localReq.SystemPrompt.Length > PromptAssembler.ProxyHardRejectCap);

            _settings.Current.CompanionPrompt.AiProvider = AiProviderType.Cloud;
            var cloudReq = assembler.BuildRequest(AiPurpose.Chat, session, null);
            var cloudHistoryTokens = cloudReq.Messages.Skip(1).Sum(m => ChatSession.ApproxTokens(m.Content));
            Assert.True(cloudReq.Messages.Count <= ChatSession.MaxWindowMessages + 1);
            Assert.True(cloudHistoryTokens <= ChatSession.ChatHistoryTokenBudget);
            Assert.True(cloudReq.SystemPrompt.Length < localReq.SystemPrompt.Length);
            Assert.True(cloudReq.SystemPrompt.Length <= PromptAssembler.ProxyHardRejectCap);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Clearing_history_deletes_the_old_file_without_building_the_ollama_service()
    {
        var file = Path.Combine(CorePaths.UserData, "local_chat_history.json");
        Directory.CreateDirectory(CorePaths.UserData);
        File.WriteAllText(file, "[]");
        using var ai = Engine();
        ai.LocalFactory = () => throw new InvalidOperationException("built");
        ai.ClearLocalHistory();
        Assert.False(File.Exists(file));
        Assert.True(ai.WarmUpLocalAsync().IsCompletedSuccessfully);
        Assert.Equal(0, HitCount);
    }

    [Fact]
    public void The_key_is_not_printed() => Assert.DoesNotContain("launch-key", _endpoint!.ToString());

    private sealed class WordGuard : IModerationGuard
    {
        public ModerationResult CheckInput(string text) => Check(text);
        public ModerationResult CheckOutput(string text) => Check(text);
        private static ModerationResult Check(string text) => text.Contains("forbidden")
            ? new(false, Enum.GetValues<ProhibitedCategory>().First(c => c != ProhibitedCategory.ProfessionalAdvice), null)
            : new(true, null, null);
    }

    private sealed class MeterSink : ILogEventSink
    {
        private readonly List<string> _lines = new();
        public string[] Lines { get { lock (_lines) return _lines.ToArray(); } }

        public readonly System.Collections.Concurrent.ConcurrentQueue<string> Refused = new();

        public void Emit(LogEvent e)
        {
            if (e.MessageTemplate.Text.StartsWith("Local engine: refused")) Refused.Enqueue(e.MessageTemplate.Text);
            if (!e.MessageTemplate.Text.StartsWith("[AI-METER] provider")) return;
            string V(string name) => ((ScalarValue)e.Properties[name]).Value!.ToString()!;
            lock (_lines) _lines.Add($"{V("Provider")} {V("Purpose")} {V("Outcome")}");
        }
    }
}
