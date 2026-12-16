using System.Text.RegularExpressions;

namespace Clarify.Windows.Utilities;

/// <summary>A run of answer text: regular, bold, italic, or code.</summary>
public sealed record AnswerSpan(string Text, bool Bold = false, bool Italic = false, bool Code = false);

/// <summary>One line of a formatted answer. <see cref="SpaceBefore"/> puts an even gap above it
/// (a new section); <see cref="IsBullet"/> draws it as a list item.</summary>
public sealed record AnswerParagraph(IReadOnlyList<AnswerSpan> Spans, bool SpaceBefore, bool IsBullet = false, bool IsMuted = false)
{
    public string PlainText => string.Concat(Spans.Select(s => s.Text));
}

/// <summary>A formatted answer. <see cref="Pronunciation"/> is set when the answer opened with a
/// pronunciation line that was lifted out, so it can be shown next to the word instead.</summary>
public sealed record FormattedAnswer(IReadOnlyList<AnswerParagraph> Paragraphs, string? Pronunciation);

/// <summary>Turns the model's plain-text answer into tidy paragraphs: "Label: text" lines get a
/// bold label and an even gap above them, light markdown (**bold**, # headings, - bullets) is
/// rendered instead of shown as symbols, and runs of blank lines collapse to one gap. Pure, so it
/// can be tested without WPF.</summary>
public static class AnswerFormatter
{
    private const int MaxLabelWords = 3;
    private const int MaxLabelLength = 30;

    // "Meaning: ...", "Example:", "意思：..." — a short label at the start of a line, then a colon.
    // A Latin colon must be followed by whitespace or end the line, so "https://" and "10:30" never match.
    private static readonly Regex LabelRegex = new(
        @"^(?<label>\p{L}[\p{L}\p{M}\p{Nd}'’ \-]*?)\s*(?<colon>:(?=\s|$)|：)\s*(?<rest>.*)$",
        RegexOptions.Compiled);

    // "**Meaning:** text" / "**Meaning**: text" — bold markers around a label.
    private static readonly Regex BoldLabelRegex = new(
        @"^\*\*(?<label>[^*\n]{1,40}?)\s*(?<colon>[:：])?\*\*\s*(?<colon2>[:：])?",
        RegexOptions.Compiled);

    private static readonly Regex HeadingRegex = new(@"^#{1,6}\s+(?<text>.+)$", RegexOptions.Compiled);
    private static readonly Regex BulletRegex = new(@"^[-*•]\s+(?<text>.+)$", RegexOptions.Compiled);

    // A pronunciation on its own: "/əˈbɪləti/", "[ˈæb]", or a few of them ("/a/ (US), /b/ (UK)").
    private static readonly Regex PronunciationRegex = new(
        @"^[/\[][^\n]{1,80}[/\]](?:\s*\([^()\n]{1,20}\))?(?:\s*[,;]\s*[/\[][^\n]{1,80}[/\]](?:\s*\([^()\n]{1,20}\))?)*$",
        RegexOptions.Compiled);

    // The word then its pronunciation: "refractory → /rɪˈfræk.tər.i/" (also "->", "—", "–").
    private static readonly Regex HeadwordPronunciationRegex = new(
        @"^[^/\[\n:]{1,60}?\s*(?:→|->|—|–)\s*(?<p>[/\[].+)$",
        RegexOptions.Compiled);

    public static FormattedAnswer Format(string? text, bool liftPronunciation = false)
    {
        var paragraphs = new List<AnswerParagraph>();
        string? pronunciation = null;
        if (string.IsNullOrEmpty(text))
            return new FormattedAnswer(paragraphs, null);

        var pendingGap = false;
        foreach (var rawLine in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0)
            {
                pendingGap = paragraphs.Count > 0;
                continue;
            }

            var first = paragraphs.Count == 0;
            var gap = !first && pendingGap;
            pendingGap = false;

            // "word → /ipa/" up front: the word is already in the lookup field; keep the sound.
            if (liftPronunciation && first && pronunciation is null &&
                HeadwordPronunciationRegex.Match(line) is { Success: true } headword &&
                IsPronunciation(headword.Groups["p"].Value))
            {
                pronunciation = headword.Groups["p"].Value.Trim();
                continue;
            }

            var heading = HeadingRegex.Match(line);
            if (heading.Success)
            {
                paragraphs.Add(new AnswerParagraph([new AnswerSpan(StripBold(heading.Groups["text"].Value), Bold: true)], !first));
                continue;
            }

            var bullet = BulletRegex.Match(line);
            if (bullet.Success && !line.StartsWith("**", StringComparison.Ordinal))
            {
                paragraphs.Add(new AnswerParagraph(ParseInline(bullet.Groups["text"].Value), gap, IsBullet: true));
                continue;
            }

            line = NormalizeBoldLabel(line);
            var label = MatchLabel(line);
            if (label is { } found)
            {
                if (IsPronunciation(found.Rest))
                {
                    if (liftPronunciation && first && pronunciation is null)
                    {
                        pronunciation = found.Rest;
                        continue;
                    }

                    paragraphs.Add(new AnswerParagraph(
                        [new AnswerSpan(found.Label + found.Colon, Bold: true), new AnswerSpan(Separator(found.Colon) + found.Rest)],
                        !first, IsMuted: true));
                    continue;
                }

                var spans = new List<AnswerSpan> { new(found.Label + found.Colon, Bold: true) };
                if (found.Rest.Length > 0)
                {
                    spans.Add(new AnswerSpan(Separator(found.Colon)));
                    spans.AddRange(ParseInline(found.Rest));
                }

                paragraphs.Add(new AnswerParagraph(spans, !first));
                continue;
            }

            if (IsPronunciation(line))
            {
                if (liftPronunciation && first && pronunciation is null)
                {
                    pronunciation = line;
                    continue;
                }

                paragraphs.Add(new AnswerParagraph([new AnswerSpan(line)], gap, IsMuted: true));
                continue;
            }

            paragraphs.Add(new AnswerParagraph(ParseInline(line), gap));
        }

        return new FormattedAnswer(paragraphs, pronunciation);
    }

    private sealed record LabelMatch(string Label, string Colon, string Rest);

    private static string Separator(string colon) => colon == "：" ? string.Empty : " ";

    private static bool IsPronunciation(string text) => PronunciationRegex.IsMatch(text.Trim());

    private static LabelMatch? MatchLabel(string line)
    {
        var match = LabelRegex.Match(line);
        if (!match.Success)
            return null;

        var label = match.Groups["label"].Value.Trim();
        if (label.Length == 0 || label.Length > MaxLabelLength)
            return null;
        if (label.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length > MaxLabelWords)
            return null;
        // One-word labels are short ("Meaning", "意思"); a long run before a colon is a sentence.
        if (!label.Contains(' ') && label.Length > (label.Any(c => c >= '⺀') ? 8 : 16))
            return null;

        return new LabelMatch(label, match.Groups["colon"].Value, match.Groups["rest"].Value.Trim());
    }

    /// <summary>"**Meaning:** text" and "**Meaning**: text" become "Meaning: text", so the label
    /// rule handles them the same way as an unmarked label.</summary>
    private static string NormalizeBoldLabel(string line)
    {
        var match = BoldLabelRegex.Match(line);
        if (!match.Success)
            return line;

        var colon = match.Groups["colon"].Success ? match.Groups["colon"].Value
            : match.Groups["colon2"].Success ? match.Groups["colon2"].Value
            : null;
        if (colon is null)
            return line; // "**bold** text" with no label colon: left to the inline parser.

        var rest = line[match.Length..].TrimStart();
        return match.Groups["label"].Value.Trim() + colon + (rest.Length > 0 ? " " + rest : string.Empty);
    }

    // **bold**, *italic* (not touching a word character, so "2*3*4" stays as it is), `code`.
    private static readonly Regex InlineRegex = new(
        @"\*\*(?<bold>.+?)\*\*|(?<![\w*])\*(?<italic>[^\s*](?:[^*\n]*?[^\s*])?)\*(?![\w*])|`(?<code>[^`\n]+)`",
        RegexOptions.Compiled);

    /// <summary>Turns **bold**, *italic* and `code` markers into styled spans. An unmatched "**"
    /// (common while an answer is still streaming in) is dropped rather than shown.</summary>
    public static IReadOnlyList<AnswerSpan> ParseInline(string text)
    {
        var spans = new List<AnswerSpan>();
        var position = 0;
        foreach (Match match in InlineRegex.Matches(text))
        {
            AddPlain(spans, text[position..match.Index]);
            if (match.Groups["bold"].Success)
                spans.Add(new AnswerSpan(match.Groups["bold"].Value, Bold: true));
            else if (match.Groups["italic"].Success)
                spans.Add(new AnswerSpan(match.Groups["italic"].Value, Italic: true));
            else
                spans.Add(new AnswerSpan(match.Groups["code"].Value, Code: true));
            position = match.Index + match.Length;
        }

        AddPlain(spans, text[position..]);
        return spans.Count == 0 ? [new AnswerSpan(string.Empty)] : spans;
    }

    private static void AddPlain(List<AnswerSpan> spans, string text)
    {
        text = text.Replace("**", string.Empty);
        if (text.Length > 0)
            spans.Add(new AnswerSpan(text));
    }

    private static string StripBold(string text) => text.Replace("**", string.Empty);
}
