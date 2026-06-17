using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Speech.Synthesis;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using Clarify.Windows.Models;

namespace Clarify.Windows.Services;

public interface ISpeechService : IDisposable
{
    bool IsAvailable { get; }
    IReadOnlyList<string> GetLocalVoices();
    Task SpeakAsync(string text, CancellationToken cancellationToken = default);

    /// <summary>Synthesizes (cloud only) and caches audio for <paramref name="text"/> without
    /// playing it, so a later <see cref="SpeakAsync"/> for the same text starts instantly. No-op for
    /// the local engine or when cloud is unavailable.</summary>
    Task PrewarmAsync(string text, CancellationToken cancellationToken = default);

    /// <summary>Drops any cached cloud audio (call when the source text changes).</summary>
    void ClearCache();

    void Stop();
}

/// <summary>
/// Reads text aloud. The local engine is in-process <see cref="System.Speech"/> (free, offline,
/// instant); the OpenAI engine streams higher-quality cloud voices and falls back to local on any
/// failure (no key, offline, API error) so "Hear" always does something.
/// </summary>
public sealed class SpeechService : ISpeechService
{
    private readonly SettingsManager _settings;
    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly object _gate = new();

    private SpeechSynthesizer? _localSynth;
    private MediaPlayer? _cloudPlayer;

    // Single-entry cache so a prefetched explanation plays without a second network round-trip.
    // Keyed by text + voice + model + speed so any setting change misses and re-fetches.
    private string? _cachedKey;
    private byte[]? _cachedAudio;

    public SpeechService(SettingsManager settings, HttpClient? httpClient = null)
    {
        _settings = settings;
        _ownsHttpClient = httpClient is null;
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
    }

    // Local TTS is always present on Windows; the cloud path degrades to it when unavailable.
    public bool IsAvailable => true;

    public IReadOnlyList<string> GetLocalVoices()
    {
        try
        {
            using var synth = new SpeechSynthesizer();
            return synth.GetInstalledVoices()
                .Where(v => v.Enabled)
                .Select(v => v.VoiceInfo.Name)
                .ToList();
        }
        catch (Exception ex)
        {
            Logger.Warn($"Could not enumerate local voices: {ex.Message}");
            return Array.Empty<string>();
        }
    }

    public async Task SpeakAsync(string text, CancellationToken cancellationToken = default)
    {
        text = text?.Trim() ?? string.Empty;
        if (text.Length == 0)
            return;

        Stop();

        Logger.Info($"Speak requested (provider={_settings.VoiceProvider}, chars={text.Length})");

        if (_settings.VoiceProvider == VoiceProvider.OpenAI)
        {
            var audio = await GetOrFetchAudioAsync(text, cancellationToken);
            if (audio is not null)
            {
                await PlayAudioAsync(audio, cancellationToken);
                return;
            }
            Logger.Info("Using local voice (OpenAI unavailable)");
        }

        await SpeakLocalAsync(text, cancellationToken);
    }

    public async Task PrewarmAsync(string text, CancellationToken cancellationToken = default)
    {
        text = text?.Trim() ?? string.Empty;
        if (text.Length == 0 || _settings.VoiceProvider != VoiceProvider.OpenAI)
            return;

        try
        {
            // Populates the cache as a side effect; failures degrade silently to an on-click fetch.
            await GetOrFetchAudioAsync(text, cancellationToken);
        }
        catch (OperationCanceledException) { /* expected when a new request supersedes this one */ }
        catch (Exception ex) { Logger.Warn($"Voice prefetch failed: {ex.Message}"); }
    }

    public void ClearCache()
    {
        lock (_gate)
        {
            _cachedKey = null;
            _cachedAudio = null;
        }
    }

    public void Stop()
    {
        lock (_gate)
        {
            try { _localSynth?.SpeakAsyncCancelAll(); } catch { /* best effort */ }
        }
        StopCloud();
    }

    // MediaPlayer is a DispatcherObject — it must be touched on the UI thread.
    private void StopCloud()
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null)
            return;
        dispatcher.Invoke(() =>
        {
            lock (_gate)
            {
                try { _cloudPlayer?.Stop(); _cloudPlayer?.Close(); } catch { /* best effort */ }
                _cloudPlayer = null;
            }
        });
    }

    public void Dispose()
    {
        Stop();
        lock (_gate)
        {
            _localSynth?.Dispose();
            _localSynth = null;
        }
        if (_ownsHttpClient)
            _httpClient.Dispose();
    }

    // ---- Local (System.Speech) ----

    private async Task SpeakLocalAsync(string text, CancellationToken cancellationToken)
    {
        SpeechSynthesizer synth;
        try
        {
            synth = new SpeechSynthesizer();
            synth.SetOutputToDefaultAudioDevice();
            synth.Rate = _settings.VoiceRate;
            synth.Volume = _settings.VoiceVolume;
            if (!string.IsNullOrWhiteSpace(_settings.LocalVoiceName))
            {
                try { synth.SelectVoice(_settings.LocalVoiceName); }
                catch (Exception ex) { Logger.Warn($"Voice '{_settings.LocalVoiceName}' unavailable: {ex.Message}"); }
            }
        }
        catch (Exception ex)
        {
            Logger.Warn($"Local speech unavailable: {ex.Message}");
            return;
        }

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        synth.SpeakCompleted += (_, _) => tcs.TrySetResult();

        lock (_gate) { _localSynth = synth; }

        try
        {
            using var registration = cancellationToken.Register(Stop);
            synth.SpeakAsync(text);
            await tcs.Task;
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_localSynth, synth))
                    _localSynth = null;
            }
            synth.Dispose();
        }
    }

    // ---- OpenAI cloud TTS ----

    private string CacheKey(string text) =>
        $"{text}|{_settings.OpenAiVoiceName}|{_settings.OpenAiVoiceModel}|{_settings.OpenAiVoiceSpeed}";

    /// <summary>Returns cloud audio for <paramref name="text"/> from the cache when present, otherwise
    /// fetches and caches it. Returns null (signalling local fallback) when cloud is unavailable.</summary>
    private async Task<byte[]?> GetOrFetchAudioAsync(string text, CancellationToken cancellationToken)
    {
        var key = CacheKey(text);
        lock (_gate)
        {
            if (_cachedKey == key && _cachedAudio is not null)
            {
                Logger.Info($"Cloud TTS cache hit ({_cachedAudio.Length} bytes)");
                return _cachedAudio;
            }
        }

        var audio = await FetchOpenAiAudioAsync(text, cancellationToken);
        if (audio is not null)
        {
            lock (_gate)
            {
                _cachedKey = key;
                _cachedAudio = audio;
            }
        }
        return audio;
    }

    /// <summary>Downloads the synthesized audio. Returns null (no audio) to signal local fallback.</summary>
    private async Task<byte[]?> FetchOpenAiAudioAsync(string text, CancellationToken cancellationToken)
    {
        var apiKey = _settings.VoiceApiKey;
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            Logger.Warn("Cloud TTS skipped: no API key; falling back to local voice.");
            return null;
        }

        byte[] audio;
        try
        {
            var body = new
            {
                model = _settings.OpenAiVoiceModel,
                input = text,
                voice = _settings.OpenAiVoiceName,
                response_format = "mp3",
                speed = _settings.OpenAiVoiceSpeed
            };

            using var request = new HttpRequestMessage(HttpMethod.Post, $"{_settings.VoiceBaseUrl}/audio/speech");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
            request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");

            // ResponseHeadersRead lets the download overlap OpenAI's generation instead of waiting for it.
            using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                Logger.Warn($"Cloud TTS returned HTTP {(int)response.StatusCode}; falling back to local voice.");
                return null;
            }

            audio = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Logger.Warn($"Cloud TTS failed ({ex.Message}); falling back to local voice.");
            return null;
        }

        if (audio.Length == 0)
        {
            Logger.Warn("Cloud TTS returned empty audio; falling back to local voice.");
            return null;
        }

        Logger.Info($"Cloud TTS fetched {audio.Length} bytes (voice={_settings.OpenAiVoiceName}, model={_settings.OpenAiVoiceModel}, speed={_settings.OpenAiVoiceSpeed})");
        return audio;
    }

    private async Task PlayAudioAsync(byte[] audio, CancellationToken cancellationToken)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null)
        {
            Logger.Warn("No UI dispatcher available for audio playback.");
            return;
        }

        // MediaPlayer.Open needs a URI, so stage the bytes in a temp file.
        var path = Path.Combine(Path.GetTempPath(), $"clarify-tts-{Guid.NewGuid():N}.mp3");
        await File.WriteAllBytesAsync(path, audio, cancellationToken);

        var finished = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            await dispatcher.InvokeAsync(() =>
            {
                var player = new MediaPlayer();
                player.MediaEnded += (_, _) => finished.TrySetResult(true);
                player.MediaFailed += (_, args) =>
                {
                    Logger.Warn($"Audio playback failed: {args.ErrorException?.Message}");
                    finished.TrySetResult(false);
                };
                player.Open(new Uri(path));
                player.Play();
                lock (_gate) { _cloudPlayer = player; }
            });

            using var registration = cancellationToken.Register(StopCloud);
            await finished.Task;
        }
        finally
        {
            StopCloud();
            try { File.Delete(path); } catch { /* temp cleanup is best effort */ }
        }
    }
}
