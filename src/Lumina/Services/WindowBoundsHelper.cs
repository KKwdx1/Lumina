using System.Windows;

namespace Lumina.Services;

/// <summary>
/// Pure calculation helpers for Win32 WM_GETMINMAXINFO work-area bounds,
/// DPI-scaled minimum track sizes, and multi-monitor fullscreen DIP bounds.
/// </summary>
internal static class WindowBoundsHelper
{
    internal readonly record struct PixelRect(int Left, int Top, int Right, int Bottom)
    {
        public int Width => Math.Abs(Right - Left);
        public int Height => Math.Abs(Bottom - Top);
    }

    internal readonly record struct MinMaxCalculation(
        int MaxPositionX,
        int MaxPositionY,
        int MaxSizeX,
        int MaxSizeY,
        int MinTrackSizeX,
        int MinTrackSizeY);

    public static MinMaxCalculation ComputeMinMaxInfo(
        PixelRect workArea,
        PixelRect monitorBounds,
        double minWidthDip,
        double minHeightDip,
        double dpiScaleX,
        double dpiScaleY,
        int currentMinTrackX = 0,
        int currentMinTrackY = 0)
    {
        int maxPosX = Math.Abs(workArea.Left - monitorBounds.Left);
        int maxPosY = Math.Abs(workArea.Top - monitorBounds.Top);
        int maxSizeX = workArea.Width;
        int maxSizeY = workArea.Height;

        int minTrackX = currentMinTrackX;
        if (minWidthDip > 0 && double.IsFinite(minWidthDip) && dpiScaleX > 0 && double.IsFinite(dpiScaleX))
            minTrackX = Math.Max(minTrackX, (int)Math.Ceiling(minWidthDip * dpiScaleX));

        int minTrackY = currentMinTrackY;
        if (minHeightDip > 0 && double.IsFinite(minHeightDip) && dpiScaleY > 0 && double.IsFinite(dpiScaleY))
            minTrackY = Math.Max(minTrackY, (int)Math.Ceiling(minHeightDip * dpiScaleY));

        return new MinMaxCalculation(maxPosX, maxPosY, maxSizeX, maxSizeY, minTrackX, minTrackY);
    }

    public static Rect ComputeFullscreenDipBounds(
        PixelRect monitorBounds,
        double dpiScaleX,
        double dpiScaleY)
    {
        double scaleX = dpiScaleX > 0 && double.IsFinite(dpiScaleX) ? dpiScaleX : 1.0;
        double scaleY = dpiScaleY > 0 && double.IsFinite(dpiScaleY) ? dpiScaleY : 1.0;

        double left = monitorBounds.Left / scaleX;
        double top = monitorBounds.Top / scaleY;
        double right = monitorBounds.Right / scaleX;
        double bottom = monitorBounds.Bottom / scaleY;

        return new Rect(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top));
    }
}
