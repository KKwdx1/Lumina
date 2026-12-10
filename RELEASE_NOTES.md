# Lumina v1.1.0 Release Notes

**Release Date:** 2026-12-11

## Highlights

### Architecture & Code Decoupling
- **Window Chrome Extraction:** Extracted `WindowChromeController` (`src/Lumina/Controllers/WindowChromeController.cs`) from `MainWindow.xaml.cs` to isolate frameless window chrome, fullscreen/maximize transitions, and multi-monitor bounds handling.
- **Focused View Contracts:** Split `IHudHostActions` into dedicated interface contracts under `src/Lumina/Views/Contracts/`:
  - `IContextMenuActions`
  - `IMediaNavigationActions`
  - `IPhotoViewportActions`
  - `IVideoPlaybackActions`
  - `IWindowChromeActions`
- **Modular HUD Controls:** Extracted UI controls from `HudOverlayWindow` into `src/Lumina/Views/Controls/` (including `FilmstripBar`, `MediaInfoPanel`, and `VideoControlBar`).

### Testing & Verification
- **Architecture Guardrail:** Added `ArchitectureTests` (`tests/Lumina.Tests/ArchitectureTests.cs`) to enforce that `Lumina.Controllers` and `Lumina.Services` do not depend on concrete `Lumina.Views` or `Lumina.Views.Controls` types.
- **Unit Test Coverage:** Added `ImageLoaderServiceTests` and `WindowBoundsHelperTests` in `tests/Lumina.Tests/`.
- **Build & Test Status:** `Lumina.sln` builds in `Release` with 0 warnings and 0 errors; all 51 unit tests in `Lumina.Tests` pass.

### Cleanup & Versioning
- Removed unused `demo-files/` assets from the repository.
- Updated application version to `1.1.0` in `src/Lumina/Lumina.csproj` and `src/Lumina/Views/HelpWindow.xaml`.
