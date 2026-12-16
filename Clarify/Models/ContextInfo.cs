namespace Clarify.Windows.Models;

public enum CaptureMethod
{
    Unknown,
    UiAutomation,
    Clipboard,
    Screenshot,

    /// <summary>Copied by the user and explained with the clipboard shortcut: whatever was on the
    /// clipboard, with no surrounding text.</summary>
    Copied,

    /// <summary>Typed by the user (quick search, or an edit unrelated to the captured passage):
    /// there is no surrounding text by design.</summary>
    Typed
}

public enum CaptureKind
{
    TextSelection,
    Screenshot
}

public enum ContextConfidence
{
    SelectionOnly,
    Partial,
    Full
}

public enum CaptureErrorKind
{
    None,
    NoSelection,
    Unsupported,
    ClipboardLocked
}

public sealed record ContextInfo(
    CaptureKind CaptureKind,
    string? SelectedText,
    string? AppName,
    string? WindowTitle,
    string? SurroundingTextBefore,
    string? SurroundingTextAfter,
    CaptureMethod CaptureMethod,
    ContextConfidence ContextConfidence,
    double? AnchorX,
    double? AnchorY,
    CaptureErrorKind CaptureErrorKind = CaptureErrorKind.None,
    string? CaptureError = null,
    string? SourceUrl = null,
    string? SourceHint = null,
    bool IsConversationContext = false,
    byte[]? ImageBytes = null,
    string? ImageMimeType = null,
    string? VisualTranscript = null,
    string? VisualSummary = null)
{
    public bool HasUsableSelection =>
        CaptureKind == CaptureKind.Screenshot
            ? ImageBytes is { Length: > 0 }
            : !string.IsNullOrWhiteSpace(SelectedText);

    public bool HasContextSignal =>
        !string.IsNullOrWhiteSpace(SurroundingTextBefore) ||
        !string.IsNullOrWhiteSpace(SurroundingTextAfter);

    public bool IsPartialContext => ContextConfidence != ContextConfidence.Full;

    public string SourceDisplayName => !string.IsNullOrWhiteSpace(AppName) ? AppName! : "Unknown app";

    public string ContextBadge => $"{SourceDisplayName} • {ContextBadgeDetail}";

    public string ContextBadgeDetail => ContextConfidence switch
    {
        _ when CaptureMethod == CaptureMethod.Screenshot => "Vision",
        _ when CaptureMethod == CaptureMethod.Typed => "Typed",
        _ when CaptureMethod == CaptureMethod.Copied => "Copied",
        ContextConfidence.Full when CaptureMethod == CaptureMethod.UiAutomation => "Full context",
        ContextConfidence.Partial when CaptureMethod == CaptureMethod.UiAutomation => "Partial context",
        ContextConfidence.Full when CaptureMethod == CaptureMethod.Clipboard => "Clipboard + context",
        ContextConfidence.Partial when CaptureMethod == CaptureMethod.Clipboard => "Clipboard fallback",
        _ when CaptureMethod == CaptureMethod.Clipboard => "Selection only",
        _ => "Selection only"
    };

    public string? PreviewText =>
        CaptureKind == CaptureKind.Screenshot
            ? Trimmed(VisualTranscript) ?? Trimmed(VisualSummary)
            : Trimmed(SelectedText);

    public string PreviewLabel =>
        CaptureKind == CaptureKind.Screenshot
            ? "Extracted content"
            : "Selection";

    public string SelectedOccurrenceContext
    {
        get
        {
            var before = Trimmed(SurroundingTextBefore);
            var selected = Trimmed(SelectedText);
            var after = Trimmed(SurroundingTextAfter);

            var parts = new List<string>();
            if (before is not null) parts.Add(before);
            if (selected is not null) parts.Add(selected);
            if (after is not null) parts.Add(after);
            return string.Join(" ", parts);
        }
    }

    public string? SurroundingLines
    {
        get
        {
            if (!HasContextSignal) return null;
            return $"{Trimmed(SurroundingTextBefore)}\n{Trimmed(SelectedText)}\n{Trimmed(SurroundingTextAfter)}".Trim();
        }
    }

    public static ContextInfo EmptyError(
        string? appName,
        string? windowTitle,
        double? anchorX,
        double? anchorY,
        CaptureErrorKind errorKind,
        string message) =>
        new(
            CaptureKind: CaptureKind.TextSelection,
            SelectedText: null,
            AppName: appName,
            WindowTitle: windowTitle,
            SurroundingTextBefore: null,
            SurroundingTextAfter: null,
            CaptureMethod: CaptureMethod.Unknown,
            ContextConfidence: ContextConfidence.SelectionOnly,
            AnchorX: anchorX,
            AnchorY: anchorY,
            CaptureErrorKind: errorKind,
            CaptureError: message);

    private static string? Trimmed(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        return text.Trim();
    }
}
