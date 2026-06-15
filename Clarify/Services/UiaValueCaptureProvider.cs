using System.Windows.Automation;
using Clarify.Windows.Models;

namespace Clarify.Windows.Services;

public sealed class UiaValueCaptureProvider : ITextCaptureProvider
{
    public string Name => "UIA ValuePattern";

    public Task<CapturePayload?> TryCaptureAsync(CaptureRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            var element = AutomationElement.FocusedElement ?? AutomationElement.FromHandle(request.ForegroundWindow);
            if (element is null) return Task.FromResult<CapturePayload?>(null);

            if (!element.TryGetCurrentPattern(ValuePattern.Pattern, out var rawPattern) ||
                rawPattern is not ValuePattern valuePattern)
            {
                return Task.FromResult<CapturePayload?>(null);
            }

            var fullText = CleanText(valuePattern.Current.Value);
            if (string.IsNullOrWhiteSpace(fullText))
                return Task.FromResult<CapturePayload?>(null);

            return Task.FromResult<CapturePayload?>(
                new CapturePayload(
                    SelectedText: null,
                    SurroundingTextBefore: null,
                    SurroundingTextAfter: null,
                    CaptureMethod: CaptureMethod.UiAutomation,
                    ContextConfidence: ContextConfidence.Partial,
                    FullText: fullText));
        }
        catch (ElementNotAvailableException)
        {
            return Task.FromResult<CapturePayload?>(null);
        }
        catch (InvalidOperationException)
        {
            return Task.FromResult<CapturePayload?>(null);
        }
        catch (Exception ex)
        {
            Logger.Warn($"UIA ValuePattern capture failed: {ex.Message}");
            return Task.FromResult<CapturePayload?>(null);
        }
    }

    private static string? CleanText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        return text.Replace("\r", " ").Replace("\n", " ").Trim();
    }
}
