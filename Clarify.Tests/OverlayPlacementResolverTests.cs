using Clarify.Windows.Models;
using Clarify.Windows.Services;
using Xunit;

namespace Clarify.Windows.Tests;

public sealed class OverlayPlacementResolverTests : IDisposable
{
    private readonly string _tempDirectory = Path.Combine(Path.GetTempPath(), "clarify-placement-tests-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void ResolveForPoint_UsesAnchoredPlacement_WhenNoUserPlacementExists()
    {
        var resolver = new OverlayPlacementResolver();

        var placement = resolver.ResolveForMonitor(
            new MonitorWorkArea("MONITOR-A", 0, 0, 1920, 1080),
            380,
            320,
            []);

        Assert.False(placement.UsedSavedPlacement);
        Assert.Equal(1516, placement.Left);
        Assert.Equal(24, placement.Top);
    }

    [Fact]
    public void ResolveForMonitor_UsesStableDefaultPlacement_WhenRequestedDirectly()
    {
        var resolver = new OverlayPlacementResolver();
        var monitor = new MonitorWorkArea("MONITOR-A", 0, 0, 1920, 1080);

        var placement = resolver.ResolveForMonitor(monitor, 380, 320, []);

        Assert.False(placement.UsedSavedPlacement);
        Assert.Equal(1516, placement.Left);
        Assert.Equal(24, placement.Top);
    }

    [Fact]
    public void ResolveForMonitor_ReusesSavedPlacement_OnSameMonitor()
    {
        var resolver = new OverlayPlacementResolver();
        var monitor = new MonitorWorkArea("MONITOR-A", 0, 0, 1920, 1080);

        var placement = resolver.ResolveForMonitor(monitor, 380, 320, [
            new OverlayPlacementState { MonitorKey = "MONITOR-A", Left = 1200, Top = 140, IsUserDefined = true }
        ]);

        Assert.True(placement.UsedSavedPlacement);
        Assert.Equal(1200, placement.Left);
        Assert.Equal(140, placement.Top);
    }

    [Fact]
    public void ResolveForPoint_IgnoresNonUserDefinedPlacement_AndAnchorsNearPoint()
    {
        var resolver = new OverlayPlacementResolver();

        var placement = resolver.ResolveForPoint(
            600,
            300,
            380,
            320,
            [new OverlayPlacementState { MonitorKey = resolver.GetMonitorWorkAreaForPoint(600, 300).MonitorKey, Left = 1200, Top = 140, IsUserDefined = false }]);

        Assert.False(placement.UsedSavedPlacement);
        Assert.Equal(410, placement.Left);
        Assert.Equal(312, placement.Top);
    }

    [Fact]
    public void ClampToWorkArea_KeepsPlacementVisible_AfterMonitorChange()
    {
        var monitor = new MonitorWorkArea("MONITOR-A", 0, 0, 1280, 720);

        var clamped = OverlayPlacementResolver.ClampToWorkArea(monitor, 1100, 600, 380, 320);

        Assert.Equal(876, clamped.Left);
        Assert.Equal(376, clamped.Top);
    }

    [Fact]
    public void AnchoredPlacement_OpensBelowTheSelection_WhenThereIsRoom()
    {
        var monitor = new MonitorWorkArea("MONITOR-A", 0, 0, 1920, 1080);

        var placement = OverlayPlacementResolver.ResolveAnchoredPlacement(monitor, 960, 300, 380, 420);

        Assert.False(placement.Above);
        Assert.Equal(312, placement.Top); // 12 px under the selection
    }

    [Fact]
    public void AnchoredPlacement_OpensAbove_WhenTheMaximumHeightWouldNotFitBelow()
    {
        var monitor = new MonitorWorkArea("MONITOR-A", 0, 0, 1920, 1080);

        var placement = OverlayPlacementResolver.ResolveAnchoredPlacement(monitor, 960, 800, 380, 420);

        Assert.True(placement.Above);
        Assert.Equal(800 - 12, placement.Top + 420); // its bottom edge sits just above the selection
    }

    [Fact]
    public async Task SettingsManager_ResetOverlayPlacements_RemovesSavedPositions()
    {
        Directory.CreateDirectory(_tempDirectory);
        var settings = new SettingsManager(Path.Combine(_tempDirectory, "settings.json"));

        await settings.SaveOverlayPlacementAsync("MONITOR-A", 100, 120);
        Assert.Single(settings.OverlayPlacements);

        await settings.ResetOverlayPlacementsAsync();

        Assert.Empty(settings.OverlayPlacements);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDirectory))
            Directory.Delete(_tempDirectory, recursive: true);
    }
}
