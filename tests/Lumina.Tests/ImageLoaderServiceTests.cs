using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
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

    private string CreateSamplePng(string name, byte r = 64, byte g = 128, byte b = 255)
    {
        string path = Path.Combine(_tempDir, name);
        byte[] pixels =
        [
            b, g, r, 255, b, g, r, 255,
            b, g, r, 255, b, g, r, 255
        ];
        var bmp = BitmapSource.Create(2, 2, 96, 96, PixelFormats.Bgra32, null, pixels, 8);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(path);
        encoder.Save(fs);
        return path;
    }

    private static MediaItem CreateMediaItem(string path) => new()
    {
        FullPath = path,
        FileName = Path.GetFileName(path),
        Extension = Path.GetExtension(path),
        Kind = MediaKind.StaticImage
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
}
