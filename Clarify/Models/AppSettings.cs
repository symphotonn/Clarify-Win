namespace Clarify.Windows.Models;

/// <summary>Which engine reads text aloud. Local is in-process Windows TTS (free, offline);
/// OpenAI streams higher-quality cloud voices (costs API usage, needs network).</summary>
public enum VoiceProvider
{
    Local,
    OpenAI
}

public sealed class AppSettings
{
    public string ApiKey { get; set; } = string.Empty;
    public string ModelName { get; set; } = string.Empty;
    public string ThemeName { get; set; } = "System";
    public HotkeyBinding Hotkey { get; set; } = HotkeyBinding.Default;
    public HotkeyBinding ScreenshotHotkey { get; set; } = HotkeyBinding.ScreenshotDefault;
    public bool HistoryEnabled { get; set; } = true;

    /// <summary>When true, explanations use the surrounding text to interpret the selection in
    /// context. When false, the selection is explained on its own (dictionary-style).</summary>
    public bool UseContext { get; set; } = true;
    public List<OverlayPlacementState> OverlayPlacements { get; set; } = [];

    /// <summary>User-customizable reader modes (overlay tabs). Seeded with the built-in defaults;
    /// an older settings file without this property keeps the seeded defaults.</summary>
    public List<ReaderMode> Modes { get; set; } = ReaderModeDefaults.CreateDefaults();

    /// <summary>Id of the mode the overlay opens in by default.</summary>
    public string DefaultModeId { get; set; } = ReaderModeDefaults.DefaultModeId;

    // ---- Voice / "Hear" settings ----

    /// <summary>Engine used for reading text aloud.</summary>
    public VoiceProvider VoiceProvider { get; set; } = VoiceProvider.Local;

    /// <summary>Installed local voice name (empty = system default voice).</summary>
    public string LocalVoiceName { get; set; } = string.Empty;

    /// <summary>Local speaking rate, System.Speech range -10..10 (negative = slower).</summary>
    public int VoiceRate { get; set; } = -1;

    /// <summary>Local volume, 0..100.</summary>
    public int VoiceVolume { get; set; } = 100;

    /// <summary>Cloud TTS voice id (e.g. alloy, nova, shimmer).</summary>
    public string OpenAiVoiceName { get; set; } = "alloy";

    /// <summary>Cloud TTS model (tts-1, tts-1-hd, or gpt-4o-mini-tts).</summary>
    public string OpenAiVoiceModel { get; set; } = "tts-1";

    /// <summary>Cloud voice endpoint (OpenAI-compatible). Empty = OpenAI's public endpoint —
    /// independent of <see cref="BaseUrl"/> so text and voice can use different providers.</summary>
    public string VoiceBaseUrl { get; set; } = string.Empty;

    /// <summary>Cloud voice API key. Empty = reuse the main API key.</summary>
    public string VoiceApiKey { get; set; } = string.Empty;

    /// <summary>Resolved voice key (voice key if set, else the main key).</summary>
    public string EffectiveVoiceApiKey =>
        !string.IsNullOrWhiteSpace(VoiceApiKey) ? VoiceApiKey : EffectiveApiKey;

    /// <summary>Resolved voice endpoint (setting, else OpenAI's public endpoint), trailing slash trimmed.</summary>
    public string EffectiveVoiceBaseUrl
    {
        get
        {
            var url = !string.IsNullOrWhiteSpace(VoiceBaseUrl) ? VoiceBaseUrl : "https://api.openai.com/v1";
            return url.Trim().TrimEnd('/');
        }
    }

    /// <summary>OpenAI-compatible API base URL (include the version segment, e.g. .../v1).
    /// Empty = the public OpenAI endpoint. Lets users point at Azure, OpenRouter, Ollama, etc.</summary>
    public string BaseUrl { get; set; } = string.Empty;

    public string EffectiveApiKey =>
        !string.IsNullOrWhiteSpace(ApiKey)
            ? ApiKey
            : Environment.GetEnvironmentVariable("OPENAI_API_KEY") ?? string.Empty;

    /// <summary>Resolved base URL (setting, else CLARIFY_BASE_URL, else public OpenAI), trailing slash trimmed.</summary>
    public string EffectiveBaseUrl
    {
        get
        {
            var url = !string.IsNullOrWhiteSpace(BaseUrl)
                ? BaseUrl
                : Environment.GetEnvironmentVariable("CLARIFY_BASE_URL");
            if (string.IsNullOrWhiteSpace(url))
                url = "https://api.openai.com/v1";
            return url.Trim().TrimEnd('/');
        }
    }

    public bool BaseUrlFromEnvironment =>
        string.IsNullOrWhiteSpace(BaseUrl) &&
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CLARIFY_BASE_URL"));

    public string EffectiveModelName =>
        !string.IsNullOrWhiteSpace(ModelName)
            ? ModelName
            : Environment.GetEnvironmentVariable("CLARIFY_MODEL") ?? "gpt-4o-mini";

    public bool ApiKeyFromEnvironment =>
        string.IsNullOrWhiteSpace(ApiKey) &&
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("OPENAI_API_KEY"));

    public bool ModelFromEnvironment =>
        string.IsNullOrWhiteSpace(ModelName) &&
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CLARIFY_MODEL"));
}
