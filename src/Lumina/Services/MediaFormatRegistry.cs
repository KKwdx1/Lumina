using System.IO;
using System.Runtime.InteropServices;
using Lumina.Models;

namespace Lumina.Services;

public static class MediaFormatRegistry
{
    public static readonly HashSet<string> StaticImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".jpe", ".jfif",
        ".png", ".bmp", ".dib",
        ".tif", ".tiff",
        ".ico", ".svg",
        ".heic", ".heif", ".hif",
        ".avif",
        ".jxl", ".tga", ".psd"
    };

    public static readonly HashSet<string> AnimatedImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".gif", ".webp", ".apng"
    };

    public static readonly HashSet<string> RawImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".dng", ".cr2", ".cr3", ".nef", ".arw", ".orf", ".rw2", ".pef", ".raf", ".srw"
    };

    public static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".m4v", ".mkv", ".mov", ".avi", ".webm",
        ".wmv", ".flv", ".ts", ".m2ts", ".mts",
        ".mpg", ".mpeg", ".3gp", ".3g2", ".ogv", ".vob", ".rmvb", ".asf"
    };

    public static readonly HashSet<string> AllSupportedExtensions;

    static MediaFormatRegistry()
    {
        AllSupportedExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        AllSupportedExtensions.UnionWith(StaticImageExtensions);
        AllSupportedExtensions.UnionWith(AnimatedImageExtensions);
        AllSupportedExtensions.UnionWith(RawImageExtensions);
        AllSupportedExtensions.UnionWith(VideoExtensions);
    }

    public static bool IsSupported(string path)
    {
        var ext = Path.GetExtension(path);
        return !string.IsNullOrEmpty(ext) && AllSupportedExtensions.Contains(ext);
    }

    public static MediaKind? GetMediaKind(string path)
    {
        var ext = Path.GetExtension(path);
        if (string.IsNullOrEmpty(ext)) return null;
        if (VideoExtensions.Contains(ext)) return MediaKind.Video;
        if (AnimatedImageExtensions.Contains(ext)) return MediaKind.AnimatedImage;
        if (RawImageExtensions.Contains(ext)) return MediaKind.RawImage;
        if (StaticImageExtensions.Contains(ext)) return MediaKind.StaticImage;
        return null;
    }

    public static bool IsFastWicFormat(string ext) =>
        ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase) ||
        ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase) ||
        ext.Equals(".jpe", StringComparison.OrdinalIgnoreCase) ||
        ext.Equals(".jfif", StringComparison.OrdinalIgnoreCase) ||
        ext.Equals(".png", StringComparison.OrdinalIgnoreCase) ||
        ext.Equals(".bmp", StringComparison.OrdinalIgnoreCase) ||
        ext.Equals(".dib", StringComparison.OrdinalIgnoreCase) ||
        ext.Equals(".ico", StringComparison.OrdinalIgnoreCase);

    public static string FormatFileSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return unit == 0 ? $"{bytes} B" : $"{value:0.##} {units[unit]}";
    }
}

public sealed class NaturalStringComparer : IComparer<string>
{
    public static readonly NaturalStringComparer Instance = new();

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int StrCmpLogicalW(string psz1, string psz2);

    public int Compare(string? x, string? y)
    {
        if (ReferenceEquals(x, y)) return 0;
        if (x is null) return -1;
        if (y is null) return 1;
        return StrCmpLogicalW(x, y);
    }
}
