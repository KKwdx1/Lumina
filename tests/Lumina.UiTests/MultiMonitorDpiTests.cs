using Lumina.Services;
using Lumina.UiTests.Helpers;
using Xunit;

namespace Lumina.UiTests;

[Collection("UI")]
public sealed class MultiMonitorDpiTests
{
    [Theory]
    [InlineData(1.00, 520, 360)]
    [InlineData(1.25, 650, 450)]
    [InlineData(1.50, 780, 540)]
    [InlineData(1.75, 910, 630)]
    [InlineData(2.00, 1040, 720)]
    public void ComputeMinMaxInfo_ScalesMinTrackSizeAcrossDpiScales(
        double dpiScale,
        int expectedMinWidthPx,
        int expectedMinHeightPx)
    {
        var monitor = new WindowBoundsHelper.PixelRect(0, 0, 3840, 2160);
        var workArea = new WindowBoundsHelper.PixelRect(0, 0, 3840, 2088);

        var calc = WindowBoundsHelper.ComputeMinMaxInfo(
            workArea,
            monitor,
            minWidthDip: 520,
            minHeightDip: 360,
            dpiScaleX: dpiScale,
            dpiScaleY: dpiScale);

        Assert.Equal(expectedMinWidthPx, calc.MinTrackSizeX);
        Assert.Equal(expectedMinHeightPx, calc.MinTrackSizeY);
    }

    [Theory]
    [InlineData(0, 0, 1920, 1080, 1.00, 0, 0, 1920, 1080)]
    [InlineData(1920, 0, 4480, 1440, 1.25, 1536, 0, 2048, 1152)]
    [InlineData(-2560, 0, 0, 1440, 1.50, -1706.6667, 0, 1706.6667, 960)]
    public void ComputeFullscreenDipBounds_ConvertsMultiMonitorPhysicalRectsByDpiScale(
        int leftPx, int topPx, int rightPx, int bottomPx,
        double dpiScale,
        double expectedLeftDip, double expectedTopDip, double expectedWidthDip, double expectedHeightDip)
    {
        var monitor = new WindowBoundsHelper.PixelRect(leftPx, topPx, rightPx, bottomPx);
        var rect = WindowBoundsHelper.ComputeFullscreenDipBounds(monitor, dpiScale, dpiScale);

        Assert.Equal(expectedLeftDip, rect.Left, precision: 3);
        Assert.Equal(expectedTopDip, rect.Top, precision: 3);
        Assert.Equal(expectedWidthDip, rect.Width, precision: 3);
        Assert.Equal(expectedHeightDip, rect.Height, precision: 3);
    }

    [Fact]
    public void ComputeMinMaxInfo_PreservesLargerExistingOsMinTrackSize()
    {
        var monitor = new WindowBoundsHelper.PixelRect(0, 0, 1920, 1080);
        var workArea = new WindowBoundsHelper.PixelRect(0, 0, 1920, 1040);

        var calc = WindowBoundsHelper.ComputeMinMaxInfo(
            workArea,
            monitor,
            minWidthDip: 520,
            minHeightDip: 360,
            dpiScaleX: 1.0,
            dpiScaleY: 1.0,
            currentMinTrackX: 600,
            currentMinTrackY: 400);

        Assert.Equal(600, calc.MinTrackSizeX);
        Assert.Equal(400, calc.MinTrackSizeY);
    }

    [Fact]
    public void LiveMainWindow_GetDpiForWindow_ReturnsValidScaleAndMatchesMinTrackCalculation()
    {
        using var session = LuminaAppSession.LaunchWithTestImages();
        IntPtr hwnd = session.MainWindow.Properties.NativeWindowHandle.Value;
        Assert.NotEqual(IntPtr.Zero, hwnd);

        uint dpi = Win32WindowInterop.GetDpiForWindow(hwnd);
        Assert.True(dpi >= 96, $"Expected DPI >= 96, got {dpi}.");

        double scale = dpi / 96.0;
        var monitorInfo = Win32WindowInterop.GetMonitorInfoForWindow(hwnd);
        var monitor = new WindowBoundsHelper.PixelRect(
            monitorInfo.rcMonitor.Left, monitorInfo.rcMonitor.Top,
            monitorInfo.rcMonitor.Right, monitorInfo.rcMonitor.Bottom);
        var work = new WindowBoundsHelper.PixelRect(
            monitorInfo.rcWork.Left, monitorInfo.rcWork.Top,
            monitorInfo.rcWork.Right, monitorInfo.rcWork.Bottom);

        var calc = WindowBoundsHelper.ComputeMinMaxInfo(work, monitor, 520, 360, scale, scale);
        Assert.Equal((int)Math.Ceiling(520 * scale), calc.MinTrackSizeX);
        Assert.Equal((int)Math.Ceiling(360 * scale), calc.MinTrackSizeY);
    }

    [Fact]
    public void ClampWindowBoundsToWorkArea_ClampsDefaultHeightOnScaledLaptopWorkArea()
    {
        // 1920x1080 at 150% DPI => ~1280x680 DIP work area
        var workArea = new System.Windows.Rect(0, 0, 1280, 680);
        var requested = new System.Windows.Rect(double.NaN, double.NaN, 1280, 780);

        var clamped = WindowBoundsHelper.ClampWindowBoundsToWorkArea(requested, workArea, 520, 360);

        Assert.Equal(0, clamped.Left);
        Assert.Equal(0, clamped.Top);
        Assert.Equal(1280, clamped.Width);
        Assert.Equal(680, clamped.Height);
    }

    [Fact]
    public void ClampWindowBoundsToWorkArea_ClampsPositionInsideNegativeSecondaryMonitor()
    {
        var workArea = new System.Windows.Rect(-1920, 0, 1920, 1040);
        var requested = new System.Windows.Rect(-2100, 900, 1000, 600);

        var clamped = WindowBoundsHelper.ClampWindowBoundsToWorkArea(requested, workArea, 520, 360);

        Assert.Equal(-1920, clamped.Left);
        Assert.Equal(440, clamped.Top);
        Assert.Equal(1000, clamped.Width);
        Assert.Equal(600, clamped.Height);
    }
}
