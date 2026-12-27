using Hedges.Core.Domain;

namespace Hedges.Core.Geometry;

public readonly record struct SnapOptions(
    bool SnapToEdges = true,
    bool SnapToContainers = true,
    bool SnapToGrid = false,
    double SnapThresholdDip = 12.0,
    double EdgeMarginDip = 12.0,
    double ContainerGapDip = 8.0,
    double GridStepDip = 16.0);

/// <summary>
/// Pure geometry solver for container snapping, intelligent display-edge margins (FR-004, FR-005),
/// auto-hide taskbar clearance (NFR-023), negative virtual coordinates (FR-105),
/// resolution scaling (FR-108), off-screen recovery (FR-110), and direction-aware Roll-Up (FR-082).
/// </summary>
public static class LayoutGeometrySolver
{
    public const double AutoHideTaskbarClearanceDip = 2.0;

    public static (double LeftInset, double TopInset, double RightInset, double BottomInset) GetSafeEdgeInsets(
        in MonitorWorkArea monitor,
        double baseEdgeMarginDip)
    {
        double left = baseEdgeMarginDip;
        double top = baseEdgeMarginDip;
        double right = baseEdgeMarginDip;
        double bottom = baseEdgeMarginDip;

        switch (monitor.AutoHideEdge)
        {
            case AutoHideTaskbarEdge.Left: left = Math.Max(left, AutoHideTaskbarClearanceDip); break;
            case AutoHideTaskbarEdge.Top: top = Math.Max(top, AutoHideTaskbarClearanceDip); break;
            case AutoHideTaskbarEdge.Right: right = Math.Max(right, AutoHideTaskbarClearanceDip); break;
            case AutoHideTaskbarEdge.Bottom: bottom = Math.Max(bottom, AutoHideTaskbarClearanceDip); break;
        }

        return (left, top, right, bottom);
    }

    public static MonitorRectDip SnapContainer(
        MonitorRectDip candidate,
        in MonitorWorkArea monitor,
        ReadOnlySpan<MonitorRectDip> peers,
        in SnapOptions options,
        bool bypassSnap = false)
    {
        candidate = candidate.WithMinimumSize();
        if (bypassSnap)
        {
            return ClampInsideMonitor(candidate, monitor, 0);
        }

        double x = candidate.OffsetX;
        double y = candidate.OffsetY;
        double w = candidate.Width;
        double h = candidate.Height;

        var (leftInset, topInset, rightInset, bottomInset) = GetSafeEdgeInsets(monitor, options.EdgeMarginDip);
        double maxRight = monitor.WorkWidthDip - rightInset;
        double maxBottom = monitor.WorkHeightDip - bottomInset;

        bool snappedX = false;
        bool snappedY = false;

        if (options.SnapToEdges)
        {
            if (Math.Abs(x - leftInset) <= options.SnapThresholdDip)
            {
                x = leftInset;
                snappedX = true;
            }
            else if (Math.Abs((x + w) - maxRight) <= options.SnapThresholdDip)
            {
                x = maxRight - w;
                snappedX = true;
            }

            if (Math.Abs(y - topInset) <= options.SnapThresholdDip)
            {
                y = topInset;
                snappedY = true;
            }
            else if (Math.Abs((y + h) - maxBottom) <= options.SnapThresholdDip)
            {
                y = maxBottom - h;
                snappedY = true;
            }
        }

        if (options.SnapToContainers)
        {
            for (int i = 0; i < peers.Length; i++)
            {
                ref readonly var peer = ref peers[i];
                if (!string.Equals(peer.MonitorKey, monitor.MonitorKey, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (!snappedX)
                {
                    double rightOfPeer = peer.Right + options.ContainerGapDip;
                    double leftOfPeer = peer.OffsetX - options.ContainerGapDip - w;

                    if (Math.Abs(x - rightOfPeer) <= options.SnapThresholdDip)
                    {
                        x = rightOfPeer;
                        snappedX = true;
                    }
                    else if (Math.Abs(x - leftOfPeer) <= options.SnapThresholdDip)
                    {
                        x = leftOfPeer;
                        snappedX = true;
                    }
                    else if (Math.Abs(x - peer.OffsetX) <= options.SnapThresholdDip)
                    {
                        x = peer.OffsetX;
                        snappedX = true;
                    }
                }

                if (!snappedY)
                {
                    double belowPeer = peer.Bottom + options.ContainerGapDip;
                    double abovePeer = peer.OffsetY - options.ContainerGapDip - h;

                    if (Math.Abs(y - belowPeer) <= options.SnapThresholdDip)
                    {
                        y = belowPeer;
                        snappedY = true;
                    }
                    else if (Math.Abs(y - abovePeer) <= options.SnapThresholdDip)
                    {
                        y = abovePeer;
                        snappedY = true;
                    }
                    else if (Math.Abs(y - peer.OffsetY) <= options.SnapThresholdDip)
                    {
                        y = peer.OffsetY;
                        snappedY = true;
                    }
                }
            }
        }

        if (options.SnapToGrid && options.GridStepDip > 1.0)
        {
            if (!snappedX) x = Math.Round(x / options.GridStepDip) * options.GridStepDip;
            if (!snappedY) y = Math.Round(y / options.GridStepDip) * options.GridStepDip;
        }

        return ClampInsideMonitor(candidate with { OffsetX = x, OffsetY = y }, monitor,
            monitor.AutoHideEdge == AutoHideTaskbarEdge.None ? 0 : AutoHideTaskbarClearanceDip);
    }

    public static MonitorRectDip ClampInsideMonitor(
        MonitorRectDip rect,
        in MonitorWorkArea monitor,
        double minClearanceDip = 0)
    {
        rect = rect.WithMinimumSize();
        var (leftMin, topMin, rightMin, bottomMin) = GetSafeEdgeInsets(monitor, minClearanceDip);

        double maxW = Math.Max(MonitorRectDip.MinWidthDip, monitor.WorkWidthDip - leftMin - rightMin);
        double maxH = Math.Max(MonitorRectDip.MinHeightDip, monitor.WorkHeightDip - topMin - bottomMin);

        double w = Math.Min(rect.Width, maxW);
        double h = Math.Min(rect.Height, maxH);
        double x = Math.Clamp(rect.OffsetX, leftMin, Math.Max(leftMin, monitor.WorkWidthDip - rightMin - w));
        double y = Math.Clamp(rect.OffsetY, topMin, Math.Max(topMin, monitor.WorkHeightDip - bottomMin - h));

        return new MonitorRectDip(monitor.MonitorKey, x, y, w, h);
    }

    public static PointDip ToVirtualScreenDip(in MonitorRectDip rect, in MonitorWorkArea monitor) =>
        new(monitor.VirtualLeftDip + rect.OffsetX, monitor.VirtualTopDip + rect.OffsetY);

    public static MonitorRectDip FromVirtualScreenDip(
        double virtualX,
        double virtualY,
        double width,
        double height,
        in MonitorWorkArea monitor) =>
        new MonitorRectDip(
            monitor.MonitorKey,
            virtualX - monitor.VirtualLeftDip,
            virtualY - monitor.VirtualTopDip,
            width,
            height).WithMinimumSize();

    /// <summary>
    /// Finds the monitor containing a physical virtual-screen pixel point (supporting negative coordinates
    /// and mixed-DPI displays), falling back to the nearest monitor by squared distance if the point lies in a taskbar gap.
    /// </summary>
    public static MonitorWorkArea FindMonitorAtVirtualPixel(
        double virtualPxX,
        double virtualPxY,
        IReadOnlyList<MonitorWorkArea> monitors,
        MonitorWorkArea fallback)
    {
        if (monitors.Count == 0)
            return fallback;

        MonitorWorkArea? nearest = null;
        double bestDistSq = double.MaxValue;

        for (int i = 0; i < monitors.Count; i++)
        {
            var m = monitors[i];
            double scale = m.DpiScale > 0 ? m.DpiScale : 1.0;
            double ml = m.VirtualLeftDip * scale;
            double mt = m.VirtualTopDip * scale;
            double mr = ml + m.WorkWidthDip * scale;
            double mb = mt + m.WorkHeightDip * scale;

            if (virtualPxX >= ml && virtualPxX < mr && virtualPxY >= mt && virtualPxY < mb)
                return m;

            double dx = virtualPxX < ml ? ml - virtualPxX : (virtualPxX > mr ? virtualPxX - mr : 0);
            double dy = virtualPxY < mt ? mt - virtualPxY : (virtualPxY > mb ? virtualPxY - mb : 0);
            double distSq = dx * dx + dy * dy;
            if (distSq < bestDistSq)
            {
                bestDistSq = distSq;
                nearest = m;
            }
        }

        return nearest ?? fallback;
    }

    /// <summary>
    /// Creates a monitor-relative DIP container rectangle placed at the given physical virtual-screen click point
    /// on whichever monitor contains that point, clamped cleanly inside that monitor's work area.
    /// </summary>
    public static MonitorRectDip CreateRectAtVirtualPixel(
        double virtualPxX,
        double virtualPxY,
        double widthDip,
        double heightDip,
        IReadOnlyList<MonitorWorkArea> monitors,
        MonitorWorkArea fallback)
    {
        var mon = FindMonitorAtVirtualPixel(virtualPxX, virtualPxY, monitors, fallback);
        double scale = mon.DpiScale > 0 ? mon.DpiScale : 1.0;
        double offsetX = (virtualPxX / scale) - mon.VirtualLeftDip;
        double offsetY = (virtualPxY / scale) - mon.VirtualTopDip;
        var rect = new MonitorRectDip(mon.MonitorKey, offsetX, offsetY, widthDip, heightDip).WithMinimumSize();
        return ClampInsideMonitor(rect, mon);
    }

    /// <summary>FR-108: Adapts a container rectangle when a monitor changes resolution/work area.</summary>
    public static MonitorRectDip AdaptToResolutionChange(
        MonitorRectDip rect,
        in MonitorWorkArea oldMonitor,
        in MonitorWorkArea newMonitor,
        ResolutionScalingMode strategy)
    {
        if (strategy == ResolutionScalingMode.ScaleProportional &&
            oldMonitor.WorkWidthDip > 0 && oldMonitor.WorkHeightDip > 0)
        {
            double sx = newMonitor.WorkWidthDip / oldMonitor.WorkWidthDip;
            double sy = newMonitor.WorkHeightDip / oldMonitor.WorkHeightDip;
            var scaled = new MonitorRectDip(
                newMonitor.MonitorKey,
                rect.OffsetX * sx,
                rect.OffsetY * sy,
                rect.Width * sx,
                rect.Height * sy);
            return ClampInsideMonitor(scaled, newMonitor);
        }

        // PreserveDipAnchor: anchor to nearest horizontal/vertical edge to avoid drifting off-screen.
        double distLeft = rect.OffsetX;
        double distRight = Math.Max(0, oldMonitor.WorkWidthDip - rect.Right);
        double newX = distRight < distLeft
            ? newMonitor.WorkWidthDip - distRight - rect.Width
            : distLeft;

        double distTop = rect.OffsetY;
        double distBottom = Math.Max(0, oldMonitor.WorkHeightDip - rect.Bottom);
        double newY = distBottom < distTop
            ? newMonitor.WorkHeightDip - distBottom - rect.Height
            : distTop;

        return ClampInsideMonitor(rect with { MonitorKey = newMonitor.MonitorKey, OffsetX = newX, OffsetY = newY }, newMonitor);
    }

    /// <summary>FR-110: Recovers any container whose owning monitor disconnected or whose bounds are off-screen.</summary>
    public static MonitorRectDip RecoverOffScreenContainer(
        MonitorRectDip rect,
        IReadOnlyList<MonitorWorkArea> activeMonitors)
    {
        if (activeMonitors.Count == 0)
            return rect.WithMinimumSize();

        var owner = activeMonitors.FirstOrDefault(m =>
            string.Equals(m.MonitorKey, rect.MonitorKey, StringComparison.OrdinalIgnoreCase));

        if (!string.IsNullOrEmpty(owner.MonitorKey))
        {
            bool isOutside = rect.Right <= 16 || rect.OffsetX >= owner.WorkWidthDip - 16 ||
                             rect.Bottom <= 16 || rect.OffsetY >= owner.WorkHeightDip - 16;
            return isOutside ? ClampInsideMonitor(rect, owner, 12.0) : rect.WithMinimumSize();
        }

        var primary = activeMonitors.FirstOrDefault(m => m.IsPrimary);
        if (string.IsNullOrEmpty(primary.MonitorKey))
            primary = activeMonitors[0];

        return ClampInsideMonitor(rect with { MonitorKey = primary.MonitorKey }, primary, 12.0);
    }

    /// <summary>FR-082: Direction-aware Roll-Up collapses toward bottom edge when anchored near screen bottom.</summary>
    public static MonitorRectDip ComputeRolledUpBounds(
        in MonitorRectDip expandedRect,
        in MonitorWorkArea monitor,
        double headerHeightDip = 34.0,
        double bottomAnchorThresholdDip = 48.0)
    {
        double collapsedHeight = Math.Max(24.0, headerHeightDip);
        bool nearBottom = (monitor.WorkHeightDip - expandedRect.Bottom) <= bottomAnchorThresholdDip;
        double newY = nearBottom ? expandedRect.Bottom - collapsedHeight : expandedRect.OffsetY;
        return expandedRect with { OffsetY = Math.Max(0, newY), Height = collapsedHeight };
    }
}
