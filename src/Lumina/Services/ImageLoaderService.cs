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
    public long EstimatedBytes { get; init; }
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
    public const int DefaultMaxCacheEntries = 9;
    public const long MinDynamicCacheBytes = 256L * 1024 * 1024;
    public const long MaxDynamicCacheBytes = 1024L * 1024 * 1024;
    public const long MaxAnimatedBudgetBytes = 256L * 1024 * 1024;
    public const int DefaultMaxPreloadConcurrency = 2;

    private readonly int _maxCacheEntries;
    private readonly long _maxCacheBytes;
    private readonly long _maxAnimatedImageBytes;
    private readonly LinkedList<string> _lruOrder = new();
    private readonly Dictionary<string, LoadedImageResult> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _cacheLock = new();
    private long _currentCacheBytes;
    private readonly ConcurrentDictionary<string, Task<LoadedImageResult?>> _inflight = new(StringComparer.OrdinalIgnoreCase);

    private readonly object _preloadLock = new();
    private CancellationTokenSource? _preloadCts;
    private readonly SemaphoreSlim _preloadSemaphore;
    private readonly ConcurrentDictionary<string, byte> _preloadInflight = new(StringComparer.OrdinalIgnoreCase);

    public ImageLoaderService(
        int maxCacheEntries = DefaultMaxCacheEntries,
        long? maxCacheBytes = null,
        long? maxAnimatedImageBytes = null,
        int maxPreloadConcurrency = DefaultMaxPreloadConcurrency)
    {
        _maxCacheEntries = Math.Max(1, maxCacheEntries);
        _maxCacheBytes = Math.Max(1, maxCacheBytes ?? ComputeDefaultMaxCacheBytes());
        _maxAnimatedImageBytes = Math.Max(1, maxAnimatedImageBytes ?? Math.Min(Math.Max(1, _maxCacheBytes / 2), MaxAnimatedBudgetBytes));
        _preloadSemaphore = new SemaphoreSlim(Math.Max(1, maxPreloadConcurrency));
    }

    public int MaxCacheEntries => _maxCacheEntries;
    public long MaxCacheBytes => _maxCacheBytes;
    public long MaxAnimatedImageBytes => _maxAnimatedImageBytes;

    public long CurrentCacheBytes
    {
        get
        {
            lock (_cacheLock) return _currentCacheBytes;
        }
    }

    public int CachedCount
    {
        get
        {
            lock (_cacheLock) return _cache.Count;
        }
    }

    public static long ComputeDefaultMaxCacheBytes()
    {
        long totalMemory = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        if (totalMemory <= 0)
            return 512L * 1024 * 1024;
        long fivePercent = totalMemory / 20;
        return Math.Clamp(fivePercent, MinDynamicCacheBytes, MaxDynamicCacheBytes);
    }

    public static void ConfigureMagickResourceLimits()
    {
        try
        {
            ulong limitBytes = (ulong)ComputeDefaultMaxCacheBytes();
            ResourceLimits.Memory = limitBytes;
        }
        catch { }
    }

    public void Invalidate(string path)
    {
        lock (_cacheLock)
        {
            if (_cache.Remove(path, out var removed))
            {
                _currentCacheBytes = Math.Max(0, _currentCacheBytes - removed.EstimatedBytes);
                var node = _lruOrder.Find(path);
                if (node != null) _lruOrder.Remove(node);
            }
        }
    }

    public void ClearCache()
    {
        CancelPreloads();
        lock (_cacheLock)
        {
            _cache.Clear();
            _lruOrder.Clear();
            _currentCacheBytes = 0;
        }
    }

    public void CancelPreloads()
    {
        CancellationTokenSource? oldCts;
        lock (_preloadLock)
        {
            oldCts = _preloadCts;
            _preloadCts = null;
        }

        if (oldCts is not null)
        {
            try { oldCts.Cancel(); } catch { }
            oldCts.Dispose();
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

                var result = DecodeImage(item, _maxAnimatedImageBytes);
                if (result != null)
                {
                    StoreInCache(item.FullPath, result);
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
        CancellationToken preloadCt;
        CancellationTokenSource? oldCts;
        lock (_preloadLock)
        {
            oldCts = _preloadCts;
            _preloadCts = new CancellationTokenSource();
            preloadCt = _preloadCts.Token;
        }

        if (oldCts is not null)
        {
            try { oldCts.Cancel(); } catch { }
            oldCts.Dispose();
        }

        foreach (var neighbor in neighbors)
        {
            if (preloadCt.IsCancellationRequested) break;
            if (!neighbor.IsImage) continue;

            lock (_cacheLock)
            {
                if (_cache.ContainsKey(neighbor.FullPath)) continue;
            }
            if (_inflight.ContainsKey(neighbor.FullPath)) continue;
            if (!_preloadInflight.TryAdd(neighbor.FullPath, 0)) continue;

            var target = neighbor;
            _ = Task.Run(async () =>
            {
                bool acquired = false;
                try
                {
                    await _preloadSemaphore.WaitAsync(preloadCt);
                    acquired = true;

                    if (preloadCt.IsCancellationRequested || !File.Exists(target.FullPath))
                        return;

                    lock (_cacheLock)
                    {
                        if (_cache.ContainsKey(target.FullPath)) return;
                    }

                    var result = DecodeImage(target, _maxAnimatedImageBytes);
                    if (result != null && !preloadCt.IsCancellationRequested)
                    {
                        StoreInCache(target.FullPath, result);
                    }
                }
                catch (OperationCanceledException) { }
                catch { }
                finally
                {
                    if (acquired)
                        _preloadSemaphore.Release();
                    _preloadInflight.TryRemove(target.FullPath, out _);
                }
            }, preloadCt);
        }
    }

    private void StoreInCache(string path, LoadedImageResult result)
    {
        // Guard: if a single image exceeds the entire cache budget, display it without caching
        if (result.EstimatedBytes > _maxCacheBytes)
            return;

        lock (_cacheLock)
        {
            if (_cache.TryGetValue(path, out var existing))
            {
                _currentCacheBytes = Math.Max(0, _currentCacheBytes - existing.EstimatedBytes);
            }

            _cache[path] = result;
            _currentCacheBytes += result.EstimatedBytes;
            TouchLru(path);

            while ((_lruOrder.Count > _maxCacheEntries || _currentCacheBytes > _maxCacheBytes)
                   && _lruOrder.Count > 1)
            {
                var oldest = _lruOrder.Last!.Value;
                _lruOrder.RemoveLast();
                if (_cache.Remove(oldest, out var evicted))
                {
                    _currentCacheBytes = Math.Max(0, _currentCacheBytes - evicted.EstimatedBytes);
                }
            }
        }
    }

    private void TouchLru(string path)
    {
        var existing = _lruOrder.Find(path);
        if (existing != null)
            _lruOrder.Remove(existing);
        _lruOrder.AddFirst(path);
    }

    private static long EstimateFrameBytes(int width, int height) =>
        Math.Max(1L, (long)width * height * 4L);

    private static LoadedImageResult? DecodeImage(MediaItem item, long maxAnimatedBytes)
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
            return DecodeAnimatedWithMagick(item.FullPath, maxAnimatedBytes);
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
            EstimatedBytes = EstimateFrameBytes(oriented.PixelWidth, oriented.PixelHeight),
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
            EstimatedBytes = EstimateFrameBytes((int)image.Width, (int)image.Height),
            FormatName = format,
            ExifDetails = exifDetails
        };
    }

    private static LoadedImageResult DecodeAnimatedWithMagick(string path, long maxAnimatedBytes)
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
                EstimatedBytes = EstimateFrameBytes((int)single.Width, (int)single.Height),
                FormatName = single.Format.ToString(),
                ExifDetails = ExtractMagickExif(single)
            };
        }

        collection.Coalesce();
        int frameCount = collection.Count;
        int origWidth = (int)collection[0].Width;
        int origHeight = (int)collection[0].Height;
        long estimatedTotal = (long)origWidth * origHeight * 4L * frameCount;

        bool shouldScale = estimatedTotal > maxAnimatedBytes && origWidth > 1 && origHeight > 1;
        MagickGeometry? targetGeometry = null;
        if (shouldScale)
        {
            double scale = Math.Sqrt((double)maxAnimatedBytes / estimatedTotal);
            uint targetW = (uint)Math.Max(1, (int)Math.Floor(origWidth * scale));
            uint targetH = (uint)Math.Max(1, (int)Math.Floor(origHeight * scale));
            targetGeometry = new MagickGeometry(targetW, targetH) { IgnoreAspectRatio = true };
        }

        var frames = new List<AnimatedFrame>(frameCount);
        long totalBytes = 0;
        for (int i = 0; i < frameCount; i++)
        {
            var frame = collection[i];
            if (targetGeometry is not null)
            {
                frame.Resize(targetGeometry);
            }

            int delayMs = (int)frame.AnimationDelay * 10;
            if (delayMs <= 10) delayMs = 100;
            var bmp = MagickImageToBitmapSource(frame);
            totalBytes += EstimateFrameBytes(bmp.PixelWidth, bmp.PixelHeight);
            frames.Add(new AnimatedFrame
            {
                Image = bmp,
                DelayMs = delayMs
            });
        }

        return new LoadedImageResult
        {
            FirstFrame = frames[0].Image,
            AnimationFrames = frames,
            PixelWidth = frames[0].Image.PixelWidth,
            PixelHeight = frames[0].Image.PixelHeight,
            EstimatedBytes = totalBytes,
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

    private sealed class SharedThumbWork
    {
        public required string PathKey { get; init; }
        public required MediaItem Item { get; init; }
        public required int Size { get; init; }
        public TaskCompletionSource<BitmapSource?> Tcs { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _activeWaiters = 1;
        private volatile bool _abandoned;

        public bool IsAbandoned => _abandoned;

        public bool TryAddWaiter()
        {
            while (true)
            {
                if (_abandoned) return false;
                int current = Volatile.Read(ref _activeWaiters);
                if (current <= 0) return false;
                if (Interlocked.CompareExchange(ref _activeWaiters, current + 1, current) == current)
                    return true;
            }
        }

        public void ReleaseWaiter()
        {
            if (Interlocked.Decrement(ref _activeWaiters) <= 0)
            {
                _abandoned = true;
            }
        }
    }

    private static readonly object _thumbQueueLock = new();
    private static readonly Stack<SharedThumbWork> _thumbWorkStack = new(); // LIFO: newest visible items first
    private static readonly SemaphoreSlim _thumbQueueSignal = new(0);
    private static readonly ConcurrentDictionary<string, SharedThumbWork> _thumbInflight = new(StringComparer.OrdinalIgnoreCase);
    private static bool _thumbWorkersStarted;

    private static void EnsureThumbWorkersStarted()
    {
        if (_thumbWorkersStarted) return;
        lock (_thumbQueueLock)
        {
            if (_thumbWorkersStarted) return;
            _thumbWorkersStarted = true;
            int workerCount = Math.Clamp(Environment.ProcessorCount / 2, 2, 4);
            for (int i = 0; i < workerCount; i++)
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
            SharedThumbWork? work = null;
            lock (_thumbQueueLock)
            {
                if (_thumbWorkStack.Count > 0)
                    work = _thumbWorkStack.Pop();
            }
            if (work is null) continue;

            try
            {
                if (work.IsAbandoned)
                {
                    work.Tcs.TrySetResult(null);
                    continue;
                }

                var bmp = DecodeThumbnailSlow(work.Item, work.Size);
                work.Tcs.TrySetResult(bmp);
            }
            catch
            {
                work.Tcs.TrySetResult(null);
            }
            finally
            {
                _thumbInflight.TryRemove(new KeyValuePair<string, SharedThumbWork>(work.PathKey, work));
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
        // Each caller tracks its own cancellation independently so cancelling one caller does not poison others.
        EnsureThumbWorkersStarted();
        SharedThumbWork work = AcquireOrEnqueueThumbWork(item, size);

        try
        {
            return await work.Tcs.Task.WaitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            work.ReleaseWaiter();
            return null;
        }
    }

    private static string MakeThumbKey(string fullPath, int size) => $"{fullPath}|{size}";

    private static SharedThumbWork AcquireOrEnqueueThumbWork(MediaItem item, int size)
    {
        string pathKey = MakeThumbKey(item.FullPath, size);
        while (true)
        {
            if (_thumbInflight.TryGetValue(pathKey, out var existing))
            {
                if (existing.TryAddWaiter())
                    return existing;
                // Existing work was abandoned right before removal; remove and enqueue a fresh one
                _thumbInflight.TryRemove(new KeyValuePair<string, SharedThumbWork>(pathKey, existing));
            }

            var created = new SharedThumbWork { PathKey = pathKey, Item = item, Size = size };
            if (_thumbInflight.TryAdd(pathKey, created))
            {
                lock (_thumbQueueLock)
                {
                    _thumbWorkStack.Push(created);
                }
                _thumbQueueSignal.Release();
                return created;
            }
        }
    }

    private static BitmapSource? DecodeThumbnailSlow(MediaItem item, int size)
    {
        var shellThumb = TryGetShellThumbnail(item.FullPath, size, cacheOnly: false);
        if (shellThumb != null) return shellThumb;

        if (!item.IsImage) return null;

        // Fast WIC subsampled decode for common static formats (JPG/PNG/BMP/ICO)
        if (item.Kind == MediaKind.StaticImage && MediaFormatRegistry.IsFastWicFormat(item.Extension))
        {
            var wicThumb = TryDecodeWicThumbnail(item.FullPath, size);
            if (wicThumb != null) return wicThumb;
        }

        // Fast embedded EXIF/preview thumbnail extraction (avoids full RAW demosaic or full HEIC decode)
        var embeddedThumb = TryDecodeEmbeddedExifThumbnail(item.FullPath, size);
        if (embeddedThumb != null) return embeddedThumb;

        // Controlled fallback via Magick.NET
        try
        {
            var settings = new MagickReadSettings
            {
                Width = (uint)size,
                Height = (uint)size
            };
            using var img = new MagickImage(item.FullPath, settings);
            img.AutoOrient();
            img.Thumbnail((uint)size, (uint)size);
            return MagickImageToBitmapSource(img);
        }
        catch
        {
            return null;
        }
    }

    private static BitmapSource? TryDecodeWicThumbnail(string path, int size)
    {
        try
        {
            int pixelW;
            int pixelH;
            ushort orientation = 1;

            using (var probeStream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                var decoder = BitmapDecoder.Create(probeStream, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
                if (decoder.Frames.Count == 0) return null;
                var frame = decoder.Frames[0];
                pixelW = frame.PixelWidth;
                pixelH = frame.PixelHeight;
                if (frame.Metadata is BitmapMetadata meta)
                {
                    orientation = TryReadExifOrientation(meta);
                }
            }

            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad;
            // Bound longest edge to size without upscaling smaller images
            if (Math.Max(pixelW, pixelH) > size)
            {
                if (pixelW >= pixelH)
                    bi.DecodePixelWidth = size;
                else
                    bi.DecodePixelHeight = size;
            }
            bi.StreamSource = fs;
            bi.EndInit();
            bi.Freeze();

            return ApplyExifOrientation(bi, orientation);
        }
        catch
        {
            return null;
        }
    }

    private static ushort TryReadExifOrientation(BitmapMetadata meta)
    {
        try
        {
            object? val = meta.GetQuery("/app1/ifd/{ushort=274}")
                ?? meta.GetQuery("System.Photo.Orientation");
            if (val is not null)
                return Convert.ToUInt16(val);
        }
        catch { }
        return 1;
    }

    private static BitmapSource ApplyExifOrientation(BitmapSource source, ushort orientation)
    {
        Transform? transform = orientation switch
        {
            2 => new ScaleTransform(-1, 1),
            3 => new RotateTransform(180),
            4 => new ScaleTransform(1, -1),
            5 => CreateFlipRotateTransform(flipX: true, angle: 90),
            6 => new RotateTransform(90),
            7 => CreateFlipRotateTransform(flipX: true, angle: 270),
            8 => new RotateTransform(270),
            _ => null
        };
        if (transform is null) return source;

        var transformed = new TransformedBitmap(source, transform);
        transformed.Freeze();
        return transformed;
    }

    private static Transform CreateFlipRotateTransform(bool flipX, double angle)
    {
        var group = new TransformGroup();
        group.Children.Add(new ScaleTransform(flipX ? -1 : 1, flipX ? 1 : -1));
        group.Children.Add(new RotateTransform(angle));
        return group;
    }

    private static BitmapSource? TryDecodeEmbeddedExifThumbnail(string path, int size)
    {
        try
        {
            using var ping = new MagickImage();
            ping.Ping(path);
            var exif = ping.GetExifProfile();
            using var thumb = exif?.CreateThumbnail();
            if (thumb is null || thumb.Width < 32 || thumb.Height < 32)
                return null;

            thumb.AutoOrient();
            if (thumb.Width > (uint)size || thumb.Height > (uint)size)
                thumb.Thumbnail((uint)size, (uint)size);
            return MagickImageToBitmapSource(thumb);
        }
        catch
        {
            return null;
        }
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
        IShellItemImageFactory? factory = null;
        try
        {
            var guid = new Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b");
            SHCreateItemFromParsingName(path, IntPtr.Zero, ref guid, out factory);
            // SIIGBF_RESIZETOFIT (0x00) | optional SIIGBF_INCACHEONLY (0x100) — cap thumbnail to requested size
            int flags = cacheOnly ? 0x100 : 0x00;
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
            if (factory is not null)
                Marshal.ReleaseComObject(factory);
        }
    }
}
