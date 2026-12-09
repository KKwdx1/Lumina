using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Lumina.Models;
using Lumina.Services;
using Lumina.Views.Contracts;

namespace Lumina.Views;

public partial class HudOverlayWindow : Window, IHudStateView
{
    private readonly IHudHostActions _host;
    private readonly DispatcherTimer _autoHideTimer;
    private readonly DispatcherTimer _toastTimer;
    private bool _isPointerOverHud;
    private bool _isHudVisible = true;
    private bool _isDraggingSeek;
    private bool _suppressVolumeEvent;
    private bool _suppressSelectionEvent;
    private bool _isVideoMode;
    private bool _isCropMode;
    private Thickness _lastEmittedPadding = new(-1);

    public event Action<Thickness>? MediaViewportPaddingChanged;

    public HudOverlayWindow(IHudHostActions host)
    {
        _host = host;
        _suppressVolumeEvent = true;
        InitializeComponent();
        _suppressVolumeEvent = false;

        _autoHideTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.4) };
        _autoHideTimer.Tick += (_, _) =>
        {
            _autoHideTimer.Stop();
            if (!_host.ShouldKeepHudAlwaysVisible && !_isPointerOverHud && !_host.IsCropActive && InfoPanel.Visibility != Visibility.Visible)
                SetHudVisible(false);
        };

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.2) };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            ToastPill.Visibility = Visibility.Collapsed;
        };

        PreviewKeyDown += (_, e) => _host.HandleSharedKeyDown(e);
        TopBar.SizeChanged += (_, _) => NotifyViewportPadding();
        BottomArea.SizeChanged += (_, _) => NotifyViewportPadding();
        DragOver += (_, e) =>
        {
            e.Effects = e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop)
                ? System.Windows.DragDropEffects.Copy
                : System.Windows.DragDropEffects.None;
            e.Handled = true;
        };
        Drop += (_, e) => _host.HandleFileDrop(e);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
            _ = ImmAssociateContext(hwnd, IntPtr.Zero);
    }

    protected override void OnClosed(EventArgs e)
    {
        _autoHideTimer.Stop();
        _toastTimer.Stop();
        CancelAllPendingThumbnails();
        base.OnClosed(e);
    }

    [DllImport("imm32.dll")]
    private static extern IntPtr ImmAssociateContext(IntPtr hWnd, IntPtr hIMC);

    public void BindPlaylist(System.Collections.IEnumerable items)
    {
        FilmstripList.ItemsSource = items;
    }

    public void SetMode(bool hasMedia, bool isVideo, bool isCropActive)
    {
        _isVideoMode = hasMedia && isVideo;
        _isCropMode = isCropActive;
        bool videoInteractive = _isVideoMode && !isCropActive;
        VideoInteractionLayer.Visibility = videoInteractive ? Visibility.Visible : Visibility.Collapsed;
        VideoInteractionLayer.IsHitTestVisible = videoInteractive;

        if (isCropActive)
        {
            EdgeTriggerTop.Visibility = Visibility.Collapsed;
            EdgeTriggerBottom.Visibility = Visibility.Collapsed;
            EdgeTriggerLeft.Visibility = Visibility.Collapsed;
            EdgeTriggerRight.Visibility = Visibility.Collapsed;
            TopBar.Visibility = Visibility.Collapsed;
            BottomArea.Visibility = Visibility.Collapsed;
            PrevArrowBtn.Visibility = Visibility.Collapsed;
            NextArrowBtn.Visibility = Visibility.Collapsed;
            NotifyViewportPadding();
            return;
        }

        OnHostWindowModeChanged();

        TopBar.Visibility = Visibility.Visible;
        BottomArea.Visibility = Visibility.Visible;
        VideoBar.Visibility = hasMedia && isVideo ? Visibility.Visible : Visibility.Collapsed;
        PhotoBar.Visibility = hasMedia && !isVideo ? Visibility.Visible : Visibility.Collapsed;
        PrevArrowBtn.Visibility = hasMedia ? Visibility.Visible : Visibility.Collapsed;
        NextArrowBtn.Visibility = hasMedia ? Visibility.Visible : Visibility.Collapsed;

        UpdateBarCornerRadii();
        WakeHud();
        Dispatcher.BeginInvoke(NotifyViewportPadding, DispatcherPriority.Loaded);
    }

    public void UpdateHeader(string fileName, int index, int total, string metaSummary)
    {
        TitleFileNameText.Text = string.IsNullOrEmpty(fileName) ? "Lumina" : fileName;
        if (total > 0 && index >= 0)
        {
            IndexBadge.Visibility = Visibility.Visible;
            IndexText.Text = $"{index + 1} / {total}";
        }
        else
        {
            IndexBadge.Visibility = Visibility.Collapsed;
        }
        MetaSummaryText.Text = metaSummary;
    }

    public void UpdateMaxIcon(bool isMaximizedOrFullscreen)
    {
        MaxIconMaximize.Visibility = isMaximizedOrFullscreen ? Visibility.Collapsed : Visibility.Visible;
        MaxIconRestore.Visibility = isMaximizedOrFullscreen ? Visibility.Visible : Visibility.Collapsed;
    }

    public void UpdateZoomText(string text) => ActualZoomBtn.Content = text;

    public void UpdateVideoPlayState(bool isPaused) =>
        PlayPauseIcon.Data = (System.Windows.Media.Geometry)FindResource(isPaused ? "HeroIcon.Play" : "HeroIcon.Pause");

    public void UpdateVideoTime(double pos, double dur)
    {
        if (_isDraggingSeek) return;
        TotalTimeText.Text = MpvPlayer.FormatTime(dur);
        SeekSlider.Maximum = Math.Max(1, dur);
        if (DateTime.UtcNow < _seekHoldUntilUtc) return;
        CurrentTimeText.Text = MpvPlayer.FormatTime(pos);
        SeekSlider.Value = Math.Clamp(pos, 0, SeekSlider.Maximum);
    }

    public void UpdateVolumeUi(double volume, bool muted)
    {
        _suppressVolumeEvent = true;
        VolumeSlider.Value = Math.Clamp(volume, 0, 100);
        VolumeText.Text = muted ? "靜音" : $"{(int)Math.Round(volume)}%";
        MuteIcon.Data = (System.Windows.Media.Geometry)FindResource(muted || volume <= 0 ? "HeroIcon.SpeakerXMark" : "HeroIcon.SpeakerWave");
        _suppressVolumeEvent = false;
    }

    public void UpdateEndActionUi(VideoEndAction action)
    {
        var (iconKey, label) = action switch
        {
            VideoEndAction.Loop => ("HeroIcon.ArrowPath", "單片循環"),
            VideoEndAction.NextFile => ("HeroIcon.Forward", "播完下一檔"),
            VideoEndAction.PauseAtEnd => ("HeroIcon.Stop", "停在結尾"),
            _ => ("HeroIcon.ArrowPath", "單片循環")
        };
        EndActionIcon.Data = (System.Windows.Media.Geometry)FindResource(iconKey);
        EndActionText.Text = label;
    }

    public void UpdateSpeedUi(double speed) => SpeedBtn.Content = $"{speed:0.##}x";

    public void SetFilmstripVisible(bool visible)
    {
        FilmstripBar.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        UpdateBarCornerRadii();
        if (!visible)
        {
            CancelAllPendingThumbnails();
        }
        else
        {
            if (_host.CurrentMediaItem != null)
                ScrollFilmstripTo(_host.CurrentMediaItem);
            _ = Dispatcher.BeginInvoke(TriggerMissingVisibleThumbnails, DispatcherPriority.Loaded);
        }
        Dispatcher.BeginInvoke(NotifyViewportPadding, DispatcherPriority.Loaded);
    }

    public void ScrollFilmstripTo(MediaItem item)
    {
        _suppressSelectionEvent = true;
        FilmstripList.SelectedItem = item;
        FilmstripList.ScrollIntoView(item);
        _suppressSelectionEvent = false;
    }

    public void ToggleInfoPanel(List<KeyValuePair<string, string>>? details)
    {
        if (InfoPanel.Visibility == Visibility.Visible)
        {
            InfoPanel.Visibility = Visibility.Collapsed;
            return;
        }
        if (details != null)
        {
            InfoItemsControl.ItemsSource = details;
            InfoPanel.Visibility = Visibility.Visible;
        }
    }

    public void RefreshInfoPanelIfOpen(List<KeyValuePair<string, string>> details)
    {
        if (InfoPanel.Visibility == Visibility.Visible)
            InfoItemsControl.ItemsSource = details;
    }

    public void ShowToast(string message)
    {
        ToastText.Text = message;
        ToastPill.Visibility = Visibility.Visible;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    public void UpdateMp3Progress(bool visible, string fileName = "", double percent = 0)
    {
        if (!visible)
        {
            Mp3ProgressPill.Visibility = Visibility.Collapsed;
            return;
        }
        Mp3ProgressPill.Visibility = Visibility.Visible;
        Mp3FileText.Text = $"轉 MP3：{fileName}";
        Mp3PctText.Text = $"{(int)Math.Round(percent)}%";
        Mp3ProgressBar.Value = percent;
    }

    public void OnHostWindowModeChanged()
    {
        UpdateBarCornerRadii();
        bool edgeTriggersEnabled = !_host.ShouldKeepHudAlwaysVisible && !_host.IsCropActive;
        var vis = edgeTriggersEnabled ? Visibility.Visible : Visibility.Collapsed;
        EdgeTriggerTop.Visibility = vis;
        EdgeTriggerBottom.Visibility = vis;
        EdgeTriggerLeft.Visibility = vis;
        EdgeTriggerRight.Visibility = vis;

        if (_host.ShouldKeepHudAlwaysVisible)
        {
            _autoHideTimer.Stop();
            if (!_isHudVisible) SetHudVisible(true);
            else NotifyViewportPadding();
        }
        else if (_host.HasMedia && !_isPointerOverHud)
        {
            _autoHideTimer.Stop();
            _autoHideTimer.Start();
            NotifyViewportPadding();
        }
    }

    public void WakeHud()
    {
        if (!_isHudVisible) SetHudVisible(true);
        _autoHideTimer.Stop();
        if (!_host.ShouldKeepHudAlwaysVisible && !_isPointerOverHud && _host.HasMedia)
            _autoHideTimer.Start();
    }

    private void SetHudVisible(bool visible)
    {
        _isHudVisible = visible;
        double target = visible ? 1.0 : 0.0;
        var anim = new DoubleAnimation(target, TimeSpan.FromMilliseconds(visible ? 140 : 280));
        TopBar.BeginAnimation(OpacityProperty, anim);
        BottomArea.BeginAnimation(OpacityProperty, anim);
        PrevArrowBtn.BeginAnimation(OpacityProperty, anim);
        NextArrowBtn.BeginAnimation(OpacityProperty, anim);

        TopBar.IsHitTestVisible = visible;
        BottomArea.IsHitTestVisible = visible;
        PrevArrowBtn.IsHitTestVisible = visible;
        NextArrowBtn.IsHitTestVisible = visible;

        NotifyViewportPadding();
    }

    private void UpdateBarCornerRadii()
    {
        if (!_host.ShouldKeepHudAlwaysVisible)
        {
            TopBar.CornerRadius = new CornerRadius(0);
            PhotoBar.CornerRadius = new CornerRadius(0);
            VideoBar.CornerRadius = new CornerRadius(0);
            FilmstripBar.CornerRadius = new CornerRadius(0);
            return;
        }

        TopBar.CornerRadius = new CornerRadius(6, 6, 0, 0);
        bool filmstripShown = FilmstripBar.Visibility == Visibility.Visible;
        FilmstripBar.CornerRadius = filmstripShown ? new CornerRadius(0, 0, 6, 6) : new CornerRadius(0);
        PhotoBar.CornerRadius = filmstripShown ? new CornerRadius(0) : new CornerRadius(0, 0, 6, 6);
        VideoBar.CornerRadius = filmstripShown ? new CornerRadius(0) : new CornerRadius(0, 0, 6, 6);
    }

    public void NotifyViewportPadding()
    {
        Thickness next;
        if (_isCropMode || _host.IsCropActive)
        {
            // Keep breathing room around all edges (away from 6px resize border & bottom floating crop toolbar)
            next = new Thickness(16, 16, 16, 78);
        }
        else if (!_isHudVisible || !_host.HasMedia)
        {
            next = new Thickness(0);
        }
        else
        {
            double inset = _host.ShouldKeepHudAlwaysVisible ? 6.0 : 0.0;
            double top = TopBar.Visibility == Visibility.Visible ? TopBar.ActualHeight + inset : 0;
            double bottom = BottomArea.Visibility == Visibility.Visible ? BottomArea.ActualHeight + inset : 0;
            next = new Thickness(0, top, 0, bottom);
        }

        if (next != _lastEmittedPadding)
        {
            _lastEmittedPadding = next;
            MediaViewportPaddingChanged?.Invoke(next);
        }
    }

    private void EdgeTrigger_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        WakeHud();
    }

    private void HudArea_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _isPointerOverHud = true;
        _autoHideTimer.Stop();
        if (!_isHudVisible) SetHudVisible(true);
    }

    private void HudArea_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _isPointerOverHud = false;
        if (!_host.ShouldKeepHudAlwaysVisible && _host.HasMedia)
            _autoHideTimer.Start();
    }

    private void TopBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            _host.ToggleMaximize();
        }
        else if (e.LeftButton == MouseButtonState.Pressed)
        {
            _host.BeginWindowDrag();
        }
    }

    // Video interaction surface events
    private void VideoInteractionLayer_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        // HUD is woken by the 4-edge trigger strips so subtle mouse movement doesn't resize/flicker playback
    }

    private void VideoInteractionLayer_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        Focus();
        if (e.ClickCount == 2)
            _host.ToggleFullscreen();
        else
            _host.ToggleVideoPlayPause();
    }

    private void VideoInteractionLayer_MouseRightButtonUp(object sender, MouseButtonEventArgs e) =>
        _host.ShowMediaContextMenu(this);

    private void VideoInteractionLayer_MouseWheel(object sender, MouseWheelEventArgs e) =>
        _host.AdjustVolume(e.Delta > 0 ? 5 : -5);

    private void VideoInteractionLayer_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.XButton1) _host.NavigatePrevious();
        else if (e.ChangedButton == MouseButton.XButton2) _host.NavigateNext();
    }

    // Seek & Volume
    private double _lastSentSeekTarget = double.NaN;
    private DateTime _seekHoldUntilUtc = DateTime.MinValue;

    private double ComputeSeekValueFromMouse(System.Windows.Input.MouseEventArgs e)
    {
        double width = SeekSlider.ActualWidth;
        if (width <= 0) return SeekSlider.Value;
        double ratio = Math.Clamp(e.GetPosition(SeekSlider).X / width, 0.0, 1.0);
        return SeekSlider.Minimum + ratio * (SeekSlider.Maximum - SeekSlider.Minimum);
    }

    private void SeekSlider_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _isDraggingSeek = true;
        double target = ComputeSeekValueFromMouse(e);
        SeekSlider.Value = target;
        CurrentTimeText.Text = MpvPlayer.FormatTime(target);
        _lastSentSeekTarget = target;
        _seekHoldUntilUtc = DateTime.UtcNow.AddMilliseconds(250);
        _host.SeekVideoAbsolute(target, resumePlayback: true);
        SeekSlider.CaptureMouse();
        e.Handled = true;
    }

    private void SeekSlider_PreviewMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_isDraggingSeek || e.LeftButton != MouseButtonState.Pressed) return;
        double target = ComputeSeekValueFromMouse(e);
        SeekSlider.Value = target;
        CurrentTimeText.Text = MpvPlayer.FormatTime(target);
    }

    private void SeekSlider_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDraggingSeek) return;
        double target = ComputeSeekValueFromMouse(e);
        SeekSlider.Value = target;
        CurrentTimeText.Text = MpvPlayer.FormatTime(target);
        _isDraggingSeek = false;
        if (SeekSlider.IsMouseCaptured)
            SeekSlider.ReleaseMouseCapture();
        if (double.IsNaN(_lastSentSeekTarget) || Math.Abs(target - _lastSentSeekTarget) > 0.05)
        {
            _seekHoldUntilUtc = DateTime.UtcNow.AddMilliseconds(250);
            _host.SeekVideoAbsolute(target, resumePlayback: true);
        }
        _lastSentSeekTarget = double.NaN;
        e.Handled = true;
    }

    private void SeekSlider_LostMouseCapture(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_isDraggingSeek) return;
        _isDraggingSeek = false;
        if (double.IsNaN(_lastSentSeekTarget) || Math.Abs(SeekSlider.Value - _lastSentSeekTarget) > 0.05)
        {
            _seekHoldUntilUtc = DateTime.UtcNow.AddMilliseconds(250);
            _host.SeekVideoAbsolute(SeekSlider.Value, resumePlayback: true);
        }
        _lastSentSeekTarget = double.NaN;
    }

    private void SeekSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isDraggingSeek)
            CurrentTimeText.Text = MpvPlayer.FormatTime(SeekSlider.Value);
    }

    private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressVolumeEvent || _host is null || !IsLoaded) return;
        _host.SetVolume(VolumeSlider.Value);
    }

    // Filmstrip
    private readonly Dictionary<FrameworkElement, CancellationTokenSource> _thumbCtsMap = new();

    private void CancelAllPendingThumbnails()
    {
        foreach (var cts in _thumbCtsMap.Values)
        {
            try { cts.Cancel(); cts.Dispose(); } catch { }
        }
        _thumbCtsMap.Clear();
    }

    private void CancelThumbForElement(FrameworkElement fe)
    {
        if (_thumbCtsMap.Remove(fe, out var oldCts))
        {
            try { oldCts.Cancel(); oldCts.Dispose(); } catch { }
        }
    }

    private void RequestThumbForElement(FrameworkElement fe) => _ = RequestThumbForElementAsync(fe);

    private async Task RequestThumbForElementAsync(FrameworkElement fe)
    {
        CancelThumbForElement(fe);

        if (FilmstripBar.Visibility != Visibility.Visible) return;
        if (fe.DataContext is not MediaItem item || item.Thumbnail is not null) return;

        var cts = new CancellationTokenSource();
        _thumbCtsMap[fe] = cts;

        try
        {
            var thumb = await ImageLoaderService.LoadThumbnailAsync(item, 128, cts.Token);
            if (!cts.IsCancellationRequested && thumb != null)
                item.Thumbnail = thumb;
        }
        catch (OperationCanceledException) { }
        catch
        {
            // Ignore thumbnail decode errors for corrupt or inaccessible files
        }
        finally
        {
            if (_thumbCtsMap.TryGetValue(fe, out var current) && ReferenceEquals(current, cts))
            {
                _thumbCtsMap.Remove(fe);
                cts.Dispose();
            }
        }
    }

    private void TriggerMissingVisibleThumbnails()
    {
        if (FilmstripBar.Visibility != Visibility.Visible) return;
        for (int i = 0; i < FilmstripList.Items.Count; i++)
        {
            if (FilmstripList.ItemContainerGenerator.ContainerFromIndex(i) is ListBoxItem lbi
                && lbi.DataContext is MediaItem item && item.Thumbnail is null)
            {
                RequestThumbForElement(lbi);
            }
        }
    }

    private void ThumbItem_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe)
            RequestThumbForElement(fe);
    }

    private void ThumbItem_DataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.IsLoaded)
            RequestThumbForElement(fe);
    }

    private void ThumbItem_Unloaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe)
            CancelThumbForElement(fe);
    }

    private void FilmstripList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelectionEvent) return;
        if (FilmstripList.SelectedItem is MediaItem item)
            _host.SelectMediaItem(item);
    }

    private void FilmstripList_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (FindScrollViewer(FilmstripList) is ScrollViewer sv)
        {
            sv.ScrollToHorizontalOffset(sv.HorizontalOffset - e.Delta * 0.8);
            e.Handled = true;
        }
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is ScrollViewer sv) return sv;
            var found = FindScrollViewer(child);
            if (found != null) return found;
        }
        return null;
    }

    private void ThumbItem_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is MediaItem item)
        {
            _host.SelectMediaItem(item);
            e.Handled = true;
        }
    }

    private void ThumbItem_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is MediaItem item)
        {
            _host.ShowThumbnailContextMenu(item, fe);
            e.Handled = true;
        }
    }

    // Buttons
    private void OpenFileBtn_Click(object sender, RoutedEventArgs e) => _host.PromptOpenFile();
    private void SortBtn_Click(object sender, RoutedEventArgs e) => _host.ShowSortMenu(SortBtn);
    private void InfoBtn_Click(object sender, RoutedEventArgs e) => _host.ToggleInfoHud();
    private void HelpBtn_Click(object sender, RoutedEventArgs e) => _host.OpenHelp();
    private void SettingsBtn_Click(object sender, RoutedEventArgs e) => _host.OpenSettings();
    private void MinBtn_Click(object sender, RoutedEventArgs e) => _host.MinimizeWindow();
    private void MaxBtn_Click(object sender, RoutedEventArgs e) => _host.ToggleMaximize();
    private void CloseBtn_Click(object sender, RoutedEventArgs e) => _host.Close();
    private void PrevBtn_Click(object sender, RoutedEventArgs e) => _host.NavigatePrevious();
    private void NextBtn_Click(object sender, RoutedEventArgs e) => _host.NavigateNext();
    private void PlayPauseBtn_Click(object sender, RoutedEventArgs e) => _host.ToggleVideoPlayPause();
    private void MuteBtn_Click(object sender, RoutedEventArgs e) => _host.ToggleMute();
    private void EndActionBtn_Click(object sender, RoutedEventArgs e) => _host.CycleVideoEndAction();
    private void SpeedBtn_Click(object sender, RoutedEventArgs e) => _host.ShowSpeedMenu(SpeedBtn);
    private void TracksBtn_Click(object sender, RoutedEventArgs e) => _host.ShowTracksMenu(TracksBtn);
    private void ConvertMp3Btn_Click(object sender, RoutedEventArgs e) => _host.ConvertCurrentVideoToMp3();
    private void FilmstripToggleBtn_Click(object sender, RoutedEventArgs e) => _host.ToggleFilmstrip();
    private void FullscreenBtn_Click(object sender, RoutedEventArgs e) => _host.ToggleFullscreen();
    private void ZoomInBtn_Click(object sender, RoutedEventArgs e) => _host.ZoomBy(1.2);
    private void ZoomOutBtn_Click(object sender, RoutedEventArgs e) => _host.ZoomBy(1 / 1.2);
    private void ActualZoomBtn_Click(object sender, RoutedEventArgs e) => _host.SetRealPixelZoom(1.0);
    private void FitZoomBtn_Click(object sender, RoutedEventArgs e) => _host.ResetPhotoZoomAndPan();
    private void RotateLeftBtn_Click(object sender, RoutedEventArgs e) => _host.RotatePhoto(-90);
    private void RotateRightBtn_Click(object sender, RoutedEventArgs e) => _host.RotatePhoto(90);
    private void FlipHBtn_Click(object sender, RoutedEventArgs e) => _host.FlipPhoto(horizontal: true);
    private void FlipVBtn_Click(object sender, RoutedEventArgs e) => _host.FlipPhoto(horizontal: false);
    private void CropBtn_Click(object sender, RoutedEventArgs e) => _host.BeginPhotoCrop();
    private void DeleteBtn_Click(object sender, RoutedEventArgs e) => _host.DeleteCurrentFile();
}
