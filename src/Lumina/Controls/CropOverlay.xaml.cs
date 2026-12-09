using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Lumina.Services;

namespace Lumina.Controls;

public partial class CropOverlay : System.Windows.Controls.UserControl
{
    private Rect _imageBounds;
    private Rect _cropRect;
    private int _pixelWidth;
    private int _pixelHeight;
    private double? _aspectRatio; // width / height, null = free

    private string? _dragMode; // "MOVE" or "NW","N","NE","E","SE","S","SW","W"
    private System.Windows.Point _dragStart;
    private Rect _dragStartRect;

    public event Action<Int32Rect, CropSaveMode>? CropConfirmed;
    public event Action? CropCancelled;

    public bool IsActive => Visibility == Visibility.Visible;

    public CropOverlay()
    {
        InitializeComponent();

        CropBox.MouseLeftButtonDown += (s, e) => BeginDrag("MOVE", e);
        foreach (var handle in new[] { HandleNW, HandleN, HandleNE, HandleE, HandleSE, HandleS, HandleSW, HandleW })
        {
            handle.MouseLeftButtonDown += (s, e) => BeginDrag((string)((Border)s!).Tag, e);
        }

        MouseMove += OnOverlayMouseMove;
        MouseLeftButtonUp += OnOverlayMouseUp;
        SizeChanged += (_, _) => UpdateVisuals();
    }

    public void BeginCrop(Rect imageDisplayBounds, int pixelWidth, int pixelHeight, bool canOverwrite)
    {
        _imageBounds = imageDisplayBounds;
        _pixelWidth = Math.Max(1, pixelWidth);
        _pixelHeight = Math.Max(1, pixelHeight);
        _aspectRatio = null;

        // Default crop box: 80% centered
        double w = _imageBounds.Width * 0.8;
        double h = _imageBounds.Height * 0.8;
        _cropRect = new Rect(
            _imageBounds.Left + (_imageBounds.Width - w) / 2,
            _imageBounds.Top + (_imageBounds.Height - h) / 2,
            Math.Max(20, w),
            Math.Max(20, h));

        OverwriteBtn.IsEnabled = canOverwrite;
        HighlightRatioButton(RatioFreeBtn);
        Visibility = Visibility.Visible;
        UpdateVisuals();
    }

    public void EndCrop()
    {
        Visibility = Visibility.Collapsed;
        _dragMode = null;
        ReleaseMouseCapture();
    }

    public void UpdateImageBounds(Rect newImageBounds)
    {
        if (!IsActive || newImageBounds.Width < 10 || newImageBounds.Height < 10) return;

        if (_imageBounds.Width > 0 && _imageBounds.Height > 0)
        {
            double relL = (_cropRect.Left - _imageBounds.Left) / _imageBounds.Width;
            double relT = (_cropRect.Top - _imageBounds.Top) / _imageBounds.Height;
            double relW = _cropRect.Width / _imageBounds.Width;
            double relH = _cropRect.Height / _imageBounds.Height;

            _imageBounds = newImageBounds;
            double w = Math.Clamp(relW * _imageBounds.Width, 24, _imageBounds.Width);
            double h = Math.Clamp(relH * _imageBounds.Height, 24, _imageBounds.Height);
            double l = Math.Clamp(_imageBounds.Left + relL * _imageBounds.Width, _imageBounds.Left, _imageBounds.Right - w);
            double t = Math.Clamp(_imageBounds.Top + relT * _imageBounds.Height, _imageBounds.Top, _imageBounds.Bottom - h);
            _cropRect = new Rect(l, t, w, h);
        }
        else
        {
            _imageBounds = newImageBounds;
        }

        UpdateVisuals();
    }

    public void ConfirmDefault()
    {
        if (!IsActive) return;
        CropConfirmed?.Invoke(ComputePixelRect(), CropSaveMode.SaveAsNewCopy);
    }

    private Int32Rect ComputePixelRect()
    {
        if (_imageBounds.Width <= 0 || _imageBounds.Height <= 0)
            return new Int32Rect(0, 0, _pixelWidth, _pixelHeight);

        double scaleX = _pixelWidth / _imageBounds.Width;
        double scaleY = _pixelHeight / _imageBounds.Height;

        int x = (int)Math.Round((_cropRect.Left - _imageBounds.Left) * scaleX);
        int y = (int)Math.Round((_cropRect.Top - _imageBounds.Top) * scaleY);
        int w = (int)Math.Round(_cropRect.Width * scaleX);
        int h = (int)Math.Round(_cropRect.Height * scaleY);

        x = Math.Clamp(x, 0, _pixelWidth - 1);
        y = Math.Clamp(y, 0, _pixelHeight - 1);
        w = Math.Clamp(w, 1, _pixelWidth - x);
        h = Math.Clamp(h, 1, _pixelHeight - y);

        return new Int32Rect(x, y, w, h);
    }

    private void BeginDrag(string mode, MouseButtonEventArgs e)
    {
        _dragMode = mode;
        _dragStart = e.GetPosition(this);
        _dragStartRect = _cropRect;
        CaptureMouse();
        e.Handled = true;
    }

    private void OnOverlayMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_dragMode is null) return;
        var pos = e.GetPosition(this);
        double dx = pos.X - _dragStart.X;
        double dy = pos.Y - _dragStart.Y;

        const double minSize = 24;
        var r = _dragStartRect;

        if (_dragMode == "MOVE")
        {
            double nx = Math.Clamp(r.Left + dx, _imageBounds.Left, _imageBounds.Right - r.Width);
            double ny = Math.Clamp(r.Top + dy, _imageBounds.Top, _imageBounds.Bottom - r.Height);
            _cropRect = new Rect(nx, ny, r.Width, r.Height);
        }
        else
        {
            double left = r.Left;
            double top = r.Top;
            double right = r.Right;
            double bottom = r.Bottom;

            if (_dragMode.Contains('W')) left = Math.Clamp(r.Left + dx, _imageBounds.Left, right - minSize);
            if (_dragMode.Contains('E')) right = Math.Clamp(r.Right + dx, left + minSize, _imageBounds.Right);
            if (_dragMode.Contains('N')) top = Math.Clamp(r.Top + dy, _imageBounds.Top, bottom - minSize);
            if (_dragMode.Contains('S')) bottom = Math.Clamp(r.Bottom + dy, top + minSize, _imageBounds.Bottom);

            double newW = right - left;
            double newH = bottom - top;

            if (_aspectRatio is double ar && ar > 0)
            {
                if (_dragMode is "N" or "S")
                {
                    newW = newH * ar;
                    double cx = (left + right) / 2;
                    left = cx - newW / 2;
                    right = cx + newW / 2;
                }
                else
                {
                    newH = newW / ar;
                    if (_dragMode.Contains('N'))
                        top = bottom - newH;
                    else
                        bottom = top + newH;
                }

                // Clamp back into image bounds while preserving aspect ratio
                if (left < _imageBounds.Left) { left = _imageBounds.Left; }
                if (top < _imageBounds.Top) { top = _imageBounds.Top; }
                if (right > _imageBounds.Right) { right = _imageBounds.Right; }
                if (bottom > _imageBounds.Bottom) { bottom = _imageBounds.Bottom; }

                newW = Math.Max(minSize, right - left);
                newH = Math.Max(minSize, bottom - top);
                if (newW / newH > ar)
                    newW = newH * ar;
                else
                    newH = newW / ar;

                if (_dragMode.Contains('W')) left = right - newW;
                if (_dragMode.Contains('N')) top = bottom - newH;
                right = left + newW;
                bottom = top + newH;
            }

            _cropRect = new Rect(left, top, Math.Max(minSize, right - left), Math.Max(minSize, bottom - top));
        }

        UpdateVisuals();
    }

    private void OnOverlayMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_dragMode != null)
        {
            _dragMode = null;
            ReleaseMouseCapture();
        }
    }

    private void UpdateVisuals()
    {
        if (!IsActive) return;

        double totalW = ActualWidth;
        double totalH = ActualHeight;

        // Exterior masks
        Canvas.SetLeft(MaskTop, 0);
        Canvas.SetTop(MaskTop, 0);
        MaskTop.Width = totalW;
        MaskTop.Height = Math.Max(0, _cropRect.Top);

        Canvas.SetLeft(MaskBottom, 0);
        Canvas.SetTop(MaskBottom, _cropRect.Bottom);
        MaskBottom.Width = totalW;
        MaskBottom.Height = Math.Max(0, totalH - _cropRect.Bottom);

        Canvas.SetLeft(MaskLeft, 0);
        Canvas.SetTop(MaskLeft, _cropRect.Top);
        MaskLeft.Width = Math.Max(0, _cropRect.Left);
        MaskLeft.Height = Math.Max(0, _cropRect.Height);

        Canvas.SetLeft(MaskRight, _cropRect.Right);
        Canvas.SetTop(MaskRight, _cropRect.Top);
        MaskRight.Width = Math.Max(0, totalW - _cropRect.Right);
        MaskRight.Height = Math.Max(0, _cropRect.Height);

        // Crop box
        Canvas.SetLeft(CropBox, _cropRect.Left);
        Canvas.SetTop(CropBox, _cropRect.Top);
        CropBox.Width = _cropRect.Width;
        CropBox.Height = _cropRect.Height;

        // Handles
        PositionCenter(HandleNW, _cropRect.Left, _cropRect.Top);
        PositionCenter(HandleN, (_cropRect.Left + _cropRect.Right) / 2, _cropRect.Top);
        PositionCenter(HandleNE, _cropRect.Right, _cropRect.Top);
        PositionCenter(HandleE, _cropRect.Right, (_cropRect.Top + _cropRect.Bottom) / 2);
        PositionCenter(HandleSE, _cropRect.Right, _cropRect.Bottom);
        PositionCenter(HandleS, (_cropRect.Left + _cropRect.Right) / 2, _cropRect.Bottom);
        PositionCenter(HandleSW, _cropRect.Left, _cropRect.Bottom);
        PositionCenter(HandleW, _cropRect.Left, (_cropRect.Top + _cropRect.Bottom) / 2);

        // Size badge
        var px = ComputePixelRect();
        SizeBadgeText.Text = $"{px.Width} × {px.Height}";
        Canvas.SetLeft(SizeBadge, _cropRect.Left + 6);
        Canvas.SetTop(SizeBadge, Math.Max(6, _cropRect.Top - 26));
    }

    private static void PositionCenter(FrameworkElement el, double cx, double cy)
    {
        Canvas.SetLeft(el, cx - el.Width / 2);
        Canvas.SetTop(el, cy - el.Height / 2);
    }

    private void RatioBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button btn) return;
        HighlightRatioButton(btn);

        _aspectRatio = (btn.Tag as string) switch
        {
            "orig" => (double)_pixelWidth / _pixelHeight,
            "1:1" => 1.0,
            "4:3" => 4.0 / 3.0,
            "16:9" => 16.0 / 9.0,
            "3:2" => 3.0 / 2.0,
            _ => null
        };

        if (_aspectRatio is double ar)
        {
            double cx = (_cropRect.Left + _cropRect.Right) / 2;
            double cy = (_cropRect.Top + _cropRect.Bottom) / 2;
            double w = _cropRect.Width;
            double h = w / ar;
            if (h > _imageBounds.Height)
            {
                h = _imageBounds.Height * 0.9;
                w = h * ar;
            }
            if (w > _imageBounds.Width)
            {
                w = _imageBounds.Width * 0.9;
                h = w / ar;
            }
            double left = Math.Clamp(cx - w / 2, _imageBounds.Left, _imageBounds.Right - w);
            double top = Math.Clamp(cy - h / 2, _imageBounds.Top, _imageBounds.Bottom - h);
            _cropRect = new Rect(left, top, w, h);
            UpdateVisuals();
        }
    }

    private void HighlightRatioButton(System.Windows.Controls.Button active)
    {
        var all = new[] { RatioFreeBtn, RatioOrigBtn, Ratio11Btn, Ratio43Btn, Ratio169Btn, Ratio32Btn };
        foreach (var b in all)
        {
            b.Background = b == active
                ? (System.Windows.Media.Brush)FindResource("BgHoverBrush")
                : System.Windows.Media.Brushes.Transparent;
        }
    }

    private void SaveCopyBtn_Click(object sender, RoutedEventArgs e) =>
        CropConfirmed?.Invoke(ComputePixelRect(), CropSaveMode.SaveAsNewCopy);

    private void OverwriteBtn_Click(object sender, RoutedEventArgs e) =>
        CropConfirmed?.Invoke(ComputePixelRect(), CropSaveMode.OverwriteOriginal);

    private void CopyClipBtn_Click(object sender, RoutedEventArgs e) =>
        CropConfirmed?.Invoke(ComputePixelRect(), CropSaveMode.CopyToClipboard);

    private void CancelBtn_Click(object sender, RoutedEventArgs e) =>
        CropCancelled?.Invoke();
}
