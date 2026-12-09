using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ImageMagick;
using Lumina.Models;

namespace Lumina.Services;

public sealed class LoadedImageResult
{
    public required BitmapSource FirstFrame { get; init; }
    public List<AnimatedFrame>? AnimationFrames { get; init; }
    public int PixelWidth { get; init; }
    public int PixelHeight { get; init; }
    public string FormatName { get; init; } = "";
    public List<KeyValuePair<string, string>> ExifDetails { get; init; } = new();
    public bool IsAnimated => AnimationFrames is { Count: > 1 };
}

public sealed class AnimatedFrame
{
    public required BitmapSource Image { get; init; }
    public int DelayMs { get; init; }
}

public sealed class ImageLoaderService
{
    private const int MaxCacheEntries = 9;
    private readonly LinkedList<string> _lruOrder = new();
    private readonly Dictionary<string, LoadedImageResult> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _cacheLock = new();
    private readonly ConcurrentDictionary<string, Task<LoadedImageResult?>> _inflight = new(StringComparer.OrdinalIgnoreCase);

    public void Invalidate(string path)
    {
        lock (_cacheLock)
        {
            if (_cache.Remove(path))
            {
                var node = _lruOrder.Find(path);
                if (node != null) _lruOrder.Remove(node);
            }
        }
    }

    public void ClearCache()
    {
        lock (_cacheLock)
        {
            _cache.Clear();
            _lruOrder.Clear();
        }
    }

    public Task<LoadedImageResult?> LoadAsync(MediaItem item, CancellationToken ct = default)
    {
        lock (_cacheLock)
        {
            if (_cache.TryGetValue(item.FullPath, out var cached))
            {
                TouchLru(item.FullPath);
                return Task.FromResult<LoadedImageResult?>(cached);
            }
        }

        return _inflight.GetOrAdd(item.FullPath, pathKey => Task.Run(() =>
        {
            try
            {
                if (ct.IsCancellationRequested || !File.Exists(item.FullPath))
                    return null;

                var result = DecodeImage(item);
                if (result != null)
                {
                    lock (_cacheLock)
                    {
                        _cache[item.FullPath] = result;
                        TouchLru(item.FullPath);
                        while (_lruOrder.Count > MaxCacheEntries)
                        {
                            var oldest = _lruOrder.Last!.Value;
                            _lruOrder.RemoveLast();
                            _cache.Remove(oldest);
                        }
                    }
                }
                return result;
            }
            catch
            {
                return null;
            }
            finally
            {
                _inflight.TryRemove(pathKey, out _);
            }
        }, ct));
    }

    public void PreloadNeighbors(IEnumerable<MediaItem> neighbors)
    {
        foreach (var neighbor in neighbors)
        {
            if (!neighbor.IsImage) continue;
            lock (_cacheLock)
            {
                if (_cache.ContainsKey(neighbor.FullPath)) continue;
            }
            _ = LoadAsync(neighbor);
        }
    }

    private void TouchLru(string path)
    {
        var existing = _lruOrder.Find(path);
        if (existing != null)
            _lruOrder.Remove(existing);
        _lruOrder.AddFirst(path);
    }

    private static LoadedImageResult? DecodeImage(MediaItem item)
    {
        // Fast WIC path for common static formats (JPG, PNG, BMP, ICO)
        if (item.Kind == MediaKind.StaticImage && MediaFormatRegistry.IsFastWicFormat(item.Extension))
        {
            try
            {
                return DecodeWithWic(item.FullPath, item.Extension);
            }
            catch
            {
                // Fallback to Magick.NET
            }
        }

        // Animated images (GIF, WebP, APNG)
        if (item.Kind == MediaKind.AnimatedImage)
        {
            return DecodeAnimatedWithMagick(item.FullPath);
        }

        // Universal Magick.NET path (HEIC, HEIF, AVIF, RAW, SVG, TIFF, PSD, JXL, fallback)
        return DecodeStaticWithMagick(item.FullPath);
    }

    private static LoadedImageResult DecodeWithWic(string path, string ext)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var decoder = BitmapDecoder.Create(fs, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        BitmapSource frame = decoder.Frames[0];

        int orientation = 1;
        var exifDetails = new List<KeyValuePair<string, string>>();
        if (frame.Metadata is BitmapMetadata meta)
        {
            orientation = ReadExifOrientation(meta);
            ExtractWicExif(meta, exifDetails);
        }

        BitmapSource oriented = ApplyExifOrientation(frame, orientation);
        if (oriented.CanFreeze && !oriented.IsFrozen)
            oriented.Freeze();

        return new LoadedImageResult
        {
            FirstFrame = oriented,
            PixelWidth = oriented.PixelWidth,
            PixelHeight = oriented.PixelHeight,
            FormatName = ext.TrimStart('.').ToUpperInvariant(),
            ExifDetails = exifDetails
        };
    }

    private static LoadedImageResult DecodeStaticWithMagick(string path)
    {
        using var image = new MagickImage(path);
        image.AutoOrient();

        var exifDetails = ExtractMagickExif(image);
        var format = image.Format.ToString();
        var bmp = MagickImageToBitmapSource(image);

        return new LoadedImageResult
        {
            FirstFrame = bmp,
            PixelWidth = (int)image.Width,
            PixelHeight = (int)image.Height,
            FormatName = format,
            ExifDetails = exifDetails
        };
    }

    private static LoadedImageResult DecodeAnimatedWithMagick(string path)
    {
        using var collection = new MagickImageCollection(path);
        if (collection.Count <= 1)
        {
            var single = collection[0];
            single.AutoOrient();
            var bmp = MagickImageToBitmapSource(single);
            return new LoadedImageResult
            {
                FirstFrame = bmp,
                PixelWidth = (int)single.Width,
                PixelHeight = (int)single.Height,
                FormatName = single.Format.ToString(),
                ExifDetails = ExtractMagickExif(single)
            };
        }

        collection.Coalesce();
        var frames = new List<AnimatedFrame>(collection.Count);
        int maxFrames = Math.Min(collection.Count, 300); // guard extreme GIF memory
        for (int i = 0; i < maxFrames; i++)
        {
            var frame = collection[i];
            int delayMs = (int)frame.AnimationDelay * 10;
            if (delayMs <= 10) delayMs = 100;
            frames.Add(new AnimatedFrame
            {
                Image = MagickImageToBitmapSource(frame),
                DelayMs = delayMs
            });
        }

        return new LoadedImageResult
        {
            FirstFrame = frames[0].Image,
            AnimationFrames = frames,
            PixelWidth = frames[0].Image.PixelWidth,
            PixelHeight = frames[0].Image.PixelHeight,
            FormatName = $"{collection[0].Format} (動態, {collection.Count} 幀)"
        };
    }

    public static BitmapSource MagickImageToBitmapSource(IMagickImage<byte> image)
    {
        int width = (int)image.Width;
        int height = (int)image.Height;
        using var pixels = image.GetPixelsUnsafe();
        byte[]? raw = pixels.ToByteArray(PixelMapping.BGRA);
        if (raw is null)
            throw new InvalidOperationException("無法轉換影像像素資料");

        int stride = width * 4;
        var bmp = BitmapSource.Create(
            width, height, 96, 96,
            PixelFormats.Bgra32, null, raw, stride);
        bmp.Freeze();
        return bmp;
    }

    private static int ReadExifOrientation(BitmapMetadata meta)
    {
        try
        {
            if (meta.ContainsQuery("/app1/ifd/{ushort=274}"))
            {
                var val = meta.GetQuery("/app1/ifd/{ushort=274}");
                if (val is ushort u) return u;
            }
            if (meta.ContainsQuery("System.Photo.Orientation"))
            {
                var val = meta.GetQuery("System.Photo.Orientation");
                if (val is ushort u) return u;
            }
        }
        catch { }
        return 1;
    }

    private static BitmapSource ApplyExifOrientation(BitmapSource source, int orientation)
    {
        Transform? transform = orientation switch
        {
            2 => new ScaleTransform(-1, 1),
            3 => new RotateTransform(180),
            4 => new ScaleTransform(1, -1),
            5 => CreateGroup(new RotateTransform(90), new ScaleTransform(-1, 1)),
            6 => new RotateTransform(90),
            7 => CreateGroup(new RotateTransform(270), new ScaleTransform(-1, 1)),
            8 => new RotateTransform(270),
            _ => null
        };

        if (transform is null) return source;
        var tb = new TransformedBitmap(source, transform);
        tb.Freeze();
        return tb;
    }

    private static TransformGroup CreateGroup(params Transform[] transforms)
    {
        var g = new TransformGroup();
        foreach (var t in transforms) g.Children.Add(t);
        return g;
    }

    private static void ExtractWicExif(BitmapMetadata meta, List<KeyValuePair<string, string>> details)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(meta.CameraManufacturer) || !string.IsNullOrWhiteSpace(meta.CameraModel))
                details.Add(new("相機", $"{meta.CameraManufacturer} {meta.CameraModel}".Trim()));
            if (!string.IsNullOrWhiteSpace(meta.DateTaken))
                details.Add(new("拍攝時間", meta.DateTaken));
        }
        catch { }
    }

    private static List<KeyValuePair<string, string>> ExtractMagickExif(IMagickImage<byte> image)
    {
        var list = new List<KeyValuePair<string, string>>();
        try
        {
            var profile = image.GetExifProfile();
            if (profile is null) return list;

            string? make = profile.GetValue(ExifTag.Make)?.Value?.Trim();
            string? model = profile.GetValue(ExifTag.Model)?.Value?.Trim();
            if (!string.IsNullOrEmpty(make) || !string.IsNullOrEmpty(model))
                list.Add(new("相機", $"{make} {model}".Trim()));

            var date = profile.GetValue(ExifTag.DateTimeOriginal)?.Value?.Trim();
            if (!string.IsNullOrEmpty(date))
                list.Add(new("拍攝時間", date));

            var fnum = profile.GetValue(ExifTag.FNumber)?.Value;
            if (fnum != null && fnum.Value.Denominator != 0)
                list.Add(new("光圈", $"f/{(double)fnum.Value.Numerator / fnum.Value.Denominator:0.#}"));

            var exp = profile.GetValue(ExifTag.ExposureTime)?.Value;
            if (exp != null && exp.Value.Denominator != 0)
            {
                double secs = (double)exp.Value.Numerator / exp.Value.Denominator;
                list.Add(new("快門", secs < 1 ? $"1/{Math.Round(1.0 / secs)}s" : $"{secs:0.##}s"));
            }

            var iso = profile.GetValue(ExifTag.ISOSpeedRatings)?.Value;
            if (iso is { Length: > 0 })
                list.Add(new("ISO", iso[0].ToString()));

            var focal = profile.GetValue(ExifTag.FocalLength)?.Value;
            if (focal != null && focal.Value.Denominator != 0)
                list.Add(new("焦距", $"{(double)focal.Value.Numerator / focal.Value.Denominator:0.#} mm"));
        }
        catch { }
        return list;
    }

    // =========================================================================
    // Fast Two-Stage + STA-Throttled Thumbnail Pipeline
    // =========================================================================

    private sealed class ThumbWorkItem
    {
        public required MediaItem Item { get; init; }
        public required int Size { get; init; }
        public required CancellationToken Ct { get; init; }
        public required TaskCompletionSource<BitmapSource?> Tcs { get; init; }
    }

    private static readonly object _thumbQueueLock = new();
    private static readonly Stack<ThumbWorkItem> _thumbWorkStack = new(); // LIFO: newest visible items first
    private static readonly SemaphoreSlim _thumbQueueSignal = new(0);
    private static readonly ConcurrentDictionary<string, Task<BitmapSource?>> _thumbInflight = new(StringComparer.OrdinalIgnoreCase);
    private static bool _thumbWorkersStarted;

    private static void EnsureThumbWorkersStarted()
    {
        if (_thumbWorkersStarted) return;
        lock (_thumbQueueLock)
        {
            if (_thumbWorkersStarted) return;
            _thumbWorkersStarted = true;
            // 2 dedicated STA threads: optimal for Windows Shell COM video thumbnail handlers without saturating disk I/O
            for (int i = 0; i < 2; i++)
            {
                var t = new Thread(ThumbWorkerLoop)
                {
                    IsBackground = true,
                    Name = $"Lumina-ThumbSTA-{i}"
                };
                t.SetApartmentState(ApartmentState.STA);
                t.Start();
            }
        }
    }

    private static void ThumbWorkerLoop()
    {
        while (true)
        {
            _thumbQueueSignal.Wait();
            ThumbWorkItem? work = null;
            lock (_thumbQueueLock)
            {
                if (_thumbWorkStack.Count > 0)
                    work = _thumbWorkStack.Pop();
            }
            if (work is null) continue;

            if (work.Ct.IsCancellationRequested)
            {
                work.Tcs.TrySetResult(null);
                continue;
            }

            try
            {
                var bmp = DecodeThumbnailSlow(work.Item, work.Size);
                work.Tcs.TrySetResult(bmp);
            }
            catch
            {
                work.Tcs.TrySetResult(null);
            }
        }
    }

    public static async Task<BitmapSource?> LoadThumbnailAsync(MediaItem item, int size = 128, CancellationToken ct = default)
    {
        if (ct.IsCancellationRequested) return null;

        // Stage 1: Instant lookup in Windows Shell thumbnail cache (SIIGBF_INCACHEONLY)
        var cached = await Task.Run(() =>
            ct.IsCancellationRequested ? null : TryGetShellThumbnail(item.FullPath, size, cacheOnly: true), ct);
        if (cached != null || ct.IsCancellationRequested)
            return cached;

        // Stage 2: Deduplicated, STA-throttled, LIFO-prioritized on-demand thumbnail generation
        EnsureThumbWorkersStarted();
        return await _thumbInflight.GetOrAdd(item.FullPath, pathKey =>
        {
            var tcs = new TaskCompletionSource<BitmapSource?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var work = new ThumbWorkItem { Item = item, Size = size, Ct = ct, Tcs = tcs };
            lock (_thumbQueueLock)
            {
                _thumbWorkStack.Push(work);
            }
            _thumbQueueSignal.Release();

            return tcs.Task.ContinueWith(t =>
            {
                _thumbInflight.TryRemove(pathKey, out _);
                return t.IsCompletedSuccessfully ? t.Result : null;
            }, TaskScheduler.Default);
        });
    }

    private static BitmapSource? DecodeThumbnailSlow(MediaItem item, int size)
    {
        var shellThumb = TryGetShellThumbnail(item.FullPath, size, cacheOnly: false);
        if (shellThumb != null) return shellThumb;

        // Fallback for images via Magick.NET (e.g. HEIC/AVIF/RAW without Windows codec)
        if (item.IsImage)
        {
            try
            {
                using var img = new MagickImage(item.FullPath);
                img.AutoOrient();
                img.Thumbnail((uint)size, (uint)size);
                return MagickImageToBitmapSource(img);
            }
            catch { }
        }
        return null;
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b")]
    private interface IShellItemImageFactory
    {
        void GetImage([In, MarshalAs(UnmanagedType.Struct)] SIZE size, [In] int flags, [Out] out IntPtr phbm);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SIZE
    {
        public int cx;
        public int cy;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(
        [In] string pszPath,
        [In] IntPtr pbc,
        [In] ref Guid riid,
        [Out, MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory ppv);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr hObject);

    private static BitmapSource? TryGetShellThumbnail(string path, int size, bool cacheOnly)
    {
        IntPtr hBitmap = IntPtr.Zero;
        try
        {
            var guid = new Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b");
            SHCreateItemFromParsingName(path, IntPtr.Zero, ref guid, out var factory);
            // SIIGBF_BIGGERSIZEOK (0x01) | optional SIIGBF_INCACHEONLY (0x100)
            int flags = cacheOnly ? (0x01 | 0x100) : 0x01;
            factory.GetImage(new SIZE { cx = size, cy = size }, flags, out hBitmap);
            if (hBitmap == IntPtr.Zero) return null;

            var bmp = Imaging.CreateBitmapSourceFromHBitmap(
                hBitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (hBitmap != IntPtr.Zero)
                DeleteObject(hBitmap);
        }
    }
}
