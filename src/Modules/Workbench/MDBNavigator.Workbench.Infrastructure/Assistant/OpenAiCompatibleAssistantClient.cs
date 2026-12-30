using MDBNavigator.Workbench.Application.Assistant;
using Microsoft.Extensions.Logging;
using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MDBNavigator.Workbench.Infrastructure.Assistant
{
    // Talks to any service that offers OpenAI's chat completions API (Cloudflare Workers AI, Groq, Ollama, OpenRouter,
    // OpenAI...): one POST to {BaseUrl}/chat/completions, no SDK. The providers are tried in order; one that fails is
    // skipped for this request, and one that answers 429 also for a while (its Retry-After).
    //
    // Logs never carry the prompt, the answer, an error body or the key, and not the BaseUrl either: Cloudflare's
    // contains the account id.
    public sealed class OpenAiCompatibleAssistantClient : IAssistantClient
    {
        public const string HttpClientName = "assistant";

        private const string Timeout = "timeout";
        private static readonly TimeSpan DefaultCooldown = TimeSpan.FromSeconds(60);
        private static readonly TimeSpan MaxCooldown = TimeSpan.FromHours(1);

        private readonly AssistantOptions _options;
        private readonly IReadOnlyList<AssistantProviderOptions> _providers;
        private readonly IHttpClientFactory _httpClients;
        private readonly TimeProvider _time;
        private readonly ILogger<OpenAiCompatibleAssistantClient> _logger;
        private readonly object _lock = new();
        // By provider, until when a 429 keeps requests away from it.
        private readonly Dictionary<AssistantProviderOptions, DateTimeOffset> _waitUntil = [];

        public OpenAiCompatibleAssistantClient(AssistantOptions options, IHttpClientFactory httpClients, TimeProvider time,
            ILogger<OpenAiCompatibleAssistantClient> logger)
        {
            _options = options;
            _providers = options.UsableProviders;
            _httpClients = httpClients;
            _time = time;
            _logger = logger;

            ProviderNames = _providers.Select(p => p.Name).ToList();
            _logger.LogInformation("AI assistant: {State}",
                IsEnabled ? $"on ({string.Join(", ", ProviderNames)})" : "off (no Assistant:Providers set)");
        }

        public bool IsEnabled => _providers.Count > 0;

        public IReadOnlyList<string> ProviderNames { get; }

        public async Task<AssistantCompletion> Complete(AssistantPrompt prompt, CancellationToken cancellationToken, AssistantCallLimits? limits = null)
        {
            limits ??= new AssistantCallLimits(_options.MaxAnswerTokens, _options.TimeoutSeconds);

            var timedOut = false;
            foreach (var provider in _providers)
            {
                if (IsWaiting(provider))
                {
                    continue;
                }

                var started = Stopwatch.GetTimestamp();
                var (content, finishReason, failure, usage) = await TryProvider(provider, prompt, limits, cancellationToken);
                timedOut = failure == Timeout;
                if (content is null)
                {
                    _logger.LogWarning("Assistant provider {Provider} failed: {Reason}", provider.Name, failure);
                    continue;
                }

                _logger.LogInformation("Assistant answered by {Provider} in {ElapsedMs} ms ({PromptTokens}+{CompletionTokens} tokens)",
                    provider.Name, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds, usage.Prompt, usage.Completion);
                return new AssistantCompletion(content, provider.Name, CutOff: finishReason == "length", IsFinished: finishReason == "stop");
            }

            throw new AssistantUnavailableException(timedOut);
        }

        // The answer's content, or null with the reason it failed. The request's own cancellation is not a failure.
        private async Task<(string? Content, string? FinishReason, string? Failure, (string Prompt, string Completion) Usage)> TryProvider(
            AssistantProviderOptions provider, AssistantPrompt prompt, AssistantCallLimits limits, CancellationToken cancellationToken)
        {
            // The HttpClient's own timeout is off (see AddWorkbenchModule), so this one is told apart from the caller's.
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            attempt.CancelAfter(TimeSpan.FromSeconds(limits.TimeoutSeconds));

            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, provider.BaseUrl.TrimEnd('/') + "/chat/completions")
                {
                    Content = JsonContent.Create(new ChatRequest
                    {
                        Model = provider.Model,
                        Messages = [new ChatMessage("system", prompt.System), new ChatMessage("user", prompt.User)],
                        MaxTokens = limits.MaxAnswerTokens,
                        Temperature = 0.2,
                        ReasoningEffort = string.IsNullOrEmpty(provider.ReasoningEffort) ? null : provider.ReasoningEffort
                    })
                };
                if (!string.IsNullOrEmpty(provider.ApiKey))
                {
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", provider.ApiKey);
                }

                using var http = _httpClients.CreateClient(HttpClientName);
                using var response = await http.SendAsync(request, attempt.Token);
                if (!response.IsSuccessStatusCode)
                {
                    if ((int)response.StatusCode == 429)
                    {
                        WaitFor(provider, response.Headers.RetryAfter);
                    }
                    return (null, null, $"HTTP {(int)response.StatusCode}", default);
                }

                await using var body = await response.Content.ReadAsStreamAsync(attempt.Token);
                using var document = await JsonDocument.ParseAsync(body, cancellationToken: attempt.Token);
                var root = document.RootElement;

                if (!root.TryGetProperty("choices", out var choices) || choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0
                    || !choices[0].TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.Object)
                {
                    return (null, null, "bad answer", default);
                }

                var finishReason = choices[0].TryGetProperty("finish_reason", out var reason) && reason.ValueKind == JsonValueKind.String
                    ? reason.GetString()
                    : null;

                // null when the model spent every token on reasoning.
                if (!message.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.String
                    || string.IsNullOrWhiteSpace(content.GetString()))
                {
                    // Cut off at the token limit is an answer, not a failed service: the next one would run into the same limit.
                    return finishReason == "length"
                        ? ("", finishReason, null, ReadUsage(root))
                        : (null, null, "empty answer", default);
                }

                return (content.GetString(), finishReason, null, ReadUsage(root));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // The browser went away: not this provider's failure, and the next one must not be asked.
                throw;
            }
            catch (OperationCanceledException)
            {
                return (null, null, Timeout, default);
            }
            catch (HttpRequestException)
            {
                return (null, null, "network error", default);
            }
            catch (JsonException)
            {
                return (null, null, "bad answer", default);
            }
        }

        private static (string Prompt, string Completion) ReadUsage(JsonElement root)
        {
            string Tokens(string name) => root.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object
                && usage.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
                    ? value.GetRawText()
                    : "?";
            return (Tokens("prompt_tokens"), Tokens("completion_tokens"));
        }

        private bool IsWaiting(AssistantProviderOptions provider)
        {
            lock (_lock)
            {
                return _waitUntil.TryGetValue(provider, out var until) && _time.GetUtcNow() < until;
            }
        }

        // Retry-After is seconds or a date; missing or unusable: a minute. Never more than an hour.
        private void WaitFor(AssistantProviderOptions provider, RetryConditionHeaderValue? retryAfter)
        {
            var wait = DefaultCooldown;
            if (retryAfter?.Delta is { } delta)
            {
                wait = delta;
            }
            else if (retryAfter?.Date is { } date)
            {
                wait = date - _time.GetUtcNow();
            }
            wait = wait < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : wait > MaxCooldown ? MaxCooldown : wait;

            lock (_lock)
            {
                _waitUntil[provider] = _time.GetUtcNow() + wait;
            }
        }

        // The request body: these exact names (not camel case); reasoning_effort only when set.
        private sealed class ChatRequest
        {
            [JsonPropertyName("model")] public required string Model { get; init; }
            [JsonPropertyName("messages")] public required ChatMessage[] Messages { get; init; }
            [JsonPropertyName("max_tokens")] public int MaxTokens { get; init; }
            [JsonPropertyName("temperature")] public double Temperature { get; init; }
            [JsonPropertyName("reasoning_effort"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string? ReasoningEffort { get; init; }
        }

        private sealed record ChatMessage([property: JsonPropertyName("role")] string Role, [property: JsonPropertyName("content")] string Content);
    }
}
