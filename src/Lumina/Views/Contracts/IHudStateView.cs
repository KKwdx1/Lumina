using System.Collections;
using System.Windows;
using Lumina.Models;

namespace Lumina.Views.Contracts;

public interface IHudStateView
{
    event Action<Thickness>? MediaViewportPaddingChanged;

    void BindPlaylist(IEnumerable items);
    void SetMode(bool hasMedia, bool isVideo, bool isCropActive);
    void UpdateHeader(string title, int currentIndex, int totalCount, string summary);
    void UpdateMaxIcon(bool isMaxOrFull);
    void UpdateZoomText(string text);
    void UpdateVideoPlayState(bool isPaused);
    void UpdateVideoTime(double position, double duration);
    void UpdateVolumeUi(double volume, bool isMuted);
    void UpdateEndActionUi(VideoEndAction action);
    void UpdateSpeedUi(double speed);
    void SetFilmstripVisible(bool visible);
    void ScrollFilmstripTo(MediaItem item);
    void ToggleInfoPanel(List<KeyValuePair<string, string>> details);
    void RefreshInfoPanelIfOpen(List<KeyValuePair<string, string>> details);
    void ShowToast(string message);
    void UpdateMp3Progress(bool visible, string fileName = "", double percent = 0);
    void OnHostWindowModeChanged();
    void WakeHud();
    void NotifyViewportPadding();
}
