using System.Text.Json.Serialization;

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

    /// <summary>Language for Clarify's own interface (buttons, menus, settings). ".NET culture name,
    /// or "Auto" (default) to follow the Windows UI language. Applied at startup; see
    /// <see cref="Services.LocalizationManager"/>.</summary>
    public string DisplayLanguage { get; set; } = "Auto";
    public HotkeyBinding Hotkey { get; set; } = HotkeyBinding.Default;
    public HotkeyBinding ScreenshotHotkey { get; set; } = HotkeyBinding.ScreenshotDefault;
    public HotkeyBinding QuickSearchHotkey { get; set; } = HotkeyBinding.QuickSearchDefault;
    public HotkeyBinding ClipboardHotkey { get; set; } = HotkeyBinding.ClipboardDefault;

    /// <summary>Where the quick-search box opens: near the mouse (default), or at the top centre
    /// of the screen. A pinned overlay stays where it is either way.</summary>
    public bool QuickSearchAtTopCenter { get; set; }
    public bool HistoryEnabled { get; set; } = true;

    /// <summary>Once a day, ask GitHub whether a newer release is out, and say so in the tray.</summary>
    public bool CheckForUpdates { get; set; } = true;

    /// <summary>The release last announced with a notification, so each one is announced once.</summary>
    public string LastNotifiedUpdate { get; set; } = string.Empty;

    /// <summary>When true, explanations use the surrounding text to interpret the selection in
    /// context. When false, the selection is explained on its own (dictionary-style).</summary>
    public bool UseContext { get; set; } = true;

    /// <summary>When true, a looked-up passage opens in full under the lookup field (up to four
    /// lines, scrolling); when false (default) it stays folded behind "Show passage".</summary>
    public bool ShowPassageOpen { get; set; }

    /// <summary>Language explanations and chat answers are written in. "Auto" (default) keeps the
    /// original behaviour: answer in the same language as the selected text. Any other value (see
    /// <see cref="ResponseLanguages"/>) forces the response into that language. The cloud voice
    /// reads whatever language the text is in, so this also changes what is spoken.</summary>
    public string ResponseLanguage { get; set; } = ResponseLanguages.Auto;

    public List<OverlayPlacementState> OverlayPlacements { get; set; } = [];

    /// <summary>Overlay width the user resized it to, in DIPs. 0 = default.</summary>
    public double OverlayWidth { get; set; }

    /// <summary>The overlay's maximum height, in DIPs (set by resizing it): it fits its answer up to
    /// this, then scrolls. 0 = default. Replaces the old OverlayMaxHeight, which is deliberately not
    /// carried over: it was often set small around a short answer.</summary>
    public double OverlayHeight { get; set; }

    /// <summary>Answer text zoom (Ctrl + mouse wheel), 0.8..1.6. 1 = normal.</summary>
    public double OverlayTextScale { get; set; } = 1.0;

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

    /// <summary>Speaking rate, range -10..10 (0 = normal, negative = slower, positive = faster).
    /// Applies to both engines: drives System.Speech's Rate locally and the OpenAI TTS speed
    /// multiplier in the cloud (see <see cref="VoiceRateToSpeed"/>).</summary>
    public int VoiceRate { get; set; } = 0;

    /// <summary>Maps the -10..10 rate to an OpenAI TTS <c>speed</c> multiplier (0.5×..2.0×; 0 = 1.0×).
    /// Positive steps are coarser than negative so the slider reaches a useful "faster" without
    /// pushing past OpenAI's natural-sounding range.</summary>
    public static double VoiceRateToSpeed(int rate)
    {
        rate = Math.Clamp(rate, -10, 10);
        var speed = rate >= 0 ? 1.0 + rate * 0.1 : 1.0 + rate * 0.05;
        return Math.Round(speed, 2);
    }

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

    /// <summary>When true, the explanation is read aloud automatically once it finishes generating
    /// (no "Hear" click needed). Off by default.</summary>
    public bool AutoReadExplanation { get; set; } = false;

    /// <summary>When true, cloud voice audio is synthesized in the background as soon as the
    /// explanation completes, so pressing "Hear" plays instantly. Costs a TTS charge each time. Off
    /// by default.</summary>
    public bool PrefetchVoice { get; set; } = false;

    /// <summary>Resolved voice key (voice key if set, else the main key).</summary>
    /// <summary>The voice key: its own, else the main key when voices go to the same service, else
    /// an OpenAI key the user has (voices default to OpenAI). Never another service's key: a Claude
    /// key must not be sent to OpenAI.</summary>
    [JsonIgnore]
    public string EffectiveVoiceApiKey
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(VoiceApiKey))
                return VoiceApiKey;
            if (SameHost(EffectiveVoiceBaseUrl, EffectiveBaseUrl))
                return EffectiveApiKey;
            if (SameHost(EffectiveVoiceBaseUrl, ApiProviders.OpenAI.BaseUrl))
                return OtherProviderKeys.TryGetValue(ApiProviders.OpenAIId, out var openAiKey) && !string.IsNullOrWhiteSpace(openAiKey)
                    ? openAiKey
                    : Environment.GetEnvironmentVariable("OPENAI_API_KEY") ?? string.Empty;
            return string.Empty;
        }
    }

    private static bool SameHost(string a, string b) =>
        Uri.TryCreate(a, UriKind.Absolute, out var ua) && Uri.TryCreate(b, UriKind.Absolute, out var ub) &&
        string.Equals(ua.Host, ub.Host, StringComparison.OrdinalIgnoreCase);

    /// <summary>Resolved voice endpoint (setting, else OpenAI's public endpoint), trailing slash trimmed.</summary>
    [JsonIgnore]
    public string EffectiveVoiceBaseUrl
    {
        get
        {
            var url = !string.IsNullOrWhiteSpace(VoiceBaseUrl) ? VoiceBaseUrl : "https://api.openai.com/v1";
            return url.Trim().TrimEnd('/');
        }
    }

    /// <summary>The API service (see <see cref="ApiProviders"/>): "openai", "anthropic", "gemini",
    /// "openrouter" or "custom". Empty in settings saved before providers existed; then it is
    /// worked out from <see cref="BaseUrl"/> (see <see cref="EffectiveProvider"/>).</summary>
    public string Provider { get; set; } = string.Empty;

    /// <summary>Keys for the providers not in use, by provider id, so switching back and forth in
    /// Settings doesn't lose one. The key in use is <see cref="ApiKey"/>.</summary>
    public Dictionary<string, string> OtherProviderKeys { get; set; } = new();

    /// <summary>API base URL (include the version segment, e.g. .../v1). Empty = the provider's own
    /// address. For Custom, the address of any OpenAI-compatible service (Azure, Ollama, etc.).</summary>
    public string BaseUrl { get; set; } = string.Empty;

    [JsonIgnore]
    public ApiProvider EffectiveProvider => ApiProviders.Find(Provider) ?? ApiProviders.Infer(BaseUrl);

    /// <summary>The key in use; OPENAI_API_KEY stands in for an empty one with OpenAI or Custom.</summary>
    [JsonIgnore]
    public string EffectiveApiKey =>
        !string.IsNullOrWhiteSpace(ApiKey) ? ApiKey
        : UsesOpenAiKeyVariable ? Environment.GetEnvironmentVariable("OPENAI_API_KEY") ?? string.Empty
        : string.Empty;

    private bool UsesOpenAiKeyVariable => EffectiveProvider.Id is ApiProviders.OpenAIId or ApiProviders.CustomId;

    /// <summary>Resolved base URL (setting, else CLARIFY_BASE_URL, else the provider's address), trailing slash trimmed.</summary>
    [JsonIgnore]
    public string EffectiveBaseUrl
    {
        get
        {
            var url = !string.IsNullOrWhiteSpace(BaseUrl)
                ? BaseUrl
                : Environment.GetEnvironmentVariable("CLARIFY_BASE_URL");
            if (string.IsNullOrWhiteSpace(url))
                url = EffectiveProvider.IsCustom ? ApiProviders.OpenAI.BaseUrl : EffectiveProvider.BaseUrl;
            return url.Trim().TrimEnd('/');
        }
    }

    [JsonIgnore]
    public bool BaseUrlFromEnvironment =>
        string.IsNullOrWhiteSpace(BaseUrl) &&
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CLARIFY_BASE_URL"));

    [JsonIgnore]
    public string EffectiveModelName =>
        !string.IsNullOrWhiteSpace(ModelName)
            ? ModelName
            : Environment.GetEnvironmentVariable("CLARIFY_MODEL") ?? EffectiveProvider.DefaultModel;

    [JsonIgnore]
    public bool ApiKeyFromEnvironment =>
        string.IsNullOrWhiteSpace(ApiKey) && UsesOpenAiKeyVariable &&
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("OPENAI_API_KEY"));

    [JsonIgnore]
    public bool ModelFromEnvironment =>
        string.IsNullOrWhiteSpace(ModelName) &&
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CLARIFY_MODEL"));
}
