using Clarify.Windows.Utilities;
using Xunit;

namespace Clarify.Windows.Tests;

public sealed class WordSnapTests
{
    private static string Snap(string text, string selected, int offset = 0)
    {
        var start = text.IndexOf(selected, StringComparison.Ordinal) + offset;
        var (s, l) = WordSnap.Expand(text, start, selected.Length);
        return text.Substring(s, l);
    }

    [Theory]
    [InlineData("Successes or victories achieved", "victorie", "victories")]
    [InlineData("Successes or victories achieved", "ictories", "victories")]
    [InlineData("Successes or victories achieved", "or victo", "or victories")]
    [InlineData("Successes or victories achieved", " victories ", "victories")]
    [InlineData("Successes or victories achieved", "victories", "victories")]
    [InlineData("after effort. Example", "effort.", "effort.")]
    [InlineData("a person's patience", "person", "person")]
    public void Expand_WidensToWholeWords(string text, string selected, string expected)
    {
        Assert.Equal(expected, Snap(text, selected));
    }

    [Fact]
    public void Expand_LeavesSpacelessScriptsAsSelected()
    {
        Assert.Equal("困难", Snap("意思是困难或问题", "困难"));
    }

    [Fact]
    public void Expand_WhitespaceOnly_IsEmpty()
    {
        Assert.Equal((5, 0), WordSnap.Expand("a    b", 2, 3));
    }
}
