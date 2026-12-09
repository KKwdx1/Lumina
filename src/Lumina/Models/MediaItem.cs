using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media.Imaging;

namespace Lumina.Models;

public enum MediaKind
{
    StaticImage,
    AnimatedImage,
    RawImage,
    Video
}

public sealed class MediaItem : INotifyPropertyChanged
{
    private BitmapSource? _thumbnail;
    private bool _isSelected;

    public required string FullPath { get; init; }
    public required string FileName { get; init; }
    public required string Extension { get; init; }
    public required MediaKind Kind { get; init; }
    public long FileSize { get; init; }
    public DateTime LastWriteTime { get; init; }

    public bool IsVideo => Kind == MediaKind.Video;
    public bool IsImage => Kind != MediaKind.Video;

    public BitmapSource? Thumbnail
    {
        get => _thumbnail;
        set
        {
            if (_thumbnail != value)
            {
                _thumbnail = value;
                OnPropertyChanged();
            }
        }
    }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected != value)
            {
                _isSelected = value;
                OnPropertyChanged();
            }
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
