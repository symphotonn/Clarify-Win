using Clarify.Windows.Models;
using Xunit;

namespace Clarify.Windows.Tests;

public sealed class HotkeyBindingTests
{
    [Fact]
    public void HasSameGestureAs_ReturnsTrue_ForMatchingBindings()
    {
        var text = HotkeyBinding.Default;
        var copy = HotkeyBinding.Default.Clone();

        Assert.True(text.HasSameGestureAs(copy));
    }

    [Fact]
    public void ScreenshotDefault_DiffersFromTextDefault()
    {
        Assert.False(HotkeyBinding.Default.HasSameGestureAs(HotkeyBinding.ScreenshotDefault));
    }
}
