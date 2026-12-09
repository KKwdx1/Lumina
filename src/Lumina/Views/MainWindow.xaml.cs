using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using Lumina.Models;
using Lumina.Services;

namespace Lumina.Views;

public partial class MainWindow : Window
{
    private readonly AppSettings _settings;
    private readonly FolderNavigator _navigator = new();
    private readonly ImageLoaderService _imageLoader = new();
    private readonly MpvPlayer _mpv = new();
    private HudOverlayWindow? _hud;
    private HelpWindow? _helpWindow;

    private CancellationTokenSource? _loadCts;
    private LoadedImageResult? _currentImage;
    private readonly DispatcherTimer _animTimer = new();
    private int _animFrameIndex;

    // Photo transform state
    private double _zoomFactor = 1.0;
    private int _rotationDegrees;
    private bool _flipH;
    private bool _flipV;
    private bool _isPanning;
    private System.Windows.Point _panStartMouse;
    private double _panStartX;
    private double _panStartY;

    // Fullscreen state
    private bool _isFullscreen;
    private WindowState _preFullscreenState;
    private Rect _preFullscreenBounds;

    // Video state
    private bool _mpvInitialized;
    private bool _mpvInitFailed;
    private int _activeMp3Jobs;

    public bool HasMedia => _navigator.CurrentItem != null;
    public MediaItem? CurrentMediaItem => _navigator.CurrentItem;
    public bool IsCropActive => CropOverlay.IsActive;
    public bool IsFullscreen => _isFullscreen;
    public bool ShouldKeepHudAlwaysVisible => !_isFullscreen && WindowState == WindowState.Normal;

    public MainWindow(AppSettings settings, string? initialPath)
    {
        InitializeComponent();
        _settings = settings;

        ApplySavedWindowBounds();

        _navigator.CurrentItemChanged += OnCurrentItemChanged;
        _navigator.PlaylistUpdated += OnPlaylistUpdated;
        _navigator.WrapNotification += msg => Dispatcher.BeginInvoke(() => _hud?.ShowToast(msg));

        _mpv.FileLoaded += OnMpvFileLoaded;
        _mpv.PositionChanged += pos => Dispatcher.BeginInvoke(() => _hud?.UpdateVideoTime(pos, _mpv.Duration));
        _mpv.DurationChanged += dur => Dispatcher.BeginInvoke(() => _hud?.UpdateVideoTime(_mpv.Position, dur));
        _mpv.PauseChanged += paused => Dispatcher.BeginInvoke(() => _hud?.UpdateVideoPlayState(paused));
        _mpv.EndOfFileReached += OnMpvEndOfFile;

        _animTimer.Tick += OnAnimationTick;

        CropOverlay.CropConfirmed += OnCropConfirmed;
        CropOverlay.CropCancelled += EndPhotoCrop;

        Loaded += (_, _) =>
        {
            InitializeHudOverlay();
            if (!string.IsNullOrWhiteSpace(initialPath))
            {
                OpenPath(initialPath);
            }
        };

        LocationChanged += (_, _) => SyncHudBounds();
        RootContainer.SizeChanged += (_, _) => SyncHudBounds();
        SizeChanged += (_, _) =>
        {
            SyncHudBounds();
            _ = Dispatcher.BeginInvoke(() =>
            {
                _hud?.NotifyViewportPadding();
                UpdateZoomPercentDisplay();
            }, DispatcherPriority.Loaded);
        };
        PhotoViewport.SizeChanged += (_, _) =>
        {
            UpdateZoomPercentDisplay();
            SyncCropImageBounds();
        };
        PhotoImage.SizeChanged += (_, _) => SyncCropImageBounds();
        StateChanged += OnWindowStateChanged;
        PreviewKeyDown += (_, e) => HandleSharedKeyDown(e);
        ComponentDispatcher.ThreadPreprocessMessage += OnThreadPreprocessMessage;

        DragOver += (_, e) =>
        {
            e.Effects = e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop)
                ? System.Windows.DragDropEffects.Copy
                : System.Windows.DragDropEffects.None;
            e.Handled = true;
        };
        Drop += (_, e) => HandleFileDrop(e);

        Closing += OnWindowClosing;
    }

    private void ApplySavedWindowBounds()
    {
        Width = Math.Clamp(_settings.WindowWidth, 520, SystemParameters.VirtualScreenWidth);
        Height = Math.Clamp(_settings.WindowHeight, 360, SystemParameters.VirtualScreenHeight);
        if (!double.IsNaN(_settings.WindowLeft) && !double.IsNaN(_settings.WindowTop))
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = Math.Clamp(_settings.WindowLeft, SystemParameters.VirtualScreenLeft,
                SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 200);
            Top = Math.Clamp(_settings.WindowTop, SystemParameters.VirtualScreenTop,
                SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 150);
        }
        if (_settings.IsMaximized)
        {
            WindowState = WindowState.Maximized;
        }
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (PresentationSource.FromVisual(this) is HwndSource source)
        {
            source.AddHook(WndProc);
        }
        ApplyDwmWindowStyle();
        DisableWindowIme(new WindowInteropHelper(this).Handle);
    }

    public static void DisableWindowIme(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        try { _ = ImmAssociateContext(hwnd, IntPtr.Zero); } catch { }
    }

    private void ApplyDwmWindowStyle()
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;

            int darkMode = 1;
            _ = DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkMode, sizeof(int));

            int cornerPref = (_isFullscreen || WindowState == WindowState.Maximized)
                ? DWMWCP_DONOTROUND
                : DWMWCP_ROUND;
            _ = DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerPref, sizeof(int));
        }
        catch { }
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
                    var rcWork = info.rcWork;
                    var rcMonitor = info.rcMonitor;
                    mmi.ptMaxPosition.X = Math.Abs(rcWork.Left - rcMonitor.Left);
                    mmi.ptMaxPosition.Y = Math.Abs(rcWork.Top - rcMonitor.Top);
                    mmi.ptMaxSize.X = Math.Abs(rcWork.Right - rcWork.Left);
                    mmi.ptMaxSize.Y = Math.Abs(rcWork.Bottom - rcWork.Top);

                    var dpi = VisualTreeHelper.GetDpi(this);
                    if (MinWidth > 0 && double.IsFinite(MinWidth))
                        mmi.ptMinTrackSize.X = Math.Max(mmi.ptMinTrackSize.X, (int)Math.Ceiling(MinWidth * dpi.DpiScaleX));
                    if (MinHeight > 0 && double.IsFinite(MinHeight))
                        mmi.ptMinTrackSize.Y = Math.Max(mmi.ptMinTrackSize.Y, (int)Math.Ceiling(MinHeight * dpi.DpiScaleY));

                    Marshal.StructureToPtr(mmi, lParam, true);
                    handled = true;
                }
            }
        }
        return IntPtr.Zero;
    }

    private const uint MONITOR_DEFAULTTONEAREST = 0x00000002;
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

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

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

    private void InitializeHudOverlay()
    {
        _hud = new HudOverlayWindow(this)
        {
            Owner = this
        };
        _hud.MediaViewportPaddingChanged += margin =>
        {
            VideoHost.Margin = margin;
            PhotoViewport.Margin = margin;
        };
        _hud.BindPlaylist(_navigator.Items);
        _hud.UpdateVolumeUi(_settings.Volume, _settings.IsMuted);
        _hud.UpdateEndActionUi(_settings.VideoEndAction);
        _hud.SetFilmstripVisible(_settings.ShowFilmstrip);
        _hud.SetMode(false, false, false);
        _hud.UpdateMaxIcon(WindowState == WindowState.Maximized || _isFullscreen);
        _hud.Show();
        SyncHudBounds();
    }

    private void SyncHudBounds()
    {
        if (_hud is null || !IsLoaded) return;

        if (WindowState == WindowState.Minimized)
        {
            _hud.Hide();
            return;
        }

        if (!_hud.IsVisible)
            _hud.Show();

        var source = PresentationSource.FromVisual(this);
        if (source?.CompositionTarget is null) return;

        try
        {
            var topLeftPx = RootContainer.PointToScreen(new System.Windows.Point(0, 0));
            var fromDevice = source.CompositionTarget.TransformFromDevice;
            var topLeftDip = fromDevice.Transform(topLeftPx);

            // In Normal windowed mode, inset HUD by 6px so WindowChrome's 6px resize border stays 100% unobstructed
            double inset = ShouldKeepHudAlwaysVisible ? 6.0 : 0.0;
            _hud.Left = topLeftDip.X + inset;
            _hud.Top = topLeftDip.Y + inset;
            _hud.Width = Math.Max(0, RootContainer.ActualWidth - inset * 2);
            _hud.Height = Math.Max(0, RootContainer.ActualHeight - inset * 2);
        }
        catch { }
    }

    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        ApplyDwmWindowStyle();
        _hud?.UpdateMaxIcon(WindowState == WindowState.Maximized || _isFullscreen);
        _hud?.OnHostWindowModeChanged();

        Dispatcher.BeginInvoke(() =>
        {
            SyncHudBounds();
            _hud?.NotifyViewportPadding();
        }, DispatcherPriority.Loaded);
    }

    private void OnWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        _animTimer.Stop();
        _loadCts?.Cancel();

        if (!_isFullscreen)
        {
            _settings.IsMaximized = WindowState == WindowState.Maximized;
            var rect = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
            if (rect.Width >= 400 && rect.Height >= 300)
            {
                _settings.WindowLeft = rect.Left;
                _settings.WindowTop = rect.Top;
                _settings.WindowWidth = rect.Width;
                _settings.WindowHeight = rect.Height;
            }
        }
        SettingsService.Save(_settings);

        ComponentDispatcher.ThreadPreprocessMessage -= OnThreadPreprocessMessage;
        _navigator.Dispose();
        _mpv.Dispose();
        _helpWindow?.Close();
        _hud?.Close();
    }

    private void OnThreadPreprocessMessage(ref MSG msg, ref bool handled)
    {
        const int WM_KEYDOWN = 0x0100;
        const int VK_SPACE = 0x20;
        if (handled || msg.message != WM_KEYDOWN || msg.wParam.ToInt32() != VK_SPACE)
            return;

        if (!IsActive && (_hud is null || !_hud.IsActive))
            return;

        if (CurrentMediaItem?.IsVideo == true && !IsCropActive)
        {
            ToggleVideoPlayPause();
            _hud?.WakeHud();
            handled = true;
        }
    }

    // =========================================================================
    // File / Folder Navigation
    // =========================================================================

    public void OpenPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        EndPhotoCrop();

        bool loaded = _navigator.LoadFromPath(path, _settings.SortMode);
        if (!loaded)
        {
            _hud?.ShowToast("此路徑中找不到支援的相片或影片");
        }
        ActivateWindow();
    }

    public void ActivateWindow()
    {
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
        SyncHudBounds();
    }

    public void PromptOpenFile()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "選擇相片或影片",
            Filter = "所有支援的媒體|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.webp;*.heic;*.heif;*.avif;*.tif;*.tiff;*.svg;*.ico;*.dng;*.cr2;*.cr3;*.nef;*.arw;*.mp4;*.mkv;*.mov;*.avi;*.webm;*.wmv;*.flv;*.ts;*.m4v|所有檔案 (*.*)|*.*"
        };
        if (dlg.ShowDialog(this) == true)
            OpenPath(dlg.FileName);
    }

    public void HandleFileDrop(System.Windows.DragEventArgs e)
    {
        if (e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop))
        {
            if (e.Data.GetData(System.Windows.DataFormats.FileDrop) is string[] paths && paths.Length > 0)
            {
                OpenPath(paths[0]);
            }
        }
        e.Handled = true;
    }

    public void NavigateNext()
    {
        if (IsCropActive) return;
        _navigator.MoveNext();
    }

    public void NavigatePrevious()
    {
        if (IsCropActive) return;
        _navigator.MovePrevious();
    }

    public void SelectMediaItem(MediaItem item)
    {
        if (IsCropActive) EndPhotoCrop();
        _navigator.SelectItem(item);
    }

    private void OnPlaylistUpdated()
    {
        var cur = _navigator.CurrentItem;
        if (cur != null)
            _hud?.UpdateHeader(cur.FileName, _navigator.CurrentIndex, _navigator.Count, BuildHeaderSummary(cur));
    }

    private void OnCurrentItemChanged(MediaItem? item)
    {
        var oldCts = _loadCts;
        _loadCts = new CancellationTokenSource();
        if (oldCts is not null)
        {
            try { oldCts.Cancel(); } catch { }
            oldCts.Dispose();
        }
        var ct = _loadCts.Token;
        _ = HandleCurrentItemChangedAsync(item, ct);
    }

    private async Task HandleCurrentItemChangedAsync(MediaItem? item, CancellationToken ct)
    {
        try
        {
            _animTimer.Stop();
            EndPhotoCrop();

            if (item is null)
            {
                StopVideo();
                _currentImage = null;
                PhotoImage.Source = null;
                PhotoViewport.Visibility = Visibility.Collapsed;
                VideoHost.Visibility = Visibility.Collapsed;
                WelcomePanel.Visibility = Visibility.Visible;
                Title = "Lumina";
                _hud?.UpdateHeader("Lumina", -1, 0, "");
                _hud?.SetMode(false, false, false);
                return;
            }

            WelcomePanel.Visibility = Visibility.Collapsed;
            Title = $"{item.FileName} - Lumina";
            _hud?.UpdateHeader(item.FileName, _navigator.CurrentIndex, _navigator.Count, BuildHeaderSummary(item));
            if (_settings.ShowFilmstrip)
                _hud?.ScrollFilmstripTo(item);

            if (item.IsVideo)
            {
                await ShowVideoAsync(item);
            }
            else
            {
                await ShowImageAsync(item, ct);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            LoadingBadge.Visibility = Visibility.Collapsed;
            _hud?.ShowToast($"載入失敗：{ex.Message}");
        }
    }

    private string BuildHeaderSummary(MediaItem item)
    {
        return $"{item.Extension.TrimStart('.').ToUpperInvariant()} · {MediaFormatRegistry.FormatFileSize(item.FileSize)}";
    }

    // =========================================================================
    // Image Display, Animation, Zoom/Pan/Rotate/Flip
    // =========================================================================

    private async Task ShowImageAsync(MediaItem item, CancellationToken ct)
    {
        StopVideo();
        VideoHost.Visibility = Visibility.Collapsed;
        PhotoViewport.Visibility = Visibility.Visible;

        _hud?.SetMode(true, isVideo: false, isCropActive: false);

        // Only show loading badge if decoding takes >120ms (avoids flicker on cached/fast images)
        var loadTask = _imageLoader.LoadAsync(item, ct);
        if (!loadTask.IsCompleted)
        {
            var delayTask = Task.Delay(120, ct);
            var completed = await Task.WhenAny(loadTask, delayTask);
            if (completed == delayTask && !ct.IsCancellationRequested)
                LoadingBadge.Visibility = Visibility.Visible;
        }

        var loaded = await loadTask;
        if (ct.IsCancellationRequested) return;
        LoadingBadge.Visibility = Visibility.Collapsed;

        if (loaded is null)
        {
            PhotoImage.Source = null;
            _currentImage = null;
            _hud?.ShowToast($"無法解碼影像：{item.FileName}");
            return;
        }

        ResetPhotoTransform();
        _currentImage = loaded;
        PhotoImage.Source = loaded.FirstFrame;

        string summary = $"{loaded.PixelWidth}×{loaded.PixelHeight} · {loaded.FormatName} · {MediaFormatRegistry.FormatFileSize(item.FileSize)}";
        _hud?.UpdateHeader(item.FileName, _navigator.CurrentIndex, _navigator.Count, summary);
        _hud?.RefreshInfoPanelIfOpen(BuildMediaInfoDetails(item));
        _ = Dispatcher.BeginInvoke(UpdateZoomPercentDisplay, DispatcherPriority.Loaded);

        if (loaded.IsAnimated && loaded.AnimationFrames != null)
        {
            _animFrameIndex = 0;
            _animTimer.Interval = TimeSpan.FromMilliseconds(loaded.AnimationFrames[0].DelayMs);
            _animTimer.Start();
        }

        // Background preload +/- 2 adjacent images
        _imageLoader.PreloadNeighbors(_navigator.GetPreloadNeighbors(2));
    }

    private void OnAnimationTick(object? sender, EventArgs e)
    {
        if (_currentImage?.AnimationFrames is not { Count: > 1 } frames)
        {
            _animTimer.Stop();
            return;
        }

        _animFrameIndex = (_animFrameIndex + 1) % frames.Count;
        var frame = frames[_animFrameIndex];
        PhotoImage.Source = frame.Image;
        _animTimer.Interval = TimeSpan.FromMilliseconds(frame.DelayMs);
    }

    public void ResetPhotoTransform()
    {
        _zoomFactor = 1.0;
        _rotationDegrees = 0;
        _flipH = false;
        _flipV = false;
        PhotoZoom.ScaleX = 1.0;
        PhotoZoom.ScaleY = 1.0;
        PhotoRotate.Angle = 0;
        PhotoFlipScale.ScaleX = 1;
        PhotoFlipScale.ScaleY = 1;
        PhotoPan.X = 0;
        PhotoPan.Y = 0;
        UpdateZoomPercentDisplay();
    }

    public void ResetPhotoZoomAndPan()
    {
        if (!HasMedia || CurrentMediaItem!.IsVideo || IsCropActive) return;
        _zoomFactor = 1.0;
        PhotoZoom.ScaleX = 1.0;
        PhotoZoom.ScaleY = 1.0;
        PhotoPan.X = 0;
        PhotoPan.Y = 0;
        UpdateZoomPercentDisplay();
    }

    private double GetFitToRealPixelRatio()
    {
        if (_currentImage is null || PhotoImage.ActualWidth <= 0 || PhotoImage.ActualHeight <= 0)
            return 1.0;

        bool swapped = _rotationDegrees % 180 != 0;
        double realW = swapped ? _currentImage.PixelHeight : _currentImage.PixelWidth;
        if (realW <= 0) return 1.0;

        var layoutBounds = PhotoImage.LayoutTransform.TransformBounds(
            new Rect(0, 0, PhotoImage.ActualWidth, PhotoImage.ActualHeight));
        var dpi = VisualTreeHelper.GetDpi(this);
        double displayedPhysicalW = layoutBounds.Width * dpi.DpiScaleX;
        return displayedPhysicalW / realW;
    }

    public void UpdateZoomPercentDisplay()
    {
        if (_currentImage is null || CurrentMediaItem?.IsVideo == true) return;
        double realRatio = GetFitToRealPixelRatio() * _zoomFactor;
        int pct = Math.Max(1, (int)Math.Round(realRatio * 100.0));
        _hud?.UpdateZoomText($"{pct}%");
    }

    public void SetRealPixelZoom(double targetRealRatio, System.Windows.Point? anchorInViewport = null)
    {
        if (!HasMedia || CurrentMediaItem!.IsVideo || IsCropActive || _currentImage is null) return;
        double fitRatio = GetFitToRealPixelRatio();
        if (fitRatio <= 0) return;

        double targetZoom = Math.Clamp(targetRealRatio / fitRatio, 0.05, 30.0);
        if (anchorInViewport.HasValue)
            ZoomToPoint(targetZoom, anchorInViewport.Value);
        else
            ZoomToPoint(targetZoom, new System.Windows.Point(PhotoViewport.ActualWidth / 2, PhotoViewport.ActualHeight / 2));
    }

    public void ZoomBy(double factor, System.Windows.Point? anchorInViewport = null)
    {
        if (!HasMedia || CurrentMediaItem!.IsVideo || IsCropActive) return;
        double targetZoom = Math.Clamp(_zoomFactor * factor, 0.05, 30.0);
        var anchor = anchorInViewport ?? new System.Windows.Point(PhotoViewport.ActualWidth / 2, PhotoViewport.ActualHeight / 2);
        ZoomToPoint(targetZoom, anchor);
    }

    private void ZoomToPoint(double newZoom, System.Windows.Point anchor)
    {
        double oldZoom = _zoomFactor;
        if (oldZoom <= 0) oldZoom = 1.0;

        double cx = PhotoViewport.ActualWidth / 2.0;
        double cy = PhotoViewport.ActualHeight / 2.0;
        double dx = anchor.X - cx;
        double dy = anchor.Y - cy;

        double ratio = newZoom / oldZoom;
        PhotoPan.X = dx - (dx - PhotoPan.X) * ratio;
        PhotoPan.Y = dy - (dy - PhotoPan.Y) * ratio;

        _zoomFactor = newZoom;
        PhotoZoom.ScaleX = _zoomFactor;
        PhotoZoom.ScaleY = _zoomFactor;

        if (Math.Abs(_zoomFactor - 1.0) < 0.02)
        {
            _zoomFactor = 1.0;
            PhotoZoom.ScaleX = 1.0;
            PhotoZoom.ScaleY = 1.0;
            PhotoPan.X = 0;
            PhotoPan.Y = 0;
        }
        UpdateZoomPercentDisplay();
    }

    public void RotatePhoto(int deltaDegrees)
    {
        if (!HasMedia || CurrentMediaItem!.IsVideo || IsCropActive) return;
        _rotationDegrees = (_rotationDegrees + deltaDegrees + 360) % 360;
        PhotoRotate.Angle = _rotationDegrees;
        // Reset zoom/pan so the rotated photo fits cleanly inside the viewport
        _zoomFactor = 1.0;
        PhotoZoom.ScaleX = 1.0;
        PhotoZoom.ScaleY = 1.0;
        PhotoPan.X = 0;
        PhotoPan.Y = 0;
        _ = Dispatcher.BeginInvoke(UpdateZoomPercentDisplay, DispatcherPriority.Loaded);
    }

    public void FlipPhoto(bool horizontal)
    {
        if (!HasMedia || CurrentMediaItem!.IsVideo || IsCropActive) return;
        if (horizontal) _flipH = !_flipH;
        else _flipV = !_flipV;
        PhotoFlipScale.ScaleX = _flipH ? -1 : 1;
        PhotoFlipScale.ScaleY = _flipV ? -1 : 1;
    }

    private void PhotoViewport_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (IsCropActive) return;
        double factor = e.Delta > 0 ? 1.18 : 1.0 / 1.18;
        ZoomBy(factor, e.GetPosition(PhotoViewport));
        e.Handled = true;
    }

    private void PhotoViewport_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (IsCropActive) return;
        if (e.ClickCount == 2)
        {
            var clickPos = e.GetPosition(PhotoViewport);
            if (_zoomFactor > 1.02)
            {
                ResetPhotoZoomAndPan();
            }
            else
            {
                // Zoom into clicked spot: use 100% real pixel size if image is larger than viewport, otherwise 2.5x fit
                double fitRatio = GetFitToRealPixelRatio();
                double targetZoom = fitRatio < 0.85 ? (1.0 / fitRatio) : 2.5;
                ZoomToPoint(Math.Clamp(targetZoom, 1.5, 20.0), clickPos);
            }
            e.Handled = true;
            return;
        }
        _isPanning = true;
        _panStartMouse = e.GetPosition(PhotoViewport);
        _panStartX = PhotoPan.X;
        _panStartY = PhotoPan.Y;
        PhotoViewport.CaptureMouse();
    }

    private void PhotoViewport_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_isPanning && e.LeftButton == MouseButtonState.Pressed)
        {
            var pos = e.GetPosition(PhotoViewport);
            PhotoPan.X = _panStartX + (pos.X - _panStartMouse.X);
            PhotoPan.Y = _panStartY + (pos.Y - _panStartMouse.Y);
        }
    }

    private void PhotoViewport_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_isPanning)
        {
            _isPanning = false;
            PhotoViewport.ReleaseMouseCapture();
        }
    }

    private void PhotoViewport_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!IsCropActive)
            ShowMediaContextMenu(this);
    }

    // =========================================================================
    // Photo Cropping
    // =========================================================================

    public void BeginPhotoCrop()
    {
        if (CurrentMediaItem is null || CurrentMediaItem.IsVideo || _currentImage is null) return;
        if (CurrentMediaItem.Kind == MediaKind.AnimatedImage && _currentImage.IsAnimated)
        {
            _hud?.ShowToast("動態圖暫不支援裁切，僅支援靜態照片");
            return;
        }

        // Reset zoom & pan to fit cleanly so overlay coordinates map 1:1
        _zoomFactor = 1.0;
        PhotoZoom.ScaleX = 1.0;
        PhotoZoom.ScaleY = 1.0;
        PhotoPan.X = 0;
        PhotoPan.Y = 0;

        // Switch HUD into crop mode FIRST so PhotoViewport receives its final crop-mode margins before measuring bounds
        _hud?.SetMode(true, false, isCropActive: true);
        RootContainer.UpdateLayout();

        // Compute displayed bounding rect of the image (accounting for 90/270 rotation)
        bool swapped = _rotationDegrees % 180 != 0;
        int effW = swapped ? _currentImage.PixelHeight : _currentImage.PixelWidth;
        int effH = swapped ? _currentImage.PixelWidth : _currentImage.PixelHeight;

        var imgBounds = GetDisplayedPhotoBounds();
        if (imgBounds.Width < 10 || imgBounds.Height < 10)
        {
            _hud?.SetMode(HasMedia, CurrentMediaItem?.IsVideo == true, isCropActive: false);
            return;
        }

        CropOverlay.BeginCrop(imgBounds, effW, effH, ImageCropService.CanOverwrite(CurrentMediaItem.FullPath));
    }

    private Rect GetDisplayedPhotoBounds()
    {
        if (PhotoImage.ActualWidth <= 0 || PhotoImage.ActualHeight <= 0)
            return Rect.Empty;
        return PhotoImage.TransformToAncestor(RootContainer)
            .TransformBounds(new Rect(0, 0, PhotoImage.ActualWidth, PhotoImage.ActualHeight));
    }

    private void SyncCropImageBounds()
    {
        if (!IsCropActive) return;
        _ = Dispatcher.BeginInvoke(() =>
        {
            if (!IsCropActive) return;
            var bounds = GetDisplayedPhotoBounds();
            if (bounds.Width >= 10 && bounds.Height >= 10)
                CropOverlay.UpdateImageBounds(bounds);
        }, DispatcherPriority.Loaded);
    }

    public void EndPhotoCrop()
    {
        if (!CropOverlay.IsActive) return;
        CropOverlay.EndCrop();
        _hud?.SetMode(HasMedia, CurrentMediaItem?.IsVideo == true, isCropActive: false);
    }

    private void OnCropConfirmed(Int32Rect pixelRect, CropSaveMode mode)
    {
        _ = HandleCropConfirmedAsync(pixelRect, mode);
    }

    private async Task HandleCropConfirmedAsync(Int32Rect pixelRect, CropSaveMode mode)
    {
        var item = CurrentMediaItem;
        if (item is null) return;

        EndPhotoCrop();
        LoadingBadge.Visibility = Visibility.Visible;

        try
        {
            var res = await ImageCropService.CropAsync(
                item.FullPath, pixelRect, _rotationDegrees, _flipH, _flipV, mode);

            _hud?.ShowToast(res.Message);

            if (res.Success && mode == CropSaveMode.OverwriteOriginal)
            {
                _imageLoader.Invalidate(item.FullPath);
                item.Thumbnail = null;
                OnCurrentItemChanged(item);
            }
        }
        catch (Exception ex)
        {
            _hud?.ShowToast($"裁切失敗：{ex.Message}");
        }
        finally
        {
            LoadingBadge.Visibility = Visibility.Collapsed;
        }
    }

    // =========================================================================
    // Video Playback (libmpv) & Background MP3 Conversion
    // =========================================================================

    private Task ShowVideoAsync(MediaItem item)
    {
        PhotoViewport.Visibility = Visibility.Collapsed;
        PhotoImage.Source = null;
        _currentImage = null;
        VideoHost.Visibility = Visibility.Visible;

        EnsureMpvInitialized();
        _hud?.SetMode(true, isVideo: true, isCropActive: false);

        if (_mpvInitialized)
        {
            _mpv.SetLoopFile(_settings.VideoEndAction == VideoEndAction.Loop);
            _mpv.SetSpeed(1.0);
            _hud?.UpdateSpeedUi(1.0);
            _mpv.LoadFile(item.FullPath);
        }
        return Task.CompletedTask;
    }

    private void EnsureMpvInitialized()
    {
        if (_mpvInitialized || _mpvInitFailed) return;
        try
        {
            // Force WinForms handle creation
            var handle = VideoPanel.Handle;
            DisableWindowIme(handle);
            _mpv.Initialize(
                handle,
                _settings.HardwareDecoding,
                _settings.Volume,
                _settings.IsMuted,
                _settings.VideoEndAction == VideoEndAction.Loop);
            _mpvInitialized = true;
        }
        catch (Exception ex)
        {
            _mpvInitFailed = true;
            _hud?.ShowToast($"影片引擎初始化失敗：{ex.Message}");
        }
    }

    private void StopVideo()
    {
        if (_mpvInitialized)
            _mpv.Stop();
    }

    private void OnMpvFileLoaded()
    {
        Dispatcher.BeginInvoke(() =>
        {
            var item = CurrentMediaItem;
            if (item is null || !item.IsVideo) return;

            var res = _mpv.GetResolutionText();
            string summary = string.IsNullOrEmpty(res)
                ? BuildHeaderSummary(item)
                : $"{res} · {BuildHeaderSummary(item)}";
            _hud?.UpdateHeader(item.FileName, _navigator.CurrentIndex, _navigator.Count, summary);
            _hud?.RefreshInfoPanelIfOpen(BuildMediaInfoDetails(item));
        });
    }

    private void OnMpvEndOfFile()
    {
        if (_settings.VideoEndAction == VideoEndAction.NextFile)
        {
            Dispatcher.BeginInvoke(NavigateNext);
        }
    }

    public void ToggleVideoPlayPause()
    {
        if (CurrentMediaItem?.IsVideo == true && _mpvInitialized)
            _mpv.TogglePause();
    }

    public void SeekVideoAbsolute(double seconds, bool resumePlayback = false)
    {
        if (CurrentMediaItem?.IsVideo == true && _mpvInitialized)
        {
            _mpv.SeekAbsolute(seconds);
            if (resumePlayback && _mpv.IsPaused)
                _mpv.SetPaused(false);
        }
    }

    public void SetVolume(double vol)
    {
        _settings.Volume = Math.Clamp(vol, 0, 100);
        if (_settings.Volume > 0 && _settings.IsMuted)
        {
            _settings.IsMuted = false;
            if (_mpvInitialized) _mpv.SetMuted(false);
        }
        if (_mpvInitialized) _mpv.SetVolume(_settings.Volume);
        _hud?.UpdateVolumeUi(_settings.Volume, _settings.IsMuted);
    }

    public void AdjustVolume(double delta)
    {
        SetVolume(_settings.Volume + delta);
        _hud?.ShowToast(_settings.IsMuted ? "靜音" : $"音量 {(int)Math.Round(_settings.Volume)}%");
    }

    public void ToggleMute()
    {
        _settings.IsMuted = !_settings.IsMuted;
        if (_mpvInitialized) _mpv.SetMuted(_settings.IsMuted);
        _hud?.UpdateVolumeUi(_settings.Volume, _settings.IsMuted);
        _hud?.ShowToast(_settings.IsMuted ? "已靜音" : $"音量 {(int)Math.Round(_settings.Volume)}%");
    }

    public void CycleVideoEndAction()
    {
        _settings.VideoEndAction = _settings.VideoEndAction switch
        {
            VideoEndAction.Loop => VideoEndAction.NextFile,
            VideoEndAction.NextFile => VideoEndAction.PauseAtEnd,
            _ => VideoEndAction.Loop
        };
        if (_mpvInitialized)
            _mpv.SetLoopFile(_settings.VideoEndAction == VideoEndAction.Loop);
        _hud?.UpdateEndActionUi(_settings.VideoEndAction);
        _hud?.ShowToast(_settings.VideoEndAction switch
        {
            VideoEndAction.Loop => "播完模式：單片循環",
            VideoEndAction.NextFile => "播完模式：自動下一個檔案",
            _ => "播完模式：停在結尾"
        });
    }

    public void ConvertCurrentVideoToMp3() => _ = ConvertCurrentVideoToMp3Async();

    public async Task ConvertCurrentVideoToMp3Async()
    {
        var item = CurrentMediaItem;
        if (item is null || !item.IsVideo) return;

        string targetPath = item.FullPath;
        string targetName = item.FileName;

        Interlocked.Increment(ref _activeMp3Jobs);
        _hud?.UpdateMp3Progress(true, targetName, 0);
        _hud?.ShowToast($"開始背景轉 MP3：{targetName}");

        try
        {
            var res = await FfmpegService.ConvertVideoToMp3Async(
                targetPath,
                _settings.Mp3BitrateKbps,
                pct => Dispatcher.BeginInvoke(() => _hud?.UpdateMp3Progress(true, targetName, pct)));

            _hud?.ShowToast(res.Message);
        }
        catch (Exception ex)
        {
            _hud?.ShowToast($"轉檔錯誤：{ex.Message}");
        }
        finally
        {
            if (Interlocked.Decrement(ref _activeMp3Jobs) <= 0)
                _hud?.UpdateMp3Progress(false);
        }
    }

    // =========================================================================
    // Keyboard & Mouse Shortcuts
    // =========================================================================

    public void HandleSharedKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        Key key = e.Key == Key.ImeProcessed ? e.ImeProcessedKey : e.Key;

        if (IsCropActive)
        {
            if (key == Key.Enter) { CropOverlay.ConfirmDefault(); e.Handled = true; }
            else if (key == Key.Escape) { EndPhotoCrop(); e.Handled = true; }
            return;
        }

        if (ctrl && key == Key.O && !shift)
        {
            PromptOpenFile();
            e.Handled = true;
            return;
        }

        if (ctrl && shift && key == Key.O && CurrentMediaItem != null)
        {
            RevealInExplorer(CurrentMediaItem.FullPath);
            e.Handled = true;
            return;
        }

        if (ctrl && key == Key.C && CurrentMediaItem?.IsImage == true && _currentImage != null)
        {
            CopyCurrentImageToClipboard();
            e.Handled = true;
            return;
        }

        bool isVideo = CurrentMediaItem?.IsVideo == true;

        switch (key)
        {
            case Key.Escape:
                if (_isFullscreen) ToggleFullscreen();
                else Close();
                e.Handled = true;
                break;

            case Key.F1:
                OpenHelp();
                e.Handled = true;
                break;

            case Key.F:
            case Key.F11:
                ToggleFullscreen();
                e.Handled = true;
                break;

            case Key.Right:
                if (isVideo && ctrl)
                {
                    if (_mpvInitialized) { _mpv.SeekRelative(5); _hud?.WakeHud(); }
                }
                else
                {
                    NavigateNext();
                }
                e.Handled = true;
                break;

            case Key.Left:
                if (isVideo && ctrl)
                {
                    if (_mpvInitialized) { _mpv.SeekRelative(-5); _hud?.WakeHud(); }
                }
                else
                {
                    NavigatePrevious();
                }
                e.Handled = true;
                break;

            case Key.PageDown:
                NavigateNext();
                e.Handled = true;
                break;

            case Key.PageUp:
                NavigatePrevious();
                e.Handled = true;
                break;

            case Key.Space:
                if (isVideo)
                {
                    ToggleVideoPlayPause();
                    e.Handled = true;
                }
                break;

            case Key.M:
                if (isVideo) { ToggleMute(); e.Handled = true; }
                break;

            case Key.Up:
                if (isVideo && ctrl) { AdjustVolume(5); e.Handled = true; }
                else if (HasMedia) { ToggleFilmstrip(); e.Handled = true; }
                break;

            case Key.Down:
                if (isVideo && ctrl) { AdjustVolume(-5); e.Handled = true; }
                else if (HasMedia) { ToggleFilmstrip(); e.Handled = true; }
                break;

            case Key.I:
                ToggleInfoHud();
                e.Handled = true;
                break;

            case Key.T:
                ToggleFilmstrip();
                e.Handled = true;
                break;

            case Key.C when !ctrl:
                if (!isVideo && HasMedia) { BeginPhotoCrop(); e.Handled = true; }
                break;

            case Key.R:
                if (!isVideo && HasMedia) { RotatePhoto(shift ? -90 : 90); e.Handled = true; }
                break;

            case Key.D0:
            case Key.NumPad0:
                if (!isVideo && HasMedia) { ResetPhotoZoomAndPan(); e.Handled = true; }
                break;

            case Key.D1:
            case Key.NumPad1:
                if (!isVideo && HasMedia) { SetRealPixelZoom(1.0); e.Handled = true; }
                break;

            case Key.OemPlus:
            case Key.Add:
                if (!isVideo && HasMedia) { ZoomBy(1.2); e.Handled = true; }
                break;

            case Key.OemMinus:
            case Key.Subtract:
                if (!isVideo && HasMedia) { ZoomBy(1.0 / 1.2); e.Handled = true; }
                break;

            case Key.Delete:
                if (HasMedia) { DeleteCurrentFile(); e.Handled = true; }
                break;
        }
    }

    private void RootContainer_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        // HUD is woken by the 4-edge trigger strips in HudOverlayWindow (avoids resize flicker while viewing/panning)
    }

    private void RootContainer_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.XButton1) NavigatePrevious();
        else if (e.ChangedButton == MouseButton.XButton2) NavigateNext();
    }

    // =========================================================================
    // Menus, File Operations & Window Chrome Actions
    // =========================================================================

    public void ShowMediaContextMenu(UIElement placementTarget)
    {
        var item = CurrentMediaItem;
        if (item is null) return;

        var menu = new ContextMenu();

        var newWin = new MenuItem { Header = "在新視窗開啟此檔案" };
        newWin.Click += (_, _) => OpenInNewWindow(item.FullPath);
        menu.Items.Add(newWin);

        var reveal = new MenuItem { Header = "在檔案總管中顯示", InputGestureText = "Ctrl+Shift+O" };
        reveal.Click += (_, _) => RevealInExplorer(item.FullPath);
        menu.Items.Add(reveal);

        menu.Items.Add(new Separator());

        if (item.IsVideo)
        {
            var mp3 = new MenuItem { Header = $"轉成 MP3（{_settings.Mp3BitrateKbps} kbps）" };
            mp3.Click += (_, _) => ConvertCurrentVideoToMp3();
            menu.Items.Add(mp3);
        }
        else
        {
            var copy = new MenuItem { Header = "複製圖片到剪貼簿", InputGestureText = "Ctrl+C" };
            copy.Click += (_, _) => CopyCurrentImageToClipboard();
            menu.Items.Add(copy);

            var crop = new MenuItem { Header = "裁切照片", InputGestureText = "C" };
            crop.Click += (_, _) => BeginPhotoCrop();
            menu.Items.Add(crop);

            var rotR = new MenuItem { Header = "順時針旋轉 90°", InputGestureText = "R" };
            rotR.Click += (_, _) => RotatePhoto(90);
            menu.Items.Add(rotR);
        }

        var info = new MenuItem { Header = "媒體資訊", InputGestureText = "I" };
        info.Click += (_, _) => ToggleInfoHud();
        menu.Items.Add(info);

        menu.Items.Add(new Separator());

        var del = new MenuItem { Header = "移至資源回收筒", InputGestureText = "Delete" };
        del.Click += (_, _) => DeleteCurrentFile();
        menu.Items.Add(del);

        menu.PlacementTarget = placementTarget;
        menu.IsOpen = true;
    }

    public void ShowThumbnailContextMenu(MediaItem item, UIElement target)
    {
        var menu = new ContextMenu();

        var newWin = new MenuItem { Header = "在新視窗開啟" };
        newWin.Click += (_, _) => OpenInNewWindow(item.FullPath);
        menu.Items.Add(newWin);

        var reveal = new MenuItem { Header = "在檔案總管中顯示" };
        reveal.Click += (_, _) => RevealInExplorer(item.FullPath);
        menu.Items.Add(reveal);

        menu.PlacementTarget = target;
        menu.IsOpen = true;
    }

    public void ShowSortMenu(UIElement target)
    {
        var menu = new ContextMenu { PlacementTarget = target };
        AddSortItem(menu, "Windows 自然檔名排序", SortMode.NaturalName);
        AddSortItem(menu, "修改時間（由新到舊）", SortMode.DateModifiedDesc);
        AddSortItem(menu, "修改時間（由舊到新）", SortMode.DateModifiedAsc);
        AddSortItem(menu, "檔案大小（由大到小）", SortMode.FileSizeDesc);
        AddSortItem(menu, "隨機排序", SortMode.Random);
        menu.IsOpen = true;
    }

    private void AddSortItem(ContextMenu menu, string title, SortMode mode)
    {
        var mi = new MenuItem { Header = title, IsChecked = _settings.SortMode == mode };
        mi.Click += (_, _) =>
        {
            _settings.SortMode = mode;
            _navigator.SetSortMode(mode);
            _hud?.ShowToast($"排序方式：{title}");
        };
        menu.Items.Add(mi);
    }

    public void ShowSpeedMenu(UIElement target)
    {
        var menu = new ContextMenu { PlacementTarget = target };
        double[] speeds = [0.25, 0.5, 0.75, 1.0, 1.25, 1.5, 2.0, 3.0, 4.0];
        foreach (var s in speeds)
        {
            var mi = new MenuItem { Header = $"{s:0.##}x", IsChecked = Math.Abs(_mpv.Speed - s) < 0.01 };
            double speed = s;
            mi.Click += (_, _) =>
            {
                _mpv.SetSpeed(speed);
                _hud?.UpdateSpeedUi(speed);
                _hud?.ShowToast($"播放倍速：{speed:0.##}x");
            };
            menu.Items.Add(mi);
        }
        menu.IsOpen = true;
    }

    public void ShowTracksMenu(UIElement target)
    {
        var menu = new ContextMenu { PlacementTarget = target };

        var subHeader = new MenuItem { Header = "— 字幕軌道 —", IsEnabled = false };
        menu.Items.Add(subHeader);

        var subs = _mpv.GetTracks("sub");
        var noSub = new MenuItem { Header = "關閉字幕", IsChecked = !subs.Any(x => x.Selected) };
        noSub.Click += (_, _) => { _mpv.SetSubtitleTrack(0); _hud?.ShowToast("已關閉字幕"); };
        menu.Items.Add(noSub);

        foreach (var t in subs)
        {
            var mi = new MenuItem { Header = t.DisplayName, IsChecked = t.Selected };
            int id = t.Id;
            mi.Click += (_, _) => { _mpv.SetSubtitleTrack(id); _hud?.ShowToast($"字幕：{t.DisplayName}"); };
            menu.Items.Add(mi);
        }

        menu.Items.Add(new Separator());
        menu.Items.Add(new MenuItem { Header = "— 音訊軌道 —", IsEnabled = false });

        var audios = _mpv.GetTracks("audio");
        foreach (var t in audios)
        {
            var mi = new MenuItem { Header = t.DisplayName, IsChecked = t.Selected };
            int id = t.Id;
            mi.Click += (_, _) => { _mpv.SetAudioTrack(id); _hud?.ShowToast($"音軌：{t.DisplayName}"); };
            menu.Items.Add(mi);
        }

        menu.IsOpen = true;
    }

    public void CopyCurrentImageToClipboard()
    {
        if (_currentImage?.FirstFrame is null) return;
        try
        {
            System.Windows.Clipboard.SetImage(_currentImage.FirstFrame);
            _hud?.ShowToast("已複製圖片至剪貼簿");
        }
        catch (Exception ex)
        {
            _hud?.ShowToast($"複製失敗：{ex.Message}");
        }
    }

    public void DeleteCurrentFile()
    {
        var item = CurrentMediaItem;
        if (item is null) return;

        if (_settings.ConfirmBeforeDelete)
        {
            var ans = System.Windows.MessageBox.Show(
                this,
                $"確定要將「{item.FileName}」移至資源回收筒嗎？",
                "移至資源回收筒",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (ans != MessageBoxResult.Yes) return;
        }

        if (item.IsVideo) StopVideo();
        string path = item.FullPath;
        string name = item.FileName;
        _imageLoader.Invalidate(path);

        if (RecycleBinService.MoveToRecycleBin(path))
        {
            _navigator.RemoveCurrentAndAdvance();
            _hud?.ShowToast($"已移至資源回收筒：{name}");
        }
        else
        {
            _hud?.ShowToast("無法刪除檔案（可能正被其他程式佔用）");
        }
    }

    public static void OpenInNewWindow(string filePath)
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return;
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false };
            psi.ArgumentList.Add("--new-window");
            psi.ArgumentList.Add(filePath);
            Process.Start(psi);
        }
        catch { }
    }

    public static void RevealInExplorer(string filePath)
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{filePath}\"") { UseShellExecute = true });
        }
        catch { }
    }

    public void ToggleInfoHud()
    {
        if (CurrentMediaItem is null) return;
        _hud?.ToggleInfoPanel(BuildMediaInfoDetails(CurrentMediaItem));
    }

    private List<KeyValuePair<string, string>> BuildMediaInfoDetails(MediaItem item)
    {
        var list = new List<KeyValuePair<string, string>>
        {
            new("檔名", item.FileName),
            new("大小", MediaFormatRegistry.FormatFileSize(item.FileSize)),
            new("修改日期", item.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss")),
            new("路徑", Path.GetDirectoryName(item.FullPath) ?? "")
        };

        if (item.IsVideo)
        {
            list.AddRange(_mpv.GetVideoInfoDetails());
        }
        else if (_currentImage != null)
        {
            list.Add(new("解析度", $"{_currentImage.PixelWidth} × {_currentImage.PixelHeight}"));
            list.Add(new("格式", _currentImage.FormatName));
            list.AddRange(_currentImage.ExifDetails);
        }

        return list;
    }

    public void ToggleFilmstrip()
    {
        _settings.ShowFilmstrip = !_settings.ShowFilmstrip;
        _hud?.SetFilmstripVisible(_settings.ShowFilmstrip);
        if (_settings.ShowFilmstrip)
            _hud?.WakeHud();
    }

    public void OpenHelp()
    {
        if (_helpWindow is { IsLoaded: true })
        {
            if (_helpWindow.WindowState == WindowState.Minimized)
                _helpWindow.WindowState = WindowState.Normal;
            _helpWindow.Activate();
            return;
        }

        _helpWindow = new HelpWindow { Owner = this };
        _helpWindow.Closed += (_, _) => _helpWindow = null;
        _helpWindow.Show();
    }

    public void OpenSettings()
    {
        var dlg = new SettingsWindow(_settings) { Owner = this };
        dlg.ShowDialog();
    }

    public void MinimizeWindow() => WindowState = WindowState.Minimized;

    public void ToggleMaximize()
    {
        if (_isFullscreen)
        {
            ToggleFullscreen();
            return;
        }
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    public void ToggleFullscreen()
    {
        if (!_isFullscreen)
        {
            _preFullscreenState = WindowState;
            _preFullscreenBounds = WindowState == WindowState.Normal
                ? new Rect(Left, Top, Width, Height)
                : RestoreBounds;

            var hwnd = new WindowInteropHelper(this).Handle;
            var screen = System.Windows.Forms.Screen.FromHandle(hwnd);
            var source = PresentationSource.FromVisual(this);
            var fromDevice = source?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;

            var topLeft = fromDevice.Transform(new System.Windows.Point(screen.Bounds.Left, screen.Bounds.Top));
            var bottomRight = fromDevice.Transform(new System.Windows.Point(screen.Bounds.Right, screen.Bounds.Bottom));

            // Detach WindowChrome so Windows allows true fullscreen covering the taskbar
            WindowChrome.SetWindowChrome(this, null);
            WindowState = WindowState.Normal;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            Left = topLeft.X;
            Top = topLeft.Y;
            Width = bottomRight.X - topLeft.X;
            Height = bottomRight.Y - topLeft.Y;
            Topmost = true;
            Topmost = false;
            _isFullscreen = true;
        }
        else
        {
            _isFullscreen = false;
            WindowStyle = WindowStyle.None;
            WindowChrome.SetWindowChrome(this, new WindowChrome
            {
                CaptionHeight = 0,
                CornerRadius = new CornerRadius(0),
                GlassFrameThickness = new Thickness(0),
                ResizeBorderThickness = new Thickness(6)
            });
            ResizeMode = ResizeMode.CanResize;
            Left = _preFullscreenBounds.Left;
            Top = _preFullscreenBounds.Top;
            Width = _preFullscreenBounds.Width;
            Height = _preFullscreenBounds.Height;
            WindowState = _preFullscreenState;
        }
        ApplyDwmWindowStyle();
        _hud?.UpdateMaxIcon(_isFullscreen || WindowState == WindowState.Maximized);
        _hud?.OnHostWindowModeChanged();
        Dispatcher.BeginInvoke(() =>
        {
            SyncHudBounds();
            _hud?.NotifyViewportPadding();
        }, DispatcherPriority.Loaded);
    }

    public void BeginWindowDrag()
    {
        if (_isFullscreen) return;
        try { DragMove(); } catch { }
    }

    private void WelcomeOpenBtn_Click(object sender, RoutedEventArgs e) => PromptOpenFile();
    private void WelcomeSettingsBtn_Click(object sender, RoutedEventArgs e) => OpenSettings();
    private void WelcomePanel_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2) PromptOpenFile();
    }
}
