using System.IO;
using System.Text.Json;
using Clarify.Windows.Models;

namespace Clarify.Windows.Services;

public sealed class SettingsManager
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    private readonly string _settingsPath;
    private AppSettings _settings = new();

    public event EventHandler? SettingsChanged;

    public bool SettingsWereReset { get; private set; }

    public SettingsManager(string? settingsPath = null)
    {
        if (!string.IsNullOrWhiteSpace(settingsPath))
        {
            var directory = Path.GetDirectoryName(settingsPath);
            if (!string.IsNullOrWhiteSpace(directory))
                Directory.CreateDirectory(directory);
            _settingsPath = settingsPath;
            return;
        }

        var root = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Clarify");
        Directory.CreateDirectory(root);
        _settingsPath = Path.Combine(root, "settings.json");
    }

    public AppSettings Settings => _settings;

    public string ApiKey => _settings.EffectiveApiKey;
    public string BaseUrl => _settings.EffectiveBaseUrl;
    public string ModelName => _settings.EffectiveModelName;
    public string ThemeName => _settings.ThemeName;
    public string DisplayLanguage => _settings.DisplayLanguage;
    public HotkeyBinding Hotkey => _settings.Hotkey;
    public HotkeyBinding ScreenshotHotkey => _settings.ScreenshotHotkey;
    public bool HistoryEnabled => _settings.HistoryEnabled;
    public bool UseContext => _settings.UseContext;
    public string ResponseLanguage => _settings.ResponseLanguage;
    public IReadOnlyList<OverlayPlacementState> OverlayPlacements => _settings.OverlayPlacements;
    public VoiceProvider VoiceProvider => _settings.VoiceProvider;
    public string LocalVoiceName => _settings.LocalVoiceName;
    public int VoiceRate => Math.Clamp(_settings.VoiceRate, -10, 10);
    public double OpenAiVoiceSpeed => AppSettings.VoiceRateToSpeed(VoiceRate);
    public int VoiceVolume => Math.Clamp(_settings.VoiceVolume, 0, 100);
    public string OpenAiVoiceName => _settings.OpenAiVoiceName;
    public string OpenAiVoiceModel => _settings.OpenAiVoiceModel;
    public string VoiceApiKey => _settings.EffectiveVoiceApiKey;
    public string VoiceBaseUrl => _settings.EffectiveVoiceBaseUrl;
    public bool AutoReadExplanation => _settings.AutoReadExplanation;
    public bool PrefetchVoice => _settings.PrefetchVoice;
    public IReadOnlyList<ReaderMode> Modes => _settings.Modes;
    public IReadOnlyList<ReaderMode> EnabledModes => _settings.Modes.Where(m => m.Enabled).ToList();
    public bool ApiKeyFromEnvironment => _settings.ApiKeyFromEnvironment;
    public bool ModelFromEnvironment => _settings.ModelFromEnvironment;

    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_settingsPath))
        {
            _settings = new AppSettings();
            return;
        }

        try
        {
            await using var stream = File.OpenRead(_settingsPath);
            var settings = await JsonSerializer.DeserializeAsync<AppSettings>(stream, SerializerOptions, cancellationToken);
            _settings = settings ?? new AppSettings();
        }
        catch (Exception ex)
        {
            Logger.Warn($"Settings file corrupt, resetting to defaults: {ex.Message}");
            _settings = new AppSettings();
            SettingsWereReset = true;
        }

        NormalizeModes();
    }

    /// <summary>The mode the overlay opens in (configured default, else first enabled, else first).</summary>
    public ReaderMode ResolveDefaultMode()
    {
        NormalizeModes();
        return _settings.Modes.FirstOrDefault(m => m.Id == _settings.DefaultModeId && m.Enabled)
            ?? _settings.Modes.FirstOrDefault(m => m.Enabled)
            ?? _settings.Modes[0];
    }

    /// <summary>Guarantees a usable mode list: at least one mode, at least one enabled, valid default id.</summary>
    public void NormalizeModes()
    {
        if (_settings.Modes is null || _settings.Modes.Count == 0)
            _settings.Modes = ReaderModeDefaults.CreateDefaults();

        if (!_settings.Modes.Any(m => m.Enabled))
            _settings.Modes[0].Enabled = true;

        // Cap enabled modes (e.g. from a hand-edited file) so the overlay tab strip stays bounded.
        var enabledSoFar = 0;
        foreach (var mode in _settings.Modes)
        {
            if (!mode.Enabled) continue;
            if (++enabledSoFar > ReaderModeDefaults.MaxEnabledModes)
                mode.Enabled = false;
        }

        if (!_settings.Modes.Any(m => m.Id == _settings.DefaultModeId && m.Enabled))
            _settings.DefaultModeId = _settings.Modes.First(m => m.Enabled).Id;
    }

    public async Task SaveAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await using var stream = File.Create(_settingsPath);
            await JsonSerializer.SerializeAsync(stream, _settings, SerializerOptions, cancellationToken);
            Logger.Info("Settings saved");
        }
        catch (Exception ex)
        {
            Logger.Error($"Failed to save settings: {ex.Message}");
            throw;
        }
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task UpdateAsync(Action<AppSettings> configure, CancellationToken cancellationToken = default)
    {
        configure(_settings);
        await SaveAsync(cancellationToken);
    }

    public async Task SaveOverlayPlacementAsync(
        string monitorKey,
        double left,
        double top,
        bool isUserDefined = true,
        CancellationToken cancellationToken = default)
    {
        var existing = _settings.OverlayPlacements.FirstOrDefault(state => state.MonitorKey == monitorKey);
        if (existing is null)
        {
            _settings.OverlayPlacements.Add(new OverlayPlacementState
            {
                MonitorKey = monitorKey,
                Left = left,
                Top = top,
                IsUserDefined = isUserDefined
            });
        }
        else
        {
            existing.Left = left;
            existing.Top = top;
            existing.IsUserDefined = isUserDefined;
        }

        await SaveAsync(cancellationToken);
    }

    public async Task ResetOverlayPlacementsAsync(CancellationToken cancellationToken = default)
    {
        _settings.OverlayPlacements.Clear();
        await SaveAsync(cancellationToken);
    }
}
