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
using Lumina.Controllers;
using Lumina.Models;
using Lumina.Services;
using Lumina.Views.Contracts;

namespace Lumina.Views;

public partial class MainWindow : Window, IHudHostActions
{
    private readonly AppSettings _settings;
    private readonly FolderNavigator _navigator = new();
    private readonly ImageLoaderService _imageLoader = new();
    private readonly PhotoViewportController _photoViewport;
    private readonly PlaybackCoordinator _playback;
    private readonly ShortcutRouter _shortcuts;
    private readonly ContextMenuBuilder _contextMenus;
    private HudOverlayWindow? _hud;
    private HelpWindow? _helpWindow;

    private CancellationTokenSource? _loadCts;
    private readonly DispatcherTimer _animTimer = new();
    private int _animFrameIndex;

    // Fullscreen state
    private bool _isFullscreen;
    private WindowState _preFullscreenState;
    private Rect _preFullscreenBounds;

    public bool HasMedia => _navigator.CurrentItem != null;
    public MediaItem? CurrentMediaItem => _navigator.CurrentItem;
    public bool IsCropActive => CropOverlay.IsActive;
    public bool IsFullscreen => _isFullscreen;
    public bool ShouldKeepHudAlwaysVisible => !_isFullscreen && WindowState == WindowState.Normal;

    public MainWindow(AppSettings settings, string? initialPath)
    {
        InitializeComponent();
        _settings = settings;

        _photoViewport = new PhotoViewportController(
            this,
            PhotoViewport,
            PhotoImage,
            PhotoZoom,
            PhotoRotate,
            PhotoFlipScale,
            PhotoPan,
            () => _hud,
            () => HasMedia && CurrentMediaItem?.IsVideo != true && !IsCropActive,
            Dispatcher);

        _playback = new PlaybackCoordinator(
            new MpvPlayer(),
            _settings,
            () => _hud,
            () => CurrentMediaItem,
            () => VideoPanel.Handle,
            DisableWindowIme,
            Dispatcher,
            OnMpvFileLoaded,
            OnMpvEndOfFile);

        _shortcuts = new ShortcutRouter(
            this,
            () => _isFullscreen,
            () => _photoViewport.CurrentImage != null,
            () => CropOverlay.ConfirmDefault(),
            EndPhotoCrop,
            delta => _playback.SeekRelative(delta),
            RevealInExplorer,
            CopyCurrentImageToClipboard);

        _contextMenus = new ContextMenuBuilder(
            _settings,
            _navigator,
            _playback,
            this,
            () => _hud,
            OpenInNewWindow,
            RevealInExplorer,
            CopyCurrentImageToClipboard);

        ApplySavedWindowBounds();

        _navigator.CurrentItemChanged += OnCurrentItemChanged;
        _navigator.PlaylistUpdated += OnPlaylistUpdated;
        _navigator.WrapNotification += msg => Dispatcher.BeginInvoke(() => _hud?.ShowToast(msg));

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
        var dpi = VisualTreeHelper.GetDpi(this);
        Rect workAreaDip = SystemParameters.WorkArea;
        bool hasSavedPos = !double.IsNaN(_settings.WindowLeft) && !double.IsNaN(_settings.WindowTop);
        bool onValidMonitor = false;

        if (hasSavedPos)
        {
            var pt = new POINT
            {
                X = (int)Math.Round(_settings.WindowLeft * dpi.DpiScaleX),
                Y = (int)Math.Round(_settings.WindowTop * dpi.DpiScaleY)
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

        double reqLeft = onValidMonitor ? _settings.WindowLeft : double.NaN;
        double reqTop = onValidMonitor ? _settings.WindowTop : double.NaN;
        var clamped = WindowBoundsHelper.ClampWindowBoundsToWorkArea(
            new Rect(reqLeft, reqTop, _settings.WindowWidth, _settings.WindowHeight),
            workAreaDip,
            MinWidth,
            MinHeight);

        Width = clamped.Width;
        Height = clamped.Height;
        if (onValidMonitor)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = clamped.Left;
            Top = clamped.Top;
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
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
                    var rcWork = new WindowBoundsHelper.PixelRect(
                        info.rcWork.Left, info.rcWork.Top, info.rcWork.Right, info.rcWork.Bottom);
                    var rcMonitor = new WindowBoundsHelper.PixelRect(
                        info.rcMonitor.Left, info.rcMonitor.Top, info.rcMonitor.Right, info.rcMonitor.Bottom);
                    var dpi = VisualTreeHelper.GetDpi(this);
                    var calc = WindowBoundsHelper.ComputeMinMaxInfo(
                        rcWork,
                        rcMonitor,
                        MinWidth,
                        MinHeight,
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
            var bottomRightPx = RootContainer.PointToScreen(new System.Windows.Point(RootContainer.ActualWidth, RootContainer.ActualHeight));

            var hudHwnd = new WindowInteropHelper(_hud).Handle;
            if (hudHwnd != IntPtr.Zero)
            {
                var dpi = VisualTreeHelper.GetDpi(this);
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
        if (_loadCts is not null)
        {
            try { _loadCts.Cancel(); } catch { }
            _loadCts.Dispose();
            _loadCts = null;
        }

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
        _playback.Dispose();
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
                _photoViewport.SetCurrentImage(null);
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
            _photoViewport.SetCurrentImage(null);
            _hud?.ShowToast($"無法解碼影像：{item.FileName}");
            return;
        }

        ResetPhotoTransform();
        _photoViewport.SetCurrentImage(loaded);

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
        if (_photoViewport.CurrentImage?.AnimationFrames is not { Count: > 1 } frames)
        {
            _animTimer.Stop();
            return;
        }

        _animFrameIndex = (_animFrameIndex + 1) % frames.Count;
        var frame = frames[_animFrameIndex];
        PhotoImage.Source = frame.Image;
        _animTimer.Interval = TimeSpan.FromMilliseconds(frame.DelayMs);
    }

    public void ResetPhotoTransform() => _photoViewport.ResetTransform();
    public void ResetPhotoZoomAndPan() => _photoViewport.ResetZoomAndPan();
    public void UpdateZoomPercentDisplay()
    {
        if (CurrentMediaItem?.IsVideo == true) return;
        _photoViewport.UpdateZoomPercentDisplay();
    }
    public void SetRealPixelZoom(double targetRealRatio, System.Windows.Point? anchorInViewport = null) =>
        _photoViewport.SetRealPixelZoom(targetRealRatio, anchorInViewport);
    public void ZoomBy(double factor, System.Windows.Point? anchorInViewport = null) =>
        _photoViewport.ZoomBy(factor, anchorInViewport);
    public void RotatePhoto(int deltaDegrees) => _photoViewport.Rotate(deltaDegrees);
    public void FlipPhoto(bool horizontal) => _photoViewport.Flip(horizontal);

    private void PhotoViewport_MouseWheel(object sender, MouseWheelEventArgs e) =>
        _photoViewport.HandleMouseWheel(e, IsCropActive);

    private void PhotoViewport_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) =>
        _photoViewport.HandleMouseLeftButtonDown(e, IsCropActive);

    private void PhotoViewport_MouseMove(object sender, System.Windows.Input.MouseEventArgs e) =>
        _photoViewport.HandleMouseMove(e);

    private void PhotoViewport_MouseLeftButtonUp(object sender, MouseButtonEventArgs e) =>
        _photoViewport.HandleMouseLeftButtonUp();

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
        var currentImage = _photoViewport.CurrentImage;
        if (CurrentMediaItem is null || CurrentMediaItem.IsVideo || currentImage is null) return;
        if (CurrentMediaItem.Kind == MediaKind.AnimatedImage && currentImage.IsAnimated)
        {
            _hud?.ShowToast("動態圖暫不支援裁切，僅支援靜態照片");
            return;
        }

        // Reset zoom & pan to fit cleanly so overlay coordinates map 1:1
        _photoViewport.ResetZoomAndPan();

        // Switch HUD into crop mode FIRST so PhotoViewport receives its final crop-mode margins before measuring bounds
        _hud?.SetMode(true, false, isCropActive: true);
        RootContainer.UpdateLayout();

        // Compute displayed bounding rect of the image (accounting for 90/270 rotation)
        bool swapped = _photoViewport.RotationDegrees % 180 != 0;
        int effW = swapped ? currentImage.PixelHeight : currentImage.PixelWidth;
        int effH = swapped ? currentImage.PixelWidth : currentImage.PixelHeight;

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
                item.FullPath, pixelRect, _photoViewport.RotationDegrees, _photoViewport.FlipHorizontal, _photoViewport.FlipVertical, mode);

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
        _photoViewport.SetCurrentImage(null);
        VideoHost.Visibility = Visibility.Visible;

        _hud?.SetMode(true, isVideo: true, isCropActive: false);
        _playback.LoadVideo(item);
        return Task.CompletedTask;
    }

    private void StopVideo() => _playback.Stop();

    private void OnMpvFileLoaded()
    {
        Dispatcher.BeginInvoke(() =>
        {
            var item = CurrentMediaItem;
            if (item is null || !item.IsVideo) return;

            var res = _playback.GetResolutionText();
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

    public void ToggleVideoPlayPause() => _playback.TogglePlayPause();
    public void SeekVideoAbsolute(double seconds, bool resumePlayback = false) => _playback.SeekAbsolute(seconds, resumePlayback);
    public void SetVolume(double vol) => _playback.SetVolume(vol);
    public void AdjustVolume(double delta) => _playback.AdjustVolume(delta);
    public void ToggleMute() => _playback.ToggleMute();
    public void CycleVideoEndAction() => _playback.CycleEndAction();
    public void ConvertCurrentVideoToMp3() => _ = _playback.ConvertCurrentVideoToMp3Async();

    // =========================================================================
    // Keyboard & Mouse Shortcuts
    // =========================================================================

    public void HandleSharedKeyDown(System.Windows.Input.KeyEventArgs e) => _shortcuts.HandleKeyDown(e);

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

    public void ShowMediaContextMenu(UIElement placementTarget) => _contextMenus.ShowMediaMenu(placementTarget);
    public void ShowThumbnailContextMenu(MediaItem item, UIElement target) => _contextMenus.ShowThumbnailMenu(item, target);
    public void ShowSortMenu(UIElement target) => _contextMenus.ShowSortMenu(target);
    public void ShowSpeedMenu(UIElement target) => _contextMenus.ShowSpeedMenu(target);
    public void ShowTracksMenu(UIElement target) => _contextMenus.ShowTracksMenu(target);

    public void CopyCurrentImageToClipboard()
    {
        var firstFrame = _photoViewport.CurrentImage?.FirstFrame;
        if (firstFrame is null) return;
        try
        {
            System.Windows.Clipboard.SetImage(firstFrame);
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
            list.AddRange(_playback.GetVideoInfoDetails());
        }
        else if (_photoViewport.CurrentImage is { } currentImage)
        {
            list.Add(new("解析度", $"{currentImage.PixelWidth} × {currentImage.PixelHeight}"));
            list.Add(new("格式", currentImage.FormatName));
            list.AddRange(currentImage.ExifDetails);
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
            IntPtr monitor = hwnd != IntPtr.Zero ? MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST) : IntPtr.Zero;
            var monitorInfo = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            bool hasMonitor = monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref monitorInfo);

            _isFullscreen = true;

            // Detach WindowChrome so Windows allows true fullscreen covering the taskbar
            WindowChrome.SetWindowChrome(this, null);
            WindowState = WindowState.Normal;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;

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
                var dpi = VisualTreeHelper.GetDpi(this);
                var bounds = WindowBoundsHelper.ComputeFullscreenDipBounds(
                    new WindowBoundsHelper.PixelRect(screen.Bounds.Left, screen.Bounds.Top, screen.Bounds.Right, screen.Bounds.Bottom),
                    dpi.DpiScaleX,
                    dpi.DpiScaleY);
                Left = bounds.Left;
                Top = bounds.Top;
                Width = bounds.Width;
                Height = bounds.Height;
            }

            Topmost = true;
            Topmost = false;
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
