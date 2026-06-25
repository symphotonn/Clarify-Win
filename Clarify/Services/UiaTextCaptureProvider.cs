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
                    ContextConfidence: confidence,
                    SelectionBoundarySuspect: BoundaryCutsWord(range, selectedText)));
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

    /// <summary>True when the selection appears to start or end in the middle of a word — i.e. the
    /// character immediately outside the selection and the adjacent character inside it are both
    /// word characters with no separator between them. Some UIA providers (e.g. Chromium-based apps)
    /// report a selection range offset by one character; that misalignment shows up here. We use it
    /// to decide whether to cross-check the selection against the clipboard (the true visual
    /// selection) rather than trusting the UIA text.</summary>
    private static bool BoundaryCutsWord(TextPatternRange selection, string selectedText)
    {
        if (selectedText.Length == 0) return false;

        var startCuts = IsWordChar(selectedText[0]) && IsWordChar(AdjacentChar(selection, before: true));
        var endCuts = IsWordChar(selectedText[^1]) && IsWordChar(AdjacentChar(selection, before: false));
        return startCuts || endCuts;
    }

    /// <summary>Reads the single character just before the selection start (before: true) or just
    /// after the selection end. Returns '\0' when there is none or it can't be read.</summary>
    private static char AdjacentChar(TextPatternRange selection, bool before)
    {
        try
        {
            var range = selection.Clone();
            if (before)
            {
                range.MoveEndpointByRange(TextPatternRangeEndpoint.End, selection, TextPatternRangeEndpoint.Start);
                range.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Character, -1);
            }
            else
            {
                range.MoveEndpointByRange(TextPatternRangeEndpoint.Start, selection, TextPatternRangeEndpoint.End);
                range.MoveEndpointByUnit(TextPatternRangeEndpoint.End, TextUnit.Character, 1);
            }

            var text = range.GetText(-1);
            return string.IsNullOrEmpty(text) ? '\0' : text[before ? ^1 : 0];
        }
        catch
        {
            return '\0';
        }
    }

    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c);

    private static string? CleanText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        return text.Replace("\r", " ").Replace("\n", " ").Trim();
    }
}
