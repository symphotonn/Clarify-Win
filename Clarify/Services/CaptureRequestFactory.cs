using System.Diagnostics;
using System.Text;
using Clarify.Windows.Utilities;

namespace Clarify.Windows.Services;

public static class CaptureRequestFactory
{
    public static CaptureRequest CreateForegroundRequest()
    {
        var foregroundWindow = NativeMethods.GetForegroundWindow();
        var windowTitle = GetWindowTitle(foregroundWindow);
        var appName = GetProcessName(foregroundWindow);
        NativeMethods.GetCursorPos(out var cursorPos);
        return new CaptureRequest(foregroundWindow, appName, windowTitle, cursorPos.X, cursorPos.Y);
    }

    private static string? GetWindowTitle(IntPtr hwnd)
    {
        var builder = new StringBuilder(512);
        var count = NativeMethods.GetWindowText(hwnd, builder, builder.Capacity);
        return count > 0 ? builder.ToString() : null;
    }

    internal static string? GetProcessName(IntPtr hwnd)
    {
        NativeMethods.GetWindowThreadProcessId(hwnd, out var processId);
        if (processId == 0)
            return null;

        try
        {
            return Process.GetProcessById((int)processId).ProcessName;
        }
        catch
        {
            return null;
        }
    }
}
