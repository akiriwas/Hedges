using Hedges.Core.Geometry;
using Xunit;

namespace Hedges.Core.Tests;

public sealed class ContainerScrollCalculatorTests
{
    [Fact]
    public void Compute_ReturnsNoScrollbar_WhenItemsFitInViewport()
    {
        var metrics = ContainerScrollCalculator.Compute(
            itemCount: 4,
            isListView: false,
            containerWidthPx: 400f,
            containerHeightPx: 300f,
            scrollOffsetPx: 0f);

        Assert.False(metrics.HasScrollbar);
        Assert.Equal(0f, metrics.MaxScrollPx);
        Assert.Equal(0, ContainerScrollCalculator.ClampScrollOffset(120, metrics));
    }

    [Fact]
    public void Compute_ComputesScrollbarAndThumbGeometry_WhenGridOverflows()
    {
        // Width 300 -> (300 - 20) / 88 = 3 cols; 15 items = 5 rows -> 5 * 92 + 20 = 480px total
        // Height 236 -> viewport = 200px -> maxScroll = 280px
        var metrics = ContainerScrollCalculator.Compute(
            itemCount: 15,
            isListView: false,
            containerWidthPx: 300f,
            containerHeightPx: 236f,
            scrollOffsetPx: 0f);

        Assert.True(metrics.HasScrollbar);
        Assert.Equal(200f, metrics.ViewportHeightPx);
        Assert.Equal(480f, metrics.TotalHeightPx);
        Assert.Equal(280f, metrics.MaxScrollPx);
        Assert.Equal(metrics.TrackTopPx, metrics.ThumbTopPx);
        Assert.True(metrics.ThumbHeightPx >= ContainerScrollCalculator.ScrollbarMinThumbHeightPx);
        Assert.True(metrics.ThumbTravelPx > 0f);
    }

    [Fact]
    public void HitTestScrollbar_DistinguishesThumbTrackAndContentArea()
    {
        var metrics = ContainerScrollCalculator.Compute(
            itemCount: 20,
            isListView: true,
            containerWidthPx: 320f,
            containerHeightPx: 236f,
            scrollOffsetPx: 0f);

        Assert.True(metrics.HasScrollbar);

        // Content area (well left of right edge)
        Assert.Equal(ScrollbarHitZone.None, ContainerScrollCalculator.HitTestScrollbar(150f, metrics.ThumbTopPx + 5f, 320f, metrics));

        // On thumb (within 14px right-edge hit zone)
        Assert.Equal(ScrollbarHitZone.Thumb, ContainerScrollCalculator.HitTestScrollbar(312f, metrics.ThumbTopPx + 5f, 320f, metrics));

        // On track below thumb
        Assert.Equal(ScrollbarHitZone.Track, ContainerScrollCalculator.HitTestScrollbar(312f, metrics.TrackBottomPx - 4f, 320f, metrics));
    }

    [Fact]
    public void ComputeScrollOffsetFromDrag_MapsFullThumbTravelToMaxScrollAndClamps()
    {
        var metrics = ContainerScrollCalculator.Compute(
            itemCount: 24,
            isListView: false,
            containerWidthPx: 300f,
            containerHeightPx: 236f,
            scrollOffsetPx: 0f);

        int half = ContainerScrollCalculator.ComputeScrollOffsetFromDrag(0f, metrics.ThumbTravelPx * 0.5f, metrics);
        Assert.InRange(half, (int)Math.Round(metrics.MaxScrollPx * 0.5f) - 1, (int)Math.Round(metrics.MaxScrollPx * 0.5f) + 1);

        int bottom = ContainerScrollCalculator.ComputeScrollOffsetFromDrag(0f, metrics.ThumbTravelPx + 200f, metrics);
        Assert.Equal((int)Math.Round(metrics.MaxScrollPx), bottom);

        int top = ContainerScrollCalculator.ComputeScrollOffsetFromDrag(metrics.MaxScrollPx, -metrics.ThumbTravelPx - 200f, metrics);
        Assert.Equal(0, top);
    }

    [Fact]
    public void ComputeScrollOffsetFromTrackClick_JumpsToTopMiddleAndBottom()
    {
        var metrics = ContainerScrollCalculator.Compute(
            itemCount: 30,
            isListView: true,
            containerWidthPx: 300f,
            containerHeightPx: 236f,
            scrollOffsetPx: 0f);

        int topClick = ContainerScrollCalculator.ComputeScrollOffsetFromTrackClick(metrics.TrackTopPx, metrics);
        Assert.Equal(0, topClick);

        int bottomClick = ContainerScrollCalculator.ComputeScrollOffsetFromTrackClick(metrics.TrackBottomPx, metrics);
        Assert.Equal((int)Math.Round(metrics.MaxScrollPx), bottomClick);

        float midTrackY = metrics.TrackTopPx + metrics.TrackHeightPx * 0.5f;
        int midClick = ContainerScrollCalculator.ComputeScrollOffsetFromTrackClick(midTrackY, metrics);
        Assert.InRange(midClick, (int)Math.Round(metrics.MaxScrollPx * 0.5f) - 2, (int)Math.Round(metrics.MaxScrollPx * 0.5f) + 2);
    }

    [Fact]
    public void ClampScrollOffset_PreventsOverscrollBeyondBottom()
    {
        var metrics = ContainerScrollCalculator.Compute(
            itemCount: 12,
            isListView: true,
            containerWidthPx: 300f,
            containerHeightPx: 236f,
            scrollOffsetPx: 0f);

        Assert.Equal(0, ContainerScrollCalculator.ClampScrollOffset(-48, metrics));
        Assert.Equal((int)Math.Round(metrics.MaxScrollPx), ContainerScrollCalculator.ClampScrollOffset(99999, metrics));
    }
}
