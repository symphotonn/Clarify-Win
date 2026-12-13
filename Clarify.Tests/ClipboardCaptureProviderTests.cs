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

    private static readonly DateTime CopiedAt = new(2026, 12, 13, 1, 30, 0, DateTimeKind.Utc);

    [Fact]
    public void RecentCopy_FromTheSameApp_CountsAsTheSelection()
    {
        var copy = new ClipboardCopy(42, "WindowsTerminal", CopiedAt);

        Assert.True(ClipboardCaptureProvider.IsRecentCopyFrom(copy, "windowsterminal", 42, CopiedAt.AddSeconds(5)));
    }

    [Theory]
    [InlineData("Code", 42u, 5)]               // another app copied it
    [InlineData("WindowsTerminal", 43u, 5)]    // something was copied since
    [InlineData("WindowsTerminal", 42u, 61)]   // too long ago
    [InlineData("WindowsTerminal", 42u, -1)]   // clock went backwards
    public void RecentCopy_Otherwise_IsNotUsed(string app, uint sequence, int secondsLater)
    {
        var copy = new ClipboardCopy(42, "WindowsTerminal", CopiedAt);

        Assert.False(ClipboardCaptureProvider.IsRecentCopyFrom(copy, app, sequence, CopiedAt.AddSeconds(secondsLater)));
    }

    [Fact]
    public void RecentCopy_NeedsACopyAndAnApp()
    {
        Assert.False(ClipboardCaptureProvider.IsRecentCopyFrom(null, "WindowsTerminal", 42, CopiedAt));
        Assert.False(ClipboardCaptureProvider.IsRecentCopyFrom(new ClipboardCopy(42, "WindowsTerminal", CopiedAt), null, 42, CopiedAt));
    }
}
