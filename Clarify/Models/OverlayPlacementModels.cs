namespace Clarify.Windows.Models;

public sealed class OverlayPlacementState
{
    public string MonitorKey { get; set; } = string.Empty;
    public double Left { get; set; }
    public double Top { get; set; }
    public bool IsUserDefined { get; set; } = true;
}
