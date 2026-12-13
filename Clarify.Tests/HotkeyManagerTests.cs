using Clarify.Windows.Models;
using Clarify.Windows.Services;
using Xunit;

namespace Clarify.Windows.Tests;

public sealed class HotkeyManagerTests
{
    [Fact]
    public void RegisterBindings_ReportsTheShortcutAlreadyHeldElsewhere()
    {
        // Ctrl+Alt+Shift+F13/F14: real system hotkeys that nothing else is likely to hold.
        var text = new HotkeyBinding { UseCtrl = true, UseAlt = true, UseShift = true, VirtualKey = 0x7C };
        var screenshot = new HotkeyBinding { UseCtrl = true, UseAlt = true, UseShift = true, VirtualKey = 0x7D };
        bool holderRegistered = false, secondRegistered = true;
        HotkeyBinding? failed = null;
        Exception? error = null;

        // The hotkey window is a WPF HwndSource, which needs an STA thread.
        var thread = new Thread(() =>
        {
            try
            {
                using var holder = new HotkeyManager();
                holder.Initialize();
                holderRegistered = holder.RegisterBindings(text, screenshot);

                using var second = new HotkeyManager();
                second.Initialize();
                secondRegistered = second.RegisterBindings(text.Clone(), screenshot.Clone());
                failed = second.FailedBinding;
            }
            catch (Exception ex)
            {
                error = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.Null(error);
        if (!holderRegistered)
            return; // this machine already uses the combination; nothing to compare against

        Assert.False(secondRegistered);
        Assert.NotNull(failed);
        Assert.True(failed!.HasSameGestureAs(text));
    }
}
