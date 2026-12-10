using System.Windows;
using System.Windows.Controls;

namespace Lumina.Views.Controls;

/// <summary>
/// Floating HUD panel displaying media metadata and EXIF/codec details.
/// </summary>
public partial class MediaInfoPanel : System.Windows.Controls.UserControl
{
    public event Action? CloseRequested;

    public bool IsOpen => Visibility == Visibility.Visible;

    public MediaInfoPanel()
    {
        InitializeComponent();
    }

    public void Toggle(List<KeyValuePair<string, string>>? details)
    {
        if (Visibility == Visibility.Visible)
        {
            Visibility = Visibility.Collapsed;
            return;
        }
        if (details != null)
        {
            InfoItemsControl.ItemsSource = details;
            Visibility = Visibility.Visible;
        }
    }

    public void RefreshIfOpen(List<KeyValuePair<string, string>> details)
    {
        if (Visibility == Visibility.Visible)
            InfoItemsControl.ItemsSource = details;
    }

    private void CloseBtn_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke();
}
