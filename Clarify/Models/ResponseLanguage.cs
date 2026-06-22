namespace Clarify.Windows.Models;

/// <summary>A selectable output language for explanations and chat answers.
/// <see cref="Id"/> is the canonical English name used in the prompt directive (models follow an
/// English language name most reliably and it is what gets persisted); <see cref="DisplayName"/> is
/// the friendly label shown in Settings.</summary>
public sealed record LanguageOption(string Id, string DisplayName);

/// <summary>The built-in set of output languages. "Auto" means "answer in the same language as the
/// selected text" (the original behaviour) and adds no directive to the prompt.</summary>
public static class ResponseLanguages
{
    public const string Auto = "Auto";

    public static readonly IReadOnlyList<LanguageOption> All =
    [
        new(Auto, "Auto — match the text"),
        new("English", "English"),
        new("Spanish", "Español — Spanish"),
        new("French", "Français — French"),
        new("German", "Deutsch — German"),
        new("Italian", "Italiano — Italian"),
        new("Portuguese", "Português — Portuguese"),
        new("Dutch", "Nederlands — Dutch"),
        new("Russian", "Русский — Russian"),
        new("Chinese (Simplified)", "简体中文 — Chinese (Simplified)"),
        new("Chinese (Traditional)", "繁體中文 — Chinese (Traditional)"),
        new("Japanese", "日本語 — Japanese"),
        new("Korean", "한국어 — Korean"),
        new("Arabic", "العربية — Arabic"),
        new("Hindi", "हिन्दी — Hindi"),
    ];

    public static bool IsAuto(string? id) =>
        string.IsNullOrWhiteSpace(id) || id.Trim().Equals(Auto, StringComparison.OrdinalIgnoreCase);

    /// <summary>The stored id mapped back to a known option (falls back to Auto).</summary>
    public static LanguageOption Resolve(string? id) =>
        All.FirstOrDefault(l => l.Id.Equals(id?.Trim(), StringComparison.OrdinalIgnoreCase)) ?? All[0];
}
