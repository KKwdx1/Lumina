using System.IO;
using System.IO.Compression;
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

    [Fact]
    public void ResolveWritableFfmpegPath_UsesPreferredDirWhenWritable()
    {
        var preferred = Path.Combine(_tempDir, "app");
        var fallback = Path.Combine(_tempDir, "appdata");

        var resolved = FfmpegService.ResolveWritableFfmpegPath(preferred, fallback);
        Assert.Equal(Path.Combine(preferred, "ffmpeg.exe"), resolved);
    }

    [Fact]
    public void ExtractFfmpegFromZip_ExtractsNestedFfmpegExecutable()
    {
        var zipPath = Path.Combine(_tempDir, "ffmpeg.zip");
        var destPath = Path.Combine(_tempDir, "out", "ffmpeg.exe");
        var payload = new byte[] { 0x4D, 0x5A, 0x90, 0x00 };

        using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            var readme = archive.CreateEntry("ffmpeg-release/README.txt");
            using (var sw = new StreamWriter(readme.Open()))
                sw.Write("docs");

            var exe = archive.CreateEntry("ffmpeg-release/bin/ffmpeg.exe");
            using (var s = exe.Open())
                s.Write(payload, 0, payload.Length);
        }

        Assert.True(FfmpegService.ExtractFfmpegFromZip(zipPath, destPath));
        Assert.True(File.Exists(destPath));
        Assert.Equal(payload, File.ReadAllBytes(destPath));
        Assert.False(File.Exists(Path.Combine(_tempDir, "out", "README.txt")));
    }

    [Fact]
    public void ExtractFfmpegFromZip_ReturnsFalseWhenMissing()
    {
        var zipPath = Path.Combine(_tempDir, "empty.zip");
        var destPath = Path.Combine(_tempDir, "out", "ffmpeg.exe");

        using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry("other.txt");
            using var sw = new StreamWriter(entry.Open());
            sw.Write("not ffmpeg");
        }

        Assert.False(FfmpegService.ExtractFfmpegFromZip(zipPath, destPath));
        Assert.False(File.Exists(destPath));
    }
}
