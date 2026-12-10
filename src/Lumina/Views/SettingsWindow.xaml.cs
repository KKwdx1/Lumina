using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Lumina.Models;
using Lumina.Services;

namespace Lumina.Views;

public partial class SettingsWindow : Window
{
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private readonly AppSettings _settings;

    public SettingsWindow(AppSettings settings)
    {
        InitializeComponent();
        _settings = settings;

        LoadState();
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

    private void LoadState()
    {
        RefreshAssocStatus();

        RefreshFfmpegStatus();

        foreach (ComboBoxItem item in BitrateCombo.Items)
        {
            if (int.TryParse(item.Tag?.ToString(), out int br) && br == _settings.Mp3BitrateKbps)
            {
                BitrateCombo.SelectedItem = item;
                break;
            }
        }

        HwdecCheck.IsChecked = _settings.HardwareDecoding;
        ConfirmDeleteCheck.IsChecked = _settings.ConfirmBeforeDelete;
        MultiInstanceCheck.IsChecked = _settings.AllowMultipleInstances;
    }

    private CancellationTokenSource? _downloadCts;

    private void RefreshFfmpegStatus()
    {
        var ffmpeg = FfmpegService.FindFfmpegPath();
        bool found = !string.IsNullOrEmpty(ffmpeg);
        FfmpegStatusText.Text = found
            ? $"已偵測到：{ffmpeg}"
            : "未偵測到 ffmpeg.exe（首次轉 MP3 時將自動下載，或點擊右側立即下載）";
        DownloadFfmpegBtn.Visibility = found ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void DownloadFfmpegBtn_Click(object sender, RoutedEventArgs e)
    {
        DownloadFfmpegBtn.IsEnabled = false;
        DownloadFfmpegBtn.Content = "下載中 0%";
        FfmpegStatusText.Text = "正在從官方下載 FFmpeg...";

        _downloadCts?.Dispose();
        _downloadCts = new CancellationTokenSource();

        var (ok, _, msg) = await FfmpegService.EnsureFfmpegAsync(
            pct => Dispatcher.BeginInvoke(() => DownloadFfmpegBtn.Content = $"下載中 {(int)pct}%"),
            _downloadCts.Token);

        if (!IsLoaded) return;

        DownloadFfmpegBtn.IsEnabled = true;
        DownloadFfmpegBtn.Content = "立即下載 FFmpeg";
        RefreshFfmpegStatus();

        if (!ok)
        {
            System.Windows.MessageBox.Show(this, msg, "下載失敗", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _downloadCts?.Cancel();
        _downloadCts?.Dispose();
        base.OnClosed(e);
    }

    private void RefreshAssocStatus()
    {
        bool reg = FileAssociationService.IsRegistered();
        AssocStatusText.Text = reg
            ? "狀態：已註冊（已加入 Windows「開啟檔案」與右鍵「用 Lumina 在新視窗開啟」）"
            : "狀態：尚未註冊（點擊下方按鈕即可免管理員權限一鍵註冊）";
    }

    private void RegisterAssocBtn_Click(object sender, RoutedEventArgs e)
    {
        var (ok, msg) = FileAssociationService.Register();
        RefreshAssocStatus();
        System.Windows.MessageBox.Show(this, msg, ok ? "註冊成功" : "註冊失敗",
            MessageBoxButton.OK, ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }

    private void UnregisterAssocBtn_Click(object sender, RoutedEventArgs e)
    {
        var (ok, msg) = FileAssociationService.Unregister();
        RefreshAssocStatus();
        System.Windows.MessageBox.Show(this, msg, ok ? "已解除" : "解除失敗",
            MessageBoxButton.OK, ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }

    private void OpenDefaultAppsBtn_Click(object sender, RoutedEventArgs e) =>
        FileAssociationService.OpenWindowsDefaultAppsSettings();

    private void SaveCloseBtn_Click(object sender, RoutedEventArgs e)
    {
        if (BitrateCombo.SelectedItem is ComboBoxItem cbi &&
            int.TryParse(cbi.Tag?.ToString(), out int br))
        {
            _settings.Mp3BitrateKbps = br;
        }
        _settings.HardwareDecoding = HwdecCheck.IsChecked == true;
        _settings.ConfirmBeforeDelete = ConfirmDeleteCheck.IsChecked == true;
        _settings.AllowMultipleInstances = MultiInstanceCheck.IsChecked == true;
        SettingsService.Save(_settings);
        DialogResult = true;
        Close();
    }
}
