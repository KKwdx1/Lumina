using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Lumina.Models;
using Lumina.Views.Contracts;

namespace Lumina.Views;

public partial class HudOverlayWindow : Window, IHudStateView
{
    private readonly IHudHostActions _host;
    private readonly DispatcherTimer _autoHideTimer;
    private readonly DispatcherTimer _toastTimer;
    private bool _isPointerOverHud;
    private bool _isHudVisible = true;
    private bool _isVideoMode;
    private bool _isCropMode;
    private Thickness _lastEmittedPadding = new(-1);

    public event Action<Thickness>? MediaViewportPaddingChanged;

    public HudOverlayWindow(IHudHostActions host)
    {
        _host = host;
        InitializeComponent();

        InfoPanel.CloseRequested += () => _host.ToggleInfoHud();
        VideoBar.BindHost(_host, _host, _host, _host);
        PhotoBar.BindHost(_host, _host, _host);
        FilmstripBar.BindHost(_host, _host);

        _autoHideTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.4) };
        _autoHideTimer.Tick += (_, _) =>
        {
            _autoHideTimer.Stop();
            if (!_host.ShouldKeepHudAlwaysVisible && !_isPointerOverHud && !_host.IsCropActive && !InfoPanel.IsOpen)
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
        FilmstripBar.CancelAllPendingThumbnails();
        base.OnClosed(e);
    }

    [DllImport("imm32.dll")]
    private static extern IntPtr ImmAssociateContext(IntPtr hWnd, IntPtr hIMC);

    public void BindPlaylist(System.Collections.IEnumerable items) => FilmstripBar.BindPlaylist(items);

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

    public void UpdateZoomText(string text) => PhotoBar.UpdateZoomText(text);

    public void UpdateVideoPlayState(bool isPaused) => VideoBar.UpdatePlayState(isPaused);

    public void UpdateVideoTime(double pos, double dur) => VideoBar.UpdateTime(pos, dur);

    public void UpdateVolumeUi(double volume, bool muted) => VideoBar.UpdateVolume(volume, muted);

    public void UpdateEndActionUi(VideoEndAction action) => VideoBar.UpdateEndAction(action);

    public void UpdateSpeedUi(double speed) => VideoBar.UpdateSpeed(speed);

    public void SetFilmstripVisible(bool visible)
    {
        FilmstripBar.SetVisible(visible);
        UpdateBarCornerRadii();
        Dispatcher.BeginInvoke(NotifyViewportPadding, DispatcherPriority.Loaded);
    }

    public void ScrollFilmstripTo(MediaItem item) => FilmstripBar.ScrollTo(item);

    public void ToggleInfoPanel(List<KeyValuePair<string, string>>? details) => InfoPanel.Toggle(details);

    public void RefreshInfoPanelIfOpen(List<KeyValuePair<string, string>> details) => InfoPanel.RefreshIfOpen(details);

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
            PhotoBar.BarCornerRadius = new CornerRadius(0);
            VideoBar.BarCornerRadius = new CornerRadius(0);
            FilmstripBar.BarCornerRadius = new CornerRadius(0);
            return;
        }

        TopBar.CornerRadius = new CornerRadius(6, 6, 0, 0);
        bool filmstripShown = FilmstripBar.Visibility == Visibility.Visible;
        FilmstripBar.BarCornerRadius = filmstripShown ? new CornerRadius(0, 0, 6, 6) : new CornerRadius(0);
        PhotoBar.BarCornerRadius = filmstripShown ? new CornerRadius(0) : new CornerRadius(0, 0, 6, 6);
        VideoBar.BarCornerRadius = filmstripShown ? new CornerRadius(0) : new CornerRadius(0, 0, 6, 6);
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

    // Top bar & side navigation buttons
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
}
