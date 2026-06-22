using System.Globalization;

namespace Clarify.Windows.Services;

/// <summary>A selectable interface language. <see cref="Code"/> is the .NET culture name persisted in
/// settings ("" = Auto/follow Windows); <see cref="DisplayName"/> is shown in Settings.</summary>
public sealed record DisplayLanguageOption(string Code, string DisplayName);

/// <summary>Applies the UI language for Clarify's own chrome (buttons, menus, settings labels).
/// The language is applied once at startup — before any window loads — by setting the process and
/// thread UI culture; changing it takes effect on the next launch (Settings shows a restart hint).
/// The resource lookups in <see cref="Resources.Strings"/> read <see cref="CultureInfo.CurrentUICulture"/>.</summary>
public static class LocalizationManager
{
    /// <summary>Stored value meaning "follow the Windows UI language".</summary>
    public const string Auto = "Auto";

    /// <summary>UI languages that ship with a translation. English is the neutral fallback (empty code).</summary>
    public static readonly IReadOnlyList<DisplayLanguageOption> Supported =
    [
        new(Auto, "Auto"),            // DisplayName overridden by the localized "LanguageAuto" string in the UI
        new("en", "English"),
        new("zh-Hans", "简体中文 — Chinese (Simplified)"),
        new("ja", "日本語 — Japanese"),
        new("fr", "Français — French"),
    ];

    /// <summary>The stored code mapped back to a known option (falls back to Auto).</summary>
    public static DisplayLanguageOption Resolve(string? code) =>
        Supported.FirstOrDefault(o => o.Code.Equals(code?.Trim(), StringComparison.OrdinalIgnoreCase))
        ?? Supported[0];

    /// <summary>Sets the process/thread UI culture from a stored code. Call once at startup before
    /// creating any window. "Auto"/blank leaves the OS-provided culture in place.</summary>
    public static void Apply(string? code)
    {
        if (string.IsNullOrWhiteSpace(code) || code.Trim().Equals(Auto, StringComparison.OrdinalIgnoreCase))
            return; // follow Windows

        try
        {
            var culture = CultureInfo.GetCultureInfo(code.Trim());
            CultureInfo.DefaultThreadCurrentUICulture = culture;
            CultureInfo.CurrentUICulture = culture;
            Thread.CurrentThread.CurrentUICulture = culture;
        }
        catch (CultureNotFoundException ex)
        {
            Logger.Warn($"Unknown display language '{code}', using system default: {ex.Message}");
        }
    }
}
