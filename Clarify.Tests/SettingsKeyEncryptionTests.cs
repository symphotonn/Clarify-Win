using System.IO;
using Clarify.Windows.Models;
using Clarify.Windows.Services;
using Xunit;

namespace Clarify.Windows.Tests;

public sealed class SettingsKeyEncryptionTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "clarify-key-tests-" + Guid.NewGuid().ToString("N"));
    private string SettingsPath => Path.Combine(_directory, "settings.json");

    public SettingsKeyEncryptionTests() => Directory.CreateDirectory(_directory);

    public void Dispose()
    {
        try { Directory.Delete(_directory, recursive: true); } catch { }
    }

    [Fact]
    public async Task Keys_AreSavedEncrypted_AndReadBack()
    {
        var manager = new SettingsManager(SettingsPath);
        await manager.UpdateAsync(s =>
        {
            s.Provider = ApiProviders.AnthropicId;
            s.ApiKey = "sk-ant-secret-1";
            s.VoiceApiKey = "sk-voice-secret-2";
            s.OtherProviderKeys[ApiProviders.OpenAIId] = "sk-openai-secret-3";
        });

        var file = await File.ReadAllTextAsync(SettingsPath);
        Assert.DoesNotContain("secret", file);
        Assert.DoesNotContain("effectiveApiKey", file); // computed values aren't stored
        Assert.Contains(SecretProtector.Prefix, file);
        Assert.Equal("sk-ant-secret-1", manager.Settings.ApiKey); // still plain in memory

        var reloaded = new SettingsManager(SettingsPath);
        await reloaded.LoadAsync();
        Assert.Equal("sk-ant-secret-1", reloaded.Settings.ApiKey);
        Assert.Equal("sk-voice-secret-2", reloaded.Settings.VoiceApiKey);
        Assert.Equal("sk-openai-secret-3", reloaded.Settings.OtherProviderKeys[ApiProviders.OpenAIId]);
    }

    [Fact]
    public async Task PlainKeyFromAnOlderVersion_IsKept_AndEncryptedOnLoad()
    {
        await File.WriteAllTextAsync(SettingsPath, """{ "apiKey": "sk-plain-secret", "modelName": "gpt-4o-mini" }""");

        var manager = new SettingsManager(SettingsPath);
        await manager.LoadAsync();

        Assert.Equal("sk-plain-secret", manager.Settings.ApiKey);
        Assert.Equal("gpt-4o-mini", manager.Settings.ModelName);
        var file = await File.ReadAllTextAsync(SettingsPath);
        Assert.DoesNotContain("sk-plain-secret", file);
        Assert.Contains(SecretProtector.Prefix, file);
    }

    [Fact]
    public async Task KeyThatCantBeDecrypted_CountsAsMissing_AndTheRestLoads()
    {
        await File.WriteAllTextAsync(SettingsPath,
            """{ "apiKey": "dpapi:bm90LWEtcmVhbC1ibG9i", "modelName": "llama3.1", "themeName": "Dark" }""");

        var manager = new SettingsManager(SettingsPath);
        await manager.LoadAsync();

        Assert.Equal(string.Empty, manager.Settings.ApiKey);
        Assert.Equal("llama3.1", manager.Settings.ModelName);
        Assert.Equal("Dark", manager.Settings.ThemeName);
        Assert.False(manager.SettingsWereReset);
    }

    [Fact]
    public void Protect_RoundTrips_AndLeavesEmptyAlone()
    {
        var stored = SecretProtector.Protect("abc");
        Assert.StartsWith(SecretProtector.Prefix, stored);
        Assert.Equal("abc", SecretProtector.Unprotect(stored, out var readable));
        Assert.True(readable);
        Assert.Equal(string.Empty, SecretProtector.Protect(""));
        Assert.Equal(stored, SecretProtector.Protect(stored)); // not encrypted twice
    }
}
