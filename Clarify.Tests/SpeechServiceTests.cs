using System.Net;
using System.Net.Http;
using Clarify.Windows.Models;
using Clarify.Windows.Services;
using Xunit;

namespace Clarify.Windows.Tests;

public sealed class SpeechServiceTests : IDisposable
{
    private readonly string _tempDirectory = Path.Combine(Path.GetTempPath(), "clarify-speech-tests-" + Guid.NewGuid().ToString("N"));

    private SettingsManager CloudSettings()
    {
        Directory.CreateDirectory(_tempDirectory);
        var manager = new SettingsManager(Path.Combine(_tempDirectory, "settings.json"));
        manager.Settings.VoiceProvider = VoiceProvider.OpenAI;
        manager.Settings.ApiKey = "test-key";
        return manager;
    }

    [Fact]
    public async Task Prewarm_ThenSpeak_SameText_FetchesAudioOnce()
    {
        var handler = new CountingHandler([1, 2, 3]);
        using var http = new HttpClient(handler);
        using var service = new SpeechService(CloudSettings(), http);

        await service.PrewarmAsync("hello world");
        await service.SpeakAsync("hello world");

        Assert.Equal(1, handler.Count); // second call served from cache
    }

    [Fact]
    public async Task ClearCache_ForcesRefetch()
    {
        var handler = new CountingHandler([1, 2, 3]);
        using var http = new HttpClient(handler);
        using var service = new SpeechService(CloudSettings(), http);

        await service.PrewarmAsync("hello world");
        service.ClearCache();
        await service.SpeakAsync("hello world");

        Assert.Equal(2, handler.Count);
    }

    [Fact]
    public async Task Prewarm_IsNoOp_ForLocalProvider()
    {
        var handler = new CountingHandler([1, 2, 3]);
        using var http = new HttpClient(handler);
        Directory.CreateDirectory(_tempDirectory);
        var manager = new SettingsManager(Path.Combine(_tempDirectory, "settings.json"));
        manager.Settings.VoiceProvider = VoiceProvider.Local;
        using var service = new SpeechService(manager, http);

        await service.PrewarmAsync("hello world");

        Assert.Equal(0, handler.Count); // local engine never hits the network
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDirectory))
            Directory.Delete(_tempDirectory, recursive: true);
    }

    private sealed class CountingHandler : HttpMessageHandler
    {
        private readonly byte[] _audio;
        public int Count { get; private set; }

        public CountingHandler(byte[] audio) => _audio = audio;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Count++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(_audio)
            });
        }
    }
}
