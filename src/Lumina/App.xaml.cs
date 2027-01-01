using System.Windows;
using Lumina.Services;
using Lumina.Views;

namespace Lumina;

public partial class App : System.Windows.Application
{
    private SingleInstanceService? _singleInstance;
    private MainWindow? _mainWindow;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        ImageLoaderService.ConfigureMagickResourceLimits();

        DispatcherUnhandledException += (_, exArgs) =>
        {
            System.Windows.MessageBox.Show(
                $"Lumina 發生未預期的錯誤：\n{exArgs.Exception.Message}",
                "Lumina 錯誤",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            exArgs.Handled = true;
        };

        var settings = SettingsService.Load();

        bool forceNewWindow = false;
        string? initialPath = null;

        foreach (var arg in e.Args)
        {
            if (arg.Equals("--new-window", StringComparison.OrdinalIgnoreCase) ||
                arg.Equals("-n", StringComparison.OrdinalIgnoreCase))
            {
                forceNewWindow = true;
            }
            else if (string.IsNullOrEmpty(initialPath) && !arg.StartsWith("--"))
            {
                initialPath = arg;
            }
        }

        if (!forceNewWindow && !settings.AllowMultipleInstances)
        {
            _singleInstance = new SingleInstanceService();
            if (!_singleInstance.TryAcquirePrimary())
            {
                if (SingleInstanceService.TryForwardToPrimary(initialPath))
                {
                    Shutdown();
                    return;
                }
            }
            else
            {
                _singleInstance.FileReceived += incomingPath =>
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        if (_mainWindow is null) return;
                        if (!string.IsNullOrWhiteSpace(incomingPath))
                            _mainWindow.OpenPath(incomingPath);
                        else
                            _mainWindow.ActivateWindow();
                    });
                };
            }
        }

        _mainWindow = new MainWindow(settings, initialPath);
        MainWindow = _mainWindow;
        _mainWindow.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _singleInstance?.Dispose();
        base.OnExit(e);
    }
}
