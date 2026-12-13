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
        var quick = new HotkeyBinding { UseCtrl = true, UseAlt = true, UseShift = true, VirtualKey = 0x7E };
        var free = new HotkeyBinding { UseCtrl = true, UseAlt = true, UseShift = true, VirtualKey = 0x7F };
        var copied = new HotkeyBinding { UseCtrl = true, UseAlt = true, UseShift = true, VirtualKey = 0x82 };
        var freeRegistered = false;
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
                holderRegistered = holder.RegisterBindings(new HotkeySet(text, screenshot, quick, copied));

                using var second = new HotkeyManager();
                second.Initialize();
                secondRegistered = second.RegisterBindings(new HotkeySet(text.Clone(), screenshot.Clone(), free, copied.Clone()));
                failed = second.FailedBinding;
                freeRegistered = second.FailedBindings.Count == 3; // the three taken ones, not the free one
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
        Assert.True(freeRegistered); // a taken shortcut doesn't stop the others
    }

    [Fact]
    public void RegisterBindings_RejectsTheSameShortcutTwice()
    {
        var shared = new HotkeyBinding { UseCtrl = true, UseAlt = true, UseShift = true, VirtualKey = 0x80 };
        var other = new HotkeyBinding { UseCtrl = true, UseAlt = true, UseShift = true, VirtualKey = 0x81 };
        IReadOnlyList<HotkeyBinding>? failed = null;
        var thread = new Thread(() =>
        {
            using var manager = new HotkeyManager();
            manager.Initialize();
            manager.RegisterBindings(new HotkeySet(shared, other, shared.Clone(), new HotkeyBinding { UseCtrl = true, UseAlt = true, UseShift = true, VirtualKey = 0x83 }));
            failed = manager.FailedBindings;
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.NotNull(failed);
        Assert.Contains(failed!, b => b.HasSameGestureAs(shared));
    }
}
