using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace Lumina.Services;

/// <summary>
/// ObservableCollection with a single-notification ReplaceAll operation so loading or sorting
/// thousands of items does not flood WPF ItemsControls with per-item Add notifications.
/// </summary>
public sealed class BatchObservableCollection<T> : ObservableCollection<T>
{
    public void ReplaceAll(IReadOnlyList<T> items)
    {
        CheckReentrancy();
        Items.Clear();
        for (int i = 0; i < items.Count; i++)
        {
            Items.Add(items[i]);
        }

        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }
}
