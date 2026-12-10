using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using Lumina.Models;
using Lumina.Services;
using Lumina.Views.Contracts;

namespace Lumina.Controllers;

/// <summary>
/// Manages Win32 window chrome, DWM styling, multi-monitor DPI bounds,
/// physical-pixel fullscreen transitions, and HUD overlay alignment.
/// </summary>
public sealed class WindowChromeController
{
    private readonly Window _window;
    private readonly Func<Window?> _getHudWindow;
    private readonly Func<IHudStateView?> _getHudState;
    private readonly FrameworkElement _rootContainer;

    private bool _isFullscreen;
    private WindowState _preFullscreenState;
    private Rect _preFullscreenBounds;

    public bool IsFullscreen => _isFullscreen;
    public bool ShouldKeepHudAlwaysVisible => !_isFullscreen && _window.WindowState == WindowState.Normal;
    public bool IsMaximizedOrFullscreen => _isFullscreen || _window.WindowState == WindowState.Maximized;

    public WindowChromeController(
        Window window,
        Func<Window?> getHudWindow,
        Func<IHudStateView?> getHudState,
        FrameworkElement rootContainer)
    {
        _window = window;
        _getHudWindow = getHudWindow;
        _getHudState = getHudState;
        _rootContainer = rootContainer;
    }

    public void ApplySavedWindowBounds(AppSettings settings)
    {
        var dpi = VisualTreeHelper.GetDpi(_window);
        Rect workAreaDip = SystemParameters.WorkArea;
        bool hasSavedPos = !double.IsNaN(settings.WindowLeft) && !double.IsNaN(settings.WindowTop);
        bool onValidMonitor = false;

        if (hasSavedPos)
        {
            var pt = new POINT
            {
                X = (int)Math.Round(settings.WindowLeft * dpi.DpiScaleX),
                Y = (int)Math.Round(settings.WindowTop * dpi.DpiScaleY)
            };
            IntPtr monitor = MonitorFromPoint(pt, MONITOR_DEFAULTTONULL);
            if (monitor != IntPtr.Zero)
            {
                var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                if (GetMonitorInfo(monitor, ref info))
                {
                    workAreaDip = WindowBoundsHelper.ComputeFullscreenDipBounds(
                        new WindowBoundsHelper.PixelRect(info.rcWork.Left, info.rcWork.Top, info.rcWork.Right, info.rcWork.Bottom),
                        dpi.DpiScaleX,
                        dpi.DpiScaleY);
                    onValidMonitor = true;
                }
            }
        }

        double reqLeft = onValidMonitor ? settings.WindowLeft : double.NaN;
        double reqTop = onValidMonitor ? settings.WindowTop : double.NaN;
        var clamped = WindowBoundsHelper.ClampWindowBoundsToWorkArea(
            new Rect(reqLeft, reqTop, settings.WindowWidth, settings.WindowHeight),
            workAreaDip,
            _window.MinWidth,
            _window.MinHeight);

        _window.Width = clamped.Width;
        _window.Height = clamped.Height;
        if (onValidMonitor)
        {
            _window.WindowStartupLocation = WindowStartupLocation.Manual;
            _window.Left = clamped.Left;
            _window.Top = clamped.Top;
        }
        else
        {
            _window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        if (settings.IsMaximized)
        {
            _window.WindowState = WindowState.Maximized;
        }
    }

    public void SaveBoundsTo(AppSettings settings)
    {
        if (_isFullscreen) return;

        settings.IsMaximized = _window.WindowState == WindowState.Maximized;
        var rect = _window.WindowState == WindowState.Normal
            ? new Rect(_window.Left, _window.Top, _window.Width, _window.Height)
            : _window.RestoreBounds;
        if (rect.Width >= 400 && rect.Height >= 300)
        {
            settings.WindowLeft = rect.Left;
            settings.WindowTop = rect.Top;
            settings.WindowWidth = rect.Width;
            settings.WindowHeight = rect.Height;
        }
    }

    public void OnSourceInitialized()
    {
        if (PresentationSource.FromVisual(_window) is HwndSource source)
        {
            source.AddHook(WndProc);
        }
        ApplyDwmWindowStyle();
        DisableWindowIme(new WindowInteropHelper(_window).Handle);
    }

    public static void DisableWindowIme(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        try { _ = ImmAssociateContext(hwnd, IntPtr.Zero); } catch { }
    }

    public void ApplyDwmWindowStyle()
    {
        try
        {
            var hwnd = new WindowInteropHelper(_window).Handle;
            if (hwnd == IntPtr.Zero) return;

            int darkMode = 1;
            _ = DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkMode, sizeof(int));

            int cornerPref = (_isFullscreen || _window.WindowState == WindowState.Maximized)
                ? DWMWCP_DONOTROUND
                : DWMWCP_ROUND;
            _ = DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerPref, sizeof(int));
        }
        catch { }
    }

    public void SyncHudBounds()
    {
        var hud = _getHudWindow();
        if (hud is null || !_window.IsLoaded) return;

        if (_window.WindowState == WindowState.Minimized)
        {
            hud.Hide();
            return;
        }

        if (!hud.IsVisible)
            hud.Show();

        var source = PresentationSource.FromVisual(_window);
        if (source?.CompositionTarget is null) return;

        try
        {
            var topLeftPx = _rootContainer.PointToScreen(new System.Windows.Point(0, 0));
            var bottomRightPx = _rootContainer.PointToScreen(new System.Windows.Point(_rootContainer.ActualWidth, _rootContainer.ActualHeight));

            var hudHwnd = new WindowInteropHelper(hud).Handle;
            if (hudHwnd != IntPtr.Zero)
            {
                var dpi = VisualTreeHelper.GetDpi(_window);
                double insetDip = ShouldKeepHudAlwaysVisible ? 6.0 : 0.0;
                int insetX = (int)Math.Round(insetDip * dpi.DpiScaleX);
                int insetY = (int)Math.Round(insetDip * dpi.DpiScaleY);

                int x = (int)Math.Round(topLeftPx.X) + insetX;
                int y = (int)Math.Round(topLeftPx.Y) + insetY;
                int w = Math.Max(0, (int)Math.Round(bottomRightPx.X - topLeftPx.X) - insetX * 2);
                int h = Math.Max(0, (int)Math.Round(bottomRightPx.Y - topLeftPx.Y) - insetY * 2);

                SetWindowPos(hudHwnd, IntPtr.Zero, x, y, w, h, SWP_NOZORDER | SWP_NOACTIVATE);
                return;
            }

            var fromDevice = source.CompositionTarget.TransformFromDevice;
            var topLeftDip = fromDevice.Transform(topLeftPx);

            // In Normal windowed mode, inset HUD by 6px so WindowChrome's 6px resize border stays 100% unobstructed
            double inset = ShouldKeepHudAlwaysVisible ? 6.0 : 0.0;
            hud.Left = topLeftDip.X + inset;
            hud.Top = topLeftDip.Y + inset;
            hud.Width = Math.Max(0, _rootContainer.ActualWidth - inset * 2);
            hud.Height = Math.Max(0, _rootContainer.ActualHeight - inset * 2);
        }
        catch { }
    }

    public void OnWindowStateChanged()
    {
        ApplyDwmWindowStyle();
        var hud = _getHudState();
        hud?.UpdateMaxIcon(IsMaximizedOrFullscreen);
        hud?.OnHostWindowModeChanged();

        _window.Dispatcher.BeginInvoke(() =>
        {
            SyncHudBounds();
            _getHudState()?.NotifyViewportPadding();
        }, DispatcherPriority.Loaded);
    }

    public void Minimize() => _window.WindowState = WindowState.Minimized;

    public void ToggleMaximize()
    {
        if (_isFullscreen)
        {
            ToggleFullscreen();
            return;
        }
        _window.WindowState = _window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    public void ToggleFullscreen()
    {
        if (!_isFullscreen)
        {
            _preFullscreenState = _window.WindowState;
            _preFullscreenBounds = _window.WindowState == WindowState.Normal
                ? new Rect(_window.Left, _window.Top, _window.Width, _window.Height)
                : _window.RestoreBounds;

            var hwnd = new WindowInteropHelper(_window).Handle;
            IntPtr monitor = hwnd != IntPtr.Zero ? MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST) : IntPtr.Zero;
            var monitorInfo = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            bool hasMonitor = monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref monitorInfo);

            _isFullscreen = true;

            // Detach WindowChrome so Windows allows true fullscreen covering the taskbar
            WindowChrome.SetWindowChrome(_window, null);
            _window.WindowState = WindowState.Normal;
            _window.WindowStyle = WindowStyle.None;
            _window.ResizeMode = ResizeMode.NoResize;

            if (hasMonitor)
            {
                // Position directly in Win32 physical pixels to avoid DPI-scaling and multi-monitor DIP drift
                int x = monitorInfo.rcMonitor.Left;
                int y = monitorInfo.rcMonitor.Top;
                int w = monitorInfo.rcMonitor.Right - monitorInfo.rcMonitor.Left;
                int h = monitorInfo.rcMonitor.Bottom - monitorInfo.rcMonitor.Top;
                SetWindowPos(hwnd, IntPtr.Zero, x, y, w, h, SWP_NOZORDER | SWP_FRAMECHANGED | SWP_NOACTIVATE);
            }
            else
            {
                var screen = System.Windows.Forms.Screen.FromHandle(hwnd);
                var dpi = VisualTreeHelper.GetDpi(_window);
                var bounds = WindowBoundsHelper.ComputeFullscreenDipBounds(
                    new WindowBoundsHelper.PixelRect(screen.Bounds.Left, screen.Bounds.Top, screen.Bounds.Right, screen.Bounds.Bottom),
                    dpi.DpiScaleX,
                    dpi.DpiScaleY);
                _window.Left = bounds.Left;
                _window.Top = bounds.Top;
                _window.Width = bounds.Width;
                _window.Height = bounds.Height;
            }

            _window.Topmost = true;
            _window.Topmost = false;
        }
        else
        {
            _isFullscreen = false;
            _window.WindowStyle = WindowStyle.None;
            WindowChrome.SetWindowChrome(_window, new WindowChrome
            {
                CaptionHeight = 0,
                CornerRadius = new CornerRadius(0),
                GlassFrameThickness = new Thickness(0),
                ResizeBorderThickness = new Thickness(6)
            });
            _window.ResizeMode = ResizeMode.CanResize;
            _window.Left = _preFullscreenBounds.Left;
            _window.Top = _preFullscreenBounds.Top;
            _window.Width = _preFullscreenBounds.Width;
            _window.Height = _preFullscreenBounds.Height;
            _window.WindowState = _preFullscreenState;
        }

        ApplyDwmWindowStyle();
        var hud = _getHudState();
        hud?.UpdateMaxIcon(IsMaximizedOrFullscreen);
        hud?.OnHostWindowModeChanged();
        _window.Dispatcher.BeginInvoke(() =>
        {
            SyncHudBounds();
            _getHudState()?.NotifyViewportPadding();
        }, DispatcherPriority.Loaded);
    }

    public void BeginDrag()
    {
        if (_isFullscreen) return;
        try { _window.DragMove(); } catch { }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_GETMINMAXINFO = 0x0024;
        if (msg == WM_GETMINMAXINFO && !_isFullscreen)
        {
            var mmi = Marshal.PtrToStructure<MINMAXINFO>(lParam);
            IntPtr monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
            if (monitor != IntPtr.Zero)
            {
                var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                if (GetMonitorInfo(monitor, ref info))
                {
                    var rcWork = new WindowBoundsHelper.PixelRect(
                        info.rcWork.Left, info.rcWork.Top, info.rcWork.Right, info.rcWork.Bottom);
                    var rcMonitor = new WindowBoundsHelper.PixelRect(
                        info.rcMonitor.Left, info.rcMonitor.Top, info.rcMonitor.Right, info.rcMonitor.Bottom);
                    var dpi = VisualTreeHelper.GetDpi(_window);
                    var calc = WindowBoundsHelper.ComputeMinMaxInfo(
                        rcWork,
                        rcMonitor,
                        _window.MinWidth,
                        _window.MinHeight,
                        dpi.DpiScaleX,
                        dpi.DpiScaleY,
                        mmi.ptMinTrackSize.X,
                        mmi.ptMinTrackSize.Y);

                    mmi.ptMaxPosition.X = calc.MaxPositionX;
                    mmi.ptMaxPosition.Y = calc.MaxPositionY;
                    mmi.ptMaxSize.X = calc.MaxSizeX;
                    mmi.ptMaxSize.Y = calc.MaxSizeY;
                    mmi.ptMinTrackSize.X = calc.MinTrackSizeX;
                    mmi.ptMinTrackSize.Y = calc.MinTrackSizeY;

                    Marshal.StructureToPtr(mmi, lParam, true);
                    handled = true;
                }
            }
        }
        return IntPtr.Zero;
    }

    private const uint MONITOR_DEFAULTTONULL = 0x00000000;
    private const uint MONITOR_DEFAULTTONEAREST = 0x00000002;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_FRAMECHANGED = 0x0020;
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWCP_DONOTROUND = 1;
    private const int DWMWCP_ROUND = 2;

    [DllImport("imm32.dll")]
    private static extern IntPtr ImmAssociateContext(IntPtr hWnd, IntPtr hIMC);

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MINMAXINFO
    {
        public POINT ptReserved;
        public POINT ptMaxSize;
        public POINT ptMaxPosition;
        public POINT ptMinTrackSize;
        public POINT ptMaxTrackSize;
    }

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
