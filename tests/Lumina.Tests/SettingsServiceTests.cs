using System.IO;
using Lumina.Models;
using Lumina.Services;
using Xunit;

namespace Lumina.Tests;

public class SettingsServiceTests : IDisposable
{
    private readonly string _tempDir;

    public SettingsServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "LuminaSettingsTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, true); } catch { }
    }

    [Fact]
    public void SaveAndLoadFromPath_RoundTripsSettings()
    {
        var path = Path.Combine(_tempDir, "lumina.settings.json");
        var settings = new AppSettings
        {
            Volume = 55,
            IsMuted = true,
            Mp3BitrateKbps = 256,
            SortMode = SortMode.DateModifiedDesc,
            ShowFilmstrip = false
        };

        SettingsService.SaveToPath(settings, path);
        var loaded = SettingsService.LoadFromPath(path);

        Assert.Equal(55, loaded.Volume);
        Assert.True(loaded.IsMuted);
        Assert.Equal(256, loaded.Mp3BitrateKbps);
        Assert.Equal(SortMode.DateModifiedDesc, loaded.SortMode);
        Assert.False(loaded.ShowFilmstrip);
    }

    [Fact]
    public void LoadFromPath_CorruptJsonFallsBackToDefaults()
    {
        var path = Path.Combine(_tempDir, "corrupt.json");
        File.WriteAllText(path, "{ not valid json !!!");

        var loaded = SettingsService.LoadFromPath(path);
        var defaults = new AppSettings();

        Assert.Equal(defaults.Volume, loaded.Volume);
        Assert.Equal(defaults.Mp3BitrateKbps, loaded.Mp3BitrateKbps);
    }

    [Fact]
    public void ResolveSettingsPath_FallsBackWhenExistingPortableFileIsReadOnly()
    {
        var preferredDir = Path.Combine(_tempDir, "readonly_app");
        var fallbackDir = Path.Combine(_tempDir, "appdata");
        Directory.CreateDirectory(preferredDir);

        var portableFile = Path.Combine(preferredDir, "lumina.settings.json");
        File.WriteAllText(portableFile, "{}");
        File.SetAttributes(portableFile, FileAttributes.ReadOnly);

        try
        {
            var resolved = SettingsService.ResolveSettingsPath(preferredDir, fallbackDir);
            Assert.Equal(Path.Combine(fallbackDir, "lumina.settings.json"), resolved);
        }
        finally
        {
            File.SetAttributes(portableFile, FileAttributes.Normal);
        }
    }
}
