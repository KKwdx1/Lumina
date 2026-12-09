using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Lumina.Services;
using Lumina.Views.Contracts;

namespace Lumina.Controllers;

public sealed class PhotoViewportController
{
    private readonly Visual _dpiVisual;
    private readonly FrameworkElement _viewport;
    private readonly System.Windows.Controls.Image _photoImage;
    private readonly ScaleTransform _photoZoom;
    private readonly RotateTransform _photoRotate;
    private readonly ScaleTransform _photoFlipScale;
    private readonly TranslateTransform _photoPan;
    private readonly Func<IHudStateView?> _getHud;
    private readonly Func<bool> _canTransformPhoto;
    private readonly Dispatcher _dispatcher;

    private LoadedImageResult? _currentImage;
    private double _zoomFactor = 1.0;
    private int _rotationDegrees;
    private bool _flipH;
    private bool _flipV;
    private bool _isPanning;
    private System.Windows.Point _panStartMouse;
    private double _panStartX;
    private double _panStartY;

    public LoadedImageResult? CurrentImage => _currentImage;
    public int RotationDegrees => _rotationDegrees;
    public bool FlipHorizontal => _flipH;
    public bool FlipVertical => _flipV;

    public PhotoViewportController(
        Visual dpiVisual,
        FrameworkElement viewport,
        System.Windows.Controls.Image photoImage,
        ScaleTransform photoZoom,
        RotateTransform photoRotate,
        ScaleTransform photoFlipScale,
        TranslateTransform photoPan,
        Func<IHudStateView?> getHud,
        Func<bool> canTransformPhoto,
        Dispatcher dispatcher)
    {
        _dpiVisual = dpiVisual;
        _viewport = viewport;
        _photoImage = photoImage;
        _photoZoom = photoZoom;
        _photoRotate = photoRotate;
        _photoFlipScale = photoFlipScale;
        _photoPan = photoPan;
        _getHud = getHud;
        _canTransformPhoto = canTransformPhoto;
        _dispatcher = dispatcher;
    }

    public void SetCurrentImage(LoadedImageResult? loaded)
    {
        _currentImage = loaded;
        _photoImage.Source = loaded?.FirstFrame;
    }

    public void ResetTransform()
    {
        _zoomFactor = 1.0;
        _rotationDegrees = 0;
        _flipH = false;
        _flipV = false;
        _photoZoom.ScaleX = 1.0;
        _photoZoom.ScaleY = 1.0;
        _photoRotate.Angle = 0;
        _photoFlipScale.ScaleX = 1;
        _photoFlipScale.ScaleY = 1;
        _photoPan.X = 0;
        _photoPan.Y = 0;
        UpdateZoomPercentDisplay();
    }

    public void ResetZoomAndPan()
    {
        if (!_canTransformPhoto()) return;
        _zoomFactor = 1.0;
        _photoZoom.ScaleX = 1.0;
        _photoZoom.ScaleY = 1.0;
        _photoPan.X = 0;
        _photoPan.Y = 0;
        UpdateZoomPercentDisplay();
    }

    public double GetFitToRealPixelRatio()
    {
        if (_currentImage is null || _photoImage.ActualWidth <= 0 || _photoImage.ActualHeight <= 0)
            return 1.0;

        bool swapped = _rotationDegrees % 180 != 0;
        double realW = swapped ? _currentImage.PixelHeight : _currentImage.PixelWidth;
        if (realW <= 0) return 1.0;

        var layoutBounds = _photoImage.LayoutTransform.TransformBounds(
            new Rect(0, 0, _photoImage.ActualWidth, _photoImage.ActualHeight));
        var dpi = VisualTreeHelper.GetDpi(_dpiVisual);
        double displayedPhysicalW = layoutBounds.Width * dpi.DpiScaleX;
        return displayedPhysicalW / realW;
    }

    public void UpdateZoomPercentDisplay()
    {
        if (_currentImage is null) return;
        double realRatio = GetFitToRealPixelRatio() * _zoomFactor;
        int pct = Math.Max(1, (int)Math.Round(realRatio * 100.0));
        _getHud()?.UpdateZoomText($"{pct}%");
    }

    public void SetRealPixelZoom(double targetRealRatio, System.Windows.Point? anchorInViewport = null)
    {
        if (!_canTransformPhoto() || _currentImage is null) return;
        double fitRatio = GetFitToRealPixelRatio();
        if (fitRatio <= 0) return;

        double targetZoom = Math.Clamp(targetRealRatio / fitRatio, 0.05, 30.0);
        var anchor = anchorInViewport ?? new System.Windows.Point(_viewport.ActualWidth / 2, _viewport.ActualHeight / 2);
        ZoomToPoint(targetZoom, anchor);
    }

    public void ZoomBy(double factor, System.Windows.Point? anchorInViewport = null)
    {
        if (!_canTransformPhoto()) return;
        double targetZoom = Math.Clamp(_zoomFactor * factor, 0.05, 30.0);
        var anchor = anchorInViewport ?? new System.Windows.Point(_viewport.ActualWidth / 2, _viewport.ActualHeight / 2);
        ZoomToPoint(targetZoom, anchor);
    }

    public void ZoomToPoint(double newZoom, System.Windows.Point anchor)
    {
        double oldZoom = _zoomFactor;
        if (oldZoom <= 0) oldZoom = 1.0;

        double cx = _viewport.ActualWidth / 2.0;
        double cy = _viewport.ActualHeight / 2.0;
        double dx = anchor.X - cx;
        double dy = anchor.Y - cy;

        double ratio = newZoom / oldZoom;
        _photoPan.X = dx - (dx - _photoPan.X) * ratio;
        _photoPan.Y = dy - (dy - _photoPan.Y) * ratio;

        _zoomFactor = newZoom;
        _photoZoom.ScaleX = _zoomFactor;
        _photoZoom.ScaleY = _zoomFactor;

        if (Math.Abs(_zoomFactor - 1.0) < 0.02)
        {
            _zoomFactor = 1.0;
            _photoZoom.ScaleX = 1.0;
            _photoZoom.ScaleY = 1.0;
            _photoPan.X = 0;
            _photoPan.Y = 0;
        }
        UpdateZoomPercentDisplay();
    }

    public void Rotate(int deltaDegrees)
    {
        if (!_canTransformPhoto()) return;
        _rotationDegrees = (_rotationDegrees + deltaDegrees + 360) % 360;
        _photoRotate.Angle = _rotationDegrees;
        _zoomFactor = 1.0;
        _photoZoom.ScaleX = 1.0;
        _photoZoom.ScaleY = 1.0;
        _photoPan.X = 0;
        _photoPan.Y = 0;
        _ = _dispatcher.BeginInvoke(UpdateZoomPercentDisplay, DispatcherPriority.Loaded);
    }

    public void Flip(bool horizontal)
    {
        if (!_canTransformPhoto()) return;
        if (horizontal) _flipH = !_flipH;
        else _flipV = !_flipV;
        _photoFlipScale.ScaleX = _flipH ? -1 : 1;
        _photoFlipScale.ScaleY = _flipV ? -1 : 1;
    }

    public void HandleMouseWheel(MouseWheelEventArgs e, bool isCropActive)
    {
        if (isCropActive) return;
        double factor = e.Delta > 0 ? 1.18 : 1.0 / 1.18;
        ZoomBy(factor, e.GetPosition(_viewport));
        e.Handled = true;
    }

    public void HandleMouseLeftButtonDown(MouseButtonEventArgs e, bool isCropActive)
    {
        if (isCropActive) return;
        if (e.ClickCount == 2)
        {
            var clickPos = e.GetPosition(_viewport);
            if (_zoomFactor > 1.02)
            {
                ResetZoomAndPan();
            }
            else
            {
                double fitRatio = GetFitToRealPixelRatio();
                double targetZoom = fitRatio < 0.85 ? (1.0 / fitRatio) : 2.5;
                ZoomToPoint(Math.Clamp(targetZoom, 1.5, 20.0), clickPos);
            }
            e.Handled = true;
            return;
        }
        _isPanning = true;
        _panStartMouse = e.GetPosition(_viewport);
        _panStartX = _photoPan.X;
        _panStartY = _photoPan.Y;
        _viewport.CaptureMouse();
    }

    public void HandleMouseMove(System.Windows.Input.MouseEventArgs e)
    {
        if (_isPanning && e.LeftButton == MouseButtonState.Pressed)
        {
            var pos = e.GetPosition(_viewport);
            _photoPan.X = _panStartX + (pos.X - _panStartMouse.X);
            _photoPan.Y = _panStartY + (pos.Y - _panStartMouse.Y);
        }
    }

    public void HandleMouseLeftButtonUp()
    {
        if (_isPanning)
        {
            _isPanning = false;
            _viewport.ReleaseMouseCapture();
        }
    }
}
