using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Clarify.Windows.Models;
using Clarify.Windows.Services;
using Xunit;

namespace Clarify.Windows.Tests;

public sealed class AnthropicClientTests
{
    private const string AnthropicUrl = "https://api.anthropic.com/v1";

    private static string Sse(params string[] events) =>
        string.Concat(events.Select(e =>
        {
            var type = JsonDocument.Parse(e).RootElement.GetProperty("type").GetString();
            return $"event: {type}\ndata: {e}\n\n";
        }));

    private static readonly string HelloStream = Sse(
        """{"type":"message_start","message":{"id":"msg_1","type":"message","role":"assistant","content":[]}}""",
        """{"type":"content_block_start","index":0,"content_block":{"type":"thinking","thinking":""}}""",
        """{"type":"content_block_delta","index":0,"delta":{"type":"thinking_delta","thinking":"Hmm."}}""",
        """{"type":"content_block_stop","index":0}""",
        """{"type":"content_block_start","index":1,"content_block":{"type":"text","text":""}}""",
        """{"type":"ping"}""",
        """{"type":"content_block_delta","index":1,"delta":{"type":"text_delta","text":"Hel"}}""",
        """{"type":"content_block_delta","index":1,"delta":{"type":"text_delta","text":"lo"}}""",
        """{"type":"content_block_stop","index":1}""",
        """{"type":"message_delta","delta":{"stop_reason":"end_turn","stop_sequence":null},"usage":{"output_tokens":5}}""",
        """{"type":"message_stop"}""");

    private static async Task<List<StreamEvent>> Collect(IAsyncEnumerable<StreamEvent> stream)
    {
        var events = new List<StreamEvent>();
        await foreach (var item in stream)
            events.Add(item);
        return events;
    }

    [Fact]
    public async Task StreamAsync_OnAnthropic_UsesTheMessagesApi_AndStreamsOnlyTheAnswer()
    {
        var handler = new RecordingHandler((HttpStatusCode.OK, HelloStream));
        using var client = new OpenAIStreamingClient(new HttpClient(handler)) { BaseUrl = AnthropicUrl };

        var events = await Collect(client.StreamAsync("sk-ant-test", "claude-haiku-5-5", "Be brief.", "word", 140, CancellationToken.None));

        Assert.Equal("Hello", string.Concat(events.OfType<DeltaEvent>().Select(d => d.Text)));
        Assert.Equal(CompletionStopReason.Stop, Assert.IsType<DoneEvent>(events[^1]).Reason);

        var request = Assert.Single(handler.Requests);
        Assert.Equal("https://api.anthropic.com/v1/messages", request.Uri.ToString());
        Assert.Equal("sk-ant-test", request.Headers["x-api-key"]);
        Assert.Equal(OpenAIStreamingClient.AnthropicVersion, request.Headers["anthropic-version"]);
        Assert.False(request.Headers.ContainsKey("Authorization"));

        var body = JsonDocument.Parse(request.Body).RootElement;
        Assert.Equal("claude-haiku-5-5", body.GetProperty("model").GetString());
        Assert.Equal("Be brief.", body.GetProperty("system").GetString());
        Assert.Equal(140 + OpenAIStreamingClient.ReasoningTokenHeadroom, body.GetProperty("max_tokens").GetInt32());
        Assert.True(body.GetProperty("stream").GetBoolean());
        Assert.Equal("low", body.GetProperty("output_config").GetProperty("effort").GetString());
        Assert.False(body.TryGetProperty("temperature", out _));
        var message = Assert.Single(body.GetProperty("messages").EnumerateArray());
        Assert.Equal("user", message.GetProperty("role").GetString());
        Assert.Equal("word", message.GetProperty("content").GetString());
    }

    [Fact]
    public async Task StreamAsync_ModelWithoutEffort_RetriesWithoutIt_AndRemembers()
    {
        var handler = new RecordingHandler(
            (HttpStatusCode.BadRequest, """{"type":"error","error":{"type":"invalid_request_error","message":"output_config.effort: This model does not support effort."}}"""),
            (HttpStatusCode.OK, HelloStream));
        using var client = new OpenAIStreamingClient(new HttpClient(handler)) { BaseUrl = AnthropicUrl };

        var events = await Collect(client.StreamAsync("key", "claude-haiku-4-5", "sys", "hi", 140, CancellationToken.None));
        Assert.Equal("Hello", string.Concat(events.OfType<DeltaEvent>().Select(d => d.Text)));
        Assert.Equal(2, handler.Requests.Count);
        Assert.False(JsonDocument.Parse(handler.Requests[1].Body).RootElement.TryGetProperty("output_config", out _));

        await Collect(client.StreamAsync("key", "claude-haiku-4-5", "sys", "again", 140, CancellationToken.None));
        Assert.Equal(3, handler.Requests.Count);
        Assert.False(JsonDocument.Parse(handler.Requests[2].Body).RootElement.TryGetProperty("output_config", out _));
    }

    [Fact]
    public async Task StreamAsync_BadKey_ReportsTheError()
    {
        var handler = new RecordingHandler(
            (HttpStatusCode.Unauthorized, """{"type":"error","error":{"type":"authentication_error","message":"invalid x-api-key"}}"""));
        using var client = new OpenAIStreamingClient(new HttpClient(handler)) { BaseUrl = AnthropicUrl };

        var events = await Collect(client.StreamAsync("bad", "claude-haiku-5-5", "sys", "hi", 140, CancellationToken.None));

        Assert.Single(handler.Requests);
        Assert.IsType<ErrorEvent>(Assert.Single(events));
    }

    [Fact]
    public async Task StreamAsync_ErrorMidStream_EndsWithAnError()
    {
        var stream = Sse(
            """{"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"Par"}}""",
            """{"type":"error","error":{"type":"overloaded_error","message":"Overloaded"}}""");
        var handler = new RecordingHandler((HttpStatusCode.OK, stream));
        using var client = new OpenAIStreamingClient(new HttpClient(handler)) { BaseUrl = AnthropicUrl };

        var events = await Collect(client.StreamAsync("key", "claude-haiku-5-5", "sys", "hi", 140, CancellationToken.None));

        Assert.Equal("Par", Assert.IsType<DeltaEvent>(events[0]).Text);
        Assert.IsType<ErrorEvent>(events[^1]);
    }

    [Fact]
    public async Task StreamAsync_CutOffByTheTokenLimit_SaysSo()
    {
        var stream = Sse(
            """{"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"Long"}}""",
            """{"type":"message_delta","delta":{"stop_reason":"max_tokens"}}""",
            """{"type":"message_stop"}""");
        var handler = new RecordingHandler((HttpStatusCode.OK, stream));
        using var client = new OpenAIStreamingClient(new HttpClient(handler)) { BaseUrl = AnthropicUrl };

        var events = await Collect(client.StreamAsync("key", "claude-haiku-5-5", "sys", "hi", 140, CancellationToken.None));

        Assert.Equal(CompletionStopReason.Length, Assert.IsType<DoneEvent>(events[^1]).Reason);
    }

    [Fact]
    public async Task StreamVisionAsync_OnAnthropic_SendsABase64ImageBlock()
    {
        var handler = new RecordingHandler((HttpStatusCode.OK, HelloStream));
        using var client = new OpenAIStreamingClient(new HttpClient(handler)) { BaseUrl = AnthropicUrl };

        await Collect(client.StreamVisionAsync("key", "claude-haiku-5-5", "sys", "What is this?", "image/png", [1, 2, 3], 140, CancellationToken.None));

        var content = JsonDocument.Parse(handler.Requests[0].Body).RootElement
            .GetProperty("messages")[0].GetProperty("content");
        var image = content[0];
        Assert.Equal("image", image.GetProperty("type").GetString());
        Assert.Equal("base64", image.GetProperty("source").GetProperty("type").GetString());
        Assert.Equal("image/png", image.GetProperty("source").GetProperty("media_type").GetString());
        Assert.Equal(Convert.ToBase64String(new byte[] { 1, 2, 3 }), image.GetProperty("source").GetProperty("data").GetString());
        Assert.Equal("What is this?", content[1].GetProperty("text").GetString());
    }

    [Fact]
    public async Task StreamChatAsync_OnAnthropic_LiftsTheSystemPrompt()
    {
        var handler = new RecordingHandler((HttpStatusCode.OK, HelloStream));
        using var client = new OpenAIStreamingClient(new HttpClient(handler)) { BaseUrl = AnthropicUrl };
        var messages = new List<ConversationMessage>
        {
            new() { Role = ConversationRole.System, Content = "You explain things." },
            new() { Role = ConversationRole.User, Content = "What is a monad?" },
            new() { Role = ConversationRole.Assistant, Content = "A pattern." },
            new() { Role = ConversationRole.User, Content = "Simpler?" }
        };

        await Collect(client.StreamChatAsync("key", "claude-haiku-5-5", messages, CancellationToken.None));

        var body = JsonDocument.Parse(handler.Requests[0].Body).RootElement;
        Assert.Equal("You explain things.", body.GetProperty("system").GetString());
        var roles = body.GetProperty("messages").EnumerateArray().Select(m => m.GetProperty("role").GetString()!).ToArray();
        Assert.Equal(["user", "assistant", "user"], roles);
    }

    [Fact]
    public async Task StreamAsync_OnOtherServices_StillUsesChatCompletionsWithABearerToken()
    {
        var handler = new RecordingHandler((HttpStatusCode.OK, "data: [DONE]\n\n"));
        using var client = new OpenAIStreamingClient(new HttpClient(handler)) { BaseUrl = ApiProviders.Gemini.BaseUrl };

        await Collect(client.StreamAsync("key", "gemini-3.5-flash-lite", "sys", "hi", 140, CancellationToken.None));

        var request = Assert.Single(handler.Requests);
        Assert.EndsWith("/v1beta/openai/chat/completions", request.Uri.ToString());
        Assert.Equal("Bearer key", request.Headers["Authorization"]);
        var body = JsonDocument.Parse(request.Body).RootElement;
        Assert.False(body.TryGetProperty("store", out _));
        Assert.Equal(140 + OpenAIStreamingClient.ReasoningTokenHeadroom, body.GetProperty("max_tokens").GetInt32());
        Assert.False(body.TryGetProperty("max_completion_tokens", out _));
        Assert.False(body.TryGetProperty("temperature", out _));
    }

    private sealed record RecordedRequest(Uri Uri, Dictionary<string, string> Headers, string Body);

    private sealed class RecordingHandler(params (HttpStatusCode Status, string Body)[] responses) : HttpMessageHandler
    {
        public List<RecordedRequest> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var headers = request.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value));
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add(new RecordedRequest(request.RequestUri!, headers, body));
            var (status, text) = responses[Math.Min(Requests.Count - 1, responses.Length - 1)];
            return new HttpResponseMessage(status) { Content = new StringContent(text, Encoding.UTF8) };
        }
    }
}
