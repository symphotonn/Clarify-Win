using Clarify.Windows.Models;

namespace Clarify.Windows.Services;

public class TextCaptureService
{
    private readonly ITextCaptureProvider _uiaTextProvider;
    private readonly ITextCaptureProvider _uiaValueProvider;
    private readonly ITextCaptureProvider _clipboardProvider;
    private readonly Func<CaptureRequest?>? _requestFactory;
    private readonly CaptureStepMemory _stepMemory = new();

    private const string UiaTextStep = "uia-text";
    private const string UiaValueStep = "uia-value";

    public TextCaptureService()
        : this(new UiaTextCaptureProvider(), new UiaValueCaptureProvider(), new ClipboardCaptureProvider())
    {
    }

    public TextCaptureService(
        ITextCaptureProvider uiaTextProvider,
        ITextCaptureProvider uiaValueProvider,
        ITextCaptureProvider clipboardProvider,
        Func<CaptureRequest?>? requestFactory = null)
    {
        _uiaTextProvider = uiaTextProvider;
        _uiaValueProvider = uiaValueProvider;
        _clipboardProvider = clipboardProvider;
        _requestFactory = requestFactory;
    }

    public virtual async Task<ContextInfo> CaptureAsync(CancellationToken cancellationToken)
    {
        var request = CreateCaptureRequest();

        if (request.ForegroundWindow == IntPtr.Zero)
        {
            return ContextInfo.EmptyError(
                request.AppName,
                request.WindowTitle,
                request.AnchorX,
                request.AnchorY,
                CaptureErrorKind.Unsupported,
                "Clarify could not access the current window.");
        }

        // Per-step timings go to the log, to see which step makes a slow app slow.
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var tryUiaText = _stepMemory.ShouldTry(request.AppName, UiaTextStep);
        var uiaSelection = tryUiaText ? await _uiaTextProvider.TryCaptureAsync(request, cancellationToken) : null;
        var uiaMs = clock.ElapsedMilliseconds;
        if (uiaSelection?.HasUsableSelection == true)
        {
            if (tryUiaText)
                _stepMemory.Record(request.AppName, UiaTextStep, worked: true);
            uiaSelection = await ReconcileSuspectSelectionAsync(request, uiaSelection, cancellationToken);
            Logger.Info($"Capture succeeded via {_uiaTextProvider.Name} ({uiaMs} ms; total {clock.ElapsedMilliseconds} ms)");
            return BuildContextInfo(request, uiaSelection);
        }

        var tryUiaValue = _stepMemory.ShouldTry(request.AppName, UiaValueStep);
        var uiaValueContext = tryUiaValue ? await _uiaValueProvider.TryCaptureAsync(request, cancellationToken) : null;
        var valueMs = clock.ElapsedMilliseconds - uiaMs;
        var clipboardSelection = await _clipboardProvider.TryCaptureAsync(request, cancellationToken);
        var clipboardMs = clock.ElapsedMilliseconds - uiaMs - valueMs;

        if (clipboardSelection?.HasUsableSelection == true)
        {
            var merged = MergeWithValueContext(clipboardSelection, uiaValueContext);
            // A step only missed if there was a selection for it to find: a press with nothing
            // selected says nothing about whether UI Automation works in this app.
            if (tryUiaText)
                _stepMemory.Record(request.AppName, UiaTextStep, worked: false);
            if (tryUiaValue)
                _stepMemory.Record(request.AppName, UiaValueStep, !ReferenceEquals(merged, clipboardSelection));
            Logger.Info($"Capture succeeded via {_clipboardProvider.Name} " +
                $"(UI Automation text {Timing(tryUiaText, uiaMs)}, value {Timing(tryUiaValue, valueMs)}, clipboard {clipboardMs} ms)");
            return BuildContextInfo(request, merged);
        }

        Logger.Info($"No selection found in {request.AppName} " +
            $"(UI Automation text {Timing(tryUiaText, uiaMs)}, value {Timing(tryUiaValue, valueMs)}, clipboard {clipboardMs} ms)");

        if (clipboardSelection?.FailureKind == CaptureErrorKind.ClipboardLocked)
        {
            return ContextInfo.EmptyError(
                request.AppName,
                request.WindowTitle,
                request.AnchorX,
                request.AnchorY,
                CaptureErrorKind.ClipboardLocked,
                clipboardSelection.FailureMessage ?? "Clipboard is in use by another app.");
        }

        if (clipboardSelection?.FailureKind == CaptureErrorKind.NoSelection)
        {
            return ContextInfo.EmptyError(
                request.AppName,
                request.WindowTitle,
                request.AnchorX,
                request.AnchorY,
                CaptureErrorKind.NoSelection,
                clipboardSelection.FailureMessage ?? "No selected text found. Select some text and press the shortcut again, or type it above.");
        }

        var errorKind = uiaValueContext is null && uiaSelection is null
            ? CaptureErrorKind.Unsupported
            : CaptureErrorKind.NoSelection;
        var message = errorKind == CaptureErrorKind.Unsupported
            ? "This app does not expose readable text selection yet. Try selecting text in another app."
            : "No selected text found. Select some text and press the shortcut again, or type it above.";

        return ContextInfo.EmptyError(request.AppName, request.WindowTitle, request.AnchorX, request.AnchorY, errorKind, message);
    }

    /// <summary>When the UIA selection looks misaligned (starts or ends mid-word — the signature of
    /// providers that report a selection range offset by a character), cross-check it against the
    /// clipboard, which reflects exactly what the user highlighted. If the clipboard text differs,
    /// trust it for the selected token while keeping the UIA surrounding context.</summary>
    private async Task<CapturePayload> ReconcileSuspectSelectionAsync(
        CaptureRequest request, CapturePayload uiaSelection, CancellationToken cancellationToken)
    {
        if (!uiaSelection.SelectionBoundarySuspect)
            return uiaSelection;

        var clipboard = await _clipboardProvider.TryCaptureAsync(request, cancellationToken);
        if (clipboard?.HasUsableSelection != true)
            return uiaSelection;

        var uiaText = uiaSelection.SelectedText!.Trim();
        var clipboardText = clipboard.SelectedText!.Trim();
        if (string.Equals(uiaText, clipboardText, StringComparison.Ordinal))
            return uiaSelection;

        Logger.Info("UIA selection looked misaligned (mid-word boundary); using clipboard selection text instead.");
        return uiaSelection with { SelectedText = clipboardText };
    }

    private static string Timing(bool tried, long ms) => tried ? $"{ms} ms" : "skipped";

    private static ContextInfo BuildContextInfo(CaptureRequest request, CapturePayload payload) =>
        new(
            CaptureKind: CaptureKind.TextSelection,
            SelectedText: payload.SelectedText,
            AppName: request.AppName,
            WindowTitle: request.WindowTitle,
            SurroundingTextBefore: payload.SurroundingTextBefore,
            SurroundingTextAfter: payload.SurroundingTextAfter,
            CaptureMethod: payload.CaptureMethod,
            ContextConfidence: payload.ContextConfidence,
            AnchorX: request.AnchorX,
            AnchorY: request.AnchorY);

    private static CapturePayload MergeWithValueContext(CapturePayload clipboardSelection, CapturePayload? valueContext)
    {
        if (valueContext is null || string.IsNullOrWhiteSpace(valueContext.FullText) || string.IsNullOrWhiteSpace(clipboardSelection.SelectedText))
            return clipboardSelection;

        var fullText = valueContext.FullText!;
        var selected = clipboardSelection.SelectedText!.Trim();
        var index = fullText.IndexOf(selected, StringComparison.OrdinalIgnoreCase);
        if (index < 0)
            return clipboardSelection;

        var beforeStart = Math.Max(0, index - 180);
        var before = fullText[beforeStart..index].Trim();
        var afterStart = index + selected.Length;
        var afterLength = Math.Min(180, Math.Max(0, fullText.Length - afterStart));
        var after = afterLength > 0 ? fullText.Substring(afterStart, afterLength).Trim() : null;

        var confidence = !string.IsNullOrWhiteSpace(before) && !string.IsNullOrWhiteSpace(after)
            ? ContextConfidence.Full
            : ContextConfidence.Partial;

        return clipboardSelection with
        {
            SurroundingTextBefore = string.IsNullOrWhiteSpace(before) ? null : before,
            SurroundingTextAfter = string.IsNullOrWhiteSpace(after) ? null : after,
            ContextConfidence = confidence
        };
    }

    private CaptureRequest CreateCaptureRequest()
    {
        var request = _requestFactory?.Invoke();
        if (request is not null)
            return request;

        return CaptureRequestFactory.CreateForegroundRequest();
    }
}
