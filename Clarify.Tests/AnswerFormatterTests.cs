using Clarify.Windows.Utilities;
using Xunit;

namespace Clarify.Windows.Tests;

public sealed class AnswerFormatterTests
{
    private static string Render(FormattedAnswer answer) => string.Join("|", answer.Paragraphs.Select(p =>
        (p.SpaceBefore ? "^" : "") + (p.IsBullet ? "• " : "") + (p.IsMuted ? "~" : "") +
        string.Concat(p.Spans.Select(s => s.Bold ? $"<{s.Text}>" : s.Italic ? $"_{s.Text}_" : s.Code ? $"[{s.Text}]" : s.Text))));

    [Fact]
    public void LabelledLines_GetBoldLabelsAndEvenGaps()
    {
        var answer = AnswerFormatter.Format(
            "Pronunciation: /əˈbɪləti/\n\nMeaning: It refers to the skill.\nExample: She has the ability.");

        Assert.Equal("~<Pronunciation:> /əˈbɪləti/|^<Meaning:> It refers to the skill.|^<Example:> She has the ability.",
            Render(answer));
        Assert.Null(answer.Pronunciation);
    }

    [Fact]
    public void LeadingPronunciation_IsLiftedWhenAsked()
    {
        var answer = AnswerFormatter.Format("/prɪˈpɛrdnəs/\nMeaning: Being ready.", liftPronunciation: true);

        Assert.Equal("/prɪˈpɛrdnəs/", answer.Pronunciation);
        Assert.Equal("<Meaning:> Being ready.", Render(answer));
    }

    [Fact]
    public void LabelledPronunciation_IsLiftedWithoutItsLabel()
    {
        var answer = AnswerFormatter.Format("Pronunciation: /əˈbɪləti/\n\nMeaning: Skill.", liftPronunciation: true);

        Assert.Equal("/əˈbɪləti/", answer.Pronunciation);
        Assert.Equal("<Meaning:> Skill.", Render(answer));
    }

    [Theory]
    [InlineData("refractory → /rɪˈfræk.tər.i/")]
    [InlineData("**refractory** -> /rɪˈfræk.tər.i/")]
    public void WordThenPronunciation_IsLiftedWithoutTheWord(string firstLine)
    {
        var answer = AnswerFormatter.Format(firstLine + "\n\nMeaning: Hard to change.", liftPronunciation: true);

        Assert.Equal("/rɪˈfræk.tər.i/", answer.Pronunciation);
        Assert.Equal("<Meaning:> Hard to change.", Render(answer));
    }

    [Fact]
    public void WordThenSomethingElse_IsLeftInTheAnswer()
    {
        var answer = AnswerFormatter.Format("cheap → expensive\nMeaning: Opposites.", liftPronunciation: true);

        Assert.Null(answer.Pronunciation);
    }

    [Fact]
    public void PronunciationLaterInTheAnswer_IsNotLifted()
    {
        var answer = AnswerFormatter.Format("Meaning: Skill.\n/əˈbɪləti/", liftPronunciation: true);

        Assert.Null(answer.Pronunciation);
        Assert.Equal("<Meaning:> Skill.|~/əˈbɪləti/", Render(answer));
    }

    [Fact]
    public void BlankLineRuns_CollapseToOneGap()
    {
        Assert.Equal("First.|^Second.", Render(AnswerFormatter.Format("\n\nFirst.\n\n\n\nSecond.\n\n")));
    }

    [Fact]
    public void PlainLinesWithoutBlankLines_StayTogether()
    {
        Assert.Equal("One.|Two.", Render(AnswerFormatter.Format("One.\nTwo.")));
    }

    [Theory]
    [InlineData("**Meaning:** Skill.", "<Meaning:> Skill.")]
    [InlineData("**Meaning**: Skill.", "<Meaning:> Skill.")]
    [InlineData("It is **very** hard.", "It is <very> hard.")]
    [InlineData("## Summary", "<Summary>")]
    [InlineData("Say *everywhere* instead.", "Say _everywhere_ instead.")]
    [InlineData("Call `Dispose()` first.", "Call [Dispose()] first.")]
    [InlineData("**Fairly formal.** Use *really common*.", "<Fairly formal.> Use _really common_.")]
    [InlineData("2*3*4 = 24", "2*3*4 = 24")]
    [InlineData("a * b * c", "a * b * c")]
    [InlineData("意思：能力", "<意思：>能力")]
    public void Markdown_IsRenderedNotShown(string input, string expected)
    {
        Assert.Equal(expected, Render(AnswerFormatter.Format(input)));
    }

    [Fact]
    public void Bullets_AreListItems()
    {
        Assert.Equal("<Uses:>|• one|• <two>", Render(AnswerFormatter.Format("Uses:\n- one\n* **two**")));
    }

    [Theory]
    [InlineData("See https://example.com for more.")]
    [InlineData("It starts at 10:30 today.")]
    [InlineData("So the answer is quite simple: practice.")]
    [InlineData("这个词的意思是指一个人做事情的能力：比如")]
    public void SentencesWithColons_AreNotLabels(string input)
    {
        Assert.DoesNotContain("<", Render(AnswerFormatter.Format(input)));
    }

    [Fact]
    public void UnmatchedBoldMarker_WhileStreaming_IsHidden()
    {
        Assert.Equal("It is very", Render(AnswerFormatter.Format("It is **very")));
    }
}
