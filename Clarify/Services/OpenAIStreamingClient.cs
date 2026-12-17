using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Clarify.Windows.Models;
using Clarify.Windows.Resources;

namespace Clarify.Windows.Services;

/// <summary>Streams answers from the configured API. OpenAI-compatible services (OpenAI, Gemini,
/// OpenRouter, custom) get chat completions; Anthropic's address gets the native Messages API (see
/// OpenAIStreamingClient.Anthropic.cs).</summary>
public partial class OpenAIStreamingClient : IDisposable
{
    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;

    // Models (per endpoint) that rejected the classic parameters this session; see StreamRequestAsync.
    private readonly ConcurrentDictionary<string, byte> _reasoningProfileModels = new();

    private DateTime _lastWarmupUtc = DateTime.MinValue;
    private static readonly TimeSpan WarmupInterval = TimeSpan.FromSeconds(60);

    /// <summary>OpenAI-compatible base URL (include the version segment). Set per session from settings.</summary>
    public string BaseUrl { get; set; } = "https://api.openai.com/v1";

    public OpenAIStreamingClient(HttpClient? httpClient = null)
    {
        _ownsHttpClient = httpClient is null;
        _httpClient = httpClient ?? new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(30)
        };
    }

    /// <summary>Best-effort, fire-and-forget: opens a pooled TLS connection to the API host so the
    /// first real request skips the handshake. Throttled, result and errors ignored.</summary>
    public virtual async Task WarmupAsync(string apiKey)
    {
        var now = DateTime.UtcNow;
        if (now - _lastWarmupUtc < WarmupInterval)
            return;
        _lastWarmupUtc = now;

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{BaseUrl}/models");
            if (!string.IsNullOrWhiteSpace(apiKey))
                SetAuthHeaders(request, BaseUrl, apiKey);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            // We only care that the connection is now pooled; the status/body are irrelevant.
        }
        catch (Exception ex)
        {
            Logger.Info($"Connection warm-up skipped: {ex.Message}");
        }
    }

    public virtual IAsyncEnumerable<StreamEvent> StreamAsync(
        string apiKey,
        string model,
        string instructions,
        string input,
        int maxOutputTokens,
        CancellationToken cancellationToken)
    {
        if (Models.ApiProviders.IsAnthropicEndpoint(BaseUrl))
            return StreamAnthropicAsync(apiKey, model, instructions,
                [new { role = "user", content = input }], maxOutputTokens, cancellationToken);

        var messages = new object[]
        {
            new { role = "system", content = instructions },
            new { role = "user", content = input }
        };

        return StreamRequestAsync(apiKey, model, messages, maxOutputTokens, cancellationToken);
    }

    public virtual IAsyncEnumerable<StreamEvent> StreamVisionAsync(
        string apiKey,
        string model,
        string instructions,
        string input,
        string imageMimeType,
        byte[] imageBytes,
        int maxOutputTokens,
        CancellationToken cancellationToken)
    {
        if (Models.ApiProviders.IsAnthropicEndpoint(BaseUrl))
            return StreamAnthropicAsync(apiKey, model, instructions,
                [AnthropicImageMessage(input, imageMimeType, imageBytes)], maxOutputTokens, cancellationToken);

        var dataUrl = $"data:{imageMimeType};base64,{Convert.ToBase64String(imageBytes)}";
        var messages = new object[]
        {
            new { role = "system", content = instructions },
            new
            {
                role = "user",
                content = new object[]
                {
                    new { type = "text", text = input },
                    new
                    {
                        type = "image_url",
                        image_url = new
                        {
                            url = dataUrl
                        }
                    }
                }
            }
        };

        return StreamRequestAsync(apiKey, model, messages, maxOutputTokens, cancellationToken);
    }

    public virtual IAsyncEnumerable<StreamEvent> StreamChatAsync(
        string apiKey,
        string model,
        IReadOnlyList<ConversationMessage> messages,
        CancellationToken cancellationToken)
    {
        if (Models.ApiProviders.IsAnthropicEndpoint(BaseUrl))
        {
            var (system, turns) = AnthropicChat(messages);
            return StreamAnthropicAsync(apiKey, model, system, turns, ChatMaxOutputTokens, cancellationToken);
        }

        var payload = messages.Select(message => new
        {
            role = message.Role.ToString().ToLowerInvariant(),
            content = message.RequestContent
        });

        return StreamRequestAsync(apiKey, model, payload, ChatMaxOutputTokens, cancellationToken);
    }

    private const int ChatMaxOutputTokens = 1024;

    /// <summary>Extra completion budget for reasoning models: their hidden reasoning tokens count
    /// against <c>max_completion_tokens</c>, so the visible-answer budgets (140–320) alone would often
    /// be spent before any text is produced. Answer length is still governed by the prompt.</summary>
    public const int ReasoningTokenHeadroom = 2048;

    /// <summary>Builds the chat-completions body. Classic models get <c>max_tokens</c> and
    /// <c>temperature = 0</c>, which every OpenAI-compatible server accepts. Reasoning models (o1/o3/o4…,
    /// gpt-5 and later) reject both, so they get <c>max_completion_tokens</c> (with headroom) and the
    /// default temperature; models recognised by name also get low reasoning effort to stay fast. The
    /// public OpenAI endpoint gets <c>max_completion_tokens</c> for every model, as <c>max_tokens</c>
    /// is deprecated there. <paramref name="reasoningProfile"/> forces the reasoning-style body for a
    /// model that is not recognised by name but turned out to need it.</summary>
    public static Dictionary<string, object?> BuildRequestBody(
        string baseUrl,
        string model,
        object messages,
        int maxOutputTokens,
        bool reasoningProfile = false)
    {
        var body = new Dictionary<string, object?>
        {
            ["model"] = model,
            ["messages"] = messages,
            ["stream"] = true
        };
        // Don't let OpenAI keep the request; other services don't know the field.
        if (IsOpenAiEndpoint(baseUrl))
            body["store"] = false;

        var knownReasoningModel = IsReasoningModel(model);
        if (knownReasoningModel || reasoningProfile)
        {
            // OpenAI and Azure want max_completion_tokens for reasoning models; Gemini and OpenRouter
            // document max_tokens.
            body[UsesMaxTokensForReasoning(baseUrl) ? "max_tokens" : "max_completion_tokens"] = maxOutputTokens + ReasoningTokenHeadroom;
            // Only sent to models known to accept it; an unrecognised model may reject it.
            if (knownReasoningModel)
                body["reasoning_effort"] = "low";
        }
        else
        {
            body[IsOpenAiEndpoint(baseUrl) ? "max_completion_tokens" : "max_tokens"] = maxOutputTokens;
            body["temperature"] = 0;
        }

        return body;
    }

    private static readonly Regex GptGenerationPattern = new(@"^gpt-(\d+)", RegexOptions.Compiled);
    private static readonly Regex GeminiGenerationPattern = new(@"^gemini-(\d+)", RegexOptions.Compiled);
    private static readonly Regex OSeriesPattern = new(@"^o\d", RegexOptions.Compiled);

    /// <summary>True for reasoning models: OpenAI's o-series (o1, o3, o4-mini…) and gpt-5 or any
    /// later generation (gpt-5.4-mini, gpt-6-luna…), and Gemini 3 or later, including
    /// provider-prefixed ids such as <c>openai/o3-mini</c> (OpenRouter). The <c>-chat</c> variants
    /// are classic chat models.</summary>
    public static bool IsReasoningModel(string? model)
    {
        if (string.IsNullOrWhiteSpace(model))
            return false;

        var name = model.Trim().ToLowerInvariant();
        var slash = name.LastIndexOf('/');
        if (slash >= 0)
            name = name[(slash + 1)..];

        if (name.Contains("-chat", StringComparison.Ordinal))
            return false;

        if (OSeriesPattern.IsMatch(name))
            return true;

        var gpt = GptGenerationPattern.Match(name);
        if (gpt.Success)
            return int.TryParse(gpt.Groups[1].Value, out var generation) && generation >= 5;

        // Gemini 3 and later always think, and their thinking counts against the output budget.
        var gemini = GeminiGenerationPattern.Match(name);
        return gemini.Success && int.TryParse(gemini.Groups[1].Value, out var geminiGeneration) && geminiGeneration >= 3;
    }

    /// <summary>True when a 400 says the model rejected the classic sampling parameters
    /// (<c>max_tokens</c> or a non-default <c>temperature</c>): the signal to retry with the
    /// reasoning-style body.</summary>
    public static bool IsUnsupportedClassicParameterError(string? detail) =>
        !string.IsNullOrWhiteSpace(detail) &&
        detail.Contains("unsupported", StringComparison.OrdinalIgnoreCase) &&
        (detail.Contains("max_tokens", StringComparison.OrdinalIgnoreCase) ||
         detail.Contains("temperature", StringComparison.OrdinalIgnoreCase));

    private static bool UsesMaxTokensForReasoning(string? baseUrl) =>
        Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) &&
        (uri.Host.Equals("generativelanguage.googleapis.com", StringComparison.OrdinalIgnoreCase) ||
         uri.Host.Equals("openrouter.ai", StringComparison.OrdinalIgnoreCase));

    private static bool IsOpenAiEndpoint(string? baseUrl) =>
        Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) &&
        string.Equals(uri.Host, "api.openai.com", StringComparison.OrdinalIgnoreCase);

    private async IAsyncEnumerable<StreamEvent> StreamRequestAsync(
        string apiKey,
        string model,
        object messages,
        int maxOutputTokens,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var profileKey = $"{BaseUrl}|{model}";
        var reasoningProfile = _reasoningProfileModels.ContainsKey(profileKey);

        var (response, sendError) = await SendChatRequestAsync(
            apiKey, BuildRequestBody(BaseUrl, model, messages, maxOutputTokens, reasoningProfile), cancellationToken);

        string? errorDetail = null;
        if (response is { StatusCode: HttpStatusCode.BadRequest } && !reasoningProfile && !IsReasoningModel(model))
        {
            errorDetail = await ReadErrorDetailAsync(response, cancellationToken);
            if (IsUnsupportedClassicParameterError(errorDetail))
            {
                // A newer model that isn't recognised by name: retry once with the reasoning-style
                // body and remember that for the rest of the session.
                Logger.Info($"Model '{model}' rejected classic parameters ({errorDetail}); retrying with reasoning-style request");
                _reasoningProfileModels[profileKey] = 0;
                response.Dispose();
                errorDetail = null;
                (response, sendError) = await SendChatRequestAsync(
                    apiKey, BuildRequestBody(BaseUrl, model, messages, maxOutputTokens, reasoningProfile: true), cancellationToken);
            }
        }

        if (sendError is not null)
        {
            yield return new ErrorEvent(sendError);
            yield break;
        }

        var httpResponse = response!;
        using (httpResponse)
        {
            if (!httpResponse.IsSuccessStatusCode)
            {
                var statusCode = (int)httpResponse.StatusCode;
                var detail = errorDetail ?? await ReadErrorDetailAsync(httpResponse, cancellationToken);
                Logger.Error($"API returned HTTP {statusCode}: {detail ?? "(no detail)"}");
                yield return new ErrorEvent(TranslateHttpError(statusCode, detail));
                yield break;
            }

            await foreach (var payload in ReadSseDataAsync(httpResponse, cancellationToken))
            {
                if (payload is null)
                {
                    yield return new ErrorEvent(Strings.ApiErrorConnectionLost);
                    yield break;
                }

                if (payload == "[DONE]")
                {
                    yield return new DoneEvent(CompletionStopReason.Stop);
                    yield break;
                }

                DeltaEvent? deltaToYield = null;
                DoneEvent? doneToYield = null;
                try
                {
                    using var document = JsonDocument.Parse(payload);
                    var choices = document.RootElement.GetProperty("choices");
                    if (choices.GetArrayLength() == 0)
                        continue;

                    var choice = choices[0];

                    if (choice.TryGetProperty("delta", out var delta) &&
                        delta.TryGetProperty("content", out var content))
                    {
                        var text = ExtractContentText(content);
                        if (!string.IsNullOrEmpty(text))
                            deltaToYield = new DeltaEvent(text);
                    }

                    if (choice.TryGetProperty("finish_reason", out var finishReasonElement) &&
                        finishReasonElement.ValueKind == JsonValueKind.String)
                    {
                        doneToYield = new DoneEvent(ParseReason(finishReasonElement.GetString()));
                    }
                }
                catch (JsonException ex)
                {
                    Logger.Warn($"Malformed JSON in stream: {ex.Message}");
                    continue;
                }
                catch (KeyNotFoundException)
                {
                    continue;
                }

                if (deltaToYield is not null)
                    yield return deltaToYield;
                if (doneToYield is not null)
                {
                    yield return doneToYield;
                    yield break;
                }
            }
        }
    }

    private static string? ExtractContentText(JsonElement content)
    {
        return content.ValueKind switch
        {
            JsonValueKind.String => content.GetString(),
            JsonValueKind.Array => string.Concat(
                content.EnumerateArray()
                    .Select(item =>
                    {
                        if (item.ValueKind == JsonValueKind.String)
                            return item.GetString();

                        if (item.ValueKind == JsonValueKind.Object &&
                            item.TryGetProperty("text", out var text))
                            return text.GetString();

                        return null;
                    })
                    .Where(text => !string.IsNullOrEmpty(text))),
            _ => null
        };
    }

    /// <summary>Sends one streaming chat request. Returns the response (headers read, body not yet
    /// consumed) or a user-facing error message when the request never got an HTTP answer.</summary>
    private Task<(HttpResponseMessage? Response, string? Error)> SendChatRequestAsync(
        string apiKey,
        object requestBody,
        CancellationToken cancellationToken)
    {
        var json = JsonSerializer.Serialize(requestBody);
        return SendStreamingRequestAsync(() =>
        {
            var request = new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}/chat/completions");
            SetAuthHeaders(request, BaseUrl, apiKey);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
            return request;
        }, cancellationToken);
    }

    /// <summary>How long to wait before each retry of a request the service turned away as busy
    /// (overloaded or briefly down). Settable so tests don't wait.</summary>
    public IReadOnlyList<TimeSpan> BusyRetryDelays { get; set; } = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2.5)];

    /// <summary>"Busy" answers worth a retry: overloaded (503, Anthropic's 529), a gateway error, or a
    /// brief server error. Not 429, which usually means a quota that waiting a second won't fix.</summary>
    public static bool IsBusyStatus(int statusCode) => statusCode is 500 or 502 or 503 or 504 or 529;

    /// <summary>Sends a streaming request, retrying a busy answer after <see cref="BusyRetryDelays"/>.
    /// Returns the response (headers read, body not yet consumed) or a user-facing error message
    /// when the request never got an HTTP answer.</summary>
    private async Task<(HttpResponseMessage? Response, string? Error)> SendStreamingRequestAsync(
        Func<HttpRequestMessage> makeRequest,
        CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            using var request = makeRequest();
            HttpResponseMessage response;
            try
            {
                response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            }
            catch (HttpRequestException ex)
            {
                Logger.Error($"HTTP request failed: {ex.Message}");
                return (null, Strings.ApiErrorConnection);
            }
            catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                Logger.Warn("Request timed out");
                return (null, Strings.ApiErrorTimeout);
            }

            var status = (int)response.StatusCode;
            if (!IsBusyStatus(status) || attempt >= BusyRetryDelays.Count)
                return (response, null);

            Logger.Warn($"API busy (HTTP {status}); retrying in {BusyRetryDelays[attempt].TotalSeconds:0.#} s");
            response.Dispose();
            await Task.Delay(BusyRetryDelays[attempt], cancellationToken);
        }
    }

    private const int MaxErrorDetailLength = 300;

    /// <summary>Turns an HTTP failure into a short message, followed by the provider's own error text
    /// when it sent one (e.g. "Unsupported parameter…" or "The model `x` does not exist"), which is
    /// usually what the user needs to fix their settings.</summary>
    public static string TranslateHttpError(int statusCode, string? detail = null)
    {
        var summary = statusCode switch
        {
            401 => Strings.ApiErrorKey,
            403 => Strings.ApiErrorForbidden,
            404 => Strings.ApiErrorNotFound,
            429 => Strings.ApiErrorQuota,
            _ when IsBusyStatus(statusCode) || statusCode is >= 500 and <= 599 => Strings.ApiErrorBusy,
            _ => string.Format(Strings.ApiErrorOther, statusCode)
        };

        return string.IsNullOrWhiteSpace(detail) ? summary : $"{summary}\n{detail}";
    }

    private static async Task<string?> ReadErrorDetailAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            return ExtractErrorDetail(body);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.Warn($"Could not read error body: {ex.Message}");
            return null;
        }
    }

    /// <summary>Pulls a human-readable message out of an error body. Understands OpenAI-style
    /// <c>{"error":{"message":…}}</c>, Ollama-style <c>{"error":"…"}</c> and <c>{"message":…}</c>;
    /// short plain-text bodies are used as-is; HTML error pages are ignored.</summary>
    public static string? ExtractErrorDetail(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
            return null;

        var trimmed = body.Trim();
        string? message = null;

        if (trimmed.StartsWith('{'))
        {
            try
            {
                using var document = JsonDocument.Parse(trimmed);
                var root = document.RootElement;
                if (root.TryGetProperty("error", out var error))
                {
                    if (error.ValueKind == JsonValueKind.String)
                        message = error.GetString();
                    else if (error.ValueKind == JsonValueKind.Object &&
                             error.TryGetProperty("message", out var nested) &&
                             nested.ValueKind == JsonValueKind.String)
                        message = nested.GetString();
                }

                if (message is null &&
                    root.TryGetProperty("message", out var topMessage) &&
                    topMessage.ValueKind == JsonValueKind.String)
                    message = topMessage.GetString();
            }
            catch (JsonException)
            {
                // Fall through: not JSON after all.
            }
        }
        else if (!trimmed.StartsWith('<'))
        {
            message = trimmed;
        }

        if (string.IsNullOrWhiteSpace(message))
            return null;

        message = message.Trim();
        return message.Length <= MaxErrorDetailLength
            ? message
            : message[..MaxErrorDetailLength].TrimEnd() + "…";
    }

    private static CompletionStopReason ParseReason(string? finishReason) =>
        finishReason switch
        {
            "stop" => CompletionStopReason.Stop,
            "length" => CompletionStopReason.Length,
            _ => CompletionStopReason.Unknown
        };

    public void Dispose()
    {
        if (_ownsHttpClient)
            _httpClient.Dispose();
    }
}
