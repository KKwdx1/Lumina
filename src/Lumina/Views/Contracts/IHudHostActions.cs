namespace Lumina.Views.Contracts;

/// <summary>
/// Composite HUD host contract combining focused domain action interfaces.
/// Prefer depending on the narrowest sub-interface when extracting HUD controls.
/// </summary>
public interface IHudHostActions :
    IMediaNavigationActions,
    IPhotoViewportActions,
    IVideoPlaybackActions,
    IWindowChromeActions,
    IContextMenuActions
{
}
