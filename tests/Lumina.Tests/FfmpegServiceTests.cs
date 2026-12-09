using System.IO;
using Lumina.Services;
using Xunit;

namespace Lumina.Tests;

public class FfmpegServiceTests : IDisposable
{
    private readonly string _tempDir;

    public FfmpegServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "LuminaFfmpegTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, true); } catch { }
    }

    [Fact]
    public void TryParseDurationSeconds_ParsesFfmpegOutput()
    {
        const string line = "  Duration: 01:02:03.50, start: 0.000000, bitrate: 1500 kb/s";
        Assert.True(FfmpegService.TryParseDurationSeconds(line, out double sec));
        Assert.Equal(3723.5, sec, 2);
    }

    [Fact]
    public void TryParseTimeSeconds_ParsesProgressLine()
    {
        const string line = "size=    1024kB time=00:01:25.25 bitrate= 192.0kbits/s speed=10.2x";
        Assert.True(FfmpegService.TryParseTimeSeconds(line, out double sec));
        Assert.Equal(85.25, sec, 2);
    }

    [Fact]
    public void BuildUniqueMp3Path_AppendsCounterWhenCollisionExists()
    {
        var video = Path.Combine(_tempDir, "demo.mp4");
        File.WriteAllText(Path.Combine(_tempDir, "demo.mp3"), "");
        File.WriteAllText(Path.Combine(_tempDir, "demo (1).mp3"), "");

        var unique = FfmpegService.BuildUniqueMp3Path(video);
        Assert.Equal(Path.Combine(_tempDir, "demo (2).mp3"), unique);
    }
}
