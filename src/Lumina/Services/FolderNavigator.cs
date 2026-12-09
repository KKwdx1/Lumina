using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using Lumina.Models;

namespace Lumina.Services;

public sealed class FolderNavigator : IDisposable
{
    private readonly ObservableCollection<MediaItem> _items = new();
    private FileSystemWatcher? _watcher;
    private System.Timers.Timer? _debounceTimer;
    private string? _currentFolder;
    private int _currentIndex = -1;
    private SortMode _sortMode = SortMode.NaturalName;
    private readonly Random _rng = new();

    public ObservableCollection<MediaItem> Items => _items;
    public string? CurrentFolder => _currentFolder;
    public int CurrentIndex => _currentIndex;
    public int Count => _items.Count;
    public SortMode SortMode => _sortMode;
    public MediaItem? CurrentItem => _currentIndex >= 0 && _currentIndex < _items.Count ? _items[_currentIndex] : null;

    public event Action<MediaItem?>? CurrentItemChanged;
    public event Action? PlaylistUpdated;
    public event Action<string>? WrapNotification;

    public bool LoadFromPath(string path, SortMode sortMode)
    {
        _sortMode = sortMode;
        if (string.IsNullOrWhiteSpace(path)) return false;

        string? folder;
        string? targetFile = null;

        if (Directory.Exists(path))
        {
            folder = Path.GetFullPath(path);
        }
        else if (File.Exists(path))
        {
            targetFile = Path.GetFullPath(path);
            folder = Path.GetDirectoryName(targetFile);
        }
        else
        {
            return false;
        }

        if (string.IsNullOrEmpty(folder)) return false;

        bool folderChanged = !string.Equals(_currentFolder, folder, StringComparison.OrdinalIgnoreCase);
        _currentFolder = folder;

        ScanFolder(targetFile);

        if (folderChanged)
        {
            SetupWatcher(folder);
        }

        return _items.Count > 0;
    }

    public void SetSortMode(SortMode mode)
    {
        if (_sortMode == mode && mode != SortMode.Random) return;
        _sortMode = mode;
        var currentPath = CurrentItem?.FullPath;
        if (!string.IsNullOrEmpty(_currentFolder))
        {
            ApplySort(currentPath);
            PlaylistUpdated?.Invoke();
        }
    }

    public MediaItem? MoveNext()
    {
        if (_items.Count == 0) return null;
        int next = _currentIndex + 1;
        if (next >= _items.Count)
        {
            next = 0;
            if (_items.Count > 1)
                WrapNotification?.Invoke("已回到第一個檔案");
        }
        return SelectIndex(next);
    }

    public MediaItem? MovePrevious()
    {
        if (_items.Count == 0) return null;
        int prev = _currentIndex - 1;
        if (prev < 0)
        {
            prev = _items.Count - 1;
            if (_items.Count > 1)
                WrapNotification?.Invoke("已跳至最後一個檔案");
        }
        return SelectIndex(prev);
    }

    public MediaItem? SelectIndex(int index)
    {
        if (_items.Count == 0)
        {
            _currentIndex = -1;
            CurrentItemChanged?.Invoke(null);
            return null;
        }

        index = Math.Clamp(index, 0, _items.Count - 1);
        if (_currentIndex >= 0 && _currentIndex < _items.Count)
            _items[_currentIndex].IsSelected = false;

        _currentIndex = index;
        _items[_currentIndex].IsSelected = true;
        var item = _items[_currentIndex];
        CurrentItemChanged?.Invoke(item);
        return item;
    }

    public MediaItem? SelectItem(MediaItem item)
    {
        int idx = _items.IndexOf(item);
        return idx >= 0 ? SelectIndex(idx) : null;
    }

    public MediaItem? RemoveCurrentAndAdvance()
    {
        if (_currentIndex < 0 || _currentIndex >= _items.Count) return null;
        int oldIndex = _currentIndex;
        _items.RemoveAt(oldIndex);

        if (_items.Count == 0)
        {
            _currentIndex = -1;
            PlaylistUpdated?.Invoke();
            CurrentItemChanged?.Invoke(null);
            return null;
        }

        int newIndex = oldIndex < _items.Count ? oldIndex : _items.Count - 1;
        _currentIndex = -1; // force selection update
        PlaylistUpdated?.Invoke();
        return SelectIndex(newIndex);
    }

    public List<MediaItem> GetPreloadNeighbors(int radius = 2)
    {
        var result = new List<MediaItem>();
        if (_items.Count <= 1 || _currentIndex < 0) return result;

        for (int offset = 1; offset <= radius; offset++)
        {
            int next = (_currentIndex + offset) % _items.Count;
            if (_items[next].IsImage) result.Add(_items[next]);

            int prev = (_currentIndex - offset + _items.Count) % _items.Count;
            if (prev != next && _items[prev].IsImage) result.Add(_items[prev]);
        }
        return result;
    }

    private void ScanFolder(string? targetFile)
    {
        if (string.IsNullOrEmpty(_currentFolder) || !Directory.Exists(_currentFolder)) return;

        var existingThumbs = new Dictionary<string, System.Windows.Media.Imaging.BitmapSource?>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in _items)
        {
            if (item.Thumbnail != null)
                existingThumbs[item.FullPath] = item.Thumbnail;
        }

        var list = new List<MediaItem>();
        try
        {
            var dirInfo = new DirectoryInfo(_currentFolder);
            foreach (var fi in dirInfo.EnumerateFiles())
            {
                var kind = MediaFormatRegistry.GetMediaKind(fi.FullName);
                if (kind is null) continue;

                var item = new MediaItem
                {
                    FullPath = fi.FullName,
                    FileName = fi.Name,
                    Extension = fi.Extension.ToLowerInvariant(),
                    Kind = kind.Value,
                    FileSize = fi.Length,
                    LastWriteTime = fi.LastWriteTime
                };
                if (existingThumbs.TryGetValue(fi.FullName, out var thumb))
                    item.Thumbnail = thumb;

                list.Add(item);
            }
        }
        catch
        {
            // Ignore transient access errors
        }

        var sorted = SortList(list);
        _items.Clear();
        foreach (var item in sorted)
            _items.Add(item);

        int newIdx = -1;
        if (!string.IsNullOrEmpty(targetFile))
        {
            for (int i = 0; i < _items.Count; i++)
            {
                if (string.Equals(_items[i].FullPath, targetFile, StringComparison.OrdinalIgnoreCase))
                {
                    newIdx = i;
                    break;
                }
            }
        }
        if (newIdx < 0 && _items.Count > 0)
            newIdx = 0;

        _currentIndex = -1;
        PlaylistUpdated?.Invoke();
        SelectIndex(newIdx);
    }

    private void ApplySort(string? keepSelectedPath)
    {
        var sorted = SortList(_items.ToList());
        _items.Clear();
        foreach (var item in sorted)
            _items.Add(item);

        int newIdx = 0;
        if (!string.IsNullOrEmpty(keepSelectedPath))
        {
            for (int i = 0; i < _items.Count; i++)
            {
                if (string.Equals(_items[i].FullPath, keepSelectedPath, StringComparison.OrdinalIgnoreCase))
                {
                    newIdx = i;
                    break;
                }
            }
        }
        _currentIndex = newIdx;
        for (int i = 0; i < _items.Count; i++)
            _items[i].IsSelected = i == _currentIndex;
    }

    private List<MediaItem> SortList(List<MediaItem> source)
    {
        return _sortMode switch
        {
            SortMode.NaturalName => source.OrderBy(x => x.FileName, NaturalStringComparer.Instance).ToList(),
            SortMode.DateModifiedDesc => source.OrderByDescending(x => x.LastWriteTime).ThenBy(x => x.FileName, NaturalStringComparer.Instance).ToList(),
            SortMode.DateModifiedAsc => source.OrderBy(x => x.LastWriteTime).ThenBy(x => x.FileName, NaturalStringComparer.Instance).ToList(),
            SortMode.FileSizeDesc => source.OrderByDescending(x => x.FileSize).ThenBy(x => x.FileName, NaturalStringComparer.Instance).ToList(),
            SortMode.Random => source.OrderBy(_ => _rng.Next()).ToList(),
            _ => source
        };
    }

    private void SetupWatcher(string folder)
    {
        _watcher?.Dispose();
        _debounceTimer?.Dispose();

        try
        {
            _debounceTimer = new System.Timers.Timer(350) { AutoReset = false };
            _debounceTimer.Elapsed += (_, _) =>
            {
                System.Windows.Application.Current?.Dispatcher.BeginInvoke(RefreshFromWatcher);
            };

            _watcher = new FileSystemWatcher(folder)
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                IncludeSubdirectories = false,
                EnableRaisingEvents = true
            };
            _watcher.Created += OnFsEvent;
            _watcher.Deleted += OnFsEvent;
            _watcher.Renamed += OnFsEvent;
        }
        catch
        {
            // Network share or unsupported path
        }
    }

    private void OnFsEvent(object sender, FileSystemEventArgs e)
    {
        if (!MediaFormatRegistry.IsSupported(e.FullPath))
        {
            if (e is RenamedEventArgs re && MediaFormatRegistry.IsSupported(re.OldFullPath))
            {
                // renamed away from supported
            }
            else return;
        }

        _debounceTimer?.Stop();
        _debounceTimer?.Start();
    }

    private void RefreshFromWatcher()
    {
        if (string.IsNullOrEmpty(_currentFolder) || !Directory.Exists(_currentFolder)) return;

        var oldCurrentPath = CurrentItem?.FullPath;
        bool currentStillExists = !string.IsNullOrEmpty(oldCurrentPath) && File.Exists(oldCurrentPath);

        // Preserve current without reloading video/image if still present
        var existingThumbs = _items.Where(x => x.Thumbnail != null)
            .ToDictionary(x => x.FullPath, x => x.Thumbnail, StringComparer.OrdinalIgnoreCase);

        var list = new List<MediaItem>();
        try
        {
            foreach (var fi in new DirectoryInfo(_currentFolder).EnumerateFiles())
            {
                var kind = MediaFormatRegistry.GetMediaKind(fi.FullName);
                if (kind is null) continue;
                var item = new MediaItem
                {
                    FullPath = fi.FullName,
                    FileName = fi.Name,
                    Extension = fi.Extension.ToLowerInvariant(),
                    Kind = kind.Value,
                    FileSize = fi.Length,
                    LastWriteTime = fi.LastWriteTime
                };
                if (existingThumbs.TryGetValue(fi.FullName, out var thumb))
                    item.Thumbnail = thumb;
                list.Add(item);
            }
        }
        catch { return; }

        var sorted = SortList(list);
        _items.Clear();
        foreach (var item in sorted) _items.Add(item);

        if (_items.Count == 0)
        {
            _currentIndex = -1;
            PlaylistUpdated?.Invoke();
            CurrentItemChanged?.Invoke(null);
            return;
        }

        if (currentStillExists && !string.IsNullOrEmpty(oldCurrentPath))
        {
            int idx = -1;
            for (int i = 0; i < _items.Count; i++)
            {
                if (string.Equals(_items[i].FullPath, oldCurrentPath, StringComparison.OrdinalIgnoreCase))
                {
                    idx = i;
                    break;
                }
            }
            if (idx >= 0)
            {
                _currentIndex = idx;
                _items[_currentIndex].IsSelected = true;
                PlaylistUpdated?.Invoke();
                return;
            }
        }

        // Current file was deleted or renamed externally
        int fallback = Math.Clamp(_currentIndex, 0, _items.Count - 1);
        _currentIndex = -1;
        PlaylistUpdated?.Invoke();
        SelectIndex(fallback);
    }

    public void Dispose()
    {
        _watcher?.Dispose();
        _debounceTimer?.Dispose();
    }
}
