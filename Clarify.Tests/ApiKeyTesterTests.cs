using System.Net;
using System.Net.Http;
using Clarify.Windows.Models;
using Clarify.Windows.Services;
using Xunit;

namespace Clarify.Windows.Tests;

public sealed class ApiKeyTesterTests
{
    private const string Pad = "0123456789abcdefghijklmnop";

    [Theory]
    [InlineData("AQ.Ab8RN6" + Pad, ApiProviders.GeminiId)]
    [InlineData("AIzaSyD" + Pad, ApiProviders.GeminiId)]
    [InlineData("sk-ant-api03-" + Pad, ApiProviders.AnthropicId)]
    [InlineData("sk-or-v1-" + Pad, ApiProviders.OpenRouterId)]
    [InlineData("sk-proj-" + Pad, ApiProviders.OpenAIId)]
    [InlineData("sk-" + Pad, ApiProviders.OpenAIId)]
    [InlineData("  sk-proj-" + Pad + "\n", ApiProviders.OpenAIId)]
    public void DetectFromKey_KnowsEachServiceByHowItsKeyStarts(string key, string expected)
    {
        Assert.Equal(expected, ApiProviders.DetectFromKey(key)?.Id);
    }

    [Theory]
    [InlineData("")]
    [InlineData("sk-short")]
    [InlineData("gsk_" + Pad)]               // another service: set up under "another service"
    [InlineData("sk-proj-abc def ghi jkl mno")] // a sentence, not a key
    [InlineData("hello, this is not a key at all")]
    public void DetectFromKey_IsNullForAnythingElse(string key)
    {
        Assert.Null(ApiProviders.DetectFromKey(key));
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, ApiProviders.OpenAIId, ApiKeyTestOutcome.Valid)]
    [InlineData(HttpStatusCode.Unauthorized, ApiProviders.OpenAIId, ApiKeyTestOutcome.Invalid)]
    [InlineData(HttpStatusCode.Forbidden, ApiProviders.AnthropicId, ApiKeyTestOutcome.Invalid)]
    [InlineData(HttpStatusCode.BadRequest, ApiProviders.GeminiId, ApiKeyTestOutcome.Invalid)]
    [InlineData(HttpStatusCode.BadRequest, ApiProviders.OpenAIId, ApiKeyTestOutcome.OtherError)]
    [InlineData(HttpStatusCode.ServiceUnavailable, ApiProviders.GeminiId, ApiKeyTestOutcome.OtherError)]
    public async Task TestAsync_SaysWhetherTheKeyWorks(HttpStatusCode status, string providerId, ApiKeyTestOutcome expected)
    {
        var provider = ApiProviders.Find(providerId)!;
        var handler = new Handler(_ => new HttpResponseMessage(status));

        var (outcome, code) = await ApiKeyTester.TestAsync(provider, provider.BaseUrl, "key", handler);

        Assert.Equal(expected, outcome);
        Assert.Equal((int)status, code);
    }

    [Fact]
    public async Task TestAsync_AsksOpenRouterAboutTheKey_AndOthersForTheirModels()
    {
        var urls = new List<string>();
        var handler = new Handler(r => { urls.Add(r.RequestUri!.ToString()); return new HttpResponseMessage(HttpStatusCode.OK); });

        await ApiKeyTester.TestAsync(ApiProviders.OpenRouter, ApiProviders.OpenRouter.BaseUrl, "k", handler);
        await ApiKeyTester.TestAsync(ApiProviders.Gemini, ApiProviders.Gemini.BaseUrl, "k", handler);

        Assert.Equal(["https://openrouter.ai/api/v1/key", "https://generativelanguage.googleapis.com/v1beta/openai/models"], urls);
    }

    [Fact]
    public async Task TestAsync_NoConnection_IsUnreachable()
    {
        var handler = new Handler(_ => throw new HttpRequestException("no network"));

        var (outcome, _) = await ApiKeyTester.TestAsync(ApiProviders.OpenAI, ApiProviders.OpenAI.BaseUrl, "k", handler);

        Assert.Equal(ApiKeyTestOutcome.Unreachable, outcome);
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}
