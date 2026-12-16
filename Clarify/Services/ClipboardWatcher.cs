using System.Diagnostics;
using System.Windows.Interop;
using Clarify.Windows.Utilities;

namespace Clarify.Windows.Services;

/// <summary>A copy some app put on the clipboard: which app, when, and the clipboard sequence
/// number it produced (so a later copy is easy to tell apart).</summary>
public sealed record ClipboardCopy(uint Sequence, string AppName, DateTime AtUtc);

/// <summary>Notes which app copied last. Some terminal programs (Claude Code, tmux, terminals set
/// to copy on select) copy a selection the moment it is made and keep no selection the terminal
/// itself knows about, so the copy shortcut Clarify sends finds nothing; this lets the clipboard
/// step use what that app just copied instead.</summary>
public sealed class ClipboardWatcher : IDisposable
{
    private static ClipboardCopy? _lastCopy;
    private HwndSource? _hwndSource;

    public static ClipboardCopy? LastCopy => Volatile.Read(ref _lastCopy);

    public void Start()
    {
        _hwndSource = new HwndSource(new HwndSourceParameters("ClarifyClipboardWindow")
        {
            Width = 0,
            Height = 0,
            WindowStyle = 0x00000000
        });
        _hwndSource.AddHook(WndProc);
        if (!NativeMethods.AddClipboardFormatListener(_hwndSource.Handle))
            Logger.Warn("Could not watch the clipboard; copy-on-select apps may report no selection");
    }

    private static IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WmClipboardUpdate)
            Record();
        return IntPtr.Zero;
    }

    private static void Record()
    {
        // Credit the copy to the app the user is in, not the clipboard's owner window: programs in
        // a terminal copy through the terminal (OSC 52) or through helpers such as clip.exe, and
        // some of those leave no owner at all.
        var appName = CaptureRequestFactory.GetProcessName(NativeMethods.GetForegroundWindow());
        if (appName is null || string.Equals(appName, CurrentProcessName, StringComparison.OrdinalIgnoreCase))
            return;

        Volatile.Write(ref _lastCopy, new ClipboardCopy(NativeMethods.GetClipboardSequenceNumber(), appName, DateTime.UtcNow));
    }

    private static readonly string CurrentProcessName = Process.GetCurrentProcess().ProcessName;

    // Clipboard changes Clarify makes itself (putting the user's clipboard back after a capture).
    // They happen while the user's app is in front, so they must not pass for that app's copies.
    private static readonly uint[] OwnWrites = new uint[8];
    private static int _ownWriteCount;

    /// <summary>Puts text on the clipboard for the user (Copy) and notes it as Clarify's own, so a
    /// later lookup in the app in front can't mistake Clarify's answer for that app's copy.</summary>
    public static void SetText(string text)
    {
        System.Windows.Clipboard.SetText(text);
        NoteOwnWrite();
    }

    public static void NoteOwnWrite()
    {
        var sequence = NativeMethods.GetClipboardSequenceNumber();
        lock (OwnWrites)
            OwnWrites[_ownWriteCount++ % OwnWrites.Length] = sequence;
    }

    public static bool IsOwnWrite(uint sequence)
    {
        lock (OwnWrites)
            return Array.IndexOf(OwnWrites, sequence, 0, Math.Min(_ownWriteCount, OwnWrites.Length)) >= 0;
    }

    public void Dispose()
    {
        if (_hwndSource is null)
            return;

        NativeMethods.RemoveClipboardFormatListener(_hwndSource.Handle);
        _hwndSource.RemoveHook(WndProc);
        _hwndSource.Dispose();
        _hwndSource = null;
    }
}
