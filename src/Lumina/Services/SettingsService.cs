using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Lumina.Models;

namespace Lumina.Services;

public static class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals
    };

    internal static string ResolveSettingsPath(string? preferredDir = null, string? fallbackDir = null)
    {
        // Portable first: next to Lumina.exe (only when writable)
        var exeDir = preferredDir ?? AppContext.BaseDirectory;
        var portablePath = Path.Combine(exeDir, "lumina.settings.json");
        try
        {
            if (File.Exists(portablePath) && File.GetAttributes(portablePath).HasFlag(FileAttributes.ReadOnly))
                throw new UnauthorizedAccessException("Portable settings file is read-only.");

            var probe = Path.Combine(exeDir, $".write_test_{Guid.NewGuid():N}");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return portablePath;
        }
        catch
        {
            var appDataDir = fallbackDir ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Lumina");
            Directory.CreateDirectory(appDataDir);
            return Path.Combine(appDataDir, "lumina.settings.json");
        }
    }

    public static AppSettings Load()
    {
        var resolved = ResolveSettingsPath();
        if (File.Exists(resolved))
            return LoadFromPath(resolved);

        // If portable folder is read-only but contains a seed settings file, load from it initially
        var portableSeed = Path.Combine(AppContext.BaseDirectory, "lumina.settings.json");
        if (!string.Equals(resolved, portableSeed, StringComparison.OrdinalIgnoreCase) && File.Exists(portableSeed))
            return LoadFromPath(portableSeed);

        return new AppSettings();
    }

    internal static AppSettings LoadFromPath(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                var json = File.ReadAllText(path);
                return JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
            }
        }
        catch
        {
            // Fallback to defaults
        }
        return new AppSettings();
    }

    public static void Save(AppSettings settings) => SaveToPath(settings, ResolveSettingsPath());

    internal static void SaveToPath(AppSettings settings, string path)
    {
        try
        {
            var json = JsonSerializer.Serialize(settings, JsonOptions);
            File.WriteAllText(path, json);
        }
        catch
        {
            // Ignore write errors on shutdown
        }
    }
}
