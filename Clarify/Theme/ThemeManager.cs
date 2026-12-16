using Microsoft.Win32;
using System.Windows;
using System.Windows.Media;

namespace Clarify.Windows.Theme;

public sealed class ClarifyTheme
{
    public required string Name { get; init; }
    public required Color Background { get; init; }
    public required Color Surface { get; init; }
    public required Color Headline { get; init; }
    public required Color Body { get; init; }
    public required Color Tertiary { get; init; }
    public required Color Button { get; init; }
    public required Color ButtonText { get; init; }
    public required Color Shimmer { get; init; }
    public required Color Error { get; init; }
    public required Color Success { get; init; }
    public required Color Info { get; init; }

    public Color UserBubble => Color.FromArgb(IsDark ? (byte)72 : (byte)40, Button.R, Button.G, Button.B); // a soft tint of the accent
    public Color AssistantBubble => Surface;
    public Color Divider => Color.FromArgb(77, Tertiary.R, Tertiary.G, Tertiary.B); // ~30% opacity

    /// <summary>Whether the background is dark (light text on it).</summary>
    public bool IsDark => 0.2126 * Background.R + 0.7152 * Background.G + 0.0722 * Background.B < 128;

    /// <summary>The selected segment of a segmented control: raised above the track.</summary>
    public Color SegmentThumb => IsDark ? Color.FromArgb(0x52, 0xFF, 0xFF, 0xFF) : Colors.White;

    /// <summary>A grouped card in Settings: a little lighter than the page behind it.</summary>
    public Color Card => IsDark ? Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF) : Colors.White;

    /// <summary>The Settings page behind its cards: a touch darker than the background (light themes).</summary>
    public Color Page => IsDark
        ? Background
        : Color.FromRgb((byte)(Background.R * 0.955), (byte)(Background.G * 0.955), (byte)(Background.B * 0.96));

    /// <summary>The window's edge: a hairline that only just separates it from what's behind.</summary>
    public Color Hairline => IsDark ? Color.FromArgb(0x29, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x1A, 0x00, 0x00, 0x00);

    public static readonly ClarifyTheme System = new()
    {
        Name = "System",
        Background = Color.FromRgb(0x1E, 0x1E, 0x20),
        Surface = Color.FromArgb(0x3D, 0x76, 0x76, 0x80),    // neutral grey fill, 24%
        Headline = Colors.White,
        Body = Color.FromArgb(0xEB, 0xFF, 0xFF, 0xFF),       // 92%
        Tertiary = Color.FromArgb(0x99, 0xEB, 0xEB, 0xF5),   // 60%, slightly cool
        Button = Color.FromRgb(0x00, 0x78, 0xD4), // Windows accent blue
        ButtonText = Colors.White,
        Shimmer = Colors.White,
        Error = Color.FromRgb(0xFF, 0x9F, 0x0A),
        Success = Color.FromRgb(0x30, 0xD1, 0x58),
        Info = Color.FromRgb(0x0A, 0x84, 0xFF)
    };

    public static readonly ClarifyTheme DarkViolet = new()
    {
        Name = "Dark Violet",
        Background = Color.FromRgb(0x16, 0x16, 0x1A),
        Surface = Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF),
        Headline = Colors.White,
        Body = Color.FromArgb(0xD9, 0xFF, 0xFF, 0xFF),       // 85%
        Tertiary = Color.FromArgb(0x8C, 0xFF, 0xFF, 0xFF),   // 55%
        Button = Color.FromRgb(0x7F, 0x5A, 0xF0),
        ButtonText = Colors.White,
        Shimmer = Color.FromArgb(0x66, 0x7F, 0x5A, 0xF0),   // 40%
        Error = Color.FromRgb(0xFF, 0xBD, 0x2E),
        Success = Color.FromRgb(0x2C, 0xB6, 0x7D),
        Info = Color.FromArgb(0xCC, 0x7F, 0x5A, 0xF0)        // 80%
    };

    public static readonly ClarifyTheme WarmCream = new()
    {
        Name = "Warm Cream",
        Background = Color.FromRgb(0xFE, 0xF6, 0xE4),
        Surface = Color.FromArgb(0x14, 0x00, 0x18, 0x58),    // 8%
        Headline = Color.FromRgb(0x00, 0x18, 0x58),
        Body = Color.FromArgb(0xD9, 0x00, 0x18, 0x58),       // 85%
        Tertiary = Color.FromArgb(0x8C, 0x00, 0x18, 0x58),   // 55%
        Button = Color.FromRgb(0xF5, 0x82, 0xAE),
        ButtonText = Colors.White,
        Shimmer = Color.FromArgb(0x66, 0xF5, 0x82, 0xAE),   // 40%
        Error = Color.FromRgb(0xE1, 0x61, 0x62),
        Success = Color.FromRgb(0x2C, 0xB6, 0x7D),
        Info = Color.FromRgb(0x3D, 0xA9, 0xFC)
    };

    public static readonly ClarifyTheme Light = new()
    {
        Name = "Light",
        Background = Color.FromRgb(0xFB, 0xFB, 0xFC),
        Surface = Color.FromArgb(0x1F, 0x76, 0x76, 0x80),    // neutral grey fill, 12%
        Headline = Color.FromRgb(0x1A, 0x1A, 0x1A),
        Body = Color.FromArgb(0xE0, 0x00, 0x00, 0x00),       // 88%
        Tertiary = Color.FromArgb(0x99, 0x3C, 0x3C, 0x43),   // 60%, slightly cool
        Button = Color.FromRgb(0x00, 0x78, 0xD4),            // Windows accent blue
        ButtonText = Colors.White,
        Shimmer = Color.FromArgb(0x33, 0x00, 0x00, 0x00),    // 20% black
        Error = Color.FromRgb(0xD1, 0x34, 0x38),
        Success = Color.FromRgb(0x10, 0x7C, 0x10),
        Info = Color.FromRgb(0x00, 0x5A, 0x9E)
    };

    public static readonly ClarifyTheme[] AllThemes = [System, Light, DarkViolet, WarmCream];

    public static ClarifyTheme Named(string name) =>
        AllThemes.FirstOrDefault(t => t.Name == name) ?? System;
}

public static class ThemeManager
{
    private static ClarifyTheme _current = ClarifyTheme.System;

    public static ClarifyTheme Current => _current;

    public static event EventHandler? ThemeChanged;

    public static void Apply(string themeName)
    {
        // "System" follows the OS light/dark preference and accent color at
        // apply time; all other themes are fixed palettes.
        var theme = themeName == "System"
            ? ResolveSystemTheme()
            : ClarifyTheme.Named(themeName);
        _current = theme;

        var dict = BuildResourceDictionary(theme);
        var app = Application.Current;
        if (app is null) return;

        // Remove previous theme dictionary if present
        var existing = app.Resources.MergedDictionaries
            .FirstOrDefault(d => d.Contains("ClarifyBackground"));
        if (existing is not null)
            app.Resources.MergedDictionaries.Remove(existing);

        app.Resources.MergedDictionaries.Add(dict);
        ThemeChanged?.Invoke(null, EventArgs.Empty);
    }

    private static ResourceDictionary BuildResourceDictionary(ClarifyTheme theme)
    {
        var dict = new ResourceDictionary();

        void AddBrush(string key, Color color)
        {
            dict[key] = new SolidColorBrush(color);
            dict[key + "Color"] = color;
        }

        AddBrush("ClarifyBackground", theme.Background);
        AddBrush("ClarifySurface", theme.Surface);
        AddBrush("ClarifyHeadline", theme.Headline);
        AddBrush("ClarifyBody", theme.Body);
        AddBrush("ClarifyTertiary", theme.Tertiary);
        AddBrush("ClarifyButton", theme.Button);
        AddBrush("ClarifyButtonText", theme.ButtonText);
        AddBrush("ClarifyShimmer", theme.Shimmer);
        AddBrush("ClarifyError", theme.Error);
        AddBrush("ClarifySuccess", theme.Success);
        AddBrush("ClarifyInfo", theme.Info);
        AddBrush("ClarifyUserBubble", theme.UserBubble);
        AddBrush("ClarifyAssistantBubble", theme.AssistantBubble);
        AddBrush("ClarifyDivider", theme.Divider);
        AddBrush("ClarifySegmentThumb", theme.SegmentThumb);
        AddBrush("ClarifyHairline", theme.Hairline);
        AddBrush("ClarifyCard", theme.Card);
        AddBrush("ClarifyPage", theme.Page);

        return dict;
    }

    /// <summary>
    /// Builds the "System" palette from the current OS light/dark preference and
    /// accent color. Falls back to the static dark <see cref="ClarifyTheme.System"/>
    /// (with the Windows accent applied) when the OS cannot be queried.
    /// </summary>
    private static ClarifyTheme ResolveSystemTheme()
    {
        var accent = ReadAccentColor() ?? ClarifyTheme.System.Button;
        var accentText = PreferredTextColor(accent);

        if (UsesLightTheme())
        {
            return new ClarifyTheme
            {
                Name = "System",
                Background = ClarifyTheme.Light.Background,
                Surface = ClarifyTheme.Light.Surface,
                Headline = ClarifyTheme.Light.Headline,
                Body = ClarifyTheme.Light.Body,
                Tertiary = ClarifyTheme.Light.Tertiary,
                Button = accent,
                ButtonText = accentText,
                Shimmer = ClarifyTheme.Light.Shimmer,
                Error = ClarifyTheme.Light.Error,
                Success = ClarifyTheme.Light.Success,
                Info = accent
            };
        }

        // Dark: reuse the existing dark neutrals but adopt the live accent color.
        return new ClarifyTheme
        {
            Name = "System",
            Background = ClarifyTheme.System.Background,
            Surface = ClarifyTheme.System.Surface,
            Headline = ClarifyTheme.System.Headline,
            Body = ClarifyTheme.System.Body,
            Tertiary = ClarifyTheme.System.Tertiary,
            Button = accent,
            ButtonText = accentText,
            Shimmer = ClarifyTheme.System.Shimmer,
            Error = ClarifyTheme.System.Error,
            Success = ClarifyTheme.System.Success,
            Info = accent
        };
    }

    private static bool UsesLightTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int value)
                return value != 0;
        }
        catch
        {
            // Registry unavailable — fall through to the dark default.
        }
        return false;
    }

    private static Color? ReadAccentColor()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM");
            // DWM stores the accent as a DWORD in 0xAABBGGRR order.
            if (key?.GetValue("AccentColor") is int abgr)
            {
                byte b = (byte)((abgr >> 16) & 0xFF);
                byte g = (byte)((abgr >> 8) & 0xFF);
                byte r = (byte)(abgr & 0xFF);
                return Color.FromRgb(r, g, b);
            }
        }
        catch
        {
            // Registry unavailable — caller falls back to the default accent.
        }
        return null;
    }

    /// <summary>Picks black or white text for legibility on the given background.</summary>
    private static Color PreferredTextColor(Color background)
    {
        // Relative luminance (sRGB approximation).
        double luminance = (0.299 * background.R + 0.587 * background.G + 0.114 * background.B) / 255.0;
        return luminance > 0.6 ? Colors.Black : Colors.White;
    }
}
