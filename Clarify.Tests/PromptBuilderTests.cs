using Clarify.Windows.Models;
using Clarify.Windows.Services;
using Xunit;

namespace Clarify.Windows.Tests;

public sealed class PromptBuilderTests
{
    private static readonly ContextInfo Context = new(
        CaptureKind: CaptureKind.TextSelection,
        SelectedText: "The mitochondria is the powerhouse of the cell.",
        AppName: "msedge",
        WindowTitle: "Biology article",
        SurroundingTextBefore: "Cells need energy to function.",
        SurroundingTextAfter: "This is why ATP matters.",
        CaptureMethod: CaptureMethod.UiAutomation,
        ContextConfidence: ContextConfidence.Full,
        AnchorX: 100,
        AnchorY: 100);

    private static ReaderMode Mode(string id) =>
        ReaderModeDefaults.CreateDefaults().First(m => m.Id == id);

    [Fact]
    public void Build_Explain_UsesExplainConstraints()
    {
        var prompt = PromptBuilder.Build(Context, Mode(ReaderModeDefaults.ExplainId));

        Assert.Contains("1-2 very short sentences", prompt.Input);
        Assert.Contains("simplest everyday words possible", prompt.Instructions);
    }

    [Fact]
    public void Build_Passage_AsksForTheWholeSelection()
    {
        var passage = PromptBuilder.Build(Context, Mode(ReaderModeDefaults.ExplainId));
        var term = PromptBuilder.Build(Context with { SelectedText = "mitochondria" }, Mode(ReaderModeDefaults.ExplainId));

        Assert.Contains("do not pick out one word", passage.Input);
        Assert.DoesNotContain("do not pick out one word", term.Input);
        Assert.Contains("this exact term", term.Input);
    }

    [Fact]
    public void Build_AnswerLength_AddsAConstraint_AndRoomForDetail()
    {
        var mode = Mode(ReaderModeDefaults.ExplainId);
        var normal = PromptBuilder.Build(Context, mode);
        var shortAnswer = PromptBuilder.Build(Context, mode, answerLength: AnswerLength.Short);
        var detailed = PromptBuilder.Build(Context, mode, answerLength: AnswerLength.Detailed);

        Assert.DoesNotContain("prefers", normal.Input);
        Assert.Contains("prefers very short answers", shortAnswer.Input);
        Assert.Contains("prefers more detail", detailed.Input);
        Assert.Equal(normal.MaxOutputTokens * 2, detailed.MaxOutputTokens);
    }

    [Fact]
    public void Build_WithoutAnyContext_ForbidsClaimingIt()
    {
        var bare = Context with
        {
            SelectedText = "sported",
            SurroundingTextBefore = null,
            SurroundingTextAfter = null,
            CaptureMethod = CaptureMethod.Clipboard,
            ContextConfidence = ContextConfidence.SelectionOnly
        };

        var titleOnly = PromptBuilder.Build(bare, Mode(ReaderModeDefaults.ExplainId));
        var nothing = PromptBuilder.Build(bare with { WindowTitle = "msedge" }, Mode(ReaderModeDefaults.ExplainId));
        var with = PromptBuilder.Build(Context with { SelectedText = "sported" }, Mode(ReaderModeDefaults.ExplainId));

        // Only the title: the field it suggests, but not a claim to have seen the sentence.
        Assert.Contains("only the source's title is known", titleOnly.Instructions);
        Assert.Contains("Never say \"in this context\"", titleOnly.Instructions);
        Assert.DoesNotContain("selected occurrence available", titleOnly.Input);
        Assert.DoesNotContain("Surrounding context", titleOnly.Input);
        // Not even a title: the common meaning.
        Assert.Contains("Give its most common meaning", nothing.Instructions);
        Assert.DoesNotContain("Never say \"in this context\"", with.Instructions);
    }

    [Fact]
    public void Build_UseContextToggle_ChangesGroundingInstructions()
    {
        var withCtx = PromptBuilder.Build(Context, Mode(ReaderModeDefaults.ExplainId), useContext: true);
        var noCtx = PromptBuilder.Build(Context, Mode(ReaderModeDefaults.ExplainId), useContext: false);

        Assert.Contains("surrounding context to interpret", withCtx.Instructions);
        Assert.DoesNotContain("surrounding context to interpret", noCtx.Instructions);
        Assert.Contains("on its own", noCtx.Instructions);
    }

    [Fact]
    public void Build_Simplify_UsesRewriteConstraints()
    {
        var prompt = PromptBuilder.Build(Context, Mode(ReaderModeDefaults.SimplifyId));

        Assert.Contains("1-2 short sentences", prompt.Input);
        Assert.Contains("Make it easy for a beginner", prompt.Instructions);
    }

    [Fact]
    public void Build_Summarize_UsesBulletConstraints()
    {
        var prompt = PromptBuilder.Build(Context, Mode(ReaderModeDefaults.SummarizeId));

        Assert.Contains("at most 3 bullet points", prompt.Input);
        Assert.Contains("Summarize the selected text", prompt.Instructions);
    }

    [Fact]
    public void Build_CustomMode_IsTaskNeutral_DoesNotForceExplanation()
    {
        var phonetic = new ReaderMode { Id = "phonetic", Name = "Phonetic", Length = ModeLength.Short,
            Instruction = "Give me the phonetic symbols of the texts." };

        var prompt = PromptBuilder.Build(Context, phonetic);

        // The mode's own task drives the prompt...
        Assert.Contains("Give me the phonetic symbols of the texts.", prompt.Instructions);
        Assert.Contains("Output only what the task asks for", prompt.Instructions);
        // ...and no hardcoded "explain the selection" directive is layered on top.
        Assert.DoesNotContain("Explain the user's SELECTED TEXT", prompt.Instructions);
        Assert.DoesNotContain("explain this selected term", prompt.Input);
    }

    [Fact]
    public void Build_CustomMode_UsesInstructionAndLengthBudget()
    {
        var custom = new ReaderMode { Id = "custom", Name = "ELI5", Length = ModeLength.Long,
            Instruction = "Explain like I am five years old." };

        var prompt = PromptBuilder.Build(Context, custom);

        Assert.Contains("Explain like I am five years old.", prompt.Instructions);
        Assert.Contains("Reader action: ELI5", prompt.Input);
        Assert.Equal(ReaderModeDefaults.MaxTokensFor(ModeLength.Long), prompt.MaxOutputTokens);
    }

    [Fact]
    public void Build_ResponseLanguage_AddsDirective_WhenNotAuto()
    {
        var prompt = PromptBuilder.Build(Context, Mode(ReaderModeDefaults.ExplainId),
            responseLanguage: "Chinese (Simplified)");

        Assert.Contains("Write the entire response in Chinese (Simplified)", prompt.Instructions);
    }

    [Fact]
    public void Build_ResponseLanguage_NoDirective_ForAutoOrNull()
    {
        var auto = PromptBuilder.Build(Context, Mode(ReaderModeDefaults.ExplainId), responseLanguage: "Auto");
        var none = PromptBuilder.Build(Context, Mode(ReaderModeDefaults.ExplainId));

        Assert.DoesNotContain("Write the entire response in", auto.Instructions);
        Assert.DoesNotContain("Write the entire response in", none.Instructions);
    }

    [Fact]
    public void BuildChatSystemMessage_AddsLanguageDirective_WhenNotAuto()
    {
        var withLang = PromptBuilder.BuildChatSystemMessage(Context, Mode(ReaderModeDefaults.ExplainId),
            responseLanguage: "French");
        var auto = PromptBuilder.BuildChatSystemMessage(Context, Mode(ReaderModeDefaults.ExplainId));

        Assert.Contains("Write the entire response in French", withLang);
        Assert.DoesNotContain("Write the entire response in", auto);
    }

    [Fact]
    public void Build_Screenshot_LanguageDirective_KeepsSectionLabelsInEnglish()
    {
        var screenshotContext = new ContextInfo(
            CaptureKind: CaptureKind.Screenshot,
            SelectedText: null,
            AppName: "Acrobat",
            WindowTitle: "Worksheet",
            SurroundingTextBefore: null,
            SurroundingTextAfter: null,
            CaptureMethod: CaptureMethod.Screenshot,
            ContextConfidence: ContextConfidence.SelectionOnly,
            AnchorX: 50,
            AnchorY: 50,
            ImageBytes: [1, 2, 3],
            ImageMimeType: "image/png");

        var prompt = PromptBuilder.Build(screenshotContext, Mode(ReaderModeDefaults.ExplainId),
            responseLanguage: "Spanish");

        Assert.Contains("Write the entire response in Spanish", prompt.Instructions);
        Assert.Contains("labels", prompt.Instructions);
        Assert.Contains("Extracted content:", prompt.Instructions);
    }

    [Fact]
    public void Build_Screenshot_UsesExtractedContentFormat()
    {
        var screenshotContext = new ContextInfo(
            CaptureKind: CaptureKind.Screenshot,
            SelectedText: null,
            AppName: "Acrobat",
            WindowTitle: "Worksheet",
            SurroundingTextBefore: null,
            SurroundingTextAfter: null,
            CaptureMethod: CaptureMethod.Screenshot,
            ContextConfidence: ContextConfidence.SelectionOnly,
            AnchorX: 50,
            AnchorY: 50,
            ImageBytes: [1, 2, 3],
            ImageMimeType: "image/png");

        var prompt = PromptBuilder.Build(screenshotContext, Mode(ReaderModeDefaults.ExplainId));

        Assert.Contains("Extracted content:", prompt.Instructions);
        Assert.Contains("Capture type: screenshot image", prompt.Input);
    }
}
