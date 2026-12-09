using System.Windows.Input;
using Lumina.Views.Contracts;

namespace Lumina.Controllers;

public sealed class ShortcutRouter
{
    private readonly IHudHostActions _host;
    private readonly Func<bool> _isFullscreen;
    private readonly Func<bool> _hasLoadedImage;
    private readonly Action _confirmCrop;
    private readonly Action _cancelCrop;
    private readonly Action<double> _seekRelative;
    private readonly Action<string> _revealInExplorer;
    private readonly Action _copyCurrentImage;

    public ShortcutRouter(
        IHudHostActions host,
        Func<bool> isFullscreen,
        Func<bool> hasLoadedImage,
        Action confirmCrop,
        Action cancelCrop,
        Action<double> seekRelative,
        Action<string> revealInExplorer,
        Action copyCurrentImage)
    {
        _host = host;
        _isFullscreen = isFullscreen;
        _hasLoadedImage = hasLoadedImage;
        _confirmCrop = confirmCrop;
        _cancelCrop = cancelCrop;
        _seekRelative = seekRelative;
        _revealInExplorer = revealInExplorer;
        _copyCurrentImage = copyCurrentImage;
    }

    public void HandleKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        Key key = e.Key == Key.ImeProcessed ? e.ImeProcessedKey : e.Key;

        if (_host.IsCropActive)
        {
            if (key == Key.Enter) { _confirmCrop(); e.Handled = true; }
            else if (key == Key.Escape) { _cancelCrop(); e.Handled = true; }
            return;
        }

        if (ctrl && key == Key.O && !shift)
        {
            _host.PromptOpenFile();
            e.Handled = true;
            return;
        }

        var currentItem = _host.CurrentMediaItem;
        if (ctrl && shift && key == Key.O && currentItem != null)
        {
            _revealInExplorer(currentItem.FullPath);
            e.Handled = true;
            return;
        }

        if (ctrl && key == Key.C && currentItem?.IsImage == true && _hasLoadedImage())
        {
            _copyCurrentImage();
            e.Handled = true;
            return;
        }

        bool isVideo = currentItem?.IsVideo == true;
        bool hasMedia = _host.HasMedia;

        switch (key)
        {
            case Key.Escape:
                if (_isFullscreen()) _host.ToggleFullscreen();
                else _host.Close();
                e.Handled = true;
                break;

            case Key.F1:
                _host.OpenHelp();
                e.Handled = true;
                break;

            case Key.F:
            case Key.F11:
                _host.ToggleFullscreen();
                e.Handled = true;
                break;

            case Key.Right:
                if (isVideo && ctrl) _seekRelative(5);
                else _host.NavigateNext();
                e.Handled = true;
                break;

            case Key.Left:
                if (isVideo && ctrl) _seekRelative(-5);
                else _host.NavigatePrevious();
                e.Handled = true;
                break;

            case Key.PageDown:
                _host.NavigateNext();
                e.Handled = true;
                break;

            case Key.PageUp:
                _host.NavigatePrevious();
                e.Handled = true;
                break;

            case Key.Space:
                if (isVideo)
                {
                    _host.ToggleVideoPlayPause();
                    e.Handled = true;
                }
                break;

            case Key.M:
                if (isVideo) { _host.ToggleMute(); e.Handled = true; }
                break;

            case Key.Up:
                if (isVideo && ctrl) { _host.AdjustVolume(5); e.Handled = true; }
                else if (hasMedia) { _host.ToggleFilmstrip(); e.Handled = true; }
                break;

            case Key.Down:
                if (isVideo && ctrl) { _host.AdjustVolume(-5); e.Handled = true; }
                else if (hasMedia) { _host.ToggleFilmstrip(); e.Handled = true; }
                break;

            case Key.I:
                _host.ToggleInfoHud();
                e.Handled = true;
                break;

            case Key.T:
                _host.ToggleFilmstrip();
                e.Handled = true;
                break;

            case Key.C when !ctrl:
                if (!isVideo && hasMedia) { _host.BeginPhotoCrop(); e.Handled = true; }
                break;

            case Key.R:
                if (!isVideo && hasMedia) { _host.RotatePhoto(shift ? -90 : 90); e.Handled = true; }
                break;

            case Key.D0:
            case Key.NumPad0:
                if (!isVideo && hasMedia) { _host.ResetPhotoZoomAndPan(); e.Handled = true; }
                break;

            case Key.D1:
            case Key.NumPad1:
                if (!isVideo && hasMedia) { _host.SetRealPixelZoom(1.0); e.Handled = true; }
                break;

            case Key.OemPlus:
            case Key.Add:
                if (!isVideo && hasMedia) { _host.ZoomBy(1.2); e.Handled = true; }
                break;

            case Key.OemMinus:
            case Key.Subtract:
                if (!isVideo && hasMedia) { _host.ZoomBy(1.0 / 1.2); e.Handled = true; }
                break;

            case Key.Delete:
                if (hasMedia) { _host.DeleteCurrentFile(); e.Handled = true; }
                break;
        }
    }
}
