using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ImageMagick;
using Lumina.Models;
using Lumina.Services;
using Xunit;

namespace Lumina.Tests;

public sealed class ImageLoaderServiceTests : IDisposable
{
    private readonly string _tempDir;

    public ImageLoaderServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "LuminaImageLoaderTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, true); } catch { }
    }

    private string CreateSamplePng(string name, int width = 2, int height = 2, byte r = 64, byte g = 128, byte b = 255)
    {
        string path = Path.Combine(_tempDir, name);
        byte[] pixels = new byte[width * height * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = b;
            pixels[i + 1] = g;
            pixels[i + 2] = r;
            pixels[i + 3] = 255;
        }
        var bmp = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(path);
        encoder.Save(fs);
        return path;
    }

    private string CreateSampleAnimatedGif(string name, int width, int height, int frameCount)
    {
        string path = Path.Combine(_tempDir, name);
        using var collection = new MagickImageCollection();
        for (int i = 0; i < frameCount; i++)
        {
            var color = new MagickColor((byte)(40 * i), 120, 200);
            var frame = new MagickImage(color, (uint)width, (uint)height)
            {
                AnimationDelay = 5
            };
            collection.Add(frame);
        }
        collection.Write(path, MagickFormat.Gif);
        return path;
    }

    private static BitmapSource CreateDummyBitmap()
    {
        byte[] pixels = [255, 0, 0, 255];
        var bmp = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, pixels, 4);
        bmp.Freeze();
        return bmp;
    }

    private static MediaItem CreateMediaItem(string path, MediaKind kind = MediaKind.StaticImage) => new()
    {
        FullPath = path,
        FileName = Path.GetFileName(path),
        Extension = Path.GetExtension(path),
        Kind = kind
    };

    [Fact]
    public async Task LoadAsync_CachesResultAcrossRepeatedLoads()
    {
        var loader = new ImageLoaderService();
        string path = CreateSamplePng("sample.png");
        var item = CreateMediaItem(path);

        var first = await loader.LoadAsync(item);
        var second = await loader.LoadAsync(item);

        Assert.NotNull(first);
        Assert.Same(first, second);
        Assert.Equal(2, first!.PixelWidth);
        Assert.Equal(2, first.PixelHeight);
    }

    [Fact]
    public async Task Invalidate_EvictsSingleEntryWithoutAffectingOthers()
    {
        var loader = new ImageLoaderService();
        var itemA = CreateMediaItem(CreateSamplePng("a.png"));
        var itemB = CreateMediaItem(CreateSamplePng("b.png"));

        var firstA = await loader.LoadAsync(itemA);
        var firstB = await loader.LoadAsync(itemB);

        loader.Invalidate(itemA.FullPath);

        var secondA = await loader.LoadAsync(itemA);
        var secondB = await loader.LoadAsync(itemB);

        Assert.NotSame(firstA, secondA);
        Assert.Same(firstB, secondB);
    }

    [Fact]
    public async Task ClearCache_EvictsAllCachedEntries()
    {
        var loader = new ImageLoaderService();
        var itemA = CreateMediaItem(CreateSamplePng("clear-a.png"));
        var itemB = CreateMediaItem(CreateSamplePng("clear-b.png"));

        var firstA = await loader.LoadAsync(itemA);
        var firstB = await loader.LoadAsync(itemB);

        loader.ClearCache();

        var secondA = await loader.LoadAsync(itemA);
        var secondB = await loader.LoadAsync(itemB);

        Assert.NotSame(firstA, secondA);
        Assert.NotSame(firstB, secondB);
    }

    [Fact]
    public void ComputeDefaultMaxCacheBytes_ReturnsWithinDynamicBounds()
    {
        long bytes = ImageLoaderService.ComputeDefaultMaxCacheBytes();

        Assert.InRange(bytes, ImageLoaderService.MinDynamicCacheBytes, ImageLoaderService.MaxDynamicCacheBytes);
    }

    [Fact]
    public async Task LoadAsync_EvictsOldestEntriesWhenByteBudgetExceeded()
    {
        // Each 10x10 BGRA32 image is 400 bytes; 900-byte budget fits at most 2 entries.
        var loader = new ImageLoaderService(maxCacheEntries: 9, maxCacheBytes: 900);
        var itemA = CreateMediaItem(CreateSamplePng("budget-a.png", 10, 10));
        var itemB = CreateMediaItem(CreateSamplePng("budget-b.png", 10, 10));
        var itemC = CreateMediaItem(CreateSamplePng("budget-c.png", 10, 10));

        var firstA = await loader.LoadAsync(itemA);
        var firstB = await loader.LoadAsync(itemB);
        var firstC = await loader.LoadAsync(itemC);

        Assert.NotNull(firstA);
        Assert.NotNull(firstB);
        Assert.NotNull(firstC);
        Assert.Equal(2, loader.CachedCount);
        Assert.Equal(800, loader.CurrentCacheBytes);

        // B and C should still be cached; A should have been evicted.
        var secondB = await loader.LoadAsync(itemB);
        var secondC = await loader.LoadAsync(itemC);
        Assert.Same(firstB, secondB);
        Assert.Same(firstC, secondC);

        var secondA = await loader.LoadAsync(itemA);
        Assert.NotSame(firstA, secondA);
    }

    [Fact]
    public async Task LoadAsync_SingleImageExceedingByteBudget_ReturnsWithoutCaching()
    {
        // 20x20 BGRA32 = 1600 bytes > 500-byte cache budget
        var loader = new ImageLoaderService(maxCacheEntries: 9, maxCacheBytes: 500);
        var huge = CreateMediaItem(CreateSamplePng("huge.png", 20, 20));

        var first = await loader.LoadAsync(huge);
        var second = await loader.LoadAsync(huge);

        Assert.NotNull(first);
        Assert.Equal(1600, first!.EstimatedBytes);
        Assert.Equal(0, loader.CachedCount);
        Assert.Equal(0, loader.CurrentCacheBytes);
        Assert.NotSame(first, second);
    }

    [Fact]
    public async Task LoadAsync_AnimatedGifExceedingBudget_DownscalesAndPreservesAllFrames()
    {
        // 40x40 * 4 bytes * 4 frames = 25,600 bytes; cap animated budget to 6,400 bytes -> should scale down to <= 20x20 while keeping all 4 frames.
        var loader = new ImageLoaderService(maxCacheEntries: 9, maxCacheBytes: 100_000, maxAnimatedImageBytes: 6_400);
        var gifItem = CreateMediaItem(CreateSampleAnimatedGif("anim.gif", 40, 40, 4), MediaKind.AnimatedImage);

        var loaded = await loader.LoadAsync(gifItem);

        Assert.NotNull(loaded);
        Assert.True(loaded!.IsAnimated);
        Assert.Equal(4, loaded.AnimationFrames!.Count);
        Assert.True(loaded.PixelWidth <= 20 && loaded.PixelHeight <= 20);
        Assert.True(loaded.EstimatedBytes <= 6_400);
        Assert.Equal(1, loader.CachedCount);
    }

    [Fact]
    public async Task PreloadNeighbors_CachesNeighborsAndCancelPreloadsIsSafe()
    {
        var loader = new ImageLoaderService(maxCacheEntries: 9, maxCacheBytes: 100_000, maxPreloadConcurrency: 2);
        var itemA = CreateMediaItem(CreateSamplePng("pre-a.png", 8, 8));
        var itemB = CreateMediaItem(CreateSamplePng("pre-b.png", 8, 8));

        loader.PreloadNeighbors([itemA, itemB]);

        // Poll briefly for background preload to finish
        for (int i = 0; i < 40 && loader.CachedCount < 2; i++)
        {
            await Task.Delay(25);
        }

        Assert.Equal(2, loader.CachedCount);
        loader.CancelPreloads();
    }

    [Fact]
    public void ThumbnailLruTracker_EvictsOldestThumbnailAndRespectsTouch()
    {
        var tracker = new ThumbnailLruTracker(maxEntries: 2);
        var itemA = CreateMediaItem(Path.Combine(_tempDir, "t-a.png"));
        var itemB = CreateMediaItem(Path.Combine(_tempDir, "t-b.png"));
        var itemC = CreateMediaItem(Path.Combine(_tempDir, "t-c.png"));

        itemA.Thumbnail = CreateDummyBitmap();
        itemB.Thumbnail = CreateDummyBitmap();
        itemC.Thumbnail = CreateDummyBitmap();

        tracker.Track(itemA);
        tracker.Track(itemB);
        // Touch A so B becomes the least recently used
        tracker.Touch(itemA);
        tracker.Track(itemC);

        Assert.Equal(2, tracker.Count);
        Assert.NotNull(itemA.Thumbnail);
        Assert.Null(itemB.Thumbnail);
        Assert.NotNull(itemC.Thumbnail);
    }

    [Fact]
    public async Task LoadThumbnailAsync_CancellingFirstCaller_DoesNotCancelSecondCaller()
    {
        string path = CreateSamplePng("shared-thumb.png", 64, 64);
        var item = CreateMediaItem(path);

        using var cts1 = new CancellationTokenSource();
        using var cts2 = new CancellationTokenSource();

        var task1 = ImageLoaderService.LoadThumbnailAsync(item, 64, cts1.Token);
        var task2 = ImageLoaderService.LoadThumbnailAsync(item, 64, cts2.Token);

        cts1.Cancel();

        _ = await task1;
        var thumb2 = await task2;

        Assert.NotNull(thumb2);
        Assert.True(thumb2!.IsFrozen);
    }

    [Fact]
    public void ConfigureMagickResourceLimits_SetsMemoryWithinDynamicBounds()
    {
        ImageLoaderService.ConfigureMagickResourceLimits();

        Assert.InRange(
            (long)ResourceLimits.Memory,
            ImageLoaderService.MinDynamicCacheBytes,
            ImageLoaderService.MaxDynamicCacheBytes);
    }

    [Fact]
    public void TryDecodeWicThumbnail_AppliesExifOrientationAndBoundsWithoutUpscaling()
    {
        var method = typeof(ImageLoaderService).GetMethod(
            "TryDecodeWicThumbnail",
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
        Assert.NotNull(method);

        // 1. EXIF Orientation = RightTop (6) on 400x200 JPEG should become 128x256
        string rotatedPath = Path.Combine(_tempDir, "rotated_exif6.jpg");
        using (var img = new MagickImage(MagickColors.CornflowerBlue, 400, 200))
        {
            img.Format = MagickFormat.Jpeg;
            var profile = new ExifProfile();
            profile.SetValue(ExifTag.Orientation, (ushort)6);
            img.SetProfile(profile);
            img.Orientation = OrientationType.RightTop;
            img.Write(rotatedPath);
        }

        var rotated = (System.Windows.Media.Imaging.BitmapSource?)method!.Invoke(null, [rotatedPath, 256]);
        Assert.NotNull(rotated);
        Assert.Equal(128, rotated!.PixelWidth);
        Assert.Equal(256, rotated.PixelHeight);

        // 2. Tall portrait 1000x4000 should bound longest edge to 256 -> 64x256
        string tallPath = CreateSamplePng("tall.png", 1000, 4000);
        var tall = (System.Windows.Media.Imaging.BitmapSource?)method.Invoke(null, [tallPath, 256]);
        Assert.NotNull(tall);
        Assert.Equal(64, tall!.PixelWidth);
        Assert.Equal(256, tall.PixelHeight);

        // 3. Tiny 32x32 image should NOT upscale to 256x256
        string tinyPath = CreateSamplePng("tiny.png", 32, 32);
        var tiny = (System.Windows.Media.Imaging.BitmapSource?)method.Invoke(null, [tinyPath, 256]);
        Assert.NotNull(tiny);
        Assert.Equal(32, tiny!.PixelWidth);
        Assert.Equal(32, tiny.PixelHeight);
    }

    [Fact]
    public void AcquireOrEnqueueThumbWork_DifferentSizes_UseDistinctWorkItems()
    {
        string path = CreateSamplePng("multi-size.png", 128, 128);
        var item = CreateMediaItem(path);

        var method = typeof(ImageLoaderService).GetMethod(
            "AcquireOrEnqueueThumbWork",
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
        Assert.NotNull(method);

        var work64 = method!.Invoke(null, [item, 64]);
        var work256 = method.Invoke(null, [item, 256]);

        Assert.NotNull(work64);
        Assert.NotNull(work256);
        Assert.NotSame(work64, work256);
    }
}
