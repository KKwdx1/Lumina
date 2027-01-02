using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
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
    private readonly WindowChromeController _windowChrome;
    private HudOverlayWindow? _hud;
    private HelpWindow? _helpWindow;

    private CancellationTokenSource? _loadCts;
    private long _videoSwapGeneration;
    private long _openPathGeneration;
    private readonly DispatcherTimer _animTimer = new();
    private int _animFrameIndex;

    public bool HasMedia => _navigator.CurrentItem != null;
    public MediaItem? CurrentMediaItem => _navigator.CurrentItem;
    public bool IsCropActive => CropOverlay.IsActive;
    public bool IsFullscreen => _windowChrome.IsFullscreen;
    public bool ShouldKeepHudAlwaysVisible => _windowChrome.ShouldKeepHudAlwaysVisible;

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

        _windowChrome = new WindowChromeController(this, () => _hud, () => _hud, RootContainer);

        _playback = new PlaybackCoordinator(
            new MpvPlayer(),
            _settings,
            () => _hud,
            () => CurrentMediaItem,
            () => VideoPanel.Handle,
            WindowChromeController.DisableWindowIme,
            Dispatcher,
            OnMpvFileLoaded,
            OnMpvFirstFrameReady,
            OnMpvEndOfFile);

        _shortcuts = new ShortcutRouter(
            this,
            () => _windowChrome.IsFullscreen,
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

        _windowChrome.ApplySavedWindowBounds(_settings);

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
            _ = _playback.WarmUpAsync(300);
        };

        LocationChanged += (_, _) => _windowChrome.SyncHudBounds();
        RootContainer.SizeChanged += (_, _) => _windowChrome.SyncHudBounds();
        SizeChanged += (_, _) =>
        {
            _windowChrome.SyncHudBounds();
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
        StateChanged += (_, _) => _windowChrome.OnWindowStateChanged();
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

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _windowChrome.OnSourceInitialized();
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
            VideoPosterImage.Margin = margin;
            PhotoViewport.Margin = margin;
        };
        _hud.BindPlaylist(_navigator.Items);
        _hud.UpdateVolumeUi(_settings.Volume, _settings.IsMuted);
        _hud.UpdateEndActionUi(_settings.VideoEndAction);
        _hud.SetFilmstripVisible(_settings.ShowFilmstrip);
        _hud.SetMode(false, false, false);
        _hud.UpdateMaxIcon(_windowChrome.IsMaximizedOrFullscreen);
        _hud.Show();
        _windowChrome.SyncHudBounds();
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

        _windowChrome.SaveBoundsTo(_settings);
        SettingsService.Save(_settings);

        ComponentDispatcher.ThreadPreprocessMessage -= OnThreadPreprocessMessage;
        _imageLoader.ClearCache();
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
        _ = OpenPathAsync(path);
    }

    private async Task OpenPathAsync(string path)
    {
        long openGen = Interlocked.Increment(ref _openPathGeneration);
        EndPhotoCrop();

        string? prevFolder = _navigator.CurrentFolder;
        string? targetFolder = Directory.Exists(path)
            ? Path.GetFullPath(path)
            : File.Exists(path)
                ? Path.GetDirectoryName(Path.GetFullPath(path))
                : null;

        // Clear previous folder's image cache BEFORE LoadFromPathAsync triggers First-Frame First decoding
        if (!string.IsNullOrEmpty(targetFolder) &&
            !string.Equals(prevFolder, targetFolder, StringComparison.OrdinalIgnoreCase))
        {
            _imageLoader.ClearCache();
        }

        ActivateWindow();

        bool loaded = await _navigator.LoadFromPathAsync(path, _settings.SortMode);
        if (Volatile.Read(ref _openPathGeneration) != openGen) return;

        if (!loaded)
        {
            _hud?.ShowToast("此路徑中找不到支援的相片或影片");
        }
    }

    public void ActivateWindow()
    {
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
        _windowChrome.SyncHudBounds();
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
        _imageLoader.CancelPreloads();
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
                Interlocked.Increment(ref _videoSwapGeneration);
                StopVideo();
                _photoViewport.SetCurrentImage(null);
                PhotoViewport.Visibility = Visibility.Collapsed;
                VideoPosterImage.Visibility = Visibility.Collapsed;
                VideoPosterImage.Source = null;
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
                await ShowVideoAsync(item, ct);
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
        Interlocked.Increment(ref _videoSwapGeneration);

        var loadTask = _imageLoader.LoadAsync(item, ct);

        // Progressive swap: if full image isn't cached yet, show existing thumbnail immediately before hiding video
        if (!loadTask.IsCompleted && item.Thumbnail is not null)
        {
            ResetPhotoTransform();
            _photoViewport.SetCurrentImage(null);
            PhotoImage.Source = item.Thumbnail;
        }

        PhotoViewport.Visibility = Visibility.Visible;
        VideoPosterImage.Visibility = Visibility.Collapsed;
        VideoPosterImage.Source = null;
        VideoHost.Visibility = Visibility.Collapsed;
        StopVideo();

        _hud?.SetMode(true, isVideo: false, isCropActive: false);

        // Only show loading badge if decoding takes >120ms (avoids flicker on cached/fast images)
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

    private async Task ShowVideoAsync(MediaItem item, CancellationToken ct)
    {
        long gen = Interlocked.Increment(ref _videoSwapGeneration);

        PhotoViewport.Visibility = Visibility.Collapsed;
        _photoViewport.SetCurrentImage(null);

        // Swap-on-First-Frame: keep VideoHost Hidden (preserving non-zero layout bounds for D3D11)
        // and show the video's thumbnail poster until libmpv emits its first decoded frame.
        VideoHost.Visibility = Visibility.Hidden;
        VideoPosterImage.Source = item.Thumbnail;
        VideoPosterImage.Visibility = Visibility.Visible;

        if (item.Thumbnail is null)
        {
            _ = LoadVideoPosterFallbackAsync(item, gen, ct);
        }

        _hud?.SetMode(true, isVideo: true, isCropActive: false);
        await _playback.LoadVideoAsync(item, ct);
        if (ct.IsCancellationRequested || Volatile.Read(ref _videoSwapGeneration) != gen) return;
        _ = RevealVideoHostAfterTimeoutAsync(gen, ct);
    }

    private async Task LoadVideoPosterFallbackAsync(MediaItem item, long gen, CancellationToken ct)
    {
        try
        {
            var thumb = await ImageLoaderService.LoadThumbnailAsync(item, 256, ct);
            if (thumb is null || ct.IsCancellationRequested) return;
            if (Volatile.Read(ref _videoSwapGeneration) == gen && VideoPosterImage.Visibility == Visibility.Visible)
            {
                VideoPosterImage.Source = thumb;
            }
        }
        catch { }
    }

    private async Task RevealVideoHostAfterTimeoutAsync(long gen, CancellationToken ct)
    {
        try
        {
            await Task.Delay(1500, ct);
            if (!ct.IsCancellationRequested)
                RevealVideoHost(gen);
        }
        catch (OperationCanceledException) { }
    }

    private void OnMpvFirstFrameReady()
    {
        long gen = Volatile.Read(ref _videoSwapGeneration);
        Dispatcher.BeginInvoke(() => RevealVideoHost(gen));
    }

    private void RevealVideoHost(long expectedGen)
    {
        if (Volatile.Read(ref _videoSwapGeneration) != expectedGen) return;
        if (CurrentMediaItem?.IsVideo != true) return;

        VideoHost.Visibility = Visibility.Visible;
        VideoPosterImage.Visibility = Visibility.Collapsed;
        VideoPosterImage.Source = null;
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

    public void MinimizeWindow() => _windowChrome.Minimize();

    public void ToggleMaximize() => _windowChrome.ToggleMaximize();

    public void ToggleFullscreen() => _windowChrome.ToggleFullscreen();

    public void BeginWindowDrag() => _windowChrome.BeginDrag();

    private void WelcomeOpenBtn_Click(object sender, RoutedEventArgs e) => PromptOpenFile();
    private void WelcomeSettingsBtn_Click(object sender, RoutedEventArgs e) => OpenSettings();
    private void WelcomePanel_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2) PromptOpenFile();
    }
}
