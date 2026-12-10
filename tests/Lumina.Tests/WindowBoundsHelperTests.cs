using System.Windows;
using Lumina.Services;
using Xunit;

namespace Lumina.Tests;

public sealed class WindowBoundsHelperTests
{
    [Fact]
    public void ComputeMinMaxInfo_ScalesMinTrackByDpiAndOffsetsWorkArea()
    {
        var monitor = new WindowBoundsHelper.PixelRect(1920, 0, 3840, 1080);
        var workArea = new WindowBoundsHelper.PixelRect(1920, 40, 3840, 1080);

        var calc = WindowBoundsHelper.ComputeMinMaxInfo(
            workArea,
            monitor,
            minWidthDip: 480,
            minHeightDip: 320,
            dpiScaleX: 1.5,
            dpiScaleY: 1.5,
            currentMinTrackX: 100,
            currentMinTrackY: 100);

        Assert.Equal(0, calc.MaxPositionX);
        Assert.Equal(40, calc.MaxPositionY);
        Assert.Equal(1920, calc.MaxSizeX);
        Assert.Equal(1040, calc.MaxSizeY);
        Assert.Equal(720, calc.MinTrackSizeX);
        Assert.Equal(480, calc.MinTrackSizeY);
    }

    [Fact]
    public void ComputeFullscreenDipBounds_HandlesNegativeMonitorCoordinatesAndScaling()
    {
        var leftMonitor = new WindowBoundsHelper.PixelRect(-1920, 0, 0, 1080);
        var rect = WindowBoundsHelper.ComputeFullscreenDipBounds(leftMonitor, dpiScaleX: 1.25, dpiScaleY: 1.25);

        Assert.Equal(-1536, rect.Left);
        Assert.Equal(0, rect.Top);
        Assert.Equal(1536, rect.Width);
        Assert.Equal(864, rect.Height);
    }

    [Fact]
    public void ClampWindowBoundsToWorkArea_CentersWhenPositionIsNaNAndClampsOverflow()
    {
        var workArea = new Rect(0, 0, 1280, 720);

        var centered = WindowBoundsHelper.ClampWindowBoundsToWorkArea(
            new Rect(double.NaN, double.NaN, 800, 600),
            workArea,
            minWidthDip: 400,
            minHeightDip: 300);

        Assert.Equal(240, centered.Left);
        Assert.Equal(60, centered.Top);
        Assert.Equal(800, centered.Width);
        Assert.Equal(600, centered.Height);

        var clamped = WindowBoundsHelper.ClampWindowBoundsToWorkArea(
            new Rect(1100, 600, 1600, 900),
            workArea,
            minWidthDip: 400,
            minHeightDip: 300);

        Assert.Equal(0, clamped.Left);
        Assert.Equal(0, clamped.Top);
        Assert.Equal(1280, clamped.Width);
        Assert.Equal(720, clamped.Height);
    }
}
