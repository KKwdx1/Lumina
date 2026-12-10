# Lumina AI 協作開發實證附錄（AI Collaboration Cases）

> **文件目的**：本附錄從本專案 26+ 次 AI 協作對話與 Git 歷史紀錄中，精選 5 個最具代表性的工程實證案例，完整呈現 **「人類 Prompt 意圖 → 問題現象（Bug / 瓶頸）→ AI 根因診斷 → 可驗證 Diff 修復」** 的協作閉環。所有檔案路徑、符號名稱、Commit Hash 與程式碼片段皆與本儲存庫 `git log -p` 一致。

---

## 案例總覽（Executive Summary）

| 案例 | 對話來源（Transcript ID） | 核心問題類型 | 對應 Commit | 關鍵修復成果 |
| :--- | :--- | :--- | :--- | :--- |
| **案例一** | `fdab8d9e` | 單元測試揭露 `double.NaN` 序列化例外與 `async void` 生命週期風險 | `38ea215`、`5778ad4` | 補齊 `AllowNamedFloatingPointLiterals` 與 40+ 項單元測試；消除縮圖非同步未捕捉例外 |
| **案例二** | `fdab8d9e` | 1,509 行 `MainWindow` God Class 與 `HudOverlayWindow` 雙向緊耦合 | `4ede8da` | 抽離 `IHudHostActions` / `IHudStateView` 契約與 4 個控制器，`MainWindow.xaml.cs` 刪除 653 行（淨減 541 行） |
| **案例三** | `e0d0413e` | 免安裝版缺少 `ffmpeg.exe`、唯讀目錄權限與併發重複下載 | `b3a0c8f` | 實作 `EnsureFfmpegAsync` 按需下載、`ResolveWritableFfmpegPath` 權限回退與 `SemaphoreSlim` 鎖定 |
| **案例四** | `9e2efcb4` | 跨裝置不同 DPI 縮放與多螢幕環境下全螢幕超出螢幕範圍 | `9b7164c` | 改以 Win32 `MonitorFromWindow` + `GetMonitorInfo` + `SetWindowPos` 實體像素定位，消除 DIP 換算偏移 |
| **案例五** | `9e2efcb4` | 跨裝置潛在相容性總體檢（混合 DPI HUD、小螢幕工作區、GPU 後端與唯讀設定檔） | `b12bdb9` | 改用實體像素同步 HUD、動態依螢幕 `WorkArea` 限幅、`gpu-api=auto`、Local Mutex 與唯讀目錄回退 |

---

## 案例一：單元測試揭露 `NaN` 序列化失效與 `async void` 生命週期風險

- **人類 Prompt（`fdab8d9e`）**：「整理可以優化的方向」→「制定專業人士會做的優化計劃」（核准連續執行 Phase 0 → Phase 3）。
- **問題現象**：
  1. `AppSettings` 預設視窗座標為 `WindowLeft = double.NaN`、`WindowTop = double.NaN`（`src/Lumina/Models/AppSettings.cs`），建立 `Lumina.Tests` 進行設定檔存取測試時，發現 `System.Text.Json` 無法正確序列化含 `NaN` 的預設物件。
  2. `HudOverlayWindow.xaml.cs` 縮圖解碼使用 `async void RequestThumbForElement(FrameworkElement fe)`，且視窗關閉時未停止計時器與取消進行中的縮圖任務。
- **AI 根因診斷**：
  - `System.Text.Json` 預設不允許 IEEE 754 具名浮點常值（`NaN` / `Infinity`），導致 `SettingsService.Save` 在尚未賦值座標前序列化失敗。
  - `async void` 無法被呼叫端 `await` 或捕捉例外，若遇損毀圖檔將直接拋至 WPF Dispatcher；視窗關閉後殘留的 `CancellationTokenSource` 亦可能造成資源洩漏。
- **Diff 修復（Commit `38ea215`、`5778ad4`）**：

```diff
// Commit 38ea215 — src/Lumina/Services/SettingsService.cs
     private static readonly JsonSerializerOptions JsonOptions = new()
     {
-        WriteIndented = true
+        WriteIndented = true,
+        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals
     };
```

```diff
// Commit 5778ad4 — src/Lumina/Views/HudOverlayWindow.xaml.cs
+    protected override void OnClosed(EventArgs e)
+    {
+        _autoHideTimer.Stop();
+        _toastTimer.Stop();
+        CancelAllPendingThumbnails();
+        base.OnClosed(e);
+    }
...
-    private async void RequestThumbForElement(FrameworkElement fe)
+    private void RequestThumbForElement(FrameworkElement fe) => _ = RequestThumbForElementAsync(fe);
+
+    private async Task RequestThumbForElementAsync(FrameworkElement fe)
```

---

## 案例二：拆解 1,509 行 `MainWindow` God Class 與 HUD 雙向耦合

- **人類 Prompt（`fdab8d9e`）**：在程式碼知識圖譜盤點後，要求依專業工程標準執行架構重構，降低修改風險並提升可測試性。
- **問題現象**：`src/Lumina/Views/MainWindow.xaml.cs` 膨脹至 **1,509 行**（圖譜中心性最高節點），同時混雜 Win32 視窗訊息、照片縮放平移、影片播放協調、鍵盤快捷鍵與右鍵選單，並與 `HudOverlayWindow.xaml.cs` 直接雙向互呼。
- **AI 根因診斷**：缺乏邊界契約（Contracts）與職責分離，導致 UI 事件處理與核心業務邏輯緊密纏繞，任何單一功能修改都可能引發跨模組回歸錯誤。
- **Diff 修復（Commit `4ede8da`）**：
  - 建立介面契約：`src/Lumina/Views/Contracts/IHudHostActions.cs`、`src/Lumina/Views/Contracts/IHudStateView.cs`。
  - 抽離 4 個單一職責控制器：`PhotoViewportController.cs`、`PlaybackCoordinator.cs`、`ShortcutRouter.cs`、`ContextMenuBuilder.cs`。
  - **量化結果**：跨 8 個檔案共 `+1,011 / -656` 行，`MainWindow.xaml.cs` 刪除 **653 行**（淨減 **541 行**），徹底解除視窗類別間的直接相依。

---

## 案例三：免安裝版缺少 `ffmpeg.exe` 與唯讀目錄權限回退

- **人類 Prompt（`e0d0413e`）**：「所以現在的 zip 打開是沒辦法轉 mp3 的嗎」→「有沒有辦法他們下載完檔案後，第一次打開會連網下載放到對的位置」→「實作自動下載功能」。
- **問題現象**：為符合 GitHub 檔案大小與第三方授權邊界，`Lumina-win-x64.zip` 不預先內含 `ffmpeg.exe`。乾淨 Windows 環境解壓後無法使用「轉成 MP3」；此外，若程式放在唯讀目錄（如 `Program Files`）會無法寫入，多工同時轉檔也可能觸發重複下載。
- **AI 根因診斷**：原 `FfmpegService.FindFfmpegPath()` 僅檢查程式目錄與 `PATH`；若直接下載至 `AppContext.BaseDirectory`，在無寫入權限或併發呼叫時會失敗或產生檔案競爭。
- **Diff 修復（Commit `b3a0c8f`）**：
  - 在 `src/Lumina/Services/FfmpegService.cs` 新增：
    - `ResolveWritableFfmpegPath`：先以暫存檔實測 `AppContext.BaseDirectory` 寫入權限，失敗時自動回退至 `%LocalAppData%\Lumina\ffmpeg.exe`，並將該路徑納入 `FindFfmpegPath()` 第二順位。
    - `EnsureFfmpegAsync` 與 `ExtractFfmpegFromZip`：以 `SemaphoreSlim DownloadLock = new(1, 1)` 防止併發重複下載，並透過 `.tmp` 暫存檔解壓後原子替換（`File.Move(..., overwrite: true)`）。
  - 在 `src/Lumina/Controllers/PlaybackCoordinator.cs` 與 `src/Lumina/Views/SettingsWindow.xaml.cs` 串接下載進度回報，讓使用者免手動設定即可於首次轉檔或設定頁一鍵完成部署。

```diff
// Commit b3a0c8f — src/Lumina/Controllers/PlaybackCoordinator.cs
+            if (string.IsNullOrEmpty(FfmpegService.FindFfmpegPath()))
+            {
+                _getHud()?.UpdateMp3Progress(true, "正在下載 FFmpeg...", 0);
+                _getHud()?.ShowToast("首次使用轉 MP3，正在自動下載 FFmpeg...");
+
+                var dl = await FfmpegService.EnsureFfmpegAsync(
+                    pct => _dispatcher.BeginInvoke(() => _getHud()?.UpdateMp3Progress(true, "下載 FFmpeg 中", pct)));
```

---

## 案例四：跨裝置不同 DPI 縮放與多螢幕環境下全螢幕超出螢幕範圍

- **人類 Prompt（`9e2efcb4`）**：「/graphify 我把專案傳給別人開 結果他全螢幕會超出螢幕範圍」
- **問題現象**：在開發機（100% 縮放）全螢幕顯示正常，但將專案傳給其他 Windows 使用者（具備 125% / 150% DPI 縮放或混合 DPI 多螢幕環境）開啟並切換全螢幕時，視窗尺寸與位置會超出螢幕可視範圍。
- **AI 根因診斷**：
  1. `MainWindow.ToggleFullscreen()`（`src/Lumina/Views/MainWindow.xaml.cs`）原本透過 `System.Windows.Forms.Screen.FromHandle(hwnd)` 取得螢幕矩形，再以 `PresentationSource.CompositionTarget.TransformFromDevice` 轉為 WPF DIP；在不同 DPI 縮放與多螢幕情境下，WinForms `Screen` 座標與 WPF per-monitor DPI 轉換容易不一致。
  2. 在切換 `WindowState = WindowState.Normal` 之後才依序指派 `Left`、`Top`、`Width`、`Height`，若原本處於最大化狀態或跨螢幕，會先回到 `RestoreBounds` 並可能在中途觸發 `WM_DPICHANGED`，導致尺寸重算錯誤。
  3. `_isFullscreen` 過晚設為 `true`，使視窗狀態切換期間的 `WM_GETMINMAXINFO` 仍以非全螢幕邏輯處理。
- **Diff 修復（Commit `9b7164c`）**：
  - 於切換 `WindowChrome` 與 `WindowState` 前先透過 Win32 `MonitorFromWindow` + `GetMonitorInfo` 取得目標螢幕的實體像素範圍 `rcMonitor`，並提前設定 `_isFullscreen = true`。
  - 直接呼叫 Win32 `SetWindowPos`（`SWP_NOZORDER | SWP_FRAMECHANGED | SWP_NOACTIVATE`）以實體像素一次定位與縮放視窗，避免 DIP 換算誤差與逐一賦值觸發的 DPI 漂移（僅於 `hwnd` 無效時回退至 `WindowBoundsHelper.ComputeFullscreenDipBounds`）。
  - 驗證結果：`Lumina.Tests`（43 / 43）與 `Lumina.UiTests` 的 `Win32BoundsTests`、`MultiMonitorDpiTests`（14 / 14）全數通過。

```diff
// Commit 9b7164c — src/Lumina/Views/MainWindow.xaml.cs
             var hwnd = new WindowInteropHelper(this).Handle;
-            var screen = System.Windows.Forms.Screen.FromHandle(hwnd);
-            var source = PresentationSource.FromVisual(this);
-            var fromDevice = source?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
-
-            var topLeft = fromDevice.Transform(new System.Windows.Point(screen.Bounds.Left, screen.Bounds.Top));
-            var bottomRight = fromDevice.Transform(new System.Windows.Point(screen.Bounds.Right, screen.Bounds.Bottom));
+            IntPtr monitor = hwnd != IntPtr.Zero ? MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST) : IntPtr.Zero;
+            var monitorInfo = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
+            bool hasMonitor = monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref monitorInfo);
+
+            _isFullscreen = true;
 
             // Detach WindowChrome so Windows allows true fullscreen covering the taskbar
             WindowChrome.SetWindowChrome(this, null);
             WindowState = WindowState.Normal;
             WindowStyle = WindowStyle.None;
             ResizeMode = ResizeMode.NoResize;
-            Left = topLeft.X;
-            Top = topLeft.Y;
-            Width = bottomRight.X - topLeft.X;
-            Height = bottomRight.Y - topLeft.Y;
+
+            if (hasMonitor)
+            {
+                // Position directly in Win32 physical pixels to avoid DPI-scaling and multi-monitor DIP drift
+                int x = monitorInfo.rcMonitor.Left;
+                int y = monitorInfo.rcMonitor.Top;
+                int w = monitorInfo.rcMonitor.Right - monitorInfo.rcMonitor.Left;
+                int h = monitorInfo.rcMonitor.Bottom - monitorInfo.rcMonitor.Top;
+                SetWindowPos(hwnd, IntPtr.Zero, x, y, w, h, SWP_NOZORDER | SWP_FRAMECHANGED | SWP_NOACTIVATE);
+            }
```

---

## 案例五：跨裝置潛在相容性總體檢（混合 DPI HUD、小螢幕工作區、GPU 後端與唯讀權限）

- **人類 Prompt（`9e2efcb4`）**：「自我審查有無其他 換了電腦就會出bug的程式」→「訂定修正計劃」→「做法 A」（維持 `--no-self-contained` 利用 .NET 內建執行期下載提示）
- **問題現象與 AI 根因診斷**：針對全專案進行跨機相容性盤點後，識別出 6 項在他人電腦容易觸發的問題：
  1. `MainWindow.SyncHudBounds()`（`src/Lumina/Views/MainWindow.xaml.cs`）仍以 `TransformFromDevice` 逐一設定 `_hud.Left / Top / Width / Height`，在混合 DPI 多螢幕環境易錯位。
  2. `MainWindow.ApplySavedWindowBounds()` 只依 `VirtualScreen` 限幅，150% 縮放的 1080p 小筆電首次開啟預設 `Height="780"` 會超出工作區；拔除副螢幕時舊座標亦可能落於死區。
  3. `SettingsWindow` 與 `HelpWindow` XAML 綁定 `SystemParameters.WorkArea.Height`，於較小副螢幕開啟時仍只參考主螢幕高度。
  4. `MpvPlayer.cs` 硬編碼 `gpu-api=d3d11`，於老舊顯卡、遠端桌面（RDP）或虛擬機可能直接初始化失敗。
  5. `SingleInstanceService` 使用 `Global\` Mutex，跨 Windows 使用者切換或 RDP 工作階段會互相搶鎖。
  6. `SettingsService.ResolveSettingsPath()` 在 `lumina.settings.json` 已存在時未檢查是否唯讀，搬至 `Program Files` 等唯讀目錄會靜默存檔失敗。
- **Diff 修復（Commit `b12bdb9`）**：
  - `WindowBoundsHelper.cs` 新增 `ClampWindowBoundsToWorkArea` 與 `TryGetMonitorWorkAreaDip`，並套用至 `MainWindow.ApplySavedWindowBounds()`、`SettingsWindow.OnSourceInitialized()` 與 `HelpWindow.OnSourceInitialized()`。
  - `MainWindow.SyncHudBounds()` 改以 Win32 `SetWindowPos` 實體像素同步 `_hud` 位置與尺寸。
  - `MpvPlayer.cs` 將 `gpu-api` 改為 `"auto"`；`SingleInstanceService.cs` 改為 `Local\Lumina_MediaPlayer_Primary_v1`。
  - `SettingsService.ResolveSettingsPath()` 偵測唯讀檔案與目錄可寫性並回退至 `%LocalAppData%\Lumina\lumina.settings.json`。
  - 驗證結果：`Lumina.Tests`（44 / 44）與 `Lumina.UiTests` 的 `Win32BoundsTests`、`MultiMonitorDpiTests`（16 / 16）全數通過。
