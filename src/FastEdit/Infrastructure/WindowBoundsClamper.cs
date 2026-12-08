namespace FastEdit.Infrastructure;

public readonly record struct WindowBounds(double Left, double Top, double Width, double Height);

public static class WindowBoundsClamper
{
    private const double MinVisibleWidth = 160;
    private const double MinVisibleHeight = 80;

    public static WindowBounds Clamp(
        double left,
        double top,
        double width,
        double height,
        double virtualLeft,
        double virtualTop,
        double virtualWidth,
        double virtualHeight)
    {
        var safeWidth = double.IsFinite(width) && width > 0 ? Math.Min(width, Math.Max(600, virtualWidth)) : 1100;
        var safeHeight = double.IsFinite(height) && height > 0 ? Math.Min(height, Math.Max(400, virtualHeight)) : 700;

        if (!double.IsFinite(left) || !double.IsFinite(top) || virtualWidth <= 0 || virtualHeight <= 0)
            return new WindowBounds(double.NaN, double.NaN, safeWidth, safeHeight);

        var virtualRight = virtualLeft + virtualWidth;
        var virtualBottom = virtualTop + virtualHeight;

        var clampedLeft = left;
        var clampedTop = top;

        if (clampedLeft + MinVisibleWidth > virtualRight)
            clampedLeft = virtualRight - safeWidth;
        if (clampedLeft + safeWidth - MinVisibleWidth < virtualLeft)
            clampedLeft = virtualLeft;
        clampedLeft = Math.Clamp(clampedLeft, virtualLeft, Math.Max(virtualLeft, virtualRight - MinVisibleWidth));

        if (clampedTop < virtualTop)
            clampedTop = virtualTop;
        if (clampedTop + MinVisibleHeight > virtualBottom)
            clampedTop = Math.Max(virtualTop, virtualBottom - safeHeight);

        return new WindowBounds(clampedLeft, clampedTop, safeWidth, safeHeight);
    }
}
