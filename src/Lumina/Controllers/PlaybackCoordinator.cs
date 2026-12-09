using System.Windows.Threading;
using Lumina.Models;
using Lumina.Services;
using Lumina.Views.Contracts;

namespace Lumina.Controllers;

public sealed class PlaybackCoordinator : IDisposable
{
    private readonly MpvPlayer _mpv;
    private readonly AppSettings _settings;
    private readonly Func<IHudStateView?> _getHud;
    private readonly Func<MediaItem?> _getCurrentItem;
    private readonly Func<IntPtr> _getVideoHandle;
    private readonly Action<IntPtr> _disableWindowIme;
    private readonly Dispatcher _dispatcher;

    private bool _mpvInitialized;
    private bool _mpvInitFailed;
    private int _activeMp3Jobs;

    public bool IsInitialized => _mpvInitialized;
    public double Speed => _mpv.Speed;

    public PlaybackCoordinator(
        MpvPlayer mpv,
        AppSettings settings,
        Func<IHudStateView?> getHud,
        Func<MediaItem?> getCurrentItem,
        Func<IntPtr> getVideoHandle,
        Action<IntPtr> disableWindowIme,
        Dispatcher dispatcher,
        Action onFileLoaded,
        Action onEndOfFile)
    {
        _mpv = mpv;
        _settings = settings;
        _getHud = getHud;
        _getCurrentItem = getCurrentItem;
        _getVideoHandle = getVideoHandle;
        _disableWindowIme = disableWindowIme;
        _dispatcher = dispatcher;

        _mpv.FileLoaded += onFileLoaded;
        _mpv.PositionChanged += pos => _dispatcher.BeginInvoke(() => _getHud()?.UpdateVideoTime(pos, _mpv.Duration));
        _mpv.DurationChanged += dur => _dispatcher.BeginInvoke(() => _getHud()?.UpdateVideoTime(_mpv.Position, dur));
        _mpv.PauseChanged += paused => _dispatcher.BeginInvoke(() => _getHud()?.UpdateVideoPlayState(paused));
        _mpv.EndOfFileReached += onEndOfFile;
    }

    public void EnsureInitialized()
    {
        if (_mpvInitialized || _mpvInitFailed) return;
        try
        {
            var handle = _getVideoHandle();
            _disableWindowIme(handle);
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
            _getHud()?.ShowToast($"影片引擎初始化失敗：{ex.Message}");
        }
    }

    public void LoadVideo(MediaItem item)
    {
        EnsureInitialized();
        if (_mpvInitialized)
        {
            _mpv.SetLoopFile(_settings.VideoEndAction == VideoEndAction.Loop);
            _mpv.SetSpeed(1.0);
            _getHud()?.UpdateSpeedUi(1.0);
            _mpv.LoadFile(item.FullPath);
        }
    }

    public void Stop()
    {
        if (_mpvInitialized)
            _mpv.Stop();
    }

    public void TogglePlayPause()
    {
        if (_getCurrentItem()?.IsVideo == true && _mpvInitialized)
            _mpv.TogglePause();
    }

    public void SeekAbsolute(double seconds, bool resumePlayback = false)
    {
        if (_getCurrentItem()?.IsVideo == true && _mpvInitialized)
        {
            _mpv.SeekAbsolute(seconds);
            if (resumePlayback && _mpv.IsPaused)
                _mpv.SetPaused(false);
        }
    }

    public void SeekRelative(double deltaSeconds)
    {
        if (_mpvInitialized)
        {
            _mpv.SeekRelative(deltaSeconds);
            _getHud()?.WakeHud();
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
        _getHud()?.UpdateVolumeUi(_settings.Volume, _settings.IsMuted);
    }

    public void AdjustVolume(double delta)
    {
        SetVolume(_settings.Volume + delta);
        _getHud()?.ShowToast(_settings.IsMuted ? "靜音" : $"音量 {(int)Math.Round(_settings.Volume)}%");
    }

    public void ToggleMute()
    {
        _settings.IsMuted = !_settings.IsMuted;
        if (_mpvInitialized) _mpv.SetMuted(_settings.IsMuted);
        _getHud()?.UpdateVolumeUi(_settings.Volume, _settings.IsMuted);
        _getHud()?.ShowToast(_settings.IsMuted ? "已靜音" : $"音量 {(int)Math.Round(_settings.Volume)}%");
    }

    public void CycleEndAction()
    {
        _settings.VideoEndAction = _settings.VideoEndAction switch
        {
            VideoEndAction.Loop => VideoEndAction.NextFile,
            VideoEndAction.NextFile => VideoEndAction.PauseAtEnd,
            _ => VideoEndAction.Loop
        };
        if (_mpvInitialized)
            _mpv.SetLoopFile(_settings.VideoEndAction == VideoEndAction.Loop);
        _getHud()?.UpdateEndActionUi(_settings.VideoEndAction);
        _getHud()?.ShowToast(_settings.VideoEndAction switch
        {
            VideoEndAction.Loop => "播完模式：單片循環",
            VideoEndAction.NextFile => "播完模式：自動下一個檔案",
            _ => "播完模式：停在結尾"
        });
    }

    public void SetSpeed(double speed)
    {
        _mpv.SetSpeed(speed);
        _getHud()?.UpdateSpeedUi(speed);
        _getHud()?.ShowToast($"播放倍速：{speed:0.##}x");
    }

    public List<MpvTrackInfo> GetTracks(string type) => _mpv.GetTracks(type);
    public void SetSubtitleTrack(int id) => _mpv.SetSubtitleTrack(id);
    public void SetAudioTrack(int id) => _mpv.SetAudioTrack(id);
    public string? GetResolutionText() => _mpv.GetResolutionText();
    public List<KeyValuePair<string, string>> GetVideoInfoDetails() => _mpv.GetVideoInfoDetails();

    public async Task ConvertCurrentVideoToMp3Async()
    {
        var item = _getCurrentItem();
        if (item is null || !item.IsVideo) return;

        string targetPath = item.FullPath;
        string targetName = item.FileName;

        Interlocked.Increment(ref _activeMp3Jobs);
        try
        {
            if (string.IsNullOrEmpty(FfmpegService.FindFfmpegPath()))
            {
                _getHud()?.UpdateMp3Progress(true, "正在下載 FFmpeg...", 0);
                _getHud()?.ShowToast("首次使用轉 MP3，正在自動下載 FFmpeg...");

                var dl = await FfmpegService.EnsureFfmpegAsync(
                    pct => _dispatcher.BeginInvoke(() => _getHud()?.UpdateMp3Progress(true, "下載 FFmpeg 中", pct)));

                if (!dl.Success)
                {
                    _getHud()?.ShowToast(dl.Message);
                    return;
                }
            }

            _getHud()?.UpdateMp3Progress(true, targetName, 0);
            _getHud()?.ShowToast($"開始背景轉 MP3：{targetName}");

            var res = await FfmpegService.ConvertVideoToMp3Async(
                targetPath,
                _settings.Mp3BitrateKbps,
                pct => _dispatcher.BeginInvoke(() => _getHud()?.UpdateMp3Progress(true, targetName, pct)));

            _getHud()?.ShowToast(res.Message);
        }
        catch (Exception ex)
        {
            _getHud()?.ShowToast($"轉檔錯誤：{ex.Message}");
        }
        finally
        {
            if (Interlocked.Decrement(ref _activeMp3Jobs) <= 0)
                _getHud()?.UpdateMp3Progress(false);
        }
    }

    public void Dispose()
    {
        _mpv.Dispose();
    }
}
