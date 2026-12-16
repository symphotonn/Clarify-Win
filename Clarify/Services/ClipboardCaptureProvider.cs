using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Clarify.Windows.Models;
using Clarify.Windows.Utilities;

namespace Clarify.Windows.Services;

public sealed class ClipboardCaptureProvider : ITextCaptureProvider
{
    public string Name => "Clipboard";

    public async Task<CapturePayload?> TryCaptureAsync(CaptureRequest request, CancellationToken cancellationToken)
    {
        var originalClipboard = TryGetClipboardText(out var originalCouldOpen);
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

        // Ctrl+C will overwrite whatever the user had copied (an image, files, formatted text…), so
        // keep a copy of every format to put back afterwards, not just the plain text.
        var snapshot = ClipboardSnapshot.TryCapture();

        // Read after the snapshot: rendering delay-rendered formats must not count as "Ctrl+C worked".
        var originalSequence = NativeMethods.GetClipboardSequenceNumber();

        await WaitForModifierReleaseAsync(cancellationToken);
        var terminal = IsTerminal(request.AppName);
        SendCopyKeystroke(terminal);

        string? capturedText = null;
        var couldOpen = false;
        var clipboardUpdated = false;

        for (var attempt = 0; attempt < 6; attempt++)
        {
            await Task.Delay(attempt == 0 ? 70 : 30, cancellationToken);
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

        if (clipboardUpdated)
        {
            TryRestoreClipboard(snapshot, originalClipboard, capturedText);
            ClipboardWatcher.NoteOwnWrite();
        }

        if (!SelectionLooksFresh(originalClipboard, capturedText, clipboardUpdated)
            && terminal && !clipboardUpdated && Normalize(capturedText) is not null
            && !ClipboardWatcher.IsOwnWrite(originalSequence)
            && IsRecentCopyFrom(ClipboardWatcher.LastCopy, request.AppName, originalSequence, DateTime.UtcNow))
        {
            // The app copied its selection by itself (copy on select) and has none left for the
            // copy shortcut to find: what it just copied is the selection.
            Logger.Info($"Copy in {request.AppName} changed nothing; using the text it copied on select");
            return new CapturePayload(
                SelectedText: capturedText!.Trim(),
                SurroundingTextBefore: null,
                SurroundingTextAfter: null,
                CaptureMethod: CaptureMethod.Clipboard,
                ContextConfidence: ContextConfidence.SelectionOnly);
        }

        if (!SelectionLooksFresh(originalClipboard, capturedText, clipboardUpdated))
        {
            if (terminal)
                Logger.Info(DescribeLastCopy(ClipboardWatcher.LastCopy, originalSequence));
            Logger.Info(clipboardUpdated
                ? $"Copy in {request.AppName} gave no text"
                : $"Copy in {request.AppName} changed nothing on the clipboard (nothing selected, or the app ignored {(terminal ? "Ctrl+Insert" : "Ctrl+C")})");
            return new CapturePayload(
                SelectedText: null,
                SurroundingTextBefore: null,
                SurroundingTextAfter: null,
                CaptureMethod: CaptureMethod.Clipboard,
                ContextConfidence: ContextConfidence.SelectionOnly,
                FailureKind: CaptureErrorKind.NoSelection,
                FailureMessage: "No selected text found. Select some text and press the shortcut again, or type it above.");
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

    /// <summary>How long after an app copies on select its copy still counts as the selection.</summary>
    public static readonly TimeSpan RecentCopyWindow = TimeSpan.FromSeconds(60);

    /// <summary>True when <paramref name="appName"/> made the copy now on the clipboard (nothing
    /// was copied since: the sequence number still matches) within <see cref="RecentCopyWindow"/>.</summary>
    public static bool IsRecentCopyFrom(ClipboardCopy? copy, string? appName, uint clipboardSequence, DateTime nowUtc)
    {
        if (copy is null || appName is null || copy.Sequence != clipboardSequence)
            return false;
        if (!string.Equals(copy.AppName, appName, StringComparison.OrdinalIgnoreCase))
            return false;
        var age = nowUtc - copy.AtUtc;
        return age >= TimeSpan.Zero && age <= RecentCopyWindow;
    }

    private static string DescribeLastCopy(ClipboardCopy? copy, uint clipboardSequence) => copy is null
        ? "No copy seen since Clarify started"
        : $"Last copy: {copy.AppName}, {(DateTime.UtcNow - copy.AtUtc).TotalSeconds:0} s ago, " +
          (copy.Sequence == clipboardSequence ? "still on the clipboard" : "replaced since");

    private static string? Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        return text.Trim();
    }

    // Terminal windows. Ctrl+C there stops the running program when nothing is selected, so they
    // get Ctrl+Insert, the older copy shortcut: it copies a selection and is harmless otherwise.
    private static readonly HashSet<string> Terminals = new(StringComparer.OrdinalIgnoreCase)
    {
        "WindowsTerminal", "OpenConsole", "conhost", "cmd", "powershell", "pwsh",
        "wezterm-gui", "alacritty", "mintty", "kitty", "Hyper", "Tabby", "WaveTerm"
    };

    public static bool IsTerminal(string? appName) => appName is not null && Terminals.Contains(appName);

    private const int VkShift = 0x10, VkAlt = 0x12, VkLeftWin = 0x5B, VkRightWin = 0x5C;

    /// <summary>The shortcut fires while its keys are still down. Sent then, Ctrl+C would reach the
    /// app as Ctrl+Shift+C (developer tools in a browser, a new terminal in VS Code…), so wait a
    /// moment for Shift, Alt and Win to be let go. Ctrl doesn't matter: the copy presses it anyway.</summary>
    private static async Task WaitForModifierReleaseAsync(CancellationToken cancellationToken)
    {
        static bool Down(int vk) => (NativeMethods.GetAsyncKeyState(vk) & 0x8000) != 0;
        static bool AnyHeld() => Down(VkShift) || Down(VkAlt) || Down(VkLeftWin) || Down(VkRightWin);

        var clock = Stopwatch.StartNew();
        while (AnyHeld() && clock.ElapsedMilliseconds < 500)
            await Task.Delay(15, cancellationToken);
        if (AnyHeld())
            Logger.Info("Shortcut keys still held after 500 ms; copying anyway");
    }

    private static void SendCopyKeystroke(bool terminal)
    {
        const byte vkControl = 0x11;
        const byte vkC = 0x43;
        const byte vkInsert = 0x2D;
        const uint extendedKey = 0x0001; // Insert is an extended key; without it, it reads as numpad 0
        var key = terminal ? vkInsert : vkC;
        var flags = terminal ? extendedKey : 0u;
        NativeMethods.keybd_event(vkControl, 0, 0, UIntPtr.Zero);
        NativeMethods.keybd_event(key, 0, flags, UIntPtr.Zero);
        NativeMethods.keybd_event(key, 0, flags | NativeMethods.KeyeventfKeyup, UIntPtr.Zero);
        NativeMethods.keybd_event(vkControl, 0, NativeMethods.KeyeventfKeyup, UIntPtr.Zero);
    }

    /// <summary>The text on the clipboard, or null when there is none. Retries briefly if another
    /// app has the clipboard open.</summary>
    public static string? ReadText()
    {
        for (var attempt = 0; ; attempt++)
        {
            var text = TryGetClipboardText(out var couldOpen);
            if (couldOpen || attempt == 3)
                return text;
            Thread.Sleep(20);
        }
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

    private static void TryRestoreClipboard(ClipboardSnapshot? snapshot, string? originalClipboard, string? capturedText)
    {
        try
        {
            if (snapshot is { IsEmpty: false } && snapshot.TryRestore())
                return;

            // Snapshot unavailable or failed: at least put the original text back.
            if (string.IsNullOrWhiteSpace(originalClipboard) || string.Equals(originalClipboard, capturedText, StringComparison.Ordinal))
                return;

            SetClipboardText(originalClipboard);
        }
        catch (Exception ex)
        {
            // Best effort only.
            Logger.Warn($"Clipboard restore failed: {ex.Message}");
        }
    }

    private static void SetClipboardText(string text)
    {
        if (!NativeMethods.OpenClipboard(IntPtr.Zero)) return;
        try
        {
            NativeMethods.EmptyClipboard();
            var bytes = new byte[(text.Length + 1) * 2];
            Encoding.Unicode.GetBytes(text, 0, text.Length, bytes, 0);
            SetGlobalData(NativeMethods.CfUnicodeText, bytes);
        }
        finally
        {
            NativeMethods.CloseClipboard();
        }
    }

    /// <summary>Copies <paramref name="data"/> into a new global memory block and hands it to the
    /// clipboard (which must already be open). Frees the block if the clipboard refuses it.</summary>
    private static bool SetGlobalData(uint format, byte[] data)
    {
        var hGlobal = NativeMethods.GlobalAlloc(NativeMethods.GmemMoveable, (UIntPtr)Math.Max(data.Length, 1));
        if (hGlobal == IntPtr.Zero) return false;

        var ptr = NativeMethods.GlobalLock(hGlobal);
        if (ptr == IntPtr.Zero)
        {
            NativeMethods.GlobalFree(hGlobal);
            return false;
        }

        try
        {
            Marshal.Copy(data, 0, ptr, data.Length);
        }
        finally
        {
            NativeMethods.GlobalUnlock(hGlobal);
        }

        if (NativeMethods.SetClipboardData(format, hGlobal) == IntPtr.Zero)
        {
            NativeMethods.GlobalFree(hGlobal);
            return false;
        }

        return true;
    }

    /// <summary>A copy of every memory-backed format on the clipboard, so the user's own clipboard
    /// (images, files, rich text, app-specific data) survives the Ctrl+C used for capture.
    /// GDI-handle formats (CF_BITMAP, metafiles, palettes) are skipped: Windows re-synthesizes
    /// CF_BITMAP from CF_DIB, which is kept. Bounded in size and time so a huge or slow-to-render
    /// clipboard (e.g. a large Excel range) can't stall the hotkey; past the budget the remaining
    /// formats are dropped, which still beats losing everything.</summary>
    private sealed class ClipboardSnapshot
    {
        private const long MaxTotalBytes = 64L * 1024 * 1024;
        private static readonly TimeSpan MaxCaptureTime = TimeSpan.FromMilliseconds(250);

        // Registered formats that keep the restored copy out of Windows clipboard history (Win+V)
        // and cloud sync: the original is already there, so restoring it shouldn't add a duplicate.
        private static readonly string[] HistoryExclusionFormats =
        [
            "CanIncludeInClipboardHistory",
            "CanUploadToCloudClipboard"
        ];

        private readonly List<(uint Format, byte[] Data)> _items;

        private ClipboardSnapshot(List<(uint Format, byte[] Data)> items) => _items = items;

        public bool IsEmpty => _items.Count == 0;

        public static ClipboardSnapshot? TryCapture()
        {
            if (!NativeMethods.OpenClipboard(IntPtr.Zero))
                return null;

            var items = new List<(uint Format, byte[] Data)>();
            long totalBytes = 0;
            var stopwatch = Stopwatch.StartNew();

            try
            {
                uint format = 0;
                while ((format = NativeMethods.EnumClipboardFormats(format)) != 0)
                {
                    if (stopwatch.Elapsed > MaxCaptureTime)
                    {
                        Logger.Info($"Clipboard snapshot stopped at time budget ({items.Count} formats kept)");
                        break;
                    }

                    if (!IsMemoryFormat(format))
                        continue;

                    var handle = NativeMethods.GetClipboardData(format);
                    if (handle == IntPtr.Zero)
                        continue;

                    var size = (long)(ulong)NativeMethods.GlobalSize(handle);
                    if (size <= 0 || totalBytes + size > MaxTotalBytes)
                        continue;

                    var ptr = NativeMethods.GlobalLock(handle);
                    if (ptr == IntPtr.Zero)
                        continue;

                    try
                    {
                        var data = new byte[size];
                        Marshal.Copy(ptr, data, 0, (int)size);
                        items.Add((format, data));
                        totalBytes += size;
                    }
                    finally
                    {
                        NativeMethods.GlobalUnlock(handle);
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Warn($"Clipboard snapshot failed: {ex.Message}");
                return null;
            }
            finally
            {
                NativeMethods.CloseClipboard();
            }

            return new ClipboardSnapshot(items);
        }

        public bool TryRestore()
        {
            if (!NativeMethods.OpenClipboard(IntPtr.Zero))
                return false;

            try
            {
                if (!NativeMethods.EmptyClipboard())
                    return false;

                var restored = 0;
                foreach (var (format, data) in _items)
                {
                    if (SetGlobalData(format, data))
                        restored++;
                }

                if (restored == 0)
                    return false;

                foreach (var name in HistoryExclusionFormats)
                {
                    var exclusionFormat = NativeMethods.RegisterClipboardFormat(name);
                    if (exclusionFormat != 0)
                        SetGlobalData(exclusionFormat, BitConverter.GetBytes(0));
                }

                return true;
            }
            finally
            {
                NativeMethods.CloseClipboard();
            }
        }

        /// <summary>True for formats whose data is an HGLOBAL we can copy byte-for-byte.</summary>
        private static bool IsMemoryFormat(uint format) => format switch
        {
            2 or 3 or 9 or 14 => false,           // CF_BITMAP, CF_METAFILEPICT, CF_PALETTE, CF_ENHMETAFILE
            0x80 or 0x82 or 0x83 or 0x8E => false, // owner-display / display-only GDI formats
            >= 0x0200 and <= 0x03FF => false,      // CF_PRIVATE* and CF_GDIOBJ* ranges
            _ => true
        };
    }
}
