using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Clarify.Windows.Models;
using Clarify.Windows.Resources;
using Clarify.Windows.Services;
using Xunit;

namespace Clarify.Windows.Tests;

public sealed class OpenAIStreamingClientTests
{
    private const string OpenAiUrl = "https://api.openai.com/v1";
    private const string OllamaUrl = "http://localhost:11434/v1";

    private static JsonElement Serialize(Dictionary<string, object?> body) =>
        JsonDocument.Parse(JsonSerializer.Serialize(body)).RootElement;

    [Theory]
    [InlineData("o1", true)]
    [InlineData("o3-mini", true)]
    [InlineData("o4-mini", true)]
    [InlineData("gpt-5", true)]
    [InlineData("gpt-5-mini", true)]
    [InlineData("gpt-5.4-mini", true)]
    [InlineData("gpt-6-luna", true)]
    [InlineData("gpt-6.2-sol", true)]
    [InlineData("gpt-10", true)]
    [InlineData("o5-mini", true)]
    [InlineData("gpt-4.1-mini", false)]
    [InlineData("openai/o3-mini", true)]
    [InlineData("GPT-5", true)]
    [InlineData("gpt-5-chat-latest", false)]
    [InlineData("gpt-4o-mini", false)]
    [InlineData("gpt-4.1", false)]
    [InlineData("llama3.1", false)]
    [InlineData("olmo-2", false)]
    [InlineData("", false)]
    public void IsReasoningModel_DetectsOpenAiReasoningFamilies(string model, bool expected)
    {
        Assert.Equal(expected, OpenAIStreamingClient.IsReasoningModel(model));
    }

    [Fact]
    public void BuildRequestBody_ClassicModelOnCompatibleServer_UsesMaxTokensAndZeroTemperature()
    {
        var body = Serialize(OpenAIStreamingClient.BuildRequestBody(OllamaUrl, "llama3.1", Array.Empty<object>(), 140));

        Assert.Equal(140, body.GetProperty("max_tokens").GetInt32());
        Assert.Equal(0, body.GetProperty("temperature").GetInt32());
        Assert.False(body.TryGetProperty("max_completion_tokens", out _));
        Assert.True(body.GetProperty("stream").GetBoolean());
    }

    [Fact]
    public void BuildRequestBody_ClassicModelOnOpenAi_UsesMaxCompletionTokens()
    {
        var body = Serialize(OpenAIStreamingClient.BuildRequestBody(OpenAiUrl, "gpt-4o-mini", Array.Empty<object>(), 200));

        Assert.Equal(200, body.GetProperty("max_completion_tokens").GetInt32());
        Assert.Equal(0, body.GetProperty("temperature").GetInt32());
        Assert.False(body.TryGetProperty("max_tokens", out _));
    }

    [Fact]
    public void BuildRequestBody_ReasoningModel_OmitsTemperatureAndAddsHeadroom()
    {
        var body = Serialize(OpenAIStreamingClient.BuildRequestBody(OpenAiUrl, "gpt-5-mini", Array.Empty<object>(), 140));

        Assert.Equal(140 + OpenAIStreamingClient.ReasoningTokenHeadroom, body.GetProperty("max_completion_tokens").GetInt32());
        Assert.Equal("low", body.GetProperty("reasoning_effort").GetString());
        Assert.False(body.TryGetProperty("temperature", out _));
        Assert.False(body.TryGetProperty("max_tokens", out _));
    }

    [Theory]
    [InlineData("{\"error\":{\"message\":\"The model `gpt-9` does not exist\",\"type\":\"invalid_request_error\"}}", "The model `gpt-9` does not exist")]
    [InlineData("{\"error\":\"model 'llama9' not found\"}", "model 'llama9' not found")]
    [InlineData("{\"message\":\"Bad gateway\"}", "Bad gateway")]
    [InlineData("upstream connect error", "upstream connect error")]
    [InlineData("<html><body>502</body></html>", null)]
    [InlineData("", null)]
    [InlineData("{\"error\":{}}", null)]
    public void ExtractErrorDetail_ReadsCommonErrorShapes(string body, string? expected)
    {
        Assert.Equal(expected, OpenAIStreamingClient.ExtractErrorDetail(body));
    }

    [Fact]
    public void ExtractErrorDetail_TruncatesLongMessages()
    {
        var detail = OpenAIStreamingClient.ExtractErrorDetail(new string('x', 1000));

        Assert.NotNull(detail);
        Assert.True(detail!.Length <= 301);
        Assert.EndsWith("…", detail);
    }

    [Fact]
    public void TranslateHttpError_AppendsProviderDetail()
    {
        Assert.Equal(string.Format(Strings.ApiErrorOther, 400), OpenAIStreamingClient.TranslateHttpError(400));
        Assert.Equal(string.Format(Strings.ApiErrorOther, 400) + "\nUnsupported parameter", OpenAIStreamingClient.TranslateHttpError(400, "Unsupported parameter"));
        Assert.DoesNotContain("OpenAI", OpenAIStreamingClient.TranslateHttpError(503));
    }

    [Fact]
    public async Task StreamAsync_HttpError_SurfacesProviderMessage()
    {
        var handler = new StubHandler(HttpStatusCode.BadRequest,
            "{\"error\":{\"message\":\"Unsupported parameter: 'max_tokens'\"}}");
        using var client = new OpenAIStreamingClient(new HttpClient(handler)) { BaseUrl = OpenAiUrl };

        var events = new List<StreamEvent>();
        await foreach (var item in client.StreamAsync("key", "gpt-4o-mini", "sys", "hi", 140, CancellationToken.None))
            events.Add(item);

        var error = Assert.IsType<ErrorEvent>(Assert.Single(events));
        Assert.Contains("Unsupported parameter: 'max_tokens'", error.Message);
    }

    [Fact]
    public async Task StreamAsync_SendsBuiltBodyToChatCompletions()
    {
        var handler = new StubHandler(HttpStatusCode.OK, "data: [DONE]\n\n");
        using var client = new OpenAIStreamingClient(new HttpClient(handler)) { BaseUrl = OpenAiUrl };

        await foreach (var _ in client.StreamAsync("key", "o3-mini", "sys", "hi", 140, CancellationToken.None)) { }

        Assert.Equal($"{OpenAiUrl}/chat/completions", handler.LastRequestUri?.ToString());
        var sent = JsonDocument.Parse(handler.LastRequestBody!).RootElement;
        Assert.Equal("o3-mini", sent.GetProperty("model").GetString());
        Assert.True(sent.TryGetProperty("max_completion_tokens", out _));
        Assert.False(sent.TryGetProperty("temperature", out _));
        Assert.Equal(2, sent.GetProperty("messages").GetArrayLength());
    }

    [Fact]
    public void BuildRequestBody_ForcedReasoningProfile_DropsClassicParametersButNotEffortGuess()
    {
        var body = Serialize(OpenAIStreamingClient.BuildRequestBody(OpenAiUrl, "mystery-model", Array.Empty<object>(), 140, reasoningProfile: true));

        Assert.Equal(140 + OpenAIStreamingClient.ReasoningTokenHeadroom, body.GetProperty("max_completion_tokens").GetInt32());
        Assert.False(body.TryGetProperty("temperature", out _));
        Assert.False(body.TryGetProperty("reasoning_effort", out _));
    }

    [Theory]
    [InlineData("Unsupported value: 'temperature' does not support 0 with this model. Only the default (1) value is supported.", true)]
    [InlineData("Unsupported parameter: 'max_tokens' is not supported with this model. Use 'max_completion_tokens' instead.", true)]
    [InlineData("The model `gpt-nope` does not exist or you do not have access to it.", false)]
    [InlineData(null, false)]
    public void IsUnsupportedClassicParameterError_RecognisesOpenAiMessages(string? detail, bool expected)
    {
        Assert.Equal(expected, OpenAIStreamingClient.IsUnsupportedClassicParameterError(detail));
    }

    [Fact]
    public async Task StreamAsync_UnknownModelRejectingTemperature_RetriesOnceAndRemembers()
    {
        var handler = new SequenceHandler(
            (HttpStatusCode.BadRequest, "{\"error\":{\"message\":\"Unsupported value: 'temperature' does not support 0 with this model.\"}}"),
            (HttpStatusCode.OK, "data: {\"choices\":[{\"delta\":{\"content\":\"Hi\"}}]}\n\ndata: [DONE]\n\n"),
            (HttpStatusCode.OK, "data: [DONE]\n\n"));
        using var client = new OpenAIStreamingClient(new HttpClient(handler)) { BaseUrl = OpenAiUrl };

        var events = new List<StreamEvent>();
        await foreach (var item in client.StreamAsync("key", "future-model", "sys", "hi", 140, CancellationToken.None))
            events.Add(item);

        Assert.Equal("Hi", Assert.IsType<DeltaEvent>(events[0]).Text);
        Assert.Equal(2, handler.Bodies.Count);
        Assert.True(JsonDocument.Parse(handler.Bodies[0]).RootElement.TryGetProperty("temperature", out _));
        Assert.False(JsonDocument.Parse(handler.Bodies[1]).RootElement.TryGetProperty("temperature", out _));

        // The next request goes straight to the compatible body: no second failed attempt.
        await foreach (var _ in client.StreamAsync("key", "future-model", "sys", "again", 140, CancellationToken.None)) { }
        Assert.Equal(3, handler.Bodies.Count);
        Assert.False(JsonDocument.Parse(handler.Bodies[2]).RootElement.TryGetProperty("temperature", out _));
    }

    [Fact]
    public async Task StreamAsync_OtherBadRequest_DoesNotRetry()
    {
        var handler = new SequenceHandler(
            (HttpStatusCode.BadRequest, "{\"error\":{\"message\":\"Invalid image data\"}}"));
        using var client = new OpenAIStreamingClient(new HttpClient(handler)) { BaseUrl = OpenAiUrl };

        var events = new List<StreamEvent>();
        await foreach (var item in client.StreamAsync("key", "gpt-4o-mini", "sys", "hi", 140, CancellationToken.None))
            events.Add(item);

        Assert.Single(handler.Bodies);
        Assert.Contains("Invalid image data", Assert.IsType<ErrorEvent>(Assert.Single(events)).Message);
    }

    [Fact]
    public async Task StreamAsync_BusyService_IsRetried_UntilItAnswers()
    {
        var busy = (HttpStatusCode.ServiceUnavailable, "{\"error\":{\"message\":\"This model is currently experiencing high demand.\"}}");
        var handler = new SequenceHandler(busy, busy,
            (HttpStatusCode.OK, "data: {\"choices\":[{\"delta\":{\"content\":\"Hi\"}}]}\n\ndata: [DONE]\n\n"));
        using var client = new OpenAIStreamingClient(new HttpClient(handler)) { BaseUrl = OpenAiUrl, BusyRetryDelays = [TimeSpan.Zero, TimeSpan.Zero] };

        var events = new List<StreamEvent>();
        await foreach (var item in client.StreamAsync("key", "gpt-4o-mini", "sys", "hi", 140, CancellationToken.None))
            events.Add(item);

        Assert.Equal(3, handler.Bodies.Count);
        Assert.Equal("Hi", Assert.IsType<DeltaEvent>(events[0]).Text);
    }

    [Fact]
    public async Task StreamAsync_StillBusyAfterRetries_SaysTheServiceIsBusy()
    {
        var handler = new SequenceHandler((HttpStatusCode.ServiceUnavailable, "{\"error\":{\"message\":\"high demand\"}}"));
        using var client = new OpenAIStreamingClient(new HttpClient(handler)) { BaseUrl = OpenAiUrl, BusyRetryDelays = [TimeSpan.Zero, TimeSpan.Zero] };

        var events = new List<StreamEvent>();
        await foreach (var item in client.StreamAsync("key", "gpt-4o-mini", "sys", "hi", 140, CancellationToken.None))
            events.Add(item);

        Assert.Equal(3, handler.Bodies.Count); // the first try and two retries
        var message = Assert.IsType<ErrorEvent>(Assert.Single(events)).Message;
        Assert.StartsWith(Strings.ApiErrorBusy, message);
        Assert.Contains("high demand", message);
    }

    [Fact]
    public async Task StreamAsync_QuotaError_IsNotRetried()
    {
        var handler = new SequenceHandler((HttpStatusCode.TooManyRequests, "{\"error\":{\"message\":\"You exceeded your current quota\"}}"));
        using var client = new OpenAIStreamingClient(new HttpClient(handler)) { BaseUrl = OpenAiUrl, BusyRetryDelays = [TimeSpan.Zero, TimeSpan.Zero] };

        var events = new List<StreamEvent>();
        await foreach (var item in client.StreamAsync("key", "gpt-4o-mini", "sys", "hi", 140, CancellationToken.None))
            events.Add(item);

        Assert.Single(handler.Bodies);
        Assert.StartsWith(Strings.ApiErrorQuota, Assert.IsType<ErrorEvent>(Assert.Single(events)).Message);
    }

    private sealed class SequenceHandler(params (HttpStatusCode Status, string Body)[] responses) : HttpMessageHandler
    {
        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Bodies.Add(request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken));
            var (status, body) = responses[Math.Min(Bodies.Count - 1, responses.Length - 1)];
            return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8) };
        }
    }

    private sealed class StubHandler(HttpStatusCode status, string responseBody) : HttpMessageHandler
    {
        public Uri? LastRequestUri { get; private set; }
        public string? LastRequestBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastRequestUri = request.RequestUri;
            LastRequestBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(status)
            {
                Content = new StringContent(responseBody, Encoding.UTF8)
            };
        }
    }
}
