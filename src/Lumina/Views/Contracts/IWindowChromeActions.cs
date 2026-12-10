namespace Lumina.Views.Contracts;

/// <summary>
/// Window chrome, HUD visibility, global input, and utility dialog actions exposed by the host window.
/// </summary>
public interface IWindowChromeActions
{
    bool ShouldKeepHudAlwaysVisible { get; }

    void HandleSharedKeyDown(System.Windows.Input.KeyEventArgs e);
    void HandleFileDrop(System.Windows.DragEventArgs e);

    void ToggleInfoHud();
    void ToggleFilmstrip();
    void OpenHelp();
    void OpenSettings();

    void MinimizeWindow();
    void ToggleMaximize();
    void ToggleFullscreen();
    void BeginWindowDrag();
    void Close();
}
