using Lumina.Models;
using Lumina.Services;
using Xunit;

namespace Lumina.Tests;

public class MediaFormatRegistryTests
{
    [Theory]
    [InlineData("photo.jpg", MediaKind.StaticImage)]
    [InlineData("PHOTO.HEIC", MediaKind.StaticImage)]
    [InlineData("anim.gif", MediaKind.AnimatedImage)]
    [InlineData("sticker.webp", MediaKind.AnimatedImage)]
    [InlineData("raw.cr3", MediaKind.RawImage)]
    [InlineData("raw.DNG", MediaKind.RawImage)]
    [InlineData("clip.mp4", MediaKind.Video)]
    [InlineData("movie.MKV", MediaKind.Video)]
    public void GetMediaKind_ClassifiesSupportedFormats(string fileName, MediaKind expected)
    {
        Assert.True(MediaFormatRegistry.IsSupported(fileName));
        Assert.Equal(expected, MediaFormatRegistry.GetMediaKind(fileName));
    }

    [Theory]
    [InlineData("song.mp3")]
    [InlineData("audio.flac")]
    [InlineData("readme.txt")]
    [InlineData("no_extension")]
    public void GetMediaKind_IgnoresUnsupportedAndAudioFormats(string fileName)
    {
        Assert.False(MediaFormatRegistry.IsSupported(fileName));
        Assert.Null(MediaFormatRegistry.GetMediaKind(fileName));
    }

    [Theory]
    [InlineData(".jpg", true)]
    [InlineData(".PNG", true)]
    [InlineData(".bmp", true)]
    [InlineData(".heic", false)]
    [InlineData(".cr3", false)]
    [InlineData(".mp4", false)]
    public void IsFastWicFormat_MatchesExpectedExtensions(string ext, bool expected)
    {
        Assert.Equal(expected, MediaFormatRegistry.IsFastWicFormat(ext));
    }

    [Fact]
    public void NaturalStringComparer_SortsNumericSuffixesNaturally()
    {
        var list = new List<string> { "img10.jpg", "img2.jpg", "img1.jpg", "img20.jpg" };
        list.Sort(NaturalStringComparer.Instance);

        Assert.Equal(["img1.jpg", "img2.jpg", "img10.jpg", "img20.jpg"], list);
    }

    [Theory]
    [InlineData(512, "512 B")]
    [InlineData(1024, "1 KB")]
    [InlineData(1536, "1.5 KB")]
    [InlineData(1048576, "1 MB")]
    public void FormatFileSize_FormatsReadableUnits(long bytes, string expected)
    {
        Assert.Equal(expected, MediaFormatRegistry.FormatFileSize(bytes));
    }
}
