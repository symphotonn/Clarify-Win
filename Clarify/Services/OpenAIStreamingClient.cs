using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Clarify.Windows.Models;

namespace Clarify.Windows.Services;

public class OpenAIStreamingClient : IDisposable
{
    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;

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
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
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
        var messages = new object[]
        {
            new { role = "system", content = instructions },
            new { role = "user", content = input }
        };

        return StreamRequestAsync(
            apiKey,
            new
            {
                model,
                messages,
                stream = true,
                max_tokens = maxOutputTokens,
                temperature = 0,
                store = false
            },
            cancellationToken);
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

        return StreamRequestAsync(
            apiKey,
            new
            {
                model,
                messages,
                stream = true,
                max_tokens = maxOutputTokens,
                temperature = 0,
                store = false
            },
            cancellationToken);
    }

    public virtual IAsyncEnumerable<StreamEvent> StreamChatAsync(
        string apiKey,
        string model,
        IReadOnlyList<ConversationMessage> messages,
        CancellationToken cancellationToken)
    {
        var payload = messages.Select(message => new
        {
            role = message.Role.ToString().ToLowerInvariant(),
            content = message.Content
        });

        return StreamRequestAsync(
            apiKey,
            new
            {
                model,
                messages = payload,
                stream = true,
                max_tokens = 1024,
                temperature = 0,
                store = false
            },
            cancellationToken);
    }

    private async IAsyncEnumerable<StreamEvent> StreamRequestAsync(
        string apiKey,
        object requestBody,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}/chat/completions");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        request.Content = new StringContent(JsonSerializer.Serialize(requestBody), Encoding.UTF8, "application/json");

        HttpResponseMessage? response = null;
        string? sendError = null;
        try
        {
            response = await _httpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);
        }
        catch (HttpRequestException ex)
        {
            Logger.Error($"HTTP request failed: {ex.Message}");
            sendError = "Connection failed. Check your network and try again.";
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            Logger.Warn("Request timed out");
            sendError = "Request timed out. Try again.";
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
                var errorMsg = TranslateHttpError((int)httpResponse.StatusCode);
                Logger.Error($"API returned HTTP {(int)httpResponse.StatusCode}");
                yield return new ErrorEvent(errorMsg);
                yield break;
            }

            await using var stream = await httpResponse.Content.ReadAsStreamAsync(cancellationToken);
            using var reader = new StreamReader(stream);

            while (!reader.EndOfStream && !cancellationToken.IsCancellationRequested)
            {
                string? line;
                bool networkError = false;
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
                    yield return new ErrorEvent("Connection lost. Check your network and try again.");
                    yield break;
                }

                if (string.IsNullOrWhiteSpace(line) || !line.StartsWith("data: ", StringComparison.Ordinal))
                    continue;

                var payload = line["data: ".Length..].Trim();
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

    private static string TranslateHttpError(int statusCode) => statusCode switch
    {
        401 => "Invalid API key. Check your key in Settings.",
        429 => "Rate limited. Wait a moment and try again.",
        >= 500 and <= 503 => "OpenAI is experiencing issues. Try again shortly.",
        _ => $"API error ({statusCode})."
    };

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
