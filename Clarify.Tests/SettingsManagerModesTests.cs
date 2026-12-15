using Clarify.Windows.Models;
using Clarify.Windows.Services;
using Xunit;

namespace Clarify.Windows.Tests;

public sealed class SettingsManagerModesTests : IDisposable
{
    private readonly string _tempDirectory = Path.Combine(Path.GetTempPath(), "clarify-modes-tests-" + Guid.NewGuid().ToString("N"));

    private string SettingsPath
    {
        get
        {
            Directory.CreateDirectory(_tempDirectory);
            return Path.Combine(_tempDirectory, "settings.json");
        }
    }

    [Fact]
    public void FreshSettings_SeedThreeBuiltInModes()
    {
        var settings = new AppSettings();

        Assert.Equal(3, settings.Modes.Count);
        Assert.Equal(ReaderModeDefaults.ExplainId, settings.DefaultModeId);
        Assert.All(settings.Modes, m => Assert.True(m.IsBuiltIn));
    }

    [Fact]
    public async Task ShowPassageOpen_IsOffByDefault_AndIsSaved()
    {
        var manager = new SettingsManager(SettingsPath);
        Assert.False(manager.ShowPassageOpen);

        await manager.UpdateAsync(s => s.ShowPassageOpen = true);

        var reloaded = new SettingsManager(SettingsPath);
        await reloaded.LoadAsync();
        Assert.True(reloaded.ShowPassageOpen);
    }

    [Fact]
    public void NormalizeModes_ReseedsWhenEmpty()
    {
        var manager = new SettingsManager(SettingsPath);
        manager.Settings.Modes.Clear();

        manager.NormalizeModes();

        Assert.NotEmpty(manager.Modes);
        Assert.Contains(manager.Modes, m => m.Id == manager.Settings.DefaultModeId && m.Enabled);
    }

    [Fact]
    public void NormalizeModes_FixesInvalidDefault()
    {
        var manager = new SettingsManager(SettingsPath);
        manager.Settings.DefaultModeId = "does-not-exist";

        manager.NormalizeModes();

        Assert.Contains(manager.Modes, m => m.Id == manager.Settings.DefaultModeId && m.Enabled);
    }

    [Fact]
    public void NormalizeModes_EnablesAModeWhenAllDisabled()
    {
        var manager = new SettingsManager(SettingsPath);
        foreach (var mode in manager.Settings.Modes)
            mode.Enabled = false;

        manager.NormalizeModes();

        Assert.Contains(manager.Modes, m => m.Enabled);
        Assert.NotEmpty(manager.EnabledModes);
    }

    [Fact]
    public void NormalizeModes_CapsEnabledModesAtMax()
    {
        var manager = new SettingsManager(SettingsPath);
        manager.Settings.Modes.Clear();
        for (var i = 0; i < ReaderModeDefaults.MaxEnabledModes + 3; i++)
            manager.Settings.Modes.Add(new ReaderMode { Name = $"Mode {i}", Enabled = true });
        manager.Settings.DefaultModeId = manager.Settings.Modes[0].Id;

        manager.NormalizeModes();

        Assert.Equal(ReaderModeDefaults.MaxEnabledModes, manager.EnabledModes.Count);
        // The cap keeps the earliest modes enabled (stable order).
        Assert.All(manager.Settings.Modes.Take(ReaderModeDefaults.MaxEnabledModes), m => Assert.True(m.Enabled));
    }

    [Fact]
    public void EffectiveBaseUrl_DefaultsToOpenAi_AndTrimsTrailingSlash()
    {
        Assert.Equal("https://api.openai.com/v1", new AppSettings().EffectiveBaseUrl);
        Assert.Equal(
            "https://my-proxy.example.com/v1",
            new AppSettings { BaseUrl = "https://my-proxy.example.com/v1/" }.EffectiveBaseUrl);
    }

    [Fact]
    public void VoiceCredentials_FallBackToMainKey_AndDefaultToOpenAi()
    {
        // Blank voice fields reuse the main key and target OpenAI's endpoint.
        var shared = new AppSettings { ApiKey = "main-key" };
        Assert.Equal("main-key", shared.EffectiveVoiceApiKey);
        Assert.Equal("https://api.openai.com/v1", shared.EffectiveVoiceBaseUrl);

        // A separate voice provider: voice key/endpoint independent of the text BaseUrl.
        var split = new AppSettings
        {
            ApiKey = "ollama-key",
            BaseUrl = "http://localhost:11434/v1",
            VoiceApiKey = "openai-key",
            VoiceBaseUrl = "https://api.openai.com/v1/"
        };
        Assert.Equal("openai-key", split.EffectiveVoiceApiKey);
        Assert.Equal("https://api.openai.com/v1", split.EffectiveVoiceBaseUrl);
    }

    [Fact]
    public void VoiceRateAndVolume_AreClampedToValidRanges()
    {
        var manager = new SettingsManager(SettingsPath);
        manager.Settings.VoiceRate = 99;     // out of System.Speech's -10..10 range
        manager.Settings.VoiceVolume = -50;  // out of 0..100 range

        Assert.Equal(10, manager.VoiceRate);
        Assert.Equal(0, manager.VoiceVolume);
    }

    [Theory]
    [InlineData(0, 1.0)]    // neutral = normal speed
    [InlineData(10, 2.0)]   // max = 2x, within OpenAI's natural range
    [InlineData(-10, 0.5)]  // min = half speed
    [InlineData(5, 1.5)]
    [InlineData(99, 2.0)]   // clamped before mapping
    public void VoiceRateToSpeed_MapsRateToOpenAiSpeedMultiplier(int rate, double expected)
    {
        Assert.Equal(expected, AppSettings.VoiceRateToSpeed(rate));
    }

    [Fact]
    public async Task VoiceSpeedupToggles_RoundTripThroughDisk()
    {
        var path = SettingsPath;
        var manager = new SettingsManager(path);
        await manager.UpdateAsync(s =>
        {
            s.AutoReadExplanation = true;
            s.PrefetchVoice = true;
        });

        var reloaded = new SettingsManager(path);
        await reloaded.LoadAsync();

        Assert.True(reloaded.AutoReadExplanation);
        Assert.True(reloaded.PrefetchVoice);
        // Defaults stay off for a fresh settings object.
        Assert.False(new AppSettings().AutoReadExplanation);
        Assert.False(new AppSettings().PrefetchVoice);
    }

    [Fact]
    public async Task ResponseLanguage_RoundTripsThroughDisk_AndDefaultsToAuto()
    {
        var path = SettingsPath;
        var manager = new SettingsManager(path);
        await manager.UpdateAsync(s => s.ResponseLanguage = "Chinese (Simplified)");

        var reloaded = new SettingsManager(path);
        await reloaded.LoadAsync();

        Assert.Equal("Chinese (Simplified)", reloaded.ResponseLanguage);
        // A fresh settings object stays on Auto (original mirror-the-source behaviour).
        Assert.Equal(ResponseLanguages.Auto, new AppSettings().ResponseLanguage);
    }

    [Fact]
    public void ResponseLanguages_ResolveFallsBackToAuto_ForUnknownId()
    {
        Assert.Equal(ResponseLanguages.Auto, ResponseLanguages.Resolve("klingon").Id);
        Assert.Equal("Japanese", ResponseLanguages.Resolve("Japanese").Id);
        Assert.True(ResponseLanguages.IsAuto(null));
        Assert.True(ResponseLanguages.IsAuto("  "));
        Assert.False(ResponseLanguages.IsAuto("French"));
    }

    [Fact]
    public void ResolveDefaultMode_HonorsConfiguredDefault()
    {
        var manager = new SettingsManager(SettingsPath);
        manager.Settings.DefaultModeId = ReaderModeDefaults.SummarizeId;

        Assert.Equal(ReaderModeDefaults.SummarizeId, manager.ResolveDefaultMode().Id);
    }

    [Fact]
    public async Task SaveAsync_ConcurrentSaves_LeaveReadableFile()
    {
        var path = SettingsPath;
        var manager = new SettingsManager(path);
        await manager.LoadAsync();
        manager.Settings.ApiKey = "sk-test";

        // Overlapping writes (in the app: Settings window + overlay drag) must not collide on the
        // temp file or leave a truncated settings.json.
        await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => Task.Run(() => manager.SaveAsync())));

        var reloaded = new SettingsManager(path);
        await reloaded.LoadAsync();

        Assert.False(reloaded.SettingsWereReset);
        Assert.Equal("sk-test", reloaded.Settings.ApiKey);
        Assert.False(File.Exists(path + ".tmp"));
    }

    [Fact]
    public async Task LoadAsync_CorruptFile_IsBackedUpBeforeReset()
    {
        var path = SettingsPath;
        await File.WriteAllTextAsync(path, "{ \"apiKey\": \"sk-keep-me\", ");

        var manager = new SettingsManager(path);
        await manager.LoadAsync();

        Assert.True(manager.SettingsWereReset);
        var backup = Path.Combine(_tempDirectory, "settings.corrupt.json");
        Assert.True(File.Exists(backup));
        Assert.Contains("sk-keep-me", await File.ReadAllTextAsync(backup));
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDirectory))
            Directory.Delete(_tempDirectory, recursive: true);
    }
}
