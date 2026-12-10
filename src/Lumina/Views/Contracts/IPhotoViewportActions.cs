namespace Lumina.Views.Contracts;

/// <summary>
/// Photo zoom, pan, transform, and crop actions exposed by the host window.
/// </summary>
public interface IPhotoViewportActions
{
    bool IsCropActive { get; }

    void ResetPhotoZoomAndPan();
    void SetRealPixelZoom(double targetRealRatio, System.Windows.Point? anchorInViewport = null);
    void ZoomBy(double factor, System.Windows.Point? anchorInViewport = null);
    void RotatePhoto(int deltaDegrees);
    void FlipPhoto(bool horizontal);
    void BeginPhotoCrop();
}
