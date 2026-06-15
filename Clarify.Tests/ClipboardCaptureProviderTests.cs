using Clarify.Windows.Services;
using Xunit;

namespace Clarify.Windows.Tests;

public sealed class ClipboardCaptureProviderTests
{
    [Fact]
    public void SelectionLooksFresh_ReturnsFalse_WhenClipboardDidNotChange()
    {
        var changed = ClipboardCaptureProvider.SelectionLooksFresh("same text", "same text");

        Assert.False(changed);
    }

    [Fact]
    public void SelectionLooksFresh_ReturnsTrue_WhenClipboardContainsNewSelection()
    {
        var changed = ClipboardCaptureProvider.SelectionLooksFresh("old", "new");

        Assert.True(changed);
    }

    [Fact]
    public void SelectionLooksFresh_ReturnsTrue_WhenClipboardUpdatedWithSameText()
    {
        var changed = ClipboardCaptureProvider.SelectionLooksFresh("same text", "same text", clipboardUpdated: true);

        Assert.True(changed);
    }
}
