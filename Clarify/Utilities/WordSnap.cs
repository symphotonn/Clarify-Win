namespace Clarify.Windows.Utilities;

/// <summary>Widens a text selection to whole words, so a drag that stops a letter short
/// ("victorie") still quotes the word the reader meant ("victories"). Surrounding whitespace is
/// dropped. Scripts written without spaces (Chinese, Japanese, Korean) are left as selected,
/// since a "word" there can't be found by looking for spaces.</summary>
public static class WordSnap
{
    public static (int Start, int Length) Expand(string text, int start, int length)
    {
        if (string.IsNullOrEmpty(text) || length <= 0)
            return (start, Math.Max(0, length));

        start = Math.Clamp(start, 0, text.Length);
        var end = Math.Clamp(start + length, start, text.Length);

        while (start < end && char.IsWhiteSpace(text[start])) start++;
        while (end > start && char.IsWhiteSpace(text[end - 1])) end--;
        if (start == end)
            return (start, 0);

        if (IsWordChar(text[start]))
            while (start > 0 && IsWordChar(text[start - 1])) start--;
        if (IsWordChar(text[end - 1]))
            while (end < text.Length && IsWordChar(text[end])) end++;

        return (start, end - start);
    }

    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) && !IsSpacelessScript(c);

    // CJK ideographs, kana, Hangul and their punctuation/fullwidth forms.
    private static bool IsSpacelessScript(char c) =>
        c is >= '⺀' and <= '鿿' or >= '가' and <= '힯' or >= '豈' and <= '﫿' or >= '＀' and <= '￯';
}
