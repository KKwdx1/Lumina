using System.Collections;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Lumina.Models;
using Lumina.Services;
using Lumina.Views.Contracts;

namespace Lumina.Views.Controls;

/// <summary>
/// Virtualized bottom filmstrip bar with async thumbnail scheduling and wheel horizontal scrolling.
/// </summary>
public partial class FilmstripBar : System.Windows.Controls.UserControl
{
    private IMediaNavigationActions? _nav;
    private IContextMenuActions? _menus;
    private bool _suppressSelectionEvent;
    private readonly Dictionary<FrameworkElement, CancellationTokenSource> _thumbCtsMap = new();
    private readonly ThumbnailLruTracker _thumbnailLru = new();

    public CornerRadius BarCornerRadius
    {
        get => BarBorder.CornerRadius;
        set => BarBorder.CornerRadius = value;
    }

    public FilmstripBar()
    {
        InitializeComponent();
    }

    public void BindHost(IMediaNavigationActions nav, IContextMenuActions menus)
    {
        _nav = nav;
        _menus = menus;
    }

    public void BindPlaylist(IEnumerable items)
    {
        CancelAllPendingThumbnails();
        _thumbnailLru.Clear();
        FilmstripList.ItemsSource = items;
    }

    public void SetVisible(bool visible)
    {
        Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (!visible)
        {
            CancelAllPendingThumbnails();
        }
        else
        {
            if (_nav?.CurrentMediaItem != null)
                ScrollTo(_nav.CurrentMediaItem);
            _ = Dispatcher.BeginInvoke(TriggerMissingVisibleThumbnails, DispatcherPriority.Loaded);
        }
    }

    public void ScrollTo(MediaItem item)
    {
        _suppressSelectionEvent = true;
        FilmstripList.SelectedItem = item;
        FilmstripList.ScrollIntoView(item);
        _suppressSelectionEvent = false;
    }

    public void CancelAllPendingThumbnails()
    {
        foreach (var cts in _thumbCtsMap.Values)
        {
            try { cts.Cancel(); cts.Dispose(); } catch { }
        }
        _thumbCtsMap.Clear();
    }

    private void CancelThumbForElement(FrameworkElement fe)
    {
        if (_thumbCtsMap.Remove(fe, out var oldCts))
        {
            try { oldCts.Cancel(); oldCts.Dispose(); } catch { }
        }
    }

    private void RequestThumbForElement(FrameworkElement fe) => _ = RequestThumbForElementAsync(fe);

    private async Task RequestThumbForElementAsync(FrameworkElement fe)
    {
        CancelThumbForElement(fe);

        if (Visibility != Visibility.Visible) return;
        if (fe.DataContext is not MediaItem item) return;
        if (item.Thumbnail is not null)
        {
            _thumbnailLru.Touch(item);
            return;
        }

        var cts = new CancellationTokenSource();
        _thumbCtsMap[fe] = cts;

        try
        {
            var thumb = await ImageLoaderService.LoadThumbnailAsync(item, 128, cts.Token);
            if (!cts.IsCancellationRequested && thumb != null)
            {
                item.Thumbnail = thumb;
                _thumbnailLru.Track(item);
            }
        }
        catch (OperationCanceledException) { }
        catch
        {
            // Ignore thumbnail decode errors for corrupt or inaccessible files
        }
        finally
        {
            if (_thumbCtsMap.TryGetValue(fe, out var current) && ReferenceEquals(current, cts))
            {
                _thumbCtsMap.Remove(fe);
                cts.Dispose();
            }
        }
    }

    private void TriggerMissingVisibleThumbnails()
    {
        if (Visibility != Visibility.Visible) return;
        for (int i = 0; i < FilmstripList.Items.Count; i++)
        {
            if (FilmstripList.ItemContainerGenerator.ContainerFromIndex(i) is ListBoxItem lbi
                && lbi.DataContext is MediaItem item && item.Thumbnail is null)
            {
                RequestThumbForElement(lbi);
            }
        }
    }

    private void ThumbItem_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe)
            RequestThumbForElement(fe);
    }

    private void ThumbItem_DataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.IsLoaded)
            RequestThumbForElement(fe);
    }

    private void ThumbItem_Unloaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe)
            CancelThumbForElement(fe);
    }

    private void FilmstripList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelectionEvent) return;
        if (FilmstripList.SelectedItem is MediaItem item)
            _nav?.SelectMediaItem(item);
    }

    private void FilmstripList_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (FindScrollViewer(FilmstripList) is ScrollViewer sv)
        {
            sv.ScrollToHorizontalOffset(sv.HorizontalOffset - e.Delta * 0.8);
            e.Handled = true;
        }
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is ScrollViewer sv) return sv;
            var found = FindScrollViewer(child);
            if (found != null) return found;
        }
        return null;
    }

    private void ThumbItem_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is MediaItem item)
        {
            _nav?.SelectMediaItem(item);
            e.Handled = true;
        }
    }

    private void ThumbItem_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is MediaItem item)
        {
            _menus?.ShowThumbnailContextMenu(item, fe);
            e.Handled = true;
        }
    }
}
