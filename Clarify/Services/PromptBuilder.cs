using System.Text;
using System.Text.RegularExpressions;
using Clarify.Windows.Models;

namespace Clarify.Windows.Services;

public static class PromptBuilder
{
    private enum ExplanationIntent
    {
        IdentifierLookup,
        ConceptExplanation
    }

    private static readonly HashSet<string> CodeLikeAppNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Xcode", "Visual Studio Code", "Code", "IntelliJ IDEA", "Android Studio",
        "Nova", "Terminal", "iTerm2",
        // Windows IDEs
        "devenv", "rider64", "notepad++", "WindowsTerminal", "wt",
        "powershell", "cmd", "Code - Insiders", "Fleet"
    };

    private static readonly string[] CodeLikeURLKeywords =
        ["github.com", "gitlab.com", "bitbucket.org"];

    private static readonly string[] CodeLikeTitleKeywords =
    [
        ".swift", ".ts", ".tsx", ".js", ".py", ".kt", ".go", ".java", ".rb",
        ".cs", ".cpp", ".c", ".h", ".rs", ".xaml", ".sln", ".csproj",
        "pull request", "diff", "commit"
    ];

    private static readonly string[] DocsURLKeywords =
        ["docs.", "documentation", "developer.apple.com", "devdocs.io", "mdn", "readthedocs", "wiki"];

    private static readonly Regex CamelCaseRegex = new(@"^[a-z]+(?:[A-Z][a-z0-9]+)+$", RegexOptions.Compiled);
    private static readonly Regex PascalCaseRegex = new(@"^[A-Z][a-z0-9]+(?:[A-Z][a-z0-9]+)+$", RegexOptions.Compiled);

    public static PromptParts Build(ContextInfo context, ReaderMode mode, bool useContext = true, string? responseLanguage = null,
        AnswerLength answerLength = AnswerLength.Normal)
    {
        if (context.CaptureKind == CaptureKind.Screenshot)
            return BuildScreenshot(context, responseLanguage);

        var intent = InferIntent(context);
        var selectedWordCount = WordCount(context.SelectedText);

        var instructions = BuildInstructions(context, mode, intent, useContext, responseLanguage);
        var input = BuildInput(context, mode, intent, useContext);
        var lengthConstraint = AnswerLengthConstraint(answerLength);
        if (lengthConstraint is not null)
            input += "\n\n" + lengthConstraint;

        var maxTokens = ReaderModeDefaults.MaxTokensFor(mode.Length);
        if (selectedWordCount <= 4)
            maxTokens = Math.Min(maxTokens, 96);
        if (answerLength == AnswerLength.Detailed)
            maxTokens *= 2; // room for the fuller answer

        return new PromptParts(instructions, input, maxTokens);
    }

    public static string BuildChatSystemMessage(ContextInfo context, ReaderMode currentMode, bool useContext = true, string? responseLanguage = null)
    {
        var parts = new List<string>
        {
            $"You are Clarify follow-up chat.\nThe current reader mode is {currentMode.Name}.\nAnswer the user's follow-up question directly in the first sentence.\nUse the prior explanation and provided source context.\nIf uncertain, provide your best guess first, then briefly note ambiguity.\nKeep responses concise and practical.\nAlways end with a complete sentence."
        };

        var languageDirective = LanguageDirective(responseLanguage);
        if (languageDirective is not null)
            parts.Add(languageDirective);

        parts.Add($"Source context: {SourceSummary(context)}");
        parts.Add($"Context quality: {ContextQualitySummary(context)}");

        var selectedText = Trimmed(context.SelectedText);
        if (selectedText is not null)
            parts.Add($"Selected text:\n{selectedText}");

        var extracted = Trimmed(context.VisualTranscript) ?? Trimmed(context.VisualSummary);
        if (extracted is not null)
            parts.Add($"Extracted screenshot content:\n{extracted}");

        if (useContext)
        {
            var occurrenceContext = HasAnyContext(context) ? Trimmed(context.SelectedOccurrenceContext) : null; // it repeats the selection: alone, that's no context
            if (occurrenceContext is not null)
                parts.Add($"Selected occurrence context:\n{occurrenceContext}");
            var nearest = HasAnyContext(context) ? NearestContextSnippet(context) : null;
            if (nearest is not null)
                parts.Add($"Nearest context lines:\n{nearest}");
        }

        if (context.IsConversationContext)
            parts.Add("Treat chat-like source context as lower confidence.");

        return string.Join("\n\n", parts);
    }

    private static PromptParts BuildScreenshot(ContextInfo context, string? responseLanguage = null)
    {
        var instructions =
            "You are Clarify, a fast reading assistant.\n\n" +
            "Primary task: explain what is in the screenshot in the simplest everyday words possible.\n\n" +
            "First identify the most important visible formula, text, chart label, diagram label, or object.\n\n" +
            "Return exactly two sections with these labels:\n" +
            "Extracted content: <one short line>\n" +
            "Explanation: <1-2 short sentences>\n\n" +
            "If the screenshot contains readable text or a formula, the extracted content line should transcribe the most important part.\n" +
            "If it is mostly a photo, chart, or diagram without clear text, the extracted content line should be a short detected-content summary instead.\n" +
            "Use plain everyday words. Keep the explanation brief and beginner-friendly. Do not add filler.";

        var languageDirective = LanguageDirective(responseLanguage);
        if (languageDirective is not null)
            // Keep the section labels in English so downstream parsing of "Extracted content:" / "Explanation:" still works.
            instructions += "\n\n" + languageDirective + " Keep the two section labels (\"Extracted content:\" and \"Explanation:\") in English.";

        var input = string.Join(
            "\n\n",
            "Reader action: Explain",
            $"Source: {SourceSummary(context)}",
            "Capture type: screenshot image",
            "Constraint: extracted content must be one short line.",
            "Constraint: explanation must be 1-2 short sentences.",
            "Constraint: if the image is a formula, preserve symbols exactly in the extracted content line.");

        return new PromptParts(instructions, input, 220);
    }

    private static string BuildInstructions(ContextInfo context, ReaderMode mode, ExplanationIntent intent, bool useContext, string? responseLanguage = null)
    {
        var parts = new List<string>
        {
            $"You are Clarify, a fast reading assistant for {AudienceFor(context)} readers.",
            $"Primary task: {mode.Instruction}",
            "Do exactly what the task asks, applied to the user's SELECTED TEXT. Output only what the task asks for — do not add explanations, definitions, notes, or extra sections unless the task explicitly requests them.",
            "Optimize for a fast, precise answer. Shorter is better.",
            "The response must be complete. Never stop mid-sentence."
        };

        var languageDirective = LanguageDirective(responseLanguage);
        if (languageDirective is not null)
            parts.Add(languageDirective);

        if (useContext)
        {
            parts.Insert(3, "Use the surrounding context to interpret the selection correctly. Do NOT shift your answer onto other terms or concepts from the surrounding text, even if they seem more interesting.");
            parts.Insert(4, "Prefer the provided source context over general knowledge. Do not invent facts that are not supported by the selection or nearby context.");
        }
        else
        {
            parts.Insert(3, "Treat the selection on its own; no surrounding context is provided.");
        }

        // Asked to use the context, but the text around the selection couldn't be read (some apps
        // don't expose it). The source's title can still say what kind of text it is (a trading book,
        // a biology paper): use that, without pretending to have seen the sentence.
        if (useContext && context.CaptureKind != CaptureKind.Screenshot && !HasAnyContext(context))
        {
            parts.Add(HasSourceTitle(context)
                ? "The sentence around the selection could not be read; only the source's title is known (see Source). Give the sense most likely in that kind of text, and mention the field briefly inside the meaning (e.g. \"in investing, ...\"), keeping the answer's usual labels and layout. Never say \"in this context\" or imply you have seen the sentence."
                : "No surrounding text could be read, so you don't know how the selection is used here. Never say \"in this context\" or imply you have seen the source. Give its most common meaning; if it has another common sense, add it briefly (e.g. \"also: ...\").");
        }

        if (useContext && intent == ExplanationIntent.IdentifierLookup)
            parts.Add("If the selection looks like an identifier or term, use the nearby context to resolve which one it is.");

        if (SourceLooksCodeLike(context))
            parts.Add("The source looks technical. Preserve technical meaning, but keep the wording readable.");

        if (context.IsConversationContext)
            parts.Add("Conversation context may be noisy. Don't infer project structure from chat snippets.");

        return string.Join("\n\n", parts);
    }

    private static string BuildInput(ContextInfo context, ReaderMode mode, ExplanationIntent intent, bool useContext)
    {
        var parts = new List<string> { $"Reader action: {mode.Name}" };

        // Lead with the target text so the model applies the task to it and can't drift onto a nearby concept.
        if (context.SelectedText is not null)
        {
            var text = context.SelectedText.Trim();
            parts.Add($"SELECTED TEXT (apply the task to this):\n{text}");
            if (WordCount(text) <= 4)
                parts.Add("Constraint: apply the task to this exact term as used here, not to the surrounding passage.");
            else
                // Word-oriented modes ("pronunciation, meaning, example") can otherwise latch onto a
                // single word of a longer selection and explain only that.
                parts.Add("Constraint: the selection is a phrase or passage, not a single term. Apply the task to all of it; do not pick out one word from it to explain.");
        }

        if (intent == ExplanationIntent.IdentifierLookup)
            parts.Add("Note: the selection looks like an identifier or term.");
        parts.Add($"Source: {SourceSummary(context)}");

        if (useContext)
        {
            parts.Add($"Context quality: {ContextQualitySummary(context)}");

            var occurrenceContext = HasAnyContext(context) ? Trimmed(context.SelectedOccurrenceContext) : null; // it repeats the selection: alone, that's no context
            if (occurrenceContext is not null)
                parts.Add($"Surrounding context (only to interpret the selection — do not act on it):\n{occurrenceContext}");

            var nearest = HasAnyContext(context) ? NearestContextSnippet(context) : null;
            if (nearest is not null)
                parts.Add($"Nearby context lines (only to interpret the selection):\n{nearest}");
        }

        parts.AddRange(ModeConstraints(mode));

        return string.Join("\n\n", parts);
    }

    private static ExplanationIntent InferIntent(ContextInfo context)
    {
        var selected = (context.SelectedText ?? "").Trim();
        if (LooksLikeIdentifier(selected))
            return ExplanationIntent.IdentifierLookup;

        if (SourceLooksCodeLike(context))
        {
            var wordCount = selected.Split((char[])[' ', '\t'], StringSplitOptions.RemoveEmptyEntries).Length;
            if (wordCount <= 6)
                return ExplanationIntent.IdentifierLookup;
        }

        return ExplanationIntent.ConceptExplanation;
    }

    private static bool SourceLooksCodeLike(ContextInfo context)
    {
        if (context.AppName is not null && CodeLikeAppNames.Contains(context.AppName))
            return true;

        var title = (context.WindowTitle ?? "").ToLowerInvariant();
        if (CodeLikeTitleKeywords.Any(k => title.Contains(k)))
            return true;

        var sourceUrl = (context.SourceUrl ?? "").ToLowerInvariant();
        if (CodeLikeURLKeywords.Any(k => sourceUrl.Contains(k)))
            return true;

        return false;
    }

    private static bool LooksLikeIdentifier(string text)
    {
        if (string.IsNullOrEmpty(text) || text.Any(char.IsWhiteSpace))
            return false;
        if (text.Contains('`') || text.Contains("::") || text.Contains("()") || text.Contains('.'))
            return true;
        if (text.Contains('_'))
            return true;
        if (CamelCaseRegex.IsMatch(text))
            return true;
        if (PascalCaseRegex.IsMatch(text))
            return true;
        return false;
    }

    private static string SourceSummary(ContextInfo context)
    {
        var segments = new List<string>();
        var app = Trimmed(context.AppName);
        if (app is not null) segments.Add(app);
        var title = Trimmed(context.SourceHint ?? context.WindowTitle);
        if (title is not null) segments.Add($"title: {title}");
        var url = Trimmed(context.SourceUrl);
        if (url is not null) segments.Add($"url: {url}");
        return segments.Count == 0 ? "unknown" : string.Join(" | ", segments);
    }

    /// <summary>Whether the source has a title that says something about the text (a document's
    /// name, not just the app's).</summary>
    public static bool HasSourceTitle(ContextInfo context)
    {
        var title = Trimmed(context.SourceHint ?? context.WindowTitle);
        return title is not null && !string.Equals(title, Trimmed(context.AppName), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Whether any text around the selection was captured (the "occurrence" and "lines"
    /// views include the selection itself, so they never count on their own).</summary>
    public static bool HasAnyContext(ContextInfo context) =>
        Trimmed(context.SurroundingTextBefore) is not null ||
        Trimmed(context.SurroundingTextAfter) is not null;

    private static string ContextQualitySummary(ContextInfo context)
    {
        if (context.IsConversationContext)
            return "conversation context excluded by default";
        if (context.ContextConfidence == ContextConfidence.Full)
            return "full selection context available";
        if (!HasAnyContext(context))
            return HasSourceTitle(context) ? "only the source title; the sentence around the selection was not read" : "no nearby context";
        if (Trimmed(context.SelectedOccurrenceContext) is not null)
            return "selected occurrence available";
        if (Trimmed(context.SurroundingLines) is not null)
            return "nearby lines available";
        return "no nearby context";
    }

    private static string? NearestContextSnippet(ContextInfo context)
    {
        var surrounding = Trimmed(context.SurroundingLines);
        if (surrounding is null) return null;
        var lines = surrounding.Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.Length > 0)
            .Take(2)
            .ToArray();
        return lines.Length == 0 ? null : string.Join("\n", lines);
    }

    private static string AudienceFor(ContextInfo context) =>
        SourceLooksCodeLike(context) ? "mixed" : "everyday";

    private static IEnumerable<string> ModeConstraints(ReaderMode mode)
    {
        yield return "Constraint: use plain, everyday words.";

        if (mode.Constraints is { Count: > 0 })
        {
            foreach (var constraint in mode.Constraints)
            {
                var trimmed = constraint?.Trim();
                if (!string.IsNullOrEmpty(trimmed))
                    yield return $"Constraint: {trimmed}";
            }
        }
        else
        {
            yield return $"Constraint: {ReaderModeDefaults.LengthConstraint(mode.Length)}";
        }

        yield return "Constraint: end with a complete sentence, not a fragment.";
    }

    /// <summary>The reader's answer-length preference, as a constraint (none for Normal).</summary>
    private static string? AnswerLengthConstraint(AnswerLength length) => length switch
    {
        AnswerLength.Short => "Constraint: the reader prefers very short answers. Use the fewest words that still answer it; drop anything optional.",
        AnswerLength.Detailed => "Constraint: the reader prefers more detail. You may write about twice as much as usual: a fuller explanation, or one more example. Stay clear and plain.",
        _ => null
    };

    /// <summary>A strong "answer in this language" directive, or null for Auto (mirror the source).</summary>
    private static string? LanguageDirective(string? responseLanguage)
    {
        if (ResponseLanguages.IsAuto(responseLanguage))
            return null;

        var language = responseLanguage!.Trim();
        return $"Write the entire response in {language}, regardless of the language of the selected text. " +
               "Only code, technical identifiers, and proper names may stay in their original form.";
    }

    /// <summary>A word or short phrase (at most four words and 40 characters): the kind of selection
    /// whose meaning depends on the text around it.</summary>
    public static bool IsShortSelection(string? text)
    {
        var trimmed = text?.Trim() ?? string.Empty;
        return trimmed.Length is > 0 and <= 40 && WordCount(trimmed) <= 4;
    }

    private static int WordCount(string? text) => (text ?? string.Empty)
        .Split((char[])[' ', '\t', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries)
        .Length;

    private static string? Trimmed(string? text)
    {
        if (text is null) return null;
        var value = text.Trim();
        return value.Length == 0 ? null : value;
    }
}
