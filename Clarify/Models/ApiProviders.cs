namespace Clarify.Windows.Models;

/// <summary>A preset for an API service: where to send requests, a sensible default model, and
/// where to get a key. Claude is reached through Anthropic's own Messages API; every other preset
/// (and Custom) speaks the OpenAI chat-completions protocol.</summary>
public sealed record ApiProvider(
    string Id,
    string DisplayName,
    string BaseUrl,
    string DefaultModel,
    string? KeyUrl)
{
    public bool IsCustom => Id == ApiProviders.CustomId;
}

public static class ApiProviders
{
    public const string OpenAIId = "openai";
    public const string AnthropicId = "anthropic";
    public const string GeminiId = "gemini";
    public const string OpenRouterId = "openrouter";
    public const string CustomId = "custom";

    public static readonly ApiProvider OpenAI = new(
        OpenAIId, "OpenAI", "https://api.openai.com/v1", "gpt-4o-mini",
        "https://platform.openai.com/api-keys");

    public static readonly ApiProvider Anthropic = new(
        AnthropicId, "Anthropic Claude", "https://api.anthropic.com/v1", "claude-haiku-5-5",
        "https://platform.claude.com/keys/api-keys");

    public static readonly ApiProvider Gemini = new(
        GeminiId, "Google Gemini", "https://generativelanguage.googleapis.com/v1beta/openai", "gemini-3.5-flash-lite",
        "https://aistudio.google.com/apikey");

    public static readonly ApiProvider OpenRouter = new(
        OpenRouterId, "OpenRouter", "https://openrouter.ai/api/v1", "openai/gpt-4o-mini",
        "https://openrouter.ai/keys");

    /// <summary>Any other OpenAI-compatible service (Azure, Ollama, LM Studio…): the user types the
    /// address and model. Its display name is localized by the Settings window.</summary>
    public static readonly ApiProvider Custom = new(CustomId, "Custom", string.Empty, "gpt-4o-mini", null);

    public static readonly IReadOnlyList<ApiProvider> All = [OpenAI, Anthropic, Gemini, OpenRouter, Custom];

    public static ApiProvider? Find(string? id) =>
        All.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>The provider a base URL belongs to: none (the default) is OpenAI, a preset's host is
    /// that preset, anything else is Custom. Used for settings saved before providers existed.</summary>
    public static ApiProvider Infer(string? baseUrl)
    {
        if (string.IsNullOrWhiteSpace(baseUrl))
            return OpenAI;
        if (!Uri.TryCreate(baseUrl.Trim(), UriKind.Absolute, out var uri))
            return Custom;
        return All.FirstOrDefault(p => !p.IsCustom &&
                   Uri.TryCreate(p.BaseUrl, UriKind.Absolute, out var preset) &&
                   string.Equals(preset.Host, uri.Host, StringComparison.OrdinalIgnoreCase))
               ?? Custom;
    }

    /// <summary>The provider a pasted key belongs to, from how it starts: <c>sk-ant-</c> Claude,
    /// <c>sk-or-</c> OpenRouter, <c>AQ.</c> or <c>AIza</c> Google, any other <c>sk-</c> OpenAI. Null when it
    /// matches none (a custom service's key, or not a key at all).</summary>
    public static ApiProvider? DetectFromKey(string? key)
    {
        var k = key?.Trim() ?? string.Empty;
        if (k.Length < 20 || k.Any(char.IsWhiteSpace))
            return null;
        if (k.StartsWith("sk-ant-", StringComparison.Ordinal)) return Anthropic;
        if (k.StartsWith("sk-or-", StringComparison.Ordinal)) return OpenRouter;
        // Google's keys: "AQ." auth keys (every new AI Studio key since May 2026) and older "AIza" ones.
        if (k.StartsWith("AQ.", StringComparison.Ordinal) || k.StartsWith("AIza", StringComparison.Ordinal)) return Gemini;
        if (k.StartsWith("sk-", StringComparison.Ordinal)) return OpenAI;
        return null;
    }

    /// <summary>True when the address is Anthropic's API, which gets the native Messages protocol.</summary>
    public static bool IsAnthropicEndpoint(string? baseUrl) =>
        Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) &&
        string.Equals(uri.Host, "api.anthropic.com", StringComparison.OrdinalIgnoreCase);
}
