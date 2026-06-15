using System.Runtime.InteropServices;
using Clarify.Windows.Models;
using Clarify.Windows.Utilities;

namespace Clarify.Windows.Services;

public sealed class ClipboardCaptureProvider : ITextCaptureProvider
{
    public string Name => "Clipboard";

    public async Task<CapturePayload?> TryCaptureAsync(CaptureRequest request, CancellationToken cancellationToken)
    {
        var originalClipboard = TryGetClipboardText(out var originalCouldOpen);
        var originalSequence = NativeMethods.GetClipboardSequenceNumber();
        if (!originalCouldOpen)
        {
            return new CapturePayload(
                SelectedText: null,
                SurroundingTextBefore: null,
                SurroundingTextAfter: null,
                CaptureMethod: CaptureMethod.Clipboard,
                ContextConfidence: ContextConfidence.SelectionOnly,
                FailureKind: CaptureErrorKind.ClipboardLocked,
                FailureMessage: "Clipboard is in use by another app. Close any clipboard managers and try again.");
        }

        SendCtrlC();

        string? capturedText = null;
        var couldOpen = false;
        var clipboardUpdated = false;

        for (var attempt = 0; attempt < 5; attempt++)
        {
            await Task.Delay(attempt == 0 ? 120 : 45, cancellationToken);
            capturedText = TryGetClipboardText(out couldOpen);
            clipboardUpdated = NativeMethods.GetClipboardSequenceNumber() != originalSequence;

            if (!couldOpen)
                continue;

            if (SelectionLooksFresh(originalClipboard, capturedText, clipboardUpdated))
                break;
        }

        if (!couldOpen)
        {
            return new CapturePayload(
                SelectedText: null,
                SurroundingTextBefore: null,
                SurroundingTextAfter: null,
                CaptureMethod: CaptureMethod.Clipboard,
                ContextConfidence: ContextConfidence.SelectionOnly,
                FailureKind: CaptureErrorKind.ClipboardLocked,
                FailureMessage: "Clipboard is in use by another app. Close any clipboard managers and try again.");
        }

        TryRestoreClipboard(originalClipboard, capturedText);

        if (!SelectionLooksFresh(originalClipboard, capturedText, clipboardUpdated))
        {
            return new CapturePayload(
                SelectedText: null,
                SurroundingTextBefore: null,
                SurroundingTextAfter: null,
                CaptureMethod: CaptureMethod.Clipboard,
                ContextConfidence: ContextConfidence.SelectionOnly,
                FailureKind: CaptureErrorKind.NoSelection,
                FailureMessage: "Highlight some text, then press the hotkey again.");
        }

        return new CapturePayload(
            SelectedText: capturedText!.Trim(),
            SurroundingTextBefore: null,
            SurroundingTextAfter: null,
            CaptureMethod: CaptureMethod.Clipboard,
            ContextConfidence: ContextConfidence.SelectionOnly);
    }

    public static bool SelectionLooksFresh(string? originalClipboard, string? capturedText, bool clipboardUpdated = false)
    {
        var captured = Normalize(capturedText);
        if (captured is null) return false;

        var original = Normalize(originalClipboard);
        return clipboardUpdated || original is null || !string.Equals(original, captured, StringComparison.Ordinal);
    }

    private static string? Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        return text.Trim();
    }

    private static void SendCtrlC()
    {
        const byte vkControl = 0x11;
        const byte vkC = 0x43;
        NativeMethods.keybd_event(vkControl, 0, 0, UIntPtr.Zero);
        NativeMethods.keybd_event(vkC, 0, 0, UIntPtr.Zero);
        NativeMethods.keybd_event(vkC, 0, NativeMethods.KeyeventfKeyup, UIntPtr.Zero);
        NativeMethods.keybd_event(vkControl, 0, NativeMethods.KeyeventfKeyup, UIntPtr.Zero);
    }

    private static string? TryGetClipboardText(out bool couldOpen)
    {
        couldOpen = NativeMethods.OpenClipboard(IntPtr.Zero);
        if (!couldOpen) return null;

        try
        {
            if (!NativeMethods.IsClipboardFormatAvailable(NativeMethods.CfUnicodeText))
                return null;

            var handle = NativeMethods.GetClipboardData(NativeMethods.CfUnicodeText);
            if (handle == IntPtr.Zero) return null;

            var ptr = NativeMethods.GlobalLock(handle);
            if (ptr == IntPtr.Zero) return null;

            try
            {
                return Marshal.PtrToStringUni(ptr);
            }
            finally
            {
                NativeMethods.GlobalUnlock(handle);
            }
        }
        finally
        {
            NativeMethods.CloseClipboard();
        }
    }

    private static void TryRestoreClipboard(string? originalClipboard, string? capturedText)
    {
        if (string.IsNullOrWhiteSpace(originalClipboard) || string.Equals(originalClipboard, capturedText, StringComparison.Ordinal))
            return;

        try
        {
            SetClipboardText(originalClipboard);
        }
        catch
        {
            // Best effort only.
        }
    }

    private static void SetClipboardText(string text)
    {
        if (!NativeMethods.OpenClipboard(IntPtr.Zero)) return;
        try
        {
            NativeMethods.EmptyClipboard();
            var bytes = (text.Length + 1) * 2;
            var hGlobal = NativeMethods.GlobalAlloc(NativeMethods.GmemMoveable, (UIntPtr)bytes);
            if (hGlobal == IntPtr.Zero) return;

            var ptr = NativeMethods.GlobalLock(hGlobal);
            if (ptr == IntPtr.Zero) return;

            try
            {
                Marshal.Copy(text.ToCharArray(), 0, ptr, text.Length);
                Marshal.WriteInt16(ptr, text.Length * 2, 0);
            }
            finally
            {
                NativeMethods.GlobalUnlock(hGlobal);
            }

            NativeMethods.SetClipboardData(NativeMethods.CfUnicodeText, hGlobal);
        }
        finally
        {
            NativeMethods.CloseClipboard();
        }
    }
}
