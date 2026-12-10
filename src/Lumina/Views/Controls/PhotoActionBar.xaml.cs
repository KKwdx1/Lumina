using System.Windows;
using System.Windows.Controls;
using Lumina.Views.Contracts;

namespace Lumina.Views.Controls;

/// <summary>
/// Bottom HUD control bar for photo navigation, zoom, transform, crop, and deletion actions.
/// </summary>
public partial class PhotoActionBar : System.Windows.Controls.UserControl
{
    private IPhotoViewportActions? _photo;
    private IMediaNavigationActions? _nav;
    private IWindowChromeActions? _chrome;

    public CornerRadius BarCornerRadius
    {
        get => BarBorder.CornerRadius;
        set => BarBorder.CornerRadius = value;
    }

    public PhotoActionBar()
    {
        InitializeComponent();
    }

    public void BindHost(IPhotoViewportActions photo, IMediaNavigationActions nav, IWindowChromeActions chrome)
    {
        _photo = photo;
        _nav = nav;
        _chrome = chrome;
    }

    public void UpdateZoomText(string text) => ActualZoomBtn.Content = text;

    private void PrevBtn_Click(object sender, RoutedEventArgs e) => _nav?.NavigatePrevious();
    private void NextBtn_Click(object sender, RoutedEventArgs e) => _nav?.NavigateNext();
    private void ZoomInBtn_Click(object sender, RoutedEventArgs e) => _photo?.ZoomBy(1.2);
    private void ZoomOutBtn_Click(object sender, RoutedEventArgs e) => _photo?.ZoomBy(1 / 1.2);
    private void ActualZoomBtn_Click(object sender, RoutedEventArgs e) => _photo?.SetRealPixelZoom(1.0);
    private void FitZoomBtn_Click(object sender, RoutedEventArgs e) => _photo?.ResetPhotoZoomAndPan();
    private void RotateLeftBtn_Click(object sender, RoutedEventArgs e) => _photo?.RotatePhoto(-90);
    private void RotateRightBtn_Click(object sender, RoutedEventArgs e) => _photo?.RotatePhoto(90);
    private void FlipHBtn_Click(object sender, RoutedEventArgs e) => _photo?.FlipPhoto(horizontal: true);
    private void FlipVBtn_Click(object sender, RoutedEventArgs e) => _photo?.FlipPhoto(horizontal: false);
    private void CropBtn_Click(object sender, RoutedEventArgs e) => _photo?.BeginPhotoCrop();
    private void DeleteBtn_Click(object sender, RoutedEventArgs e) => _nav?.DeleteCurrentFile();
    private void FilmstripToggleBtn_Click(object sender, RoutedEventArgs e) => _chrome?.ToggleFilmstrip();
    private void FullscreenBtn_Click(object sender, RoutedEventArgs e) => _chrome?.ToggleFullscreen();
}
