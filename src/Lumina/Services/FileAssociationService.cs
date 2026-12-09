using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Lumina.Services;

public static class FileAssociationService
{
    private const string LegacyProgId = "Lumina.Media";
    private const string AppRegKey = @"Software\Lumina";
    private const string CapabilitiesKey = @"Software\Lumina\Capabilities";
    private const string ContextMenuVerb = "LuminaOpenNewWindow";

    private static string GetProgId(string ext) => $"Lumina.{ext.TrimStart('.').ToLowerInvariant()}";

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(uint wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);

    private const uint SHCNE_ASSOCCHANGED = 0x08000000;
    private const uint SHCNF_IDLIST = 0x0000;

    public static bool IsRegistered()
    {
        using var key = Registry.CurrentUser.OpenSubKey(CapabilitiesKey);
        return key != null;
    }

    public static (bool Success, string Message) Register()
    {
        try
        {
            string? exePath = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exePath) || !File.Exists(exePath))
                return (false, "找不到 Lumina.exe 執行檔路徑");

            string exeName = Path.GetFileName(exePath);
            string appDir = Path.GetDirectoryName(exePath) ?? AppContext.BaseDirectory;
            string docIconPath = Path.Combine(appDir, "Assets", "Lumina_document.ico");
            string defaultDocIcon = File.Exists(docIconPath) ? $"\"{docIconPath}\",0" : $"\"{exePath}\",0";

            // Clean up legacy single ProgID so Explorer doesn't show "Lumina 媒體檔案"
            Registry.CurrentUser.DeleteSubKeyTree($@"Software\Classes\{LegacyProgId}", false);

            // 1. Register Applications\Lumina.exe
            using (var appKey = Registry.CurrentUser.CreateSubKey($@"Software\Classes\Applications\{exeName}"))
            {
                appKey.SetValue("FriendlyAppName", "Lumina 媒體播放器");
                using var openCmd = appKey.CreateSubKey(@"shell\open\command");
                openCmd.SetValue("", $"\"{exePath}\" \"%1\"");

                using var supported = appKey.CreateSubKey("SupportedTypes");
                foreach (var ext in MediaFormatRegistry.AllSupportedExtensions)
                {
                    supported.SetValue(ext, "");
                }
            }

            // 2. Register per-extension ProgIDs (e.g. Lumina.jpg, Lumina.mp4), Capabilities, OpenWithProgids & context menu
            using (var capKey = Registry.CurrentUser.CreateSubKey(CapabilitiesKey))
            {
                capKey.SetValue("ApplicationName", "Lumina 媒體播放器");
                capKey.SetValue("ApplicationDescription", "極簡高速全格式照片與影片播放器");
                using var assocKey = capKey.CreateSubKey("FileAssociations");

                foreach (var ext in MediaFormatRegistry.AllSupportedExtensions)
                {
                    string progId = GetProgId(ext); // e.g. "Lumina.jpg"

                    using (var progKey = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{progId}"))
                    {
                        progKey.SetValue("", progId);
                        using var iconKey = progKey.CreateSubKey("DefaultIcon");
                        iconKey.SetValue("", defaultDocIcon);

                        using var openCmd = progKey.CreateSubKey(@"shell\open\command");
                        openCmd.SetValue("", $"\"{exePath}\" \"%1\"");

                        using var newWinVerb = progKey.CreateSubKey($@"shell\{ContextMenuVerb}");
                        newWinVerb.SetValue("", "用 Lumina 在新視窗開啟");
                        newWinVerb.SetValue("Icon", $"\"{exePath}\",0");
                        using var newWinCmd = newWinVerb.CreateSubKey("command");
                        newWinCmd.SetValue("", $"\"{exePath}\" --new-window \"%1\"");
                    }

                    assocKey.SetValue(ext, progId);

                    using (var openWith = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{ext}\OpenWithProgids"))
                    {
                        openWith.DeleteValue(LegacyProgId, false);
                        openWith.SetValue(progId, "");
                    }

                    // Per-extension Explorer context menu verb ("用 Lumina 在新視窗開啟")
                    using (var verbKey = Registry.CurrentUser.CreateSubKey($@"Software\Classes\SystemFileAssociations\{ext}\shell\{ContextMenuVerb}"))
                    {
                        verbKey.SetValue("", "用 Lumina 在新視窗開啟");
                        verbKey.SetValue("Icon", $"\"{exePath}\",0");
                        using var cmdKey = verbKey.CreateSubKey("command");
                        cmdKey.SetValue("", $"\"{exePath}\" --new-window \"%1\"");
                    }
                }
            }

            using (var regApps = Registry.CurrentUser.CreateSubKey(@"Software\RegisteredApplications"))
            {
                regApps.SetValue("Lumina", CapabilitiesKey);
            }

            SHChangeNotify(SHCNE_ASSOCCHANGED, SHCNF_IDLIST, IntPtr.Zero, IntPtr.Zero);
            return (true, "已成功註冊各副檔名獨立類型（如 Lumina.jpg、Lumina.mp4）與右鍵「在新視窗開啟」選單！\n可在 Windows「預設應用程式」中將 Lumina 設為預設播放器。");
        }
        catch (Exception ex)
        {
            return (false, $"註冊失敗：{ex.Message}");
        }
    }

    public static (bool Success, string Message) Unregister()
    {
        try
        {
            string exeName = Path.GetFileName(Environment.ProcessPath ?? "Lumina.exe");

            Registry.CurrentUser.DeleteSubKeyTree($@"Software\Classes\{LegacyProgId}", false);
            Registry.CurrentUser.DeleteSubKeyTree($@"Software\Classes\Applications\{exeName}", false);
            Registry.CurrentUser.DeleteSubKeyTree(AppRegKey, false);

            using (var regApps = Registry.CurrentUser.OpenSubKey(@"Software\RegisteredApplications", true))
            {
                regApps?.DeleteValue("Lumina", false);
            }

            foreach (var ext in MediaFormatRegistry.AllSupportedExtensions)
            {
                string progId = GetProgId(ext);
                try { Registry.CurrentUser.DeleteSubKeyTree($@"Software\Classes\{progId}", false); } catch { }

                try
                {
                    using var openWith = Registry.CurrentUser.OpenSubKey($@"Software\Classes\{ext}\OpenWithProgids", true);
                    openWith?.DeleteValue(LegacyProgId, false);
                    openWith?.DeleteValue(progId, false);
                }
                catch { }

                try
                {
                    Registry.CurrentUser.DeleteSubKeyTree($@"Software\Classes\SystemFileAssociations\{ext}\shell\{ContextMenuVerb}", false);
                }
                catch { }
            }

            SHChangeNotify(SHCNE_ASSOCCHANGED, SHCNF_IDLIST, IntPtr.Zero, IntPtr.Zero);
            return (true, "已解除 Lumina 的 Windows 檔案關聯與右鍵選單。");
        }
        catch (Exception ex)
        {
            return (false, $"解除失敗：{ex.Message}");
        }
    }

    public static void OpenWindowsDefaultAppsSettings()
    {
        try
        {
            Process.Start(new ProcessStartInfo("ms-settings:defaultapps") { UseShellExecute = true });
        }
        catch { }
    }
}
