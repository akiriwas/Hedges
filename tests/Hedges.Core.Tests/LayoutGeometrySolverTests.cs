using Hedges.Core.Domain;
using Hedges.Core.Geometry;
using Xunit;

namespace Hedges.Core.Tests;

public sealed class LayoutGeometrySolverTests
{
    [Fact]
    public void SnapContainer_SnapsToEdgeMarginAndRespectsAutoHideTaskbarClearance()
    {
        var monitor = new MonitorWorkArea("mon-left", -1920, 0, 1920, 1080, 1.0, false, AutoHideTaskbarEdge.Bottom);
        var candidate = new MonitorRectDip("mon-left", 5, 7, 300, 220);

        var snapped = LayoutGeometrySolver.SnapContainer(candidate, monitor, [], new SnapOptions(EdgeMarginDip: 12));
        Assert.Equal(12, snapped.OffsetX);
        Assert.Equal(12, snapped.OffsetY);

        // Bottom edge with 0 base margin must still leave >= 2 DIP auto-hide taskbar clearance (NFR-023).
        var bottomCandidate = new MonitorRectDip("mon-left", 50, 860, 300, 220);
        var clamped = LayoutGeometrySolver.SnapContainer(bottomCandidate, monitor, [], new SnapOptions(EdgeMarginDip: 0));
        Assert.True(clamped.Bottom <= monitor.WorkHeightDip - LayoutGeometrySolver.AutoHideTaskbarClearanceDip);
    }

    [Fact]
    public void NegativeVirtualCoordinates_RoundTripCleanly()
    {
        var leftMonitor = new MonitorWorkArea("mon-left", -1920, -240, 1920, 1080, 1.5, false);
        var local = LayoutGeometrySolver.FromVirtualScreenDip(-1800, -140, 320, 240, leftMonitor);

        Assert.Equal(120, local.OffsetX);
        Assert.Equal(100, local.OffsetY);

        var virtualPt = LayoutGeometrySolver.ToVirtualScreenDip(local, leftMonitor);
        Assert.Equal(-1800, virtualPt.X);
        Assert.Equal(-140, virtualPt.Y);
    }

    [Fact]
    public void ResolutionChange_AnchorsToNearestEdgeOrScalesProportionally()
    {
        var old4k = new MonitorWorkArea("primary", 0, 0, 2560, 1440, 1.5, true);
        var new1080 = new MonitorWorkArea("primary", 0, 0, 1920, 1080, 1.0, true);
        var rightAnchored = new MonitorRectDip("primary", 2200, 40, 320, 240); // 40 DIP from right edge

        var anchored = LayoutGeometrySolver.AdaptToResolutionChange(rightAnchored, old4k, new1080, ResolutionScalingMode.PreserveDipAnchor);
        Assert.Equal(1920 - 40 - 320, anchored.OffsetX);
        Assert.Equal(320, anchored.Width);

        var scaled = LayoutGeometrySolver.AdaptToResolutionChange(rightAnchored, old4k, new1080, ResolutionScalingMode.ScaleProportional);
        Assert.Equal(240, scaled.Width);
        Assert.Equal(180, scaled.Height);
    }

    [Fact]
    public void RecoverOffScreenContainer_MovesDisconnectedMonitorContainerToPrimary()
    {
        var primary = new MonitorWorkArea("primary", 0, 0, 1920, 1040, 1.0, true);
        var stranded = new MonitorRectDip("disconnected-hdmi", 100, 100, 300, 220);

        var recovered = LayoutGeometrySolver.RecoverOffScreenContainer(stranded, [primary]);
        Assert.Equal("primary", recovered.MonitorKey);
        Assert.True(recovered.Right <= primary.WorkWidthDip);
    }

    [Fact]
    public void ComputeRolledUpBounds_CollapsesDownwardNearBottomEdge()
    {
        var monitor = new MonitorWorkArea("primary", 0, 0, 1920, 1040, 1.0, true);
        var bottomBox = new MonitorRectDip("primary", 40, 800, 300, 220); // Bottom = 1020 (20 DIP from bottom)

        var rolled = LayoutGeometrySolver.ComputeRolledUpBounds(bottomBox, monitor, headerHeightDip: 34);
        Assert.Equal(34, rolled.Height);
        Assert.Equal(1020 - 34, rolled.OffsetY);
    }

    [Fact]
    public void FindMonitorAtVirtualPixel_DetectsNegativeXSecondaryMonitorDuringDrag()
    {
        var mon1Secondary = new MonitorWorkArea("DISPLAY1", -1920, 0, 1920, 1040, 1.0, false);
        var mon2Primary = new MonitorWorkArea("DISPLAY2", 0, 0, 1920, 1040, 1.0, true);
        var monitors = new[] { mon1Secondary, mon2Primary };

        var hitMon1 = LayoutGeometrySolver.FindMonitorAtVirtualPixel(-600, 300, monitors, mon2Primary);
        var hitMon2 = LayoutGeometrySolver.FindMonitorAtVirtualPixel(400, 300, monitors, mon2Primary);

        Assert.Equal("DISPLAY1", hitMon1.MonitorKey);
        Assert.Equal("DISPLAY2", hitMon2.MonitorKey);
    }

    [Fact]
    public void CreateRectAtVirtualPixel_PlacesNewHedgeOnClickedMonitor()
    {
        var mon1Secondary = new MonitorWorkArea("DISPLAY1", -1920, 0, 1920, 1040, 1.0, false);
        var mon2Primary = new MonitorWorkArea("DISPLAY2", 0, 0, 1920, 1040, 1.0, true);
        var monitors = new[] { mon1Secondary, mon2Primary };

        // Click at (-1500, 200) on Monitor 1 -> OffsetX should be 420 on DISPLAY1, not DISPLAY2
        var rect = LayoutGeometrySolver.CreateRectAtVirtualPixel(-1500, 200, 340, 260, monitors, mon2Primary);
        Assert.Equal("DISPLAY1", rect.MonitorKey);
        Assert.Equal(420, rect.OffsetX, 1);
        Assert.Equal(200, rect.OffsetY, 1);
    }
}
