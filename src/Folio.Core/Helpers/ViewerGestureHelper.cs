namespace Folio.Core.Helpers;

/// <summary>
/// Math and gesture accumulators for viewer pinch/wheel zoom and horizontal touchpad page swiping.
/// </summary>
public static class ViewerGestureHelper
{
    public const double MinZoomScale = 0.5;
    public const double MaxZoomScale = 4.0;

    /// <summary>
    /// Computes proportional zoom scale from mouse wheel (±120) or precision touchpad pinch deltas.
    /// </summary>
    public static double ComputeWheelZoomScale(
        double currentScale,
        int wheelDelta,
        double minScale = MinZoomScale,
        double maxScale = MaxZoomScale)
    {
        double clamped = Math.Clamp(currentScale, minScale, maxScale);
        if (wheelDelta == 0) return clamped;

        double factor = Math.Exp(wheelDelta / 120.0 * 0.14);
        return Math.Clamp(clamped * factor, minScale, maxScale);
    }

    /// <summary>
    /// Accumulates continuous horizontal wheel deltas from a precision touchpad into discrete page turns.
    /// </summary>
    public sealed class HorizontalSwipeAccumulator(
        int threshold = 120,
        long resetIdleMs = 350,
        long cooldownMs = 280)
    {
        private int _accumulated;
        private long _lastEventMs = -10_000;
        private long _lastFlipMs = -10_000;

        public void Reset()
        {
            _accumulated = 0;
        }

        /// <summary>
        /// Feeds a horizontal wheel delta and returns +1 (next page), -1 (previous page), or 0.
        /// </summary>
        public int Feed(int delta, long nowMs)
        {
            if (delta == 0) return 0;

            if (nowMs - _lastFlipMs < cooldownMs)
            {
                _accumulated = 0;
                _lastEventMs = nowMs;
                return 0;
            }

            if (nowMs - _lastEventMs > resetIdleMs ||
                (_accumulated != 0 && Math.Sign(delta) != Math.Sign(_accumulated)))
            {
                _accumulated = 0;
            }

            _accumulated += delta;
            _lastEventMs = nowMs;

            if (Math.Abs(_accumulated) >= threshold)
            {
                int direction = _accumulated > 0 ? 1 : -1;
                _accumulated = 0;
                _lastFlipMs = nowMs;
                return direction;
            }

            return 0;
        }
    }
}
