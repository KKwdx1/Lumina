using System.Windows;
using System.Windows.Input;
using Lumina.Models;

namespace Lumina.Views.Contracts;

public interface IHudHostActions
{
    bool HasMedia { get; }
    MediaItem? CurrentMediaItem { get; }
    bool IsCropActive { get; }
    bool ShouldKeepHudAlwaysVisible { get; }

    void HandleSharedKeyDown(System.Windows.Input.KeyEventArgs e);
    void HandleFileDrop(System.Windows.DragEventArgs e);

    void PromptOpenFile();
    void SelectMediaItem(MediaItem item);
    void NavigateNext();
    void NavigatePrevious();
    void DeleteCurrentFile();

    void ResetPhotoZoomAndPan();
    void SetRealPixelZoom(double targetRealRatio, System.Windows.Point? anchorInViewport = null);
    void ZoomBy(double factor, System.Windows.Point? anchorInViewport = null);
    void RotatePhoto(int deltaDegrees);
    void FlipPhoto(bool horizontal);
    void BeginPhotoCrop();

    void ToggleVideoPlayPause();
    void SeekVideoAbsolute(double seconds, bool resumePlayback = false);
    void SetVolume(double vol);
    void AdjustVolume(double delta);
    void ToggleMute();
    void CycleVideoEndAction();
    void ConvertCurrentVideoToMp3();

    void ShowMediaContextMenu(UIElement placementTarget);
    void ShowThumbnailContextMenu(MediaItem item, UIElement target);
    void ShowSortMenu(UIElement target);
    void ShowSpeedMenu(UIElement target);
    void ShowTracksMenu(UIElement target);

    void ToggleInfoHud();
    void ToggleFilmstrip();
    void OpenHelp();
    void OpenSettings();

    void MinimizeWindow();
    void ToggleMaximize();
    void ToggleFullscreen();
    void BeginWindowDrag();
    void Close();
}
