using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Clarify.Windows.Models;

namespace Clarify.Windows.Services;

/// <summary>Claude through Anthropic's native Messages API (<c>POST /v1/messages</c>), used when the
/// base URL is api.anthropic.com. Anthropic's OpenAI-compatibility layer is meant for testing, not
/// production, so it isn't used.</summary>
public partial class OpenAIStreamingClient
{
    /// <summary>The Messages API version sent with every request.</summary>
    public const string AnthropicVersion = "2026-10-21";

    // Models that rejected output_config.effort this session (older Claude models); see StreamAnthropicAsync.
    private readonly ConcurrentDictionary<string, byte> _noEffortModels = new();

    /// <summary>Anthropic takes the key in <c>x-api-key</c> with an <c>anthropic-version</c>;
    /// everyone else takes a bearer token.</summary>
    public static void SetAuthHeaders(HttpRequestMessage request, string baseUrl, string apiKey)
    {
        if (ApiProviders.IsAnthropicEndpoint(baseUrl))
        {
            request.Headers.Add("x-api-key", apiKey);
            request.Headers.Add("anthropic-version", AnthropicVersion);
        }
        else
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        }
    }

    /// <summary>The Messages body. A lookup is short and should be quick, so it asks for low effort
    /// (less thinking); thinking still counts against <c>max_tokens</c>, hence the headroom. No
    /// <c>temperature</c>: this API version rejects it.</summary>
    public static Dictionary<string, object?> BuildAnthropicBody(
        string model,
        string? system,
        object messages,
        int maxOutputTokens,
        bool lowEffort = true)
    {
        var body = new Dictionary<string, object?>
        {
            ["model"] = model,
            ["max_tokens"] = maxOutputTokens + ReasoningTokenHeadroom,
            ["stream"] = true,
            ["messages"] = messages
        };
        if (!string.IsNullOrWhiteSpace(system))
            body["system"] = system;
        if (lowEffort)
            body["output_config"] = new { effort = "low" };
        return body;
    }

    /// <summary>The user's text with an image, as a Messages content list.</summary>
    public static object AnthropicImageMessage(string input, string imageMimeType, byte[] imageBytes) => new
    {
        role = "user",
        content = new object[]
        {
            new { type = "image", source = new { type = "base64", media_type = imageMimeType, data = Convert.ToBase64String(imageBytes) } },
            new { type = "text", text = input }
        }
    };

    /// <summary>A chat for the Messages API: system messages become the top-level system prompt,
    /// the rest stay in order as user and assistant turns.</summary>
    public static (string? System, object[] Turns) AnthropicChat(IReadOnlyList<ConversationMessage> messages)
    {
        var system = string.Join("\n\n", messages
            .Where(m => m.Role == ConversationRole.System && !string.IsNullOrWhiteSpace(m.Content))
            .Select(m => m.Content.Trim()));
        var turns = messages
            .Where(m => m.Role != ConversationRole.System)
            .Select(m => (object)new
            {
                role = m.Role == ConversationRole.User ? "user" : "assistant",
                content = m.RequestContent
            })
            .ToArray();
        return (system.Length > 0 ? system : null, turns);
    }

    /// <summary>True when a 400 says the model doesn't take the effort setting (models before it).</summary>
    public static bool IsUnsupportedEffortError(string? detail) =>
        !string.IsNullOrWhiteSpace(detail) &&
        (detail.Contains("effort", StringComparison.OrdinalIgnoreCase) ||
         detail.Contains("output_config", StringComparison.OrdinalIgnoreCase));

    /// <summary>What one Messages stream event means for the answer.</summary>
    public readonly record struct AnthropicEvent(string? Text, CompletionStopReason? StopReason, bool Finished, string? Error);

    /// <summary>Reads one event's JSON: answer text (thinking is skipped), the stop reason, the end
    /// of the message, or an error sent mid-stream. Unknown events mean nothing.</summary>
    public static AnthropicEvent ParseAnthropicEvent(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var type = root.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;

        switch (type)
        {
            case "content_block_delta"
                when root.TryGetProperty("delta", out var delta) &&
                     delta.TryGetProperty("type", out var deltaType) && deltaType.GetString() == "text_delta" &&
                     delta.TryGetProperty("text", out var text):
                return new AnthropicEvent(text.GetString(), null, false, null);

            case "message_delta"
                when root.TryGetProperty("delta", out var messageDelta) &&
                     messageDelta.TryGetProperty("stop_reason", out var stop) && stop.ValueKind == JsonValueKind.String:
                return new AnthropicEvent(null, stop.GetString() switch
                {
                    "end_turn" or "stop_sequence" => CompletionStopReason.Stop,
                    "max_tokens" => CompletionStopReason.Length,
                    _ => CompletionStopReason.Unknown
                }, false, null);

            case "message_stop":
                return new AnthropicEvent(null, null, true, null);

            case "error":
                return new AnthropicEvent(null, null, false, ExtractErrorDetail(json) ?? "The API reported an error.");

            default:
                return default;
        }
    }

    private async IAsyncEnumerable<StreamEvent> StreamAnthropicAsync(
        string apiKey,
        string model,
        string? system,
        object[] messages,
        int maxOutputTokens,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var lowEffort = !_noEffortModels.ContainsKey(model);
        var (response, sendError) = await SendAnthropicRequestAsync(
            apiKey, BuildAnthropicBody(model, system, messages, maxOutputTokens, lowEffort), cancellationToken);

        string? errorDetail = null;
        if (response is { StatusCode: HttpStatusCode.BadRequest } && lowEffort)
        {
            errorDetail = await ReadErrorDetailAsync(response, cancellationToken);
            if (IsUnsupportedEffortError(errorDetail))
            {
                // An older model without the effort setting: ask again without it, and remember.
                Logger.Info($"Model '{model}' rejected the effort setting ({errorDetail}); retrying without it");
                _noEffortModels[model] = 0;
                response.Dispose();
                errorDetail = null;
                (response, sendError) = await SendAnthropicRequestAsync(
                    apiKey, BuildAnthropicBody(model, system, messages, maxOutputTokens, lowEffort: false), cancellationToken);
            }
        }

        if (sendError is not null)
        {
            yield return new ErrorEvent(sendError);
            yield break;
        }

        using var httpResponse = response!;
        if (!httpResponse.IsSuccessStatusCode)
        {
            var statusCode = (int)httpResponse.StatusCode;
            var detail = errorDetail ?? await ReadErrorDetailAsync(httpResponse, cancellationToken);
            Logger.Error($"API returned HTTP {statusCode}: {detail ?? "(no detail)"}");
            yield return new ErrorEvent(TranslateHttpError(statusCode, detail));
            yield break;
        }

        CompletionStopReason? stopReason = null;
        await foreach (var payload in ReadSseDataAsync(httpResponse, cancellationToken))
        {
            if (payload is null)
            {
                yield return new ErrorEvent("Connection lost. Check your network and try again.");
                yield break;
            }

            AnthropicEvent item;
            try
            {
                item = ParseAnthropicEvent(payload);
            }
            catch (JsonException ex)
            {
                Logger.Warn($"Malformed JSON in stream: {ex.Message}");
                continue;
            }

            if (item.Error is not null)
            {
                Logger.Error($"API stream error: {item.Error}");
                yield return new ErrorEvent(TranslateHttpError(500, item.Error));
                yield break;
            }

            if (!string.IsNullOrEmpty(item.Text))
                yield return new DeltaEvent(item.Text);
            if (item.StopReason is { } reason)
                stopReason = reason;
            if (item.Finished)
            {
                yield return new DoneEvent(stopReason ?? CompletionStopReason.Stop);
                yield break;
            }
        }
    }

    private async Task<(HttpResponseMessage? Response, string? Error)> SendAnthropicRequestAsync(
        string apiKey,
        object requestBody,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}/messages");
        SetAuthHeaders(request, BaseUrl, apiKey);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        request.Content = new StringContent(JsonSerializer.Serialize(requestBody), Encoding.UTF8, "application/json");

        try
        {
            var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            return (response, null);
        }
        catch (HttpRequestException ex)
        {
            Logger.Error($"HTTP request failed: {ex.Message}");
            return (null, "Connection failed. Check your network and try again.");
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            Logger.Warn("Request timed out");
            return (null, "Request timed out. Try again.");
        }
    }

    /// <summary>The <c>data:</c> payloads of a server-sent event stream, in order; null once if the
    /// connection drops partway.</summary>
    private static async IAsyncEnumerable<string?> ReadSseDataAsync(
        HttpResponseMessage response,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var reader = new StreamReader(stream);

        while (!reader.EndOfStream && !cancellationToken.IsCancellationRequested)
        {
            string? line;
            var networkError = false;
            try
            {
                line = await reader.ReadLineAsync(cancellationToken);
            }
            catch (IOException ex)
            {
                Logger.Error($"Stream read failed: {ex.Message}");
                networkError = true;
                line = null;
            }
            catch (HttpRequestException ex)
            {
                Logger.Error($"Stream connection lost: {ex.Message}");
                networkError = true;
                line = null;
            }

            if (networkError)
            {
                yield return null;
                yield break;
            }

            if (string.IsNullOrWhiteSpace(line) || !line.StartsWith("data:", StringComparison.Ordinal))
                continue;

            yield return line["data:".Length..].Trim();
        }
    }
}
