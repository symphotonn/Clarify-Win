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
        // Clarify's own writes (restoring the user's clipboard) open the clipboard without an
        // owner window, so they are never mistaken for a copy made in the app the user is in.
        var owner = NativeMethods.GetClipboardOwner();
        if (owner == IntPtr.Zero)
            return;

        var appName = CaptureRequestFactory.GetProcessName(owner);
        if (appName is null || string.Equals(appName, Process.GetCurrentProcess().ProcessName, StringComparison.OrdinalIgnoreCase))
            return;

        Volatile.Write(ref _lastCopy, new ClipboardCopy(NativeMethods.GetClipboardSequenceNumber(), appName, DateTime.UtcNow));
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
