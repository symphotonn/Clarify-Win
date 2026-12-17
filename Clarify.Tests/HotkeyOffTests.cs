using Clarify.Windows.Models;
using Xunit;

namespace Clarify.Windows.Tests;

public sealed class HotkeyOffTests
{
    [Fact]
    public void AShortcutTurnedOff_IsNotRegistered()
    {
        var set = new HotkeySet(HotkeyBinding.Default, HotkeyBinding.ScreenshotDefault, HotkeyBinding.Off, HotkeyBinding.Off);

        var commands = set.All().Select(b => b.Command).ToList();

        Assert.Equal([HotkeyCommand.TextExplain, HotkeyCommand.ScreenshotExplain], commands);
        Assert.True(HotkeyBinding.Off.IsOff);
        Assert.False(HotkeyBinding.Default.IsOff);
    }

    [Fact]
    public async Task AShortcutTurnedOff_StaysOffAfterSaving()
    {
        var path = Path.Combine(Path.GetTempPath(), "clarify-tests", Guid.NewGuid() + ".json");
        var manager = new Clarify.Windows.Services.SettingsManager(path);
        await manager.UpdateAsync(s => s.ClipboardHotkey = HotkeyBinding.Off);

        var reloaded = new Clarify.Windows.Services.SettingsManager(path);
        await reloaded.LoadAsync();

        Assert.True(reloaded.ClipboardHotkey.IsOff);
    }
}
