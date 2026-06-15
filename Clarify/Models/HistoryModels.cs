namespace Clarify.Windows.Models;

public sealed class HistoryEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.UtcNow;
    public string ModeName { get; set; } = "Explain";
    public CaptureKind CaptureKind { get; set; } = CaptureKind.TextSelection;
    public string? AppName { get; set; }
    public string? WindowTitle { get; set; }
    public CaptureMethod CaptureMethod { get; set; } = CaptureMethod.Unknown;
    public ContextConfidence ContextConfidence { get; set; } = ContextConfidence.SelectionOnly;
    public string SelectedText { get; set; } = string.Empty;
    public string? SurroundingTextBefore { get; set; }
    public string? SurroundingTextAfter { get; set; }
    public string? VisualTranscript { get; set; }
    public string? VisualSummary { get; set; }
    public string ResponseText { get; set; } = string.Empty;

    public string SelectedPreview => BuildPreview(
        CaptureKind == CaptureKind.Screenshot
            ? VisualTranscript ?? VisualSummary
            : SelectedText,
        120);

    public string ResponsePreview => BuildPreview(ResponseText, 180);

    public string SourceLabel
    {
        get
        {
            var title = string.IsNullOrWhiteSpace(WindowTitle) ? null : WindowTitle!.Trim();
            var app = string.IsNullOrWhiteSpace(AppName) ? "Unknown app" : AppName!.Trim();
            return title is null ? app : $"{app} • {title}";
        }
    }

    private static string BuildPreview(string? text, int limit)
    {
        var normalized = (text ?? string.Empty).Replace('\n', ' ').Replace('\r', ' ').Trim();
        if (normalized.Length <= limit) return normalized;
        return normalized[..limit].TrimEnd() + "...";
    }
}
