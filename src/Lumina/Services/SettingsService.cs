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

    private static string ResolveSettingsPath()
    {
        // Portable first: next to Lumina.exe
        var exeDir = AppContext.BaseDirectory;
        var portablePath = Path.Combine(exeDir, "lumina.settings.json");
        try
        {
            if (File.Exists(portablePath))
                return portablePath;

            // Test writability of app directory for true portable mode
            var probe = Path.Combine(exeDir, ".write_test");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return portablePath;
        }
        catch
        {
            var appDataDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Lumina");
            Directory.CreateDirectory(appDataDir);
            return Path.Combine(appDataDir, "lumina.settings.json");
        }
    }

    public static AppSettings Load() => LoadFromPath(ResolveSettingsPath());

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
