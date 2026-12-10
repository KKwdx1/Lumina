namespace Lumina.Views.Contracts;

/// <summary>
/// Video playback, seek, volume, and audio conversion actions exposed by the host window.
/// </summary>
public interface IVideoPlaybackActions
{
    void ToggleVideoPlayPause();
    void SeekVideoAbsolute(double seconds, bool resumePlayback = false);
    void SetVolume(double vol);
    void AdjustVolume(double delta);
    void ToggleMute();
    void CycleVideoEndAction();
    void ConvertCurrentVideoToMp3();
}
