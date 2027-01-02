using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using Lumina.Models;

namespace Lumina.Services;

public sealed class FolderNavigator : IDisposable
{
    private readonly BatchObservableCollection<MediaItem> _items = new();
    private FileSystemWatcher? _watcher;
    private System.Timers.Timer? _debounceTimer;
    private CancellationTokenSource? _scanCts;
    private int _scanVersion;
    private string? _currentFolder;
    private int _currentIndex = -1;
    private int _lastMoveDirection = 1;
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
        Interlocked.Increment(ref _scanVersion);
        CancelPendingScan();
        _sortMode = sortMode;
        if (!TryResolveTarget(path, out string? folder, out string? targetFile) || string.IsNullOrEmpty(folder))
            return false;

        bool folderChanged = !string.Equals(_currentFolder, folder, StringComparison.OrdinalIgnoreCase);
        _currentFolder = folder;

        ScanFolder(targetFile);

        if (folderChanged)
        {
            SetupWatcher(folder);
        }

        return _items.Count > 0;
    }

    public async Task<bool> LoadFromPathAsync(string path, SortMode sortMode)
    {
        int scanVersion = Interlocked.Increment(ref _scanVersion);
        CancelPendingScan();
        _sortMode = sortMode;
        if (!TryResolveTarget(path, out string? folder, out string? targetFile) || string.IsNullOrEmpty(folder))
            return false;

        var scanCts = new CancellationTokenSource();
        _scanCts = scanCts;
        var ct = scanCts.Token;

        bool folderChanged = !string.Equals(_currentFolder, folder, StringComparison.OrdinalIgnoreCase);
        _currentFolder = folder;

        var existingThumbs = SnapshotExistingThumbnails();

        // First-Frame First: if opening a specific supported media file, display it immediately
        MediaItem? immediateItem = null;
        if (!string.IsNullOrEmpty(targetFile))
        {
            var kind = MediaFormatRegistry.GetMediaKind(targetFile);
            if (kind is not null)
            {
                try
                {
                    var fi = new FileInfo(targetFile);
                    immediateItem = new MediaItem
                    {
                        FullPath = fi.FullName,
                        FileName = fi.Name,
                        Extension = fi.Extension.ToLowerInvariant(),
                        Kind = kind.Value,
                        FileSize = fi.Length,
                        LastWriteTime = fi.LastWriteTime
                    };
                    if (existingThumbs.TryGetValue(fi.FullName, out var thumb))
                        immediateItem.Thumbnail = thumb;

                    _items.ReplaceAll([immediateItem]);
                    _currentIndex = -1;
                    PlaylistUpdated?.Invoke();
                    SelectIndex(0);
                }
                catch
                {
                    immediateItem = null;
                }
            }
        }

        if (folderChanged)
        {
            SetupWatcher(folder);
        }

        List<MediaItem> sorted;
        try
        {
            sorted = await Task.Run(() => EnumerateAndSortFolder(folder, sortMode, existingThumbs, immediateItem, ct), ct);
        }
        catch (OperationCanceledException)
        {
            return _items.Count > 0;
        }

        if (ct.IsCancellationRequested || !string.Equals(_currentFolder, folder, StringComparison.OrdinalIgnoreCase))
            return _items.Count > 0;

        if (Volatile.Read(ref _scanVersion) != scanVersion)
        {
            // Sort mode changed (or another refresh ran) while scanning; apply current sort mode
            sorted = SortList(sorted, _sortMode);
        }

        string? keepPath = CurrentItem?.FullPath ?? targetFile;
        _items.ReplaceAll(sorted);

        if (_items.Count == 0)
        {
            _currentIndex = -1;
            PlaylistUpdated?.Invoke();
            CurrentItemChanged?.Invoke(null);
            return false;
        }

        int newIdx = FindIndexByPath(keepPath);
        if (newIdx < 0) newIdx = 0;

        if (immediateItem is not null && ReferenceEquals(_items[newIdx], immediateItem))
        {
            // Target item is already displayed; update index and playlist header without reloading media
            _currentIndex = newIdx;
            _items[_currentIndex].IsSelected = true;
            PlaylistUpdated?.Invoke();
        }
        else
        {
            _currentIndex = -1;
            PlaylistUpdated?.Invoke();
            SelectIndex(newIdx);
        }

        return true;
    }

    private static bool TryResolveTarget(string path, out string? folder, out string? targetFile)
    {
        folder = null;
        targetFile = null;
        if (string.IsNullOrWhiteSpace(path)) return false;

        if (Directory.Exists(path))
        {
            folder = Path.GetFullPath(path);
            return true;
        }
        if (File.Exists(path))
        {
            targetFile = Path.GetFullPath(path);
            folder = Path.GetDirectoryName(targetFile);
            return !string.IsNullOrEmpty(folder);
        }
        return false;
    }

    private void CancelPendingScan()
    {
        var old = _scanCts;
        _scanCts = null;
        if (old is not null)
        {
            try { old.Cancel(); } catch { }
            old.Dispose();
        }
    }

    public void SetSortMode(SortMode mode)
    {
        if (_sortMode == mode && mode != SortMode.Random) return;
        Interlocked.Increment(ref _scanVersion);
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
        return SelectIndexCore(next, explicitDirection: 1);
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
        return SelectIndexCore(prev, explicitDirection: -1);
    }

    public MediaItem? SelectIndex(int index) => SelectIndexCore(index, explicitDirection: null);

    private MediaItem? SelectIndexCore(int index, int? explicitDirection)
    {
        if (_items.Count == 0)
        {
            _currentIndex = -1;
            CurrentItemChanged?.Invoke(null);
            return null;
        }

        index = Math.Clamp(index, 0, _items.Count - 1);
        if (explicitDirection.HasValue)
        {
            _lastMoveDirection = explicitDirection.Value >= 0 ? 1 : -1;
        }
        else if (_currentIndex >= 0 && index != _currentIndex)
        {
            _lastMoveDirection = index > _currentIndex ? 1 : -1;
        }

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
        if (_items.Count <= 1 || _currentIndex < 0 || radius <= 0) return result;

        var seen = new HashSet<int> { _currentIndex };
        int dir = _lastMoveDirection >= 0 ? 1 : -1;

        // Direction-aware: prioritize items ahead in the current travel direction
        for (int offset = 1; offset <= radius; offset++)
        {
            int ahead = ((_currentIndex + dir * offset) % _items.Count + _items.Count) % _items.Count;
            if (seen.Add(ahead) && _items[ahead].IsImage)
                result.Add(_items[ahead]);
        }

        // Keep 1 item behind for instant back-step
        int behind = ((_currentIndex - dir) % _items.Count + _items.Count) % _items.Count;
        if (seen.Add(behind) && _items[behind].IsImage)
            result.Add(_items[behind]);

        return result;
    }

    private Dictionary<string, System.Windows.Media.Imaging.BitmapSource?> SnapshotExistingThumbnails()
    {
        var existingThumbs = new Dictionary<string, System.Windows.Media.Imaging.BitmapSource?>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in _items)
        {
            if (item.Thumbnail != null)
                existingThumbs[item.FullPath] = item.Thumbnail;
        }
        return existingThumbs;
    }

    private List<MediaItem> EnumerateAndSortFolder(
        string folder,
        SortMode sortMode,
        Dictionary<string, System.Windows.Media.Imaging.BitmapSource?> existingThumbs,
        MediaItem? preserveItem,
        CancellationToken ct)
    {
        var list = new List<MediaItem>();
        try
        {
            var dirInfo = new DirectoryInfo(folder);
            foreach (var fi in dirInfo.EnumerateFiles())
            {
                if (ct.IsCancellationRequested) break;
                var kind = MediaFormatRegistry.GetMediaKind(fi.FullName);
                if (kind is null) continue;

                if (preserveItem is not null &&
                    string.Equals(fi.FullName, preserveItem.FullPath, StringComparison.OrdinalIgnoreCase))
                {
                    list.Add(preserveItem);
                    continue;
                }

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

        return SortList(list, sortMode);
    }

    private int FindIndexByPath(string? fullPath)
    {
        if (string.IsNullOrEmpty(fullPath)) return -1;
        for (int i = 0; i < _items.Count; i++)
        {
            if (string.Equals(_items[i].FullPath, fullPath, StringComparison.OrdinalIgnoreCase))
                return i;
        }
        return -1;
    }

    private void ScanFolder(string? targetFile)
    {
        if (string.IsNullOrEmpty(_currentFolder) || !Directory.Exists(_currentFolder)) return;

        var existingThumbs = SnapshotExistingThumbnails();
        var sorted = EnumerateAndSortFolder(_currentFolder, _sortMode, existingThumbs, null, CancellationToken.None);
        _items.ReplaceAll(sorted);

        int newIdx = FindIndexByPath(targetFile);
        if (newIdx < 0 && _items.Count > 0)
            newIdx = 0;

        _currentIndex = -1;
        PlaylistUpdated?.Invoke();
        SelectIndex(newIdx);
    }

    private void ApplySort(string? keepSelectedPath)
    {
        var sorted = SortList(_items.ToList(), _sortMode);
        _items.ReplaceAll(sorted);

        int newIdx = FindIndexByPath(keepSelectedPath);
        if (newIdx < 0) newIdx = 0;

        _currentIndex = newIdx;
        for (int i = 0; i < _items.Count; i++)
            _items[i].IsSelected = i == _currentIndex;
    }

    private List<MediaItem> SortList(List<MediaItem> source, SortMode sortMode)
    {
        return sortMode switch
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
        _ = RefreshFromWatcherAsync();
    }

    private async Task RefreshFromWatcherAsync()
    {
        string? folder = _currentFolder;
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return;

        int scanVersion = Interlocked.Increment(ref _scanVersion);
        var oldCurrentItem = CurrentItem;
        var oldCurrentPath = oldCurrentItem?.FullPath;
        var sortMode = _sortMode;
        var existingThumbs = SnapshotExistingThumbnails();

        List<MediaItem> sorted;
        try
        {
            sorted = await Task.Run(() => EnumerateAndSortFolder(folder, sortMode, existingThumbs, oldCurrentItem, CancellationToken.None));
        }
        catch { return; }

        if (Volatile.Read(ref _scanVersion) != scanVersion ||
            !string.Equals(_currentFolder, folder, StringComparison.OrdinalIgnoreCase))
            return;

        bool currentStillExists = !string.IsNullOrEmpty(oldCurrentPath) && File.Exists(oldCurrentPath);
        _items.ReplaceAll(sorted);

        if (_items.Count == 0)
        {
            _currentIndex = -1;
            PlaylistUpdated?.Invoke();
            CurrentItemChanged?.Invoke(null);
            return;
        }

        if (currentStillExists && !string.IsNullOrEmpty(oldCurrentPath))
        {
            int idx = FindIndexByPath(oldCurrentPath);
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
        CancelPendingScan();
        _watcher?.Dispose();
        _debounceTimer?.Dispose();
    }
}
