using System.Windows.Automation;
using System.Windows.Automation.Text;
using Clarify.Windows.Models;

namespace Clarify.Windows.Services;

public sealed class UiaTextCaptureProvider : ITextCaptureProvider
{
    private const int ContextCharacters = 180;

    public string Name => "UIA TextPattern";

    public Task<CapturePayload?> TryCaptureAsync(CaptureRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            var element = AutomationElement.FromHandle(request.ForegroundWindow);
            if (element is null) return Task.FromResult<CapturePayload?>(null);

            if (!TryGetTextPattern(element, out var pattern))
            {
                var focused = AutomationElement.FocusedElement;
                if (focused is null || !TryGetTextPattern(focused, out pattern))
                    return Task.FromResult<CapturePayload?>(null);
            }

            var selection = pattern!.GetSelection();
            if (selection.Length == 0) return Task.FromResult<CapturePayload?>(null);

            var range = selection[0];
            var selectedText = CleanText(range.GetText(-1));
            if (string.IsNullOrWhiteSpace(selectedText))
                return Task.FromResult<CapturePayload?>(null);

            var before = ExtractBefore(range, ContextCharacters);
            var after = ExtractAfter(range, ContextCharacters);
            var confidence = !string.IsNullOrWhiteSpace(before) && !string.IsNullOrWhiteSpace(after)
                ? ContextConfidence.Full
                : ContextConfidence.Partial;

            return Task.FromResult<CapturePayload?>(
                new CapturePayload(
                    SelectedText: selectedText,
                    SurroundingTextBefore: before,
                    SurroundingTextAfter: after,
                    CaptureMethod: CaptureMethod.UiAutomation,
                    ContextConfidence: confidence));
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
            Logger.Warn($"UIA TextPattern capture failed: {ex.Message}");
            return Task.FromResult<CapturePayload?>(null);
        }
    }

    private static bool TryGetTextPattern(AutomationElement element, out TextPattern? pattern)
    {
        pattern = null;
        try
        {
            if (!element.TryGetCurrentPattern(TextPattern.Pattern, out var rawPattern))
                return false;

            pattern = rawPattern as TextPattern;
            return pattern is not null;
        }
        catch
        {
            return false;
        }
    }

    private static string? ExtractBefore(TextPatternRange selection, int characterCount)
    {
        try
        {
            var range = selection.Clone();
            range.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Character, -characterCount);
            range.MoveEndpointByRange(TextPatternRangeEndpoint.End, selection, TextPatternRangeEndpoint.Start);
            return CleanText(range.GetText(-1));
        }
        catch
        {
            return null;
        }
    }

    private static string? ExtractAfter(TextPatternRange selection, int characterCount)
    {
        try
        {
            var range = selection.Clone();
            range.MoveEndpointByRange(TextPatternRangeEndpoint.Start, selection, TextPatternRangeEndpoint.End);
            range.MoveEndpointByUnit(TextPatternRangeEndpoint.End, TextUnit.Character, characterCount);
            return CleanText(range.GetText(-1));
        }
        catch
        {
            return null;
        }
    }

    private static string? CleanText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        return text.Replace("\r", " ").Replace("\n", " ").Trim();
    }
}
