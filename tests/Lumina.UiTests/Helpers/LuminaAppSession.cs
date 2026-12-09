using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using FlaApplication = FlaUI.Core.Application;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Tools;
using FlaUI.UIA3;

namespace Lumina.UiTests.Helpers;

internal sealed class LuminaAppSession : IDisposable
{
    private readonly string _tempDir;
    public FlaApplication App { get; }
    public UIA3Automation Automation { get; }
    public Window MainWindow { get; }
    public string PrimaryImagePath { get; }
    public string SecondaryImagePath { get; }

    private LuminaAppSession(
        string tempDir,
        FlaApplication app,
        UIA3Automation automation,
        Window mainWindow,
        string primaryImagePath,
        string secondaryImagePath)
    {
        _tempDir = tempDir;
        App = app;
        Automation = automation;
        MainWindow = mainWindow;
        PrimaryImagePath = primaryImagePath;
        SecondaryImagePath = secondaryImagePath;
    }

    public static LuminaAppSession LaunchWithTestImages()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"LuminaUiTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        string img1 = Path.Combine(tempDir, "sample-photo-01.png");
        string img2 = Path.Combine(tempDir, "sample-photo-02.png");
        CreateTestPng(img1, 960, 640, Color.FromArgb(40, 90, 160), Color.FromArgb(20, 35, 65));
        CreateTestPng(img2, 800, 600, Color.FromArgb(160, 80, 50), Color.FromArgb(45, 25, 20));

        string exePath = ResolveLuminaExePath();
        var psi = new System.Diagnostics.ProcessStartInfo(exePath, $"--new-window \"{img1}\"")
        {
            WorkingDirectory = Path.GetDirectoryName(exePath)!,
            UseShellExecute = false
        };

        var app = FlaApplication.Launch(psi);
        var automation = new UIA3Automation();

        var mainWindow = Retry.WhileNull(
            () => FindMainWindow(app, automation),
            TimeSpan.FromSeconds(12),
            TimeSpan.FromMilliseconds(150)).Result
            ?? throw new TimeoutException("Timed out waiting for Lumina MainWindow.");

        // Ensure HUD overlay window has also initialized
        Retry.WhileNull(
            () => FindHudElementById(app, automation, "TopBar") ?? FindHudElementById(app, automation, "InfoBtn"),
            TimeSpan.FromSeconds(8),
            TimeSpan.FromMilliseconds(150));

        return new LuminaAppSession(tempDir, app, automation, mainWindow, img1, img2);
    }

    public Window[] GetAllAppWindows()
    {
        return App.GetAllTopLevelWindows(Automation);
    }

    public AutomationElement? FindElementInAnyWindow(string automationId)
    {
        return FindHudElementById(App, Automation, automationId);
    }

    public AutomationElement? FindElementByNameInAnyWindow(string name)
    {
        foreach (var win in GetAllAppWindows())
        {
            var found = win.FindFirstDescendant(cf => cf.ByName(name));
            if (found != null) return found;
        }
        return null;
    }

    public void FocusMainWindow()
    {
        var hwnd = MainWindow.Properties.NativeWindowHandle.ValueOrDefault;
        if (hwnd != IntPtr.Zero)
            Win32WindowInterop.SetForegroundWindow(hwnd);
        MainWindow.Focus();
    }

    private static Window? FindMainWindow(FlaApplication app, UIA3Automation automation)
    {
        foreach (var win in app.GetAllTopLevelWindows(automation))
        {
            if (win.FindFirstDescendant(cf => cf.ByAutomationId("PhotoImage")) != null ||
                win.FindFirstDescendant(cf => cf.ByAutomationId("WelcomePanel")) != null)
            {
                return win;
            }
        }
        return null;
    }

    private static AutomationElement? FindHudElementById(FlaApplication app, UIA3Automation automation, string automationId)
    {
        foreach (var win in app.GetAllTopLevelWindows(automation))
        {
            var found = win.FindFirstDescendant(cf => cf.ByAutomationId(automationId));
            if (found != null) return found;
        }
        return null;
    }

    private static string ResolveLuminaExePath()
    {
        string localExe = Path.Combine(AppContext.BaseDirectory, "Lumina.exe");
        if (File.Exists(localExe)) return localExe;

        throw new FileNotFoundException($"Could not locate Lumina.exe at {localExe}");
    }

    private static void CreateTestPng(string path, int width, int height, Color topColor, Color bottomColor)
    {
        using var bmp = new Bitmap(width, height, PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(bmp);
        using var brush = new System.Drawing.Drawing2D.LinearGradientBrush(
            new Rectangle(0, 0, width, height),
            topColor,
            bottomColor,
            System.Drawing.Drawing2D.LinearGradientMode.ForwardDiagonal);
        g.FillRectangle(brush, 0, 0, width, height);
        bmp.Save(path, ImageFormat.Png);
    }

    public void Dispose()
    {
        try
        {
            if (!App.HasExited)
                App.Close();
        }
        catch { }

        try
        {
            if (!App.HasExited)
                App.Kill();
        }
        catch { }

        Automation.Dispose();
        App.Dispose();

        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch { }
    }
}
