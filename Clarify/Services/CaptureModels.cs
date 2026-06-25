using Clarify.Windows.Models;

namespace Clarify.Windows.Services;

public sealed record CaptureRequest(
    IntPtr ForegroundWindow,
    string? AppName,
    string? WindowTitle,
    double? AnchorX,
    double? AnchorY);

public sealed record CapturePayload(
    string? SelectedText,
    string? SurroundingTextBefore,
    string? SurroundingTextAfter,
    CaptureMethod CaptureMethod,
    ContextConfidence ContextConfidence,
    string? FullText = null,
    CaptureErrorKind FailureKind = CaptureErrorKind.None,
    string? FailureMessage = null,
    bool SelectionBoundarySuspect = false)
{
    public bool HasUsableSelection => !string.IsNullOrWhiteSpace(SelectedText);
}

public interface ITextCaptureProvider
{
    string Name { get; }

    Task<CapturePayload?> TryCaptureAsync(CaptureRequest request, CancellationToken cancellationToken);
}
