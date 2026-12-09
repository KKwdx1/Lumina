# Lumina 媒體播放器

極簡、高速、免安裝的 Windows 原生全格式照片與影片播放器，採用 **C# / .NET 8 WPF** 搭配 `libmpv`、`Magick.NET` 與 `FFmpeg` 打造，提供無干擾深色介面與流暢的資料夾混合瀏覽體驗。

---

## 實機操作畫面（Screenshots）

> 以下為實機操作畫面預留區塊，將依測試與截圖檔名更新對應圖片：

| 畫面說明 | 預覽 |
| :--- | :--- |
| **照片檢視與智慧工具列／縮圖列** | ![照片檢視與工具列](docs/screenshots/photo-viewer.png) |
| **靜態照片互動裁切模式（`C`）** | ![互動裁切模式](docs/screenshots/crop-overlay.png) |
| **設定視窗與系統整合選項** | ![設定視窗](docs/screenshots/settings-window.png) |

---

## 功能總覽

### 1. 資料夾混合瀏覽與檔案管理
- **自動載入同資料夾媒體**：雙擊檔案、拖放相片／影片／資料夾至視窗，或按 `Ctrl + O` 開啟後，自動掃描同資料夾所有支援的照片與影片並混合連續切換。
- **即時同步與預載快取**：內建 `FileSystemWatcher` 即時同步資料夾新增、刪除與重新命名；背景預載前後各 2 張照片，並支援頭尾循環提示。
- **多元排序模式**：支援 Windows 自然檔名排序（預設）、修改時間（由新到舊／由舊到新）、檔案大小（由大到小）與隨機排序。
- **可切換底部縮圖列（`T` / `↑` / `↓`）**：完整比例不裁切顯示、影片縮圖附帶 `▶` 標記；支援滾輪橫向捲動、點擊跳轉、右鍵「在新視窗開啟」與「在檔案總管中顯示」。
- **快速檔案操作**：支援 `Delete` 移至 Windows 資源回收筒（可在設定開啟刪除前確認）、`Ctrl + Shift + O` 在檔案總管中定位檔案，以及右鍵於新視窗開啟目前檔案。

### 2. 照片檢視與互動裁切
- **高速解碼與 EXIF 轉正**：常見格式優先走 Windows WIC 高速解碼，進階格式（HEIC / AVIF / JXL / RAW / PSD / SVG 等）由 Magick.NET 完整支援，並自動依 EXIF 方向轉正。
- **直覺縮放與平移**：支援**雙擊任一處定位放大／還原**、**滾輪以游標為中心縮放**、`+ / -` 縮放、按住左鍵拖曳平移，以及 `1`（100% 原圖像素比例）與 `0`（符合視窗）快速切換。
- **旋轉與翻轉**：支援順／逆時針 90° 旋轉（`R` / `Shift + R`）及水平／垂直翻轉，旋轉後自動重新排版符合視窗不截斷。
- **靜態照片互動裁切（`C`）**：
  - 提供 8 方向拖拉框、三分線構圖格與即時像素尺寸標示。
  - 支援 **自由 / 原圖 / 1:1 / 4:3 / 16:9 / 3:2** 比例鎖定。
  - 支援 `Enter` 另存 `_crop` 新檔（自動編號防覆蓋，RAW / HEIC / SVG 自動匯出為 JPG / PNG）、覆蓋原檔（JPG / PNG / BMP / WebP / TIFF）、複製裁切結果至剪貼簿。
- **剪貼簿整合**：按 `Ctrl + C` 一鍵複製目前顯示圖片至剪貼簿。

### 3. 影片播放與背景轉 MP3
- **高效能播放引擎**：內嵌 `libmpv` 核心，支援 **D3D11 硬體解碼**（可在設定中開關，重開後生效）。
- **完整播放控制**：`Space` 或單擊畫面播放／暫停、`Ctrl + ← / →` 倒退／快進 5 秒、進度條點擊或拖曳即時跳轉並續播、滾輪或 `Ctrl + ↑ / ↓` 調整音量、`M` 靜音。
- **進階播放選項**：
  - 播完模式切換：**單片循環**（預設）／**播完自動下一檔**／**停在結尾**。
  - 播放倍速：`0.25x`、`0.5x`、`0.75x`、`1x`、`1.25x`、`1.5x`、`2x`、`3x`、`4x`。
  - 軌道切換：支援自動載入外掛字幕、內嵌字幕切換（含關閉字幕）與多音軌切換。
- **一鍵背景轉 MP3（FFmpeg）**：透過底部工具列或右鍵「轉成 MP3」，於背景非同步轉檔不中斷播放，右上角顯示即時進度條，自動輸出至原資料夾並防重名覆蓋；設定中可選擇 `192 / 256 / 320 kbps` 位元率。

### 4. 深色極簡介面與 Windows 整合
- **智慧工具列顯示**：
  - **一般視窗模式**：上下工具列恆常顯示，四周保留完整縮放邊框。
  - **最大化／全螢幕模式**：工具列自動隱藏，滑鼠移至**上、下、左、右四邊邊緣**時自動喚出；畫面中央移動滑鼠不觸發閃動。工具列顯示時自動內縮媒體顯示區避免遮擋內容。
- **媒體資訊浮層（`I`）**：即時檢視檔名、檔案大小、修改日期、路徑、解析度、格式，以及照片 EXIF 或影片串流編解碼資訊。
- **免安裝綠色版**：設定檔 `lumina.settings.json` 優先儲存在程式同資料夾（無寫入權限時自動退回 `%LocalAppData%\Lumina`），自動記憶視窗尺寸、位置、音量與偏好設定。
- **單一實例與多開支援**：預設重用既有視窗；支援檔案總管右鍵「用 Lumina 在新視窗開啟」、命令列參數 `--new-window` / `-n`，亦可在設定中開啟預設多開視窗。
- **免管理員權限檔案關聯**：設定內一鍵註冊／解除 HKCU 檔案關聯（各副檔名獨立 ProgID 如 `Lumina.jpg`、`Lumina.mp4` 並套用專屬文件圖示）與右鍵選單，並可一鍵開啟 Windows「預設應用程式」。

---

## 支援格式

| 類型 | 支援副檔名 |
| :--- | :--- |
| **靜態照片** | `JPG` `JPEG` `JPE` `JFIF` `PNG` `BMP` `DIB` `TIF` `TIFF` `ICO` `SVG` `HEIC` `HEIF` `HIF` `AVIF` `JXL` `PSD` `TGA` |
| **相機 RAW** | `DNG` `CR2` `CR3` `NEF` `ARW` `ORF` `RW2` `PEF` `RAF` `SRW` |
| **動態圖片** | `GIF` `WebP` `APNG` |
| **影片格式** | `MP4` `M4V` `MKV` `MOV` `AVI` `WebM` `WMV` `FLV` `TS` `M2TS` `MTS` `MPG` `MPEG` `3GP` `3G2` `OGV` `VOB` `RMVB` `ASF` |

> 純音訊檔（如 MP3 / FLAC / WAV）預設略過，不混入相簿瀏覽清單。

---

## 快速開始

1. 從 **GitHub Releases** 下載免安裝綠色版壓縮檔（`Lumina-win-x64.zip`），解壓後直接執行 `Lumina.exe`（搬移時請將整個資料夾一起複製）。
2. 點擊右上角 **⚙ 設定** → **註冊檔案關聯與右鍵選單**（無需系統管理員權限），再點擊 **開啟 Windows 預設應用程式** 套用預設開啟程式。
3. 如需使用「影片轉 MP3」功能，可於設定視窗一鍵按需下載 `ffmpeg.exe`，或手動放置於 `Lumina.exe` 同資料夾／`%LocalAppData%\Lumina`／系統 `PATH` 環境變數（設定視窗會顯示偵測狀態）。

### 命令列用法
```powershell
# 在既有視窗（或依設定）開啟檔案／資料夾
Lumina.exe "D:\Media\photo.jpg"

# 強制以新視窗開啟
Lumina.exe --new-window "D:\Media\video.mp4"
Lumina.exe -n "D:\Media\video.mp4"
```

---

## 操作說明與快捷鍵

### 通用與資料夾瀏覽
| 操作 / 快捷鍵 | 功能說明 |
| :--- | :--- |
| `Ctrl + O` / 雙擊歡迎畫面 / 拖放檔案 | 開啟相片、影片或資料夾 |
| `←` / `→`、`PageUp` / `PageDown`、滑鼠側鍵 | 切換上一個／下一個檔案 |
| `T` / `↑` / `↓` | 開關底部縮圖列（滾輪橫向捲動、點擊跳轉、右鍵新視窗開啟） |
| `I` | 開關媒體資訊浮層 |
| `F` / `F11` | 切換真全螢幕（覆蓋 Windows 工作列） |
| 雙擊頂部工具列 | 最大化／還原視窗 |
| 滑鼠移至螢幕上／下／左／右邊緣 | 最大化與全螢幕模式下喚出工具列 |
| `Delete` | 將目前檔案移至 Windows 資源回收筒 |
| `Ctrl + Shift + O` | 在檔案總管中顯示目前檔案 |
| `Esc` | 離開全螢幕（若處於裁切模式則取消裁切；一般模式則關閉視窗） |

### 照片檢視與裁切
| 操作 / 快捷鍵 | 功能說明 |
| :--- | :--- |
| 雙擊照片任一處 | 以點擊處為中心定位放大／再次雙擊還原符合視窗 |
| 滾輪 / `+` / `-` | 以滑鼠游標為中心縮放（鍵盤以畫面中心縮放） |
| 按住左鍵拖曳 | 平移檢視放大後的照片 |
| `1` / 點擊左下角比例 `%` 按鈕 | 切換至 100% 原圖像素比例 |
| `0` / 點擊左下角「符合」按鈕 | 還原符合視窗大小 |
| `R` / `Shift + R` | 順時針／逆時針旋轉 90°（底部工具列另提供水平 `⇄` / 垂直 `⇅` 翻轉） |
| `C` | 進入靜態照片裁切模式（`Enter` 另存 `_crop`、`Esc` 取消） |
| `Ctrl + C` | 複製目前圖片至剪貼簿 |

### 影片播放與轉檔
| 操作 / 快捷鍵 | 功能說明 |
| :--- | :--- |
| `Space` / 單擊畫面 | 播放／暫停 |
| `Ctrl + ←` / `Ctrl + →` | 倒退／快進 5 秒 |
| 點擊或拖曳底部進度條 | 即時跳轉至指定時間並繼續播放 |
| 滾輪 / `Ctrl + ↑` / `Ctrl + ↓` | 調整音量（±5%） |
| `M` | 靜音／取消靜音 |
| 雙擊影片畫面 | 切換全螢幕 |
| 工具列或右鍵「轉成 MP3」 | 背景呼叫 FFmpeg 轉檔為 MP3 並輸出至原資料夾 |

---

## 技術架構與重新建置

- **框架**：.NET 8.0（WPF + WindowsFormsHost，`win-x64`）
- **影像引擎**：Windows Imaging Component (WIC) + `Magick.NET-Q8-x64`
- **影片引擎**：`libmpv-2.dll`（因單檔超過 GitHub 100 MB 上限未納入版控；從原始碼建置時請將 x64 版 `libmpv-2.dll` 放至 `libs/libmpv-2.dll`，建置時會自動複製）
- **轉檔工具**：`ffmpeg.exe`（選用，優先讀取程式同資料夾或系統 `PATH`）

### 從原始碼建置、測試與打包綠色版
```powershell
# 執行單元測試
dotnet test Lumina.sln -c Release

# 重新打包免安裝綠色版
dotnet publish src/Lumina/Lumina.csproj -c Release -r win-x64 --no-self-contained -o dist/Lumina
```

---

## 第三方相依元件與授權注意事項

Lumina 本體原始碼採用 [MIT License](LICENSE) 授權。為兼顧全格式解碼、硬體加速播放與視覺一致性，專案整合以下第三方元件，並依各自授權條款採取對應的連結與散布方式：

| 元件 | 授權條款 | 在 Lumina 中的使用方式與合規作法 |
| :--- | :--- | :--- |
| **`libmpv-2.dll`**（mpv） | **LGPL-2.1+ / GPL-2.0+**（視編譯組態而定） | 透過 [`MpvPlayer.cs`](src/Lumina/Services/MpvPlayer.cs) 以 Cdecl P/Invoke（`DllImport("libmpv-2.dll")`）在執行期動態載入，不靜態編譯進主程式。因單檔超過 GitHub 100 MB 限制且為遵循二進位散布規範，原始碼版控庫未直接納入該 DLL（建置時若 `libs/libmpv-2.dll` 存在才會自動複製）；另行打包或散布執行檔時須隨附對應授權聲明與原始碼取得資訊。 |
| **`FFmpeg`**（`ffmpeg.exe`） | **LGPL-2.1+ / GPL-2.0+**（依建置版本而定） | 僅用於選用的「影片轉 MP3」背景轉檔功能。Lumina 透過 [`FfmpegService.cs`](src/Lumina/Services/FfmpegService.cs) 以外部獨立行程（`ProcessStartInfo`）呼叫 `ffmpeg.exe`，未連結其函式庫原始碼。為維持輕量免安裝並避免預先隨附大型二進位檔，Lumina 採**按需下載（On-Demand Download）**：優先偵測程式同資料夾、`%LocalAppData%\Lumina\ffmpeg.exe` 與系統 `PATH`，僅於使用者觸發時從 `gyan.dev` 下載 `ffmpeg-release-essentials.zip` 並解壓 `ffmpeg.exe`。 |
| **`Magick.NET-Q8-x64`** | **Apache-2.0** | 透過 [`Lumina.csproj`](src/Lumina/Lumina.csproj) NuGet 套件參照（`Version="14.*"`）整合，負責解碼 Windows WIC 未原生支援之進階影像格式（HEIC / AVIF / JXL / 相機 RAW / PSD / SVG 等）。Apache-2.0 授權與本專案之 MIT License 相容。 |
| **`Heroicons`**（`tailwindlabs/heroicons`） | **MIT** | 將 24×24 outline SVG 路徑轉為 WPF `Geometry` 資源並集中於 [`Heroicons.xaml`](src/Lumina/Themes/Heroicons.xaml)，提供一致的深色介面控制圖示；MIT 授權與本專案完全相容。 |

---

## AI 協作開發與責任邊界

本專案於開發與工程優化過程中導入 AI 輔助工具，並維持明確的**人機責任邊界（Human-in-the-Loop）**，確保架構決策、授權合規與最終品質均由人類開發者負責：

### 1. 人類開發者主導與負責項目
- **產品規格與體驗設計**：定義極簡深色介面、免安裝綠色版行為、單一實例與多開切換、無管理員權限 HKCU 檔案關聯與安全刪除（資源回收筒／防覆蓋命名）等核心需求。
- **架構與合規決策**：決定模組拆解邊界、選擇 MIT 授權、制定 `libmpv-2.dll` 不入版控與 `FFmpeg` 按需下載策略，並審查所有第三方相依元件的授權相容性。
- **最終驗收與發布責任**：對所有納入主線的變更進行程式碼審查（Diff Review）、實機操作驗證與版本發布把關。

### 2. AI 協作生成與重構項目
- **程式碼重構與除錯**：協助將 `MainWindow` 與 `HudOverlayWindow` 透過介面與控制器解耦、消除 `async void` 與修正 `CancellationTokenSource` 資源釋放、實作 `FfmpegService` 按需下載與進度回報，以及將 HUD Emoji 控制項全面替換為 `Heroicons` 向量圖示。
- **自動化測試與品質強化**：協助撰寫 `Lumina.Tests` 單元測試與自動化 UI 測試（涵蓋設定序列化、Win32 全螢幕／工作區邊界與多螢幕 DPI 縮放邏輯），並修正 `SettingsService` 的 `NaN` 序列化問題。
- **文件與案例整理**：協助撰寫本 `README.md` 技術／授權說明，以及整理具代表性的除錯與重構紀錄（詳見 [AI 協作案例附錄](docs/AI_COLLABORATION_CASES.md)）。

### 3. Human-in-the-Loop 驗證流程
- 任何 AI 生成或重構之程式碼，皆須經過人類開發者檢視 Diff、於本地執行 `dotnet test Lumina.sln -c Release` 確認自動化測試全數通過，並完成 Windows 實機播放、裁切、轉檔與多螢幕視窗縮放驗證後，方才提交並合併至專案主線。
