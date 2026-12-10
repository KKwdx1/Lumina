using System.Windows;
using Lumina.Models;

namespace Lumina.Views.Contracts;

/// <summary>
/// Context and dropdown menu presentation actions exposed by the host window.
/// </summary>
public interface IContextMenuActions
{
    void ShowMediaContextMenu(UIElement placementTarget);
    void ShowThumbnailContextMenu(MediaItem item, UIElement target);
    void ShowSortMenu(UIElement target);
    void ShowSpeedMenu(UIElement target);
    void ShowTracksMenu(UIElement target);
}
