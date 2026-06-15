using Clarify.Windows.Models;

namespace Clarify.Windows.Services;

public class TextCaptureService
{
    private readonly ITextCaptureProvider _uiaTextProvider;
    private readonly ITextCaptureProvider _uiaValueProvider;
    private readonly ITextCaptureProvider _clipboardProvider;
    private readonly Func<CaptureRequest?>? _requestFactory;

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

        var uiaSelection = await _uiaTextProvider.TryCaptureAsync(request, cancellationToken);
        if (uiaSelection?.HasUsableSelection == true)
        {
            Logger.Info($"Capture succeeded via {_uiaTextProvider.Name}");
            return BuildContextInfo(request, uiaSelection);
        }

        var uiaValueContext = await _uiaValueProvider.TryCaptureAsync(request, cancellationToken);
        var clipboardSelection = await _clipboardProvider.TryCaptureAsync(request, cancellationToken);

        if (clipboardSelection?.HasUsableSelection == true)
        {
            var merged = MergeWithValueContext(clipboardSelection, uiaValueContext);
            Logger.Info($"Capture succeeded via {_clipboardProvider.Name}");
            return BuildContextInfo(request, merged);
        }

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
                clipboardSelection.FailureMessage ?? "Highlight some text, then press the hotkey again.");
        }

        var errorKind = uiaValueContext is null && uiaSelection is null
            ? CaptureErrorKind.Unsupported
            : CaptureErrorKind.NoSelection;
        var message = errorKind == CaptureErrorKind.Unsupported
            ? "This app does not expose readable text selection yet. Try selecting text in another app."
            : "Highlight some text, then press the hotkey again.";

        return ContextInfo.EmptyError(request.AppName, request.WindowTitle, request.AnchorX, request.AnchorY, errorKind, message);
    }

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
