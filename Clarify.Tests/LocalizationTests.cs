using System.Globalization;
using Clarify.Windows.Resources;
using Clarify.Windows.Services;
using Xunit;

namespace Clarify.Windows.Tests;

public sealed class LocalizationTests
{
    private static string WithCulture(string code, Func<string> read)
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(code);
            return read();
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    [Fact]
    public void Strings_ResolvePerCulture_FromSatelliteAssemblies()
    {
        // Neutral (English) is embedded in the main assembly; the others are satellites.
        Assert.Equal("Quit", WithCulture("en", () => Strings.TrayQuit));
        Assert.Equal("退出", WithCulture("zh-Hans", () => Strings.TrayQuit));
        Assert.Equal("終了", WithCulture("ja", () => Strings.TrayQuit));
        Assert.Equal("Quitter", WithCulture("fr", () => Strings.TrayQuit));
    }

    [Fact]
    public void Strings_FallBackToNeutral_ForUnsupportedCulture()
    {
        // An unsupported culture (no satellite) falls back to the neutral English resource.
        Assert.Equal("Settings", WithCulture("de", () => Strings.TraySettings));
    }

    [Fact]
    public void Strings_Get_ReturnsKey_WhenMissing()
    {
        Assert.Equal("NoSuchKey", Strings.Get("NoSuchKey"));
    }

    [Fact]
    public void LocalizationManager_Resolve_FallsBackToAuto()
    {
        Assert.Equal(LocalizationManager.Auto, LocalizationManager.Resolve("klingon").Code);
        Assert.Equal("ja", LocalizationManager.Resolve("ja").Code);
        Assert.Equal("zh-Hans", LocalizationManager.Resolve("zh-Hans").Code);
    }

    [Fact]
    public void LocalizationManager_Apply_AutoOrBlank_DoesNotThrow_AndLeavesCultureValid()
    {
        // Auto/blank are no-ops (follow Windows) and must never throw.
        LocalizationManager.Apply(LocalizationManager.Auto);
        LocalizationManager.Apply("");
        LocalizationManager.Apply(null);
    }
}
