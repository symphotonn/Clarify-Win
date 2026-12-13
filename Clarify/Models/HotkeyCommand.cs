namespace Clarify.Windows.Models;

public enum HotkeyCommand
{
    TextExplain = 1,
    ScreenshotExplain = 2,
    QuickSearch = 3,
    ClipboardExplain = 4
}

/// <summary>All of Clarify's global shortcuts.</summary>
public sealed record HotkeySet(HotkeyBinding Text, HotkeyBinding Screenshot, HotkeyBinding QuickSearch, HotkeyBinding Clipboard)
{
    public IEnumerable<(HotkeyCommand Command, HotkeyBinding Binding)> All()
    {
        yield return (HotkeyCommand.TextExplain, Text);
        yield return (HotkeyCommand.ScreenshotExplain, Screenshot);
        yield return (HotkeyCommand.QuickSearch, QuickSearch);
        yield return (HotkeyCommand.ClipboardExplain, Clipboard);
    }
}
