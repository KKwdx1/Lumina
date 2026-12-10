using Lumina.Models;

namespace Lumina.Views.Contracts;

/// <summary>
/// Media navigation, selection, and file management actions exposed by the host window.
/// </summary>
public interface IMediaNavigationActions
{
    bool HasMedia { get; }
    MediaItem? CurrentMediaItem { get; }

    void PromptOpenFile();
    void SelectMediaItem(MediaItem item);
    void NavigateNext();
    void NavigatePrevious();
    void DeleteCurrentFile();
}
