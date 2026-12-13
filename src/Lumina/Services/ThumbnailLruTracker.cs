using Lumina.Models;

namespace Lumina.Services;

/// <summary>
/// Tracks MediaItems that currently hold a loaded Thumbnail BitmapSource and
/// evicts the least-recently-seen entries (setting Thumbnail = null) once the limit is exceeded.
/// Must be accessed from the UI thread (or externally synchronized).
/// </summary>
public sealed class ThumbnailLruTracker
{
    public const int DefaultMaxEntries = 250;

    private readonly int _maxEntries;
    private readonly LinkedList<MediaItem> _lruOrder = new();
    private readonly Dictionary<MediaItem, LinkedListNode<MediaItem>> _nodes = new(ReferenceEqualityComparer.Instance);

    public ThumbnailLruTracker(int maxEntries = DefaultMaxEntries)
    {
        _maxEntries = Math.Max(1, maxEntries);
    }

    public int MaxEntries => _maxEntries;
    public int Count => _nodes.Count;

    public void Track(MediaItem item)
    {
        if (_nodes.TryGetValue(item, out var existing))
        {
            _lruOrder.Remove(existing);
            _lruOrder.AddFirst(existing);
            return;
        }

        var node = _lruOrder.AddFirst(item);
        _nodes[item] = node;

        while (_lruOrder.Count > _maxEntries)
        {
            var oldestNode = _lruOrder.Last!;
            var oldestItem = oldestNode.Value;
            _lruOrder.RemoveLast();
            _nodes.Remove(oldestItem);
            oldestItem.Thumbnail = null;
        }
    }

    public void Touch(MediaItem item)
    {
        if (_nodes.TryGetValue(item, out var existing))
        {
            _lruOrder.Remove(existing);
            _lruOrder.AddFirst(existing);
        }
        else if (item.Thumbnail is not null)
        {
            Track(item);
        }
    }

    public void Clear()
    {
        _lruOrder.Clear();
        _nodes.Clear();
    }
}
