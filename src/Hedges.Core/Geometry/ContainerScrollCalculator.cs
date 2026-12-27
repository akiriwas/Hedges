namespace Hedges.Core.Geometry;

/// <summary>
/// Computed vertical scrollbar geometry for a single container in host pixel coordinates
/// (container-local Y coordinates).
/// </summary>
public readonly record struct ContainerScrollMetrics(
    bool HasScrollbar,
    float ViewportHeightPx,
    float TotalHeightPx,
    float MaxScrollPx,
    float ClampedScrollOffsetPx,
    float TrackTopPx,
    float TrackHeightPx,
    float ThumbTopPx,
    float ThumbHeightPx)
{
    public float TrackBottomPx => TrackTopPx + TrackHeightPx;
    public float ThumbBottomPx => ThumbTopPx + ThumbHeightPx;
    public float ThumbTravelPx => Math.Max(0f, TrackHeightPx - ThumbHeightPx);
}

public enum ScrollbarHitZone
{
    None = 0,
    Track = 1,
    Thumb = 2
}

/// <summary>
/// Shared pure geometry calculator for container vertical scrolling (FR-006),
/// used identically by Direct2D rendering, pointer hit-testing, thumb dragging,
/// track clicking, and mouse-wheel clamping.
/// </summary>
public static class ContainerScrollCalculator
{
    public const float HeaderHeightPx = 36f;
    public const float ItemCellWidthPx = 88f;
    public const float ItemCellHeightPx = 92f;
    public const float ListRowHeightPx = 28f;
    public const float GridPaddingPx = 10f;
    public const float ListPaddingPx = 6f;
    public const float ScrollbarHitWidthPx = 14f;
    public const float ScrollbarTrackInsetPx = 2f;
    public const float ScrollbarMinThumbHeightPx = 24f;

    public static ContainerScrollMetrics Compute(
        int itemCount,
        bool isListView,
        float containerWidthPx,
        float containerHeightPx,
        float scrollOffsetPx)
    {
        float viewportHeight = Math.Max(0f, containerHeightPx - HeaderHeightPx);
        if (itemCount <= 0 || viewportHeight <= 0f)
        {
            return new ContainerScrollMetrics(false, viewportHeight, 0f, 0f, 0f, HeaderHeightPx, 0f, HeaderHeightPx, 0f);
        }

        float totalHeight;
        if (isListView)
        {
            totalHeight = itemCount * ListRowHeightPx + ListPaddingPx * 2f;
        }
        else
        {
            int cols = Math.Max(1, (int)((containerWidthPx - GridPaddingPx * 2f) / ItemCellWidthPx));
            int totalRows = (itemCount + cols - 1) / cols;
            totalHeight = totalRows * ItemCellHeightPx + GridPaddingPx * 2f;
        }

        if (totalHeight <= viewportHeight + 0.5f)
        {
            return new ContainerScrollMetrics(false, viewportHeight, totalHeight, 0f, 0f, HeaderHeightPx, 0f, HeaderHeightPx, 0f);
        }

        float maxScroll = Math.Max(1f, totalHeight - viewportHeight);
        float clampedScroll = Math.Clamp(scrollOffsetPx, 0f, maxScroll);
        float trackTop = HeaderHeightPx + ScrollbarTrackInsetPx;
        float trackHeight = Math.Max(1f, viewportHeight - ScrollbarTrackInsetPx * 2f);
        float minThumb = Math.Min(ScrollbarMinThumbHeightPx, trackHeight);
        float thumbHeight = Math.Clamp(trackHeight * (viewportHeight / totalHeight), minThumb, trackHeight);
        float travel = Math.Max(0f, trackHeight - thumbHeight);
        float scrollRatio = Math.Clamp(clampedScroll / maxScroll, 0f, 1f);
        float thumbTop = trackTop + scrollRatio * travel;

        return new ContainerScrollMetrics(
            HasScrollbar: true,
            ViewportHeightPx: viewportHeight,
            TotalHeightPx: totalHeight,
            MaxScrollPx: maxScroll,
            ClampedScrollOffsetPx: clampedScroll,
            TrackTopPx: trackTop,
            TrackHeightPx: trackHeight,
            ThumbTopPx: thumbTop,
            ThumbHeightPx: thumbHeight);
    }

    public static ScrollbarHitZone HitTestScrollbar(
        float localXPx,
        float localYPx,
        float containerWidthPx,
        in ContainerScrollMetrics metrics)
    {
        if (!metrics.HasScrollbar)
            return ScrollbarHitZone.None;

        if (localXPx < containerWidthPx - ScrollbarHitWidthPx || localXPx > containerWidthPx)
            return ScrollbarHitZone.None;

        if (localYPx < metrics.TrackTopPx || localYPx > metrics.TrackBottomPx)
            return ScrollbarHitZone.None;

        if (localYPx >= metrics.ThumbTopPx && localYPx <= metrics.ThumbBottomPx)
            return ScrollbarHitZone.Thumb;

        return ScrollbarHitZone.Track;
    }

    public static int ComputeScrollOffsetFromDrag(
        float dragStartOffsetPx,
        float deltaYPx,
        in ContainerScrollMetrics metrics)
    {
        if (!metrics.HasScrollbar || metrics.ThumbTravelPx <= 0.001f)
            return 0;

        float deltaScroll = (deltaYPx / metrics.ThumbTravelPx) * metrics.MaxScrollPx;
        return (int)Math.Round(Math.Clamp(dragStartOffsetPx + deltaScroll, 0f, metrics.MaxScrollPx));
    }

    public static int ComputeScrollOffsetFromTrackClick(
        float localYPx,
        in ContainerScrollMetrics metrics)
    {
        if (!metrics.HasScrollbar || metrics.ThumbTravelPx <= 0.001f)
            return 0;

        float targetThumbTop = localYPx - metrics.ThumbHeightPx * 0.5f;
        float ratio = Math.Clamp((targetThumbTop - metrics.TrackTopPx) / metrics.ThumbTravelPx, 0f, 1f);
        return (int)Math.Round(ratio * metrics.MaxScrollPx);
    }

    public static int ClampScrollOffset(int offsetPx, in ContainerScrollMetrics metrics)
    {
        if (!metrics.HasScrollbar)
            return 0;

        return (int)Math.Round(Math.Clamp(offsetPx, 0f, metrics.MaxScrollPx));
    }
}
