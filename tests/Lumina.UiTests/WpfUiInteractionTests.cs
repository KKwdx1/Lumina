using FlaUI.Core.Input;
using FlaUI.Core.Tools;
using FlaUI.Core.WindowsAPI;
using Lumina.UiTests.Helpers;
using Xunit;

namespace Lumina.UiTests;

[Collection("UI")]
public sealed class WpfUiInteractionTests
{
    [Fact]
    public void LaunchWithTestImage_DisplaysPhotoAndTitle()
    {
        using var session = LuminaAppSession.LaunchWithTestImages();

        var titleText = Retry.WhileNull(
            () => session.FindElementInAnyWindow("TitleFileNameText"),
            TimeSpan.FromSeconds(5)).Result;

        Assert.NotNull(titleText);
        Assert.Contains("sample-photo-01.png", titleText!.Name, StringComparison.OrdinalIgnoreCase);

        var photoImage = Retry.WhileNull(
            () => session.FindElementInAnyWindow("PhotoImage"),
            TimeSpan.FromSeconds(5)).Result;
        Assert.NotNull(photoImage);
    }

    [Fact]
    public void KeyboardShortcuts_ToggleFilmstripAndInfoOverlay()
    {
        using var session = LuminaAppSession.LaunchWithTestImages();
        IntPtr hwnd = session.MainWindow.Properties.NativeWindowHandle.Value;
        Assert.NotEqual(IntPtr.Zero, hwnd);

        // 1. Toggle thumbnail filmstrip with 'T'
        bool initialFilmstripVisible = IsElementVisible(session.FindElementInAnyWindow("FilmstripList"));

        Win32WindowInterop.PostKeyPress(hwnd, (int)VirtualKeyShort.KEY_T);
        var toggledFilmstrip = Retry.WhileFalse(
            () => IsElementVisible(session.FindElementInAnyWindow("FilmstripList")) != initialFilmstripVisible,
            TimeSpan.FromSeconds(4));
        Assert.True(toggledFilmstrip.Result, "Pressing 'T' should toggle FilmstripList visibility.");

        Win32WindowInterop.PostKeyPress(hwnd, (int)VirtualKeyShort.KEY_T);
        var restoredFilmstrip = Retry.WhileFalse(
            () => IsElementVisible(session.FindElementInAnyWindow("FilmstripList")) == initialFilmstripVisible,
            TimeSpan.FromSeconds(4));
        Assert.True(restoredFilmstrip.Result, "Pressing 'T' again should restore FilmstripList visibility.");

        // 2. Toggle media info overlay with 'I'
        Assert.False(IsElementVisible(session.FindElementByNameInAnyWindow("媒體資訊")),
            "Info overlay should start collapsed.");

        Win32WindowInterop.PostKeyPress(hwnd, (int)VirtualKeyShort.KEY_I);
        var infoShown = Retry.WhileFalse(
            () => IsElementVisible(session.FindElementByNameInAnyWindow("媒體資訊")),
            TimeSpan.FromSeconds(4));
        Assert.True(infoShown.Result, "Pressing 'I' should open the media info overlay.");

        Win32WindowInterop.PostKeyPress(hwnd, (int)VirtualKeyShort.KEY_I);
        var infoHidden = Retry.WhileTrue(
            () => IsElementVisible(session.FindElementByNameInAnyWindow("媒體資訊")),
            TimeSpan.FromSeconds(4));
        Assert.True(infoHidden.Result, "Pressing 'I' again should close the media info overlay.");
    }

    [Fact]
    public void KeyboardShortcut_ToggleFullscreenAndEscapeRestoresWindow()
    {
        using var session = LuminaAppSession.LaunchWithTestImages();

        IntPtr hwnd = session.MainWindow.Properties.NativeWindowHandle.Value;
        Assert.NotEqual(IntPtr.Zero, hwnd);

        // Ensure window starts in Normal or known bounds
        Assert.True(Win32WindowInterop.GetWindowRect(hwnd, out var preRect));
        var monitorInfo = Win32WindowInterop.GetMonitorInfoForWindow(hwnd);

        // Enter fullscreen with 'F'
        Win32WindowInterop.PostKeyPress(hwnd, (int)VirtualKeyShort.KEY_F);
        var enteredFullscreen = Retry.WhileFalse(() =>
        {
            if (!Win32WindowInterop.GetWindowRect(hwnd, out var fsRect)) return false;
            return Math.Abs(fsRect.Left - monitorInfo.rcMonitor.Left) <= 2 &&
                   Math.Abs(fsRect.Top - monitorInfo.rcMonitor.Top) <= 2 &&
                   Math.Abs(fsRect.Right - monitorInfo.rcMonitor.Right) <= 2 &&
                   Math.Abs(fsRect.Bottom - monitorInfo.rcMonitor.Bottom) <= 2;
        }, TimeSpan.FromSeconds(5));

        Assert.True(enteredFullscreen.Result, "Pressing 'F' should expand MainWindow to full monitor bounds.");

        // Exit fullscreen with Escape
        Win32WindowInterop.PostKeyPress(hwnd, (int)VirtualKeyShort.ESCAPE);
        var exitedFullscreen = Retry.WhileFalse(() =>
        {
            if (!Win32WindowInterop.GetWindowRect(hwnd, out var afterRect)) return false;
            return Math.Abs(afterRect.Width - preRect.Width) <= 4 &&
                   Math.Abs(afterRect.Height - preRect.Height) <= 4;
        }, TimeSpan.FromSeconds(5));

        Assert.True(exitedFullscreen.Result, "Pressing 'Escape' should restore MainWindow from fullscreen.");
    }

    private static bool IsElementVisible(FlaUI.Core.AutomationElements.AutomationElement? element)
    {
        if (element is null) return false;
        try
        {
            return !element.Properties.IsOffscreen.ValueOrDefault;
        }
        catch
        {
            return false;
        }
    }
}
