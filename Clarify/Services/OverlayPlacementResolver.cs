using Clarify.Windows.Models;
using Clarify.Windows.Utilities;

namespace Clarify.Windows.Services;

public sealed record MonitorWorkArea(
    string MonitorKey,
    double Left,
    double Top,
    double Right,
    double Bottom);

public sealed record OverlayPlacementResult(
    string MonitorKey,
    double Left,
    double Top,
    MonitorWorkArea WorkArea,
    bool UsedSavedPlacement,
    bool OpensAbove = false);

public sealed class OverlayPlacementResolver
{
    private const double HorizontalMargin = 24;
    private const double VerticalMargin = 24;
    private const double AnchorOffsetY = 12;

    public OverlayPlacementResult ResolveForPoint(
        double anchorX,
        double anchorY,
        double overlayWidth,
        double overlayHeight,
        IReadOnlyList<OverlayPlacementState> savedPlacements)
    {
        var workArea = GetMonitorWorkAreaForPoint(anchorX, anchorY);
        var savedPlacement = savedPlacements.FirstOrDefault(state =>
            state.MonitorKey == workArea.MonitorKey &&
            state.IsUserDefined);

        if (savedPlacement is not null)
        {
            var clampedSaved = ClampToWorkArea(workArea, savedPlacement.Left, savedPlacement.Top, overlayWidth, overlayHeight);
            return new OverlayPlacementResult(workArea.MonitorKey, clampedSaved.Left, clampedSaved.Top, workArea, UsedSavedPlacement: true);
        }

        var anchored = ResolveAnchoredPlacement(workArea, anchorX, anchorY, overlayWidth, overlayHeight);
        return new OverlayPlacementResult(workArea.MonitorKey, anchored.Left, anchored.Top, workArea, UsedSavedPlacement: false,
            OpensAbove: anchored.Above);
    }

    /// <summary>Top centre of the monitor under the point, like the Windows search box: used for
    /// quick search when the user prefers that to opening near the mouse.</summary>
    public OverlayPlacementResult ResolveTopCenter(double x, double y, double overlayWidth)
    {
        var workArea = GetMonitorWorkAreaForPoint(x, y);
        var left = workArea.Left + (workArea.Right - workArea.Left - overlayWidth) / 2;
        var top = workArea.Top + (workArea.Bottom - workArea.Top) * 0.15;
        return new OverlayPlacementResult(workArea.MonitorKey, left, top, workArea, UsedSavedPlacement: false);
    }

    public OverlayPlacementResult ResolveForMonitor(
        MonitorWorkArea workArea,
        double overlayWidth,
        double overlayHeight,
        IReadOnlyList<OverlayPlacementState> savedPlacements)
    {
        var savedPlacement = savedPlacements.FirstOrDefault(state =>
            state.MonitorKey == workArea.MonitorKey &&
            state.IsUserDefined);
        if (savedPlacement is not null)
        {
            var clamped = ClampToWorkArea(workArea, savedPlacement.Left, savedPlacement.Top, overlayWidth, overlayHeight);
            return new OverlayPlacementResult(workArea.MonitorKey, clamped.Left, clamped.Top, workArea, UsedSavedPlacement: true);
        }

        var defaultLeft = Math.Max(workArea.Left + HorizontalMargin, workArea.Right - overlayWidth - HorizontalMargin);
        var defaultTop = workArea.Top + VerticalMargin;
        var defaultPlacement = ClampToWorkArea(workArea, defaultLeft, defaultTop, overlayWidth, overlayHeight);
        return new OverlayPlacementResult(workArea.MonitorKey, defaultPlacement.Left, defaultPlacement.Top, workArea, UsedSavedPlacement: false);
    }

    /// <summary>Below the anchor, or above it when the overlay wouldn't fit below. Above means the
    /// overlay's bottom edge belongs near the anchor, so a window shorter than
    /// <paramref name="overlayHeight"/> should keep its bottom there and grow upward.</summary>
    public static (double Left, double Top, bool Above) ResolveAnchoredPlacement(
        MonitorWorkArea workArea,
        double anchorX,
        double anchorY,
        double overlayWidth,
        double overlayHeight)
    {
        var preferredLeft = anchorX - (overlayWidth / 2);
        var preferredTop = anchorY + AnchorOffsetY;
        var preferredBottom = preferredTop + overlayHeight;
        var above = preferredBottom > workArea.Bottom - VerticalMargin;

        if (above)
        {
            preferredTop = anchorY - overlayHeight - AnchorOffsetY;
        }

        var clamped = ClampToWorkArea(workArea, preferredLeft, preferredTop, overlayWidth, overlayHeight);
        return (clamped.Left, clamped.Top, above);
    }

    public MonitorWorkArea GetMonitorWorkAreaForOverlay(double left, double top, double width, double height)
    {
        var centerX = left + Math.Max(width, 1) / 2;
        var centerY = top + Math.Max(height, 1) / 2;
        return GetMonitorWorkAreaForPoint(centerX, centerY);
    }

    public MonitorWorkArea GetMonitorWorkAreaForPoint(double x, double y)
    {
        var pt = new NativeMethods.Point { X = (int)Math.Round(x), Y = (int)Math.Round(y) };
        var monitor = NativeMethods.MonitorFromPoint(pt, NativeMethods.MonitorDefaulttonearest);
        var info = new NativeMethods.MonitorInfoEx
        {
            Size = System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.MonitorInfoEx>()
        };
        NativeMethods.GetMonitorInfo(monitor, ref info);

        var monitorKey = info.DeviceName.TrimEnd('\0');
        if (string.IsNullOrWhiteSpace(monitorKey))
        {
            monitorKey = $"{info.WorkArea.Left},{info.WorkArea.Top},{info.WorkArea.Right},{info.WorkArea.Bottom}";
        }

        return new MonitorWorkArea(
            monitorKey,
            info.WorkArea.Left,
            info.WorkArea.Top,
            info.WorkArea.Right,
            info.WorkArea.Bottom);
    }

    public static (double Left, double Top) ClampToWorkArea(
        MonitorWorkArea workArea,
        double left,
        double top,
        double overlayWidth,
        double overlayHeight)
    {
        var minLeft = workArea.Left + HorizontalMargin;
        var maxLeft = Math.Max(minLeft, workArea.Right - overlayWidth - HorizontalMargin);
        var minTop = workArea.Top + VerticalMargin;
        var maxTop = Math.Max(minTop, workArea.Bottom - overlayHeight - VerticalMargin);

        return (
            Left: Math.Max(minLeft, Math.Min(left, maxLeft)),
            Top: Math.Max(minTop, Math.Min(top, maxTop))
        );
    }
}
