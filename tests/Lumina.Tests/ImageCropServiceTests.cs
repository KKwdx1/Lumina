using System.IO;
using Lumina.Services;
using Xunit;

namespace Lumina.Tests;

public class ImageCropServiceTests : IDisposable
{
    private readonly string _tempDir;

    public ImageCropServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "LuminaCropTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, true); } catch { }
    }

    [Theory]
    [InlineData("a.jpg", true)]
    [InlineData("a.PNG", true)]
    [InlineData("a.webp", true)]
    [InlineData("a.heic", false)]
    [InlineData("a.cr3", false)]
    [InlineData("a.svg", false)]
    public void CanOverwrite_MatchesDirectlyWritableFormats(string fileName, bool expected)
    {
        Assert.Equal(expected, ImageCropService.CanOverwrite(fileName));
    }

    [Fact]
    public void BuildCropOutputPath_ConvertsNonWritableFormatsAndAvoidsCollisions()
    {
        var raw = Path.Combine(_tempDir, "shot.cr3");
        Assert.Equal(Path.Combine(_tempDir, "shot_crop.jpg"), ImageCropService.BuildCropOutputPath(raw));

        var svg = Path.Combine(_tempDir, "icon.svg");
        Assert.Equal(Path.Combine(_tempDir, "icon_crop.png"), ImageCropService.BuildCropOutputPath(svg));

        var jpg = Path.Combine(_tempDir, "pic.jpg");
        File.WriteAllText(Path.Combine(_tempDir, "pic_crop.jpg"), "");
        Assert.Equal(Path.Combine(_tempDir, "pic_crop (1).jpg"), ImageCropService.BuildCropOutputPath(jpg));
    }
}
