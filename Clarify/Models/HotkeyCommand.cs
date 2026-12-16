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
    /// <summary>The shortcuts that are on (one turned off is left out: nothing to register).</summary>
    public IEnumerable<(HotkeyCommand Command, HotkeyBinding Binding)> All()
    {
        var all = new[]
        {
            (HotkeyCommand.TextExplain, Text),
            (HotkeyCommand.ScreenshotExplain, Screenshot),
            (HotkeyCommand.QuickSearch, QuickSearch),
            (HotkeyCommand.ClipboardExplain, Clipboard)
        };
        return all.Where(b => !b.Item2.IsOff);
    }
}
