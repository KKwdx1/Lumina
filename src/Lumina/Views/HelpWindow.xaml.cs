using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using Lumina.Services;

namespace Lumina.Views;

public partial class HelpWindow : Window
{
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public HelpWindow()
    {
        InitializeComponent();
        var ver = Assembly.GetExecutingAssembly().GetName().Version;
        string verStr = ver != null ? $"{ver.Major}.{ver.Minor}.{ver.Build}" : "1.0.0";
        VersionText.Text = $"操作說明與快捷鍵 · v{verStr}";
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                int dark = 1;
                _ = DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));

                var refHwnd = Owner != null ? new WindowInteropHelper(Owner).Handle : IntPtr.Zero;
                if (WindowBoundsHelper.TryGetMonitorWorkAreaDip(refHwnd != IntPtr.Zero ? refHwnd : hwnd, this, out var workArea))
                {
                    MaxHeight = Math.Max(MinHeight, workArea.Height - 16);
                }
            }
        }
        catch { }
    }

    private void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
    }

    private void CloseBtn_Click(object sender, RoutedEventArgs e) => Close();
}
