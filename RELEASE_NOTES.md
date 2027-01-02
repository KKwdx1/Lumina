# Lumina Release Notes

## v1.1.3 (2027-01-02)

### Bug Fixes & Stability (Post-Review Hardening)
- **Playback Initialization Error Surfacing & Deadlock Avoidance:** Recorded initialization errors in `PlaybackCoordinator` so a failed `WarmUpAsync()` surfaces the error toast once when the user opens a video; added `EnsureInitializedAsync()` / `LoadVideoAsync()` so `MainWindow.ShowVideoAsync()` awaits pending background initialization without blocking the UI thread.
- **Cross-Folder Cache Preservation:** Updated `MainWindow.OpenPathAsync()` to clear the previous folder's image cache *before* `FolderNavigator.LoadFromPathAsync()` triggers First-Frame-First decoding, and added a generation guard (`_openPathGeneration`) to ignore stale overlapping open requests.
- **EXIF-Aware & Bounded WIC Thumbnails:** Updated `ImageLoaderService.TryDecodeWicThumbnail()` to read EXIF Orientation (`/app1/ifd/{ushort=274}` with `System.Photo.Orientation` fallback), apply `TransformedBitmap` rotation/flip, bound only the longest edge to `size`, and avoid upscaling images smaller than `size`.
- **Thumbnail Dedup Key Includes Size:** Keyed `_thumbInflight` by `"{fullPath}|{size}"` so concurrent callers requesting larger thumbnails (e.g. video poster fallback) do not receive smaller in-flight thumbnails.
- **Folder Scan & Watcher Race Protection:** Added `_scanVersion` in `FolderNavigator` so `LoadFromPathAsync()` re-sorts with the latest `_sortMode` if sorting changed mid-scan, and `RefreshFromWatcherAsync()` discards stale results.
- **Video Transition State Reset:** Reset `_coreIdle = true` in `MpvPlayer.LoadFile()` and `MpvPlayer.Stop()` to prevent premature `VideoFirstFrameReady` on rapid video-to-video switches.

### Testing & Versioning
- Added 4 regression tests covering `LoadFromPathAsync` / `RefreshFromWatcherAsync` sort races, EXIF orientation + bounded WIC thumbnail decoding without upscaling, and size-distinct `_thumbInflight` work items (`66 / 66` tests pass in `Release`).
- Verified live `Lumina.exe` (`Release`) startup, photo ↔ video switching, cross-folder IPC open, and missing `libmpv-2.dll` launch/shutdown.
- Updated application version to `1.1.3` in `src/Lumina/Lumina.csproj` and `src/Lumina/Views/HelpWindow.xaml`.

---

## v1.1.2 (2027-01-01)

### Performance & Media Switching
- **Swap-on-First-Frame Video Transition:** Added `MPV_EVENT_PLAYBACK_RESTART` and `core-idle` tracking in `MpvPlayer`, plus a dedicated `VideoPosterImage` placeholder in `MainWindow` so switching from photos to videos shows the thumbnail poster immediately and reveals `VideoHost` only once the first decoded frame is ready (with a 1500ms fallback for audio-only or edge-case media).
- **libmpv Background Warm-Up & Tuning:** Added `PlaybackCoordinator.WarmUpAsync()` to pre-initialize libmpv after startup idle (300ms), avoiding first-video startup hitch; tuned libmpv options with `gpu-api=d3d11` (auto-fallback to `auto`), `idle=yes`, `demuxer-readahead-secs=2`, and `hr-seek=no`.
- **First-Frame-First Async Folder Scan:** Added `FolderNavigator.LoadFromPathAsync()` and `BatchObservableCollection<T>.ReplaceAll()` so opening a file in large directories displays the target image immediately while scanning, sorting, and batch-updating the playlist on a background thread.
- **Thumbnail Pipeline & Unmanaged Memory:** Fixed shared `CancellationToken` poisoning in `_thumbInflight` using reference-counted `SharedThumbWork`, scaled Stage 2 STA workers to `2–4`, added explicit `Marshal.ReleaseComObject` cleanup, added WIC `DecodePixelWidth` and EXIF embedded-preview fast paths before full Magick.NET decode, and configured `Magick.NET` `ResourceLimits.Memory` at startup.
- **Direction-Aware Preload & Progressive Photo Swap:** Updated `FolderNavigator.GetPreloadNeighbors()` to prioritize neighbors ahead in the current travel direction (`[+1, +2, -1]` / `[-1, -2, +1]`), and added thumbnail placeholder display in `MainWindow.ShowImageAsync()` while uncached large images decode.

### Testing & Versioning
- Added 5 unit tests covering async first-frame-first loading, direction-aware preload, `BatchObservableCollection.ReplaceAll`, shared thumbnail cancellation safety, and `Magick.NET` memory limits (`62 / 62` tests pass in `Release`).
- Updated application version to `1.1.2` in `src/Lumina/Lumina.csproj` and `src/Lumina/Views/HelpWindow.xaml`.

---

## v1.1.1 (2026-12-13)

### Memory & Caching
- **Byte-Budget Image LRU Cache:** Added dynamic byte-budget LRU eviction (256–1024 MB based on available system memory, with a 256 MB cap for animated images) and preload concurrency throttling in `ImageLoaderService`.
- **Thumbnail LRU Eviction:** Added `ThumbnailLruTracker` (250-entry cap) integrated with `FilmstripBar` to reclaim off-screen thumbnail references.
- **Versioning:** Updated application version to `1.1.1` in `src/Lumina/Lumina.csproj`.

---

## v1.1.0 (2026-12-11)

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
