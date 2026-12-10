using System.Windows;
using System.Windows.Input;
using Lumina.Models;
using Lumina.Services;
using Lumina.Views.Contracts;

namespace Lumina.Views.Controls;

/// <summary>
/// Bottom HUD control bar for video playback transport, seekbar scrubbing, volume, speed, and tracks.
/// </summary>
public partial class VideoControlBar : System.Windows.Controls.UserControl
{
    private IVideoPlaybackActions? _video;
    private IMediaNavigationActions? _nav;
    private IContextMenuActions? _menus;
    private IWindowChromeActions? _chrome;

    private bool _isDraggingSeek;
    private bool _suppressVolumeEvent;
    private double _lastSentSeekTarget = double.NaN;
    private DateTime _seekHoldUntilUtc = DateTime.MinValue;

    public CornerRadius BarCornerRadius
    {
        get => BarBorder.CornerRadius;
        set => BarBorder.CornerRadius = value;
    }

    public VideoControlBar()
    {
        _suppressVolumeEvent = true;
        InitializeComponent();
        _suppressVolumeEvent = false;
    }

    public void BindHost(
        IVideoPlaybackActions video,
        IMediaNavigationActions nav,
        IContextMenuActions menus,
        IWindowChromeActions chrome)
    {
        _video = video;
        _nav = nav;
        _menus = menus;
        _chrome = chrome;
    }

    public void UpdatePlayState(bool isPaused) =>
        PlayPauseIcon.Data = (System.Windows.Media.Geometry)FindResource(isPaused ? "HeroIcon.Play" : "HeroIcon.Pause");

    public void UpdateTime(double pos, double dur)
    {
        if (_isDraggingSeek) return;
        TotalTimeText.Text = MpvPlayer.FormatTime(dur);
        SeekSlider.Maximum = Math.Max(1, dur);
        if (DateTime.UtcNow < _seekHoldUntilUtc) return;
        CurrentTimeText.Text = MpvPlayer.FormatTime(pos);
        SeekSlider.Value = Math.Clamp(pos, 0, SeekSlider.Maximum);
    }

    public void UpdateVolume(double volume, bool muted)
    {
        _suppressVolumeEvent = true;
        VolumeSlider.Value = Math.Clamp(volume, 0, 100);
        VolumeText.Text = muted ? "靜音" : $"{(int)Math.Round(volume)}%";
        MuteIcon.Data = (System.Windows.Media.Geometry)FindResource(muted || volume <= 0 ? "HeroIcon.SpeakerXMark" : "HeroIcon.SpeakerWave");
        _suppressVolumeEvent = false;
    }

    public void UpdateEndAction(VideoEndAction action)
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

    public void UpdateSpeed(double speed) => SpeedBtn.Content = $"{speed:0.##}x";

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
        _video?.SeekVideoAbsolute(target, resumePlayback: true);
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
            _video?.SeekVideoAbsolute(target, resumePlayback: true);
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
            _video?.SeekVideoAbsolute(SeekSlider.Value, resumePlayback: true);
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
        if (_suppressVolumeEvent || _video is null || !IsLoaded) return;
        _video.SetVolume(VolumeSlider.Value);
    }

    private void PrevBtn_Click(object sender, RoutedEventArgs e) => _nav?.NavigatePrevious();
    private void NextBtn_Click(object sender, RoutedEventArgs e) => _nav?.NavigateNext();
    private void PlayPauseBtn_Click(object sender, RoutedEventArgs e) => _video?.ToggleVideoPlayPause();
    private void MuteBtn_Click(object sender, RoutedEventArgs e) => _video?.ToggleMute();
    private void EndActionBtn_Click(object sender, RoutedEventArgs e) => _video?.CycleVideoEndAction();
    private void SpeedBtn_Click(object sender, RoutedEventArgs e) => _menus?.ShowSpeedMenu(SpeedBtn);
    private void TracksBtn_Click(object sender, RoutedEventArgs e) => _menus?.ShowTracksMenu(TracksBtn);
    private void ConvertMp3Btn_Click(object sender, RoutedEventArgs e) => _video?.ConvertCurrentVideoToMp3();
    private void FilmstripToggleBtn_Click(object sender, RoutedEventArgs e) => _chrome?.ToggleFilmstrip();
    private void FullscreenBtn_Click(object sender, RoutedEventArgs e) => _chrome?.ToggleFullscreen();
}
