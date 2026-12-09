using FlaUI.Core.AutomationElements;
using FlaUI.Core.Tools;
using Lumina.Services;
using Lumina.UiTests.Helpers;
using Xunit;

namespace Lumina.UiTests;

[Collection("UI")]
public sealed class Win32BoundsTests
{
    [Fact]
    public void ComputeMinMaxInfo_PrimaryMonitorWithBottomTaskbar_MatchesWorkArea()
    {
        var monitor = new WindowBoundsHelper.PixelRect(0, 0, 1920, 1080);
        var workArea = new WindowBoundsHelper.PixelRect(0, 0, 1920, 1032);

        var calc = WindowBoundsHelper.ComputeMinMaxInfo(
            workArea,
            monitor,
            minWidthDip: 520,
            minHeightDip: 360,
            dpiScaleX: 1.0,
            dpiScaleY: 1.0);

        Assert.Equal(0, calc.MaxPositionX);
        Assert.Equal(0, calc.MaxPositionY);
        Assert.Equal(1920, calc.MaxSizeX);
        Assert.Equal(1032, calc.MaxSizeY);
    }

    [Fact]
    public void ComputeMinMaxInfo_MonitorWithTopAndLeftTaskbar_OffsetsMaxPosition()
    {
        var monitor = new WindowBoundsHelper.PixelRect(0, 0, 2560, 1440);
        var workArea = new WindowBoundsHelper.PixelRect(64, 48, 2560, 1440);

        var calc = WindowBoundsHelper.ComputeMinMaxInfo(
            workArea,
            monitor,
            minWidthDip: 520,
            minHeightDip: 360,
            dpiScaleX: 1.0,
            dpiScaleY: 1.0);

        Assert.Equal(64, calc.MaxPositionX);
        Assert.Equal(48, calc.MaxPositionY);
        Assert.Equal(2496, calc.MaxSizeX);
        Assert.Equal(1392, calc.MaxSizeY);
    }

    [Fact]
    public void ComputeMinMaxInfo_SecondaryNegativeCoordinateMonitor_ComputesRelativePositionAndSize()
    {
        var monitor = new WindowBoundsHelper.PixelRect(-1920, 0, 0, 1080);
        var workArea = new WindowBoundsHelper.PixelRect(-1920, 0, 0, 1040);

        var calc = WindowBoundsHelper.ComputeMinMaxInfo(
            workArea,
            monitor,
            minWidthDip: 520,
            minHeightDip: 360,
            dpiScaleX: 1.0,
            dpiScaleY: 1.0);

        Assert.Equal(0, calc.MaxPositionX);
        Assert.Equal(0, calc.MaxPositionY);
        Assert.Equal(1920, calc.MaxSizeX);
        Assert.Equal(1040, calc.MaxSizeY);
    }

    [Fact]
    public void LiveMainWindow_MaximizeAndRestore_RespectsMonitorWorkAreaViaWin32()
    {
        using var session = LuminaAppSession.LaunchWithTestImages();
        session.FocusMainWindow();

        IntPtr hwnd = session.MainWindow.Properties.NativeWindowHandle.Value;
        Assert.NotEqual(IntPtr.Zero, hwnd);

        var maxBtn = Retry.WhileNull(
            () => session.FindElementInAnyWindow("MaxBtn"),
            TimeSpan.FromSeconds(5)).Result;
        Assert.NotNull(maxBtn);

        var monitorInfo = Win32WindowInterop.GetMonitorInfoForWindow(hwnd);

        // Click Maximize button via UIA InvokePattern
        maxBtn!.AsButton().Invoke();

        var maximized = Retry.WhileFalse(() =>
        {
            if (!Win32WindowInterop.GetWindowRect(hwnd, out var rect)) return false;
            return Math.Abs(rect.Left - monitorInfo.rcWork.Left) <= 2 &&
                   Math.Abs(rect.Top - monitorInfo.rcWork.Top) <= 2 &&
                   Math.Abs(rect.Width - monitorInfo.rcWork.Width) <= 4 &&
                   Math.Abs(rect.Height - monitorInfo.rcWork.Height) <= 4;
        }, TimeSpan.FromSeconds(5));

        Assert.True(maximized.Result, "Maximized MainWindow bounds should match monitor rcWork area.");

        // Click Restore button via UIA InvokePattern
        maxBtn.AsButton().Invoke();

        var restored = Retry.WhileFalse(() =>
        {
            if (!Win32WindowInterop.GetWindowRect(hwnd, out var rect)) return false;
            return rect.Width < monitorInfo.rcWork.Width - 20 || rect.Height < monitorInfo.rcWork.Height - 20;
        }, TimeSpan.FromSeconds(5));

        Assert.True(restored.Result, "Restored MainWindow should return to smaller non-maximized bounds.");
    }
}
