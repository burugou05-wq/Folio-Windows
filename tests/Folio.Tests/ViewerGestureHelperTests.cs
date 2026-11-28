using Folio.Core.Helpers;
using Xunit;

namespace Folio.Tests;

public sealed class ViewerGestureHelperTests
{
    [Fact]
    public void ComputeWheelZoomScale_HandlesTouchpadMicroDeltasAndMouseTicks()
    {
        double start = 1.0;

        // Precision touchpad sends small deltas like +8 without slamming straight to max
        double tinyZoom = ViewerGestureHelper.ComputeWheelZoomScale(start, wheelDelta: 8);
        Assert.InRange(tinyZoom, 1.005, 1.02);

        // Standard mouse wheel +120 zooms smoothly by ~15%
        double notchZoom = ViewerGestureHelper.ComputeWheelZoomScale(start, wheelDelta: 120);
        Assert.InRange(notchZoom, 1.14, 1.16);

        // Negative delta zooms out symmetrically
        double zoomOut = ViewerGestureHelper.ComputeWheelZoomScale(notchZoom, wheelDelta: -120);
        Assert.Equal(1.0, zoomOut, precision: 3);

        // Clamps to min/max bounds
        Assert.Equal(ViewerGestureHelper.MaxZoomScale, ViewerGestureHelper.ComputeWheelZoomScale(3.9, 1200));
        Assert.Equal(ViewerGestureHelper.MinZoomScale, ViewerGestureHelper.ComputeWheelZoomScale(0.55, -1200));
    }

    [Fact]
    public void HorizontalSwipeAccumulator_TurnsOnePageAndRespectsCooldown()
    {
        var acc = new ViewerGestureHelper.HorizontalSwipeAccumulator(threshold: 120, resetIdleMs: 350, cooldownMs: 280);

        Assert.Equal(0, acc.Feed(50, 1000));
        Assert.Equal(0, acc.Feed(50, 1020));
        Assert.Equal(1, acc.Feed(30, 1040)); // total 130 >= 120 -> next page

        // Inertia ticks within cooldown should not trigger extra page flips
        Assert.Equal(0, acc.Feed(150, 1100));
        Assert.Equal(0, acc.Feed(150, 1200));

        // After cooldown, opposite swipe turns back cleanly
        Assert.Equal(-1, acc.Feed(-130, 1400));
    }
}
