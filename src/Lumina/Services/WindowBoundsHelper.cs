using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;

namespace Lumina.Services;

/// <summary>
/// Pure calculation helpers for Win32 WM_GETMINMAXINFO work-area bounds,
/// DPI-scaled minimum track sizes, multi-monitor fullscreen DIP bounds,
/// and work-area clamping.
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

    public static Rect ClampWindowBoundsToWorkArea(
        Rect requestedBounds,
        Rect workAreaDip,
        double minWidthDip,
        double minHeightDip)
    {
        if (workAreaDip.Width <= 0 || workAreaDip.Height <= 0 ||
            !double.IsFinite(workAreaDip.Width) || !double.IsFinite(workAreaDip.Height))
        {
            return requestedBounds;
        }

        double effMinW = Math.Min(Math.Max(0, minWidthDip), workAreaDip.Width);
        double effMinH = Math.Min(Math.Max(0, minHeightDip), workAreaDip.Height);

        double reqW = double.IsFinite(requestedBounds.Width) && requestedBounds.Width > 0 ? requestedBounds.Width : workAreaDip.Width;
        double reqH = double.IsFinite(requestedBounds.Height) && requestedBounds.Height > 0 ? requestedBounds.Height : workAreaDip.Height;

        double w = Math.Clamp(reqW, effMinW, workAreaDip.Width);
        double h = Math.Clamp(reqH, effMinH, workAreaDip.Height);

        double left = double.IsFinite(requestedBounds.Left)
            ? Math.Clamp(requestedBounds.Left, workAreaDip.Left, workAreaDip.Right - w)
            : workAreaDip.Left + (workAreaDip.Width - w) / 2.0;

        double top = double.IsFinite(requestedBounds.Top)
            ? Math.Clamp(requestedBounds.Top, workAreaDip.Top, workAreaDip.Bottom - h)
            : workAreaDip.Top + (workAreaDip.Height - h) / 2.0;

        return new Rect(left, top, w, h);
    }

    public static bool TryGetMonitorWorkAreaDip(IntPtr hwnd, Visual? fallbackVisual, out Rect workAreaDip)
    {
        workAreaDip = Rect.Empty;
        if (hwnd == IntPtr.Zero) return false;

        IntPtr monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        if (monitor == IntPtr.Zero) return false;

        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(monitor, ref info)) return false;

        double scaleX = 1.0;
        double scaleY = 1.0;
        try
        {
            uint dpi = GetDpiForWindow(hwnd);
            if (dpi >= 96)
            {
                scaleX = dpi / 96.0;
                scaleY = dpi / 96.0;
            }
            else if (fallbackVisual != null)
            {
                var dpiScale = VisualTreeHelper.GetDpi(fallbackVisual);
                scaleX = dpiScale.DpiScaleX;
                scaleY = dpiScale.DpiScaleY;
            }
        }
        catch
        {
            if (fallbackVisual != null)
            {
                var dpiScale = VisualTreeHelper.GetDpi(fallbackVisual);
                scaleX = dpiScale.DpiScaleX;
                scaleY = dpiScale.DpiScaleY;
            }
        }

        workAreaDip = ComputeFullscreenDipBounds(
            new PixelRect(info.rcWork.Left, info.rcWork.Top, info.rcWork.Right, info.rcWork.Bottom),
            scaleX,
            scaleY);
        return workAreaDip.Width > 0 && workAreaDip.Height > 0;
    }

    private const uint MONITOR_DEFAULTTONEAREST = 0x00000002;

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }
}
