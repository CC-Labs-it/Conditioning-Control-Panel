using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Models.AiEnrichment;
using ConditioningControlPanel.Services.AIService;
using Serilog;

namespace ConditioningControlPanel.Services.LocalLlm
{
    /// <summary>The running local server as one request needs it. <paramref name="BaseUri"/> includes the
    /// API prefix (http://127.0.0.1:port/v1).</summary>
    public sealed record LocalEndpoint(Uri BaseUri, string ApiKey, string Model, int ContextTokens)
    {
        internal Uri ChatUri => new(BaseUri.AbsoluteUri.TrimEnd('/') + "/chat/completions");

        // A record prints every member, and the key must never reach a log.
        public override string ToString() => $"{Model} ({ContextTokens})";
    }

    /// <summary>Connects <c>AiProviderType.Local</c> to CCP's own engine. While <see cref="Shared"/> is unset
    /// (WPF), that provider stays the Ollama one.</summary>
    /// <param name="current">The live endpoint, read again for every request; null while no engine runs.</param>
    /// <param name="replyTimedOut">Told when a reply timed out, so the supervisor can check a stuck server.</param>
    public sealed class LocalEndpointSource(Func<LocalEndpoint?> current, Action? replyTimedOut = null)
    {
        /// <summary>Head seam, set once before the first AI call.</summary>
        public static volatile LocalEndpointSource? Shared;

        // Effects block (about 1,800 tokens, added after the prompt is fitted) plus the chat template.
        internal const int PromptMargin = 2048;

        // Local RP chat gets room for longer replies without raising AiCallOptions.OwnEndpointMaxTokens (512) for WPF/BYO.
        internal const int LocalChatMaxTokens = 1024;

        // No proxy: with http_proxy set, .NET sends even 127.0.0.1 there, prompt and key included.
        // ReplyTimeout is the only deadline, so a timeout is always told apart from a cancel.
        private readonly HttpClient _http = new(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
        { Timeout = Timeout.InfiniteTimeSpan };

        private readonly SemaphoreSlim _turn = new(1, 1);
        private double _tokensPerSecond;

        public LocalEndpoint? Current => current();

        /// <summary>Speed of the last reply as the engine reported it; null before the first one.</summary>
        public double? TokensPerSecond => Volatile.Read(ref _tokensPerSecond) is > 0 and var speed ? speed : null;

        internal void ForgetSpeed() => Volatile.Write(ref _tokensPerSecond, 0);

        internal TimeSpan ReplyTimeout { get; init; } = OwnEndpointTimeout.Local;

        /// <summary>What the prompt may use of the engine's context, or null while no engine runs.</summary>
        internal int? PromptBudget => Current is { } endpoint
            ? endpoint.ContextTokens - LocalChatMaxTokens - PromptMargin : null;

        /// <summary>One reply at a time: a user's message waits, an ambient line gets null and is dropped.</summary>
        internal async Task<IDisposable?> EnterAsync(bool wait, CancellationToken cancellationToken)
        {
            try
            {
                return await _turn.WaitAsync(wait ? Timeout.Infinite : 0, cancellationToken).ConfigureAwait(false)
                    ? new Turn(_turn) : null;
            }
            catch (OperationCanceledException) { return null; }
        }

        /// <summary>One completion; the caller holds <see cref="EnterAsync"/>. Null means it failed or was
        /// cancelled, empty means the engine answered without usable text.</summary>
        internal async Task<string?> CompleteAsync(IReadOnlyList<MessageDto> messages, int maxTokens,
            double? temperature, bool rejectTruncated, CancellationToken cancellationToken, bool allowTrimToSentence = false)
        {
            if (Current is not { } endpoint) return null;
            if (!SandboxNet.IsLoopbackLiteral(endpoint.BaseUri))
            {
                Log.Warning("Local engine: refused an endpoint that is not on this PC");
                return null;
            }

            var payload = new Dictionary<string, object>
            {
                ["model"] = endpoint.Model,
                ["messages"] = messages,
                ["max_tokens"] = maxTokens,
                ["chat_template_kwargs"] = new { enable_thinking = false }
            };
            if (temperature is { } t) payload["temperature"] = t;

            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(ReplyTimeout);
            try
            {
                using var writing = LocalModelActivity.Shared.Begin();
                using var request = new HttpRequestMessage(HttpMethod.Post, endpoint.ChatUri)
                {
                    Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
                };
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", endpoint.ApiKey);
                using var response = await _http.SendAsync(request, deadline.Token).ConfigureAwait(false);
                var json = await response.Content.ReadAsStringAsync(deadline.Token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    // Size only: an error body can quote the prompt back.
                    Log.Warning("Local engine: HTTP {Status} (body {Bytes} bytes)", (int)response.StatusCode, json.Length);
                    return null;
                }

                using var doc = JsonDocument.Parse(json);
                NoteSpeed(doc.RootElement);
                var choice = doc.RootElement.GetProperty("choices")[0];
                var cleaned = AiTextHygiene.Clean(choice.GetProperty("message").GetProperty("content").GetString()) ?? string.Empty;
                if (choice.TryGetProperty("finish_reason", out var reason) && reason.ValueKind == JsonValueKind.String
                    && reason.GetString() == "length")
                {
                    Log.Warning("[AI] local engine reply truncated at the token cap");
                    if (rejectTruncated)
                    {
                        if (!allowTrimToSentence || string.IsNullOrWhiteSpace(cleaned)) return string.Empty;
                        if (!AiTextHygiene.EndsMidSentence(cleaned)) return cleaned;
                        // finish_reason == "length" already proves truncation, so pass 1 to bypass the char-length heuristic.
                        var repaired = AiTextHygiene.TrimCutOffTail(cleaned, 1, out var trimmed);
                        return trimmed ? repaired : string.Empty;
                    }
                }
                return cleaned;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return null; }
            catch (OperationCanceledException)
            {
                Log.Warning("Local engine: no reply within {Timeout}", ReplyTimeout);
                ReportTimeout();
                return null;
            }
            catch (Exception ex)
            {
                Log.Warning("Local engine: request failed ({ErrorType})", ex.GetType().Name);
                return null;
            }
        }

        internal void ReportTimeout()
        {
            try { replyTimedOut?.Invoke(); }
            catch (Exception ex) { Log.Warning(ex, "Local engine: timeout callback failed"); }
        }

        /// <summary>llama.cpp sends timings.predicted_per_second, tabbyAPI usage.completion_tokens_per_sec
        /// (which can also be a text such as "Indeterminate").</summary>
        private void NoteSpeed(JsonElement reply)
        {
            if ((Number(reply, "timings", "predicted_per_second")
                ?? Number(reply, "usage", "completion_tokens_per_sec")) is > 0 and var speed)
                Volatile.Write(ref _tokensPerSecond, speed);
        }

        private static double? Number(JsonElement root, string group, string name) =>
            root.TryGetProperty(group, out var g) && g.ValueKind == JsonValueKind.Object
            && g.TryGetProperty(name, out var n) && n.ValueKind == JsonValueKind.Number ? n.GetDouble() : null;

        private sealed class Turn(SemaphoreSlim turn) : IDisposable
        {
            public void Dispose() => turn.Release();
        }
    }
}
