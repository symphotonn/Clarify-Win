using Clarify.Windows.Models;
using Xunit;

namespace Clarify.Windows.Tests;

public sealed class ApiProvidersTests
{
    [Theory]
    [InlineData("", ApiProviders.OpenAIId)]
    [InlineData("https://api.openai.com/v1", ApiProviders.OpenAIId)]
    [InlineData("https://api.anthropic.com/v1/", ApiProviders.AnthropicId)]
    [InlineData("https://generativelanguage.googleapis.com/v1beta/openai", ApiProviders.GeminiId)]
    [InlineData("https://openrouter.ai/api/v1", ApiProviders.OpenRouterId)]
    [InlineData("http://localhost:11434/v1", ApiProviders.CustomId)]
    [InlineData("not a url", ApiProviders.CustomId)]
    public void Infer_MapsAnAddressToItsProvider(string baseUrl, string expected)
    {
        Assert.Equal(expected, ApiProviders.Infer(baseUrl).Id);
    }

    [Fact]
    public void SettingsFromBeforeProviders_KeepWorkingAsBefore()
    {
        var openAi = new AppSettings();
        Assert.Equal(ApiProviders.OpenAIId, openAi.EffectiveProvider.Id);
        Assert.Equal("https://api.openai.com/v1", openAi.EffectiveBaseUrl);

        var ollama = new AppSettings { BaseUrl = "http://localhost:11434/v1", ModelName = "llama3.1" };
        Assert.Equal(ApiProviders.CustomId, ollama.EffectiveProvider.Id);
        Assert.Equal("http://localhost:11434/v1", ollama.EffectiveBaseUrl);
        Assert.Equal("llama3.1", ollama.EffectiveModelName);
    }

    [Fact]
    public void ChosenProvider_SuppliesItsAddressAndModel_WhenLeftEmpty()
    {
        var settings = new AppSettings { Provider = ApiProviders.AnthropicId };

        Assert.Equal("https://api.anthropic.com/v1", settings.EffectiveBaseUrl);
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CLARIFY_MODEL")))
            Assert.Equal("claude-haiku-5-5", settings.EffectiveModelName);
        Assert.True(ApiProviders.IsAnthropicEndpoint(settings.EffectiveBaseUrl));
    }

    [Fact]
    public void EveryPresetButCustom_HasAnAddressAndAKeyPage()
    {
        foreach (var provider in ApiProviders.All.Where(p => !p.IsCustom))
        {
            Assert.StartsWith("https://", provider.BaseUrl);
            Assert.StartsWith("https://", provider.KeyUrl);
            Assert.False(string.IsNullOrWhiteSpace(provider.DefaultModel));
        }
    }

    [Fact]
    public void VoiceKey_IsNeverAnotherServicesKey()
    {
        var claude = new AppSettings
        {
            Provider = ApiProviders.AnthropicId,
            ApiKey = "sk-ant-main",
            OtherProviderKeys = { [ApiProviders.OpenAIId] = "sk-openai" }
        };
        Assert.Equal("sk-openai", claude.EffectiveVoiceApiKey);

        claude.OtherProviderKeys.Clear();
        Assert.NotEqual("sk-ant-main", claude.EffectiveVoiceApiKey);

        var openAi = new AppSettings { Provider = ApiProviders.OpenAIId, ApiKey = "sk-main" };
        Assert.Equal("sk-main", openAi.EffectiveVoiceApiKey);

        var own = new AppSettings { Provider = ApiProviders.AnthropicId, ApiKey = "sk-ant-main", VoiceApiKey = "sk-voice" };
        Assert.Equal("sk-voice", own.EffectiveVoiceApiKey);
    }

    [Fact]
    public void ClaudeWithoutAKey_IsMissingAKey_EvenWithAnOpenAiVariable()
    {
        var settings = new AppSettings { Provider = ApiProviders.AnthropicId };

        Assert.Equal(string.Empty, settings.EffectiveApiKey);
        Assert.False(settings.ApiKeyFromEnvironment);
    }
}
