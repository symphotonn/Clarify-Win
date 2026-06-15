namespace Clarify.Windows.Services;

public enum CompletionFailureReason
{
    Empty,
    MissingTerminalPunctuation,
    DanglingSuffix,
    UnmatchedDelimiter,
    UnmatchedQuote
}

public static class CompletionQualityGate
{
    private static readonly char[] TerminalPunctuation = ['.', '!', '?'];
    private static readonly char[] TrailingClosers = ['"', '\'', '\u2019', ')', ']', '}', '\u201D'];
    private static readonly string[] DanglingSuffixes =
    [
        " a", " an", " the", " to", " of", " for", " with", " in", " on", " by", " at", " from", " as",
        " and", " or", " but", " if", " when", " that", " this", " these", " those",
        " refers to", " means", " is", " are", " was", " were", " because", " since", " unless"
    ];

    public static bool IsComplete(string text) => Reasons(text).Count == 0;

    public static List<CompletionFailureReason> Reasons(string text)
    {
        var sanitized = SanitizeForStructureChecks(text);
        var trimmed = sanitized.Trim();
        if (string.IsNullOrEmpty(trimmed))
            return [CompletionFailureReason.Empty];

        var failures = new List<CompletionFailureReason>();

        if (!HasTerminalSentencePunctuation(trimmed))
            failures.Add(CompletionFailureReason.MissingTerminalPunctuation);
        if (HasDanglingSuffix(trimmed))
            failures.Add(CompletionFailureReason.DanglingSuffix);
        if (HasUnmatchedDelimiters(trimmed))
            failures.Add(CompletionFailureReason.UnmatchedDelimiter);
        if (HasUnmatchedQuotes(trimmed))
            failures.Add(CompletionFailureReason.UnmatchedQuote);

        return failures;
    }

    public static string SanitizeForStructureChecks(string text) => StripFencedCodeBlocks(text);

    private static bool HasTerminalSentencePunctuation(string text)
    {
        var end = text.TrimEnd();
        // Strip trailing closers
        while (end.Length > 0 && TrailingClosers.Contains(end[^1]))
        {
            end = end[..^1].TrimEnd();
        }

        return end.Length > 0 && TerminalPunctuation.Contains(end[^1]);
    }

    private static bool HasDanglingSuffix(string text)
    {
        var lower = text.ToLowerInvariant();
        return DanglingSuffixes.Any(suffix => lower.EndsWith(suffix));
    }

    private static bool HasUnmatchedDelimiters(string text)
    {
        var stack = new Stack<char>();
        var openerForCloser = new Dictionary<char, char>
        {
            { ')', '(' },
            { ']', '[' },
            { '}', '{' }
        };

        foreach (var ch in text)
        {
            switch (ch)
            {
                case '(' or '[' or '{':
                    stack.Push(ch);
                    break;
                case ')' or ']' or '}':
                    if (stack.Count == 0 || stack.Peek() != openerForCloser[ch])
                        return true;
                    stack.Pop();
                    break;
            }
        }

        return stack.Count > 0;
    }

    private static bool HasUnmatchedQuotes(string text)
    {
        int straightDoubleCount = 0;
        bool escaped = false;
        int leftCurlyCount = 0;
        int rightCurlyCount = 0;

        foreach (var ch in text)
        {
            if (escaped)
            {
                escaped = false;
                continue;
            }
            if (ch == '\\')
            {
                escaped = true;
                continue;
            }
            switch (ch)
            {
                case '"':
                    straightDoubleCount++;
                    break;
                case '\u201C': // left curly double quote
                    leftCurlyCount++;
                    break;
                case '\u201D': // right curly double quote
                    rightCurlyCount++;
                    break;
            }
        }

        return straightDoubleCount % 2 != 0 || leftCurlyCount != rightCurlyCount;
    }

    private static string StripFencedCodeBlocks(string text)
    {
        const string fence = "```";
        var output = new System.Text.StringBuilder();
        var remaining = text.AsSpan();

        while (true)
        {
            var startIdx = remaining.IndexOf(fence);
            if (startIdx < 0)
            {
                output.Append(remaining);
                break;
            }

            output.Append(remaining[..startIdx]);
            var afterStart = remaining[(startIdx + fence.Length)..];
            var endIdx = afterStart.IndexOf(fence);
            if (endIdx < 0)
            {
                // Unclosed fence — strip remainder
                break;
            }
            remaining = afterStart[(endIdx + fence.Length)..];
        }

        return output.ToString();
    }
}
