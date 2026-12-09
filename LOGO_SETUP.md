# Lumina Logo 與系統圖示設定總覽

本文件統整 Lumina 媒體播放器的 **App 主圖示**、**介面內部 Logo** 與 **Windows 檔案總管文件圖示**之來源、規格、套用位置與重新打包方式。

---

## 1. 原始素材與輸出資源對照

| 用途 | 根目錄原始檔 | 輸出資源檔（`src\Lumina\Assets\`） | 規格說明 | 建置／打包屬性（`Lumina.csproj`） |
| :--- | :--- | :--- | :--- | :--- |
| **App 主圖示**（`.exe`、工作列、`Alt+Tab`、視窗、右鍵選單） | `Lumina_logo.png`（760×760 RGBA） | `Assets\Lumina.ico`（62,642 bytes） | 7 種尺寸多圖層 ICO：`16 / 24 / 32 / 48 / 64 / 128 / 256 px`，保留透明背景與長寬比（Lanczos 縮放） | `<ApplicationIcon>Assets\Lumina.ico</ApplicationIcon>` + `<Resource Include="Assets\Lumina.ico" />` |
| **App 介面內 Logo**（歡迎畫面、TopBar） | `Lumina_logo.png`（760×760 RGBA） | `Assets\Lumina_logo.png`（34,315 bytes） | 精簡為 `256×256` RGBA PNG（保留透明背景），避免高解析大圖佔用記憶體與執行檔體積 | `<Resource Include="Assets\Lumina_logo.png" />` |
| **Windows 檔案關聯文件圖示**（檔案總管內關聯檔案） | `Lumina_documentIcon_crop.png`（1638×1638 RGBA） | `Assets\Lumina_document.ico`（80,981 bytes） | 7 種尺寸多圖層 ICO：`16 / 24 / 32 / 48 / 64 / 128 / 256 px`，保留透明背景與長寬比（Lanczos 縮放） | `<None Include="Assets\Lumina_document.ico">` 設定 `CopyToOutputDirectory=PreserveNewest`，隨綠色版輸出至 `dist\Lumina\Assets\Lumina_document.ico` |

---

## 2. 專案與程式碼套用位置

### A. 專案檔設定（`src\Lumina\Lumina.csproj`）
- `<ApplicationIcon>Assets\Lumina.ico</ApplicationIcon>`：嵌入至 `Lumina.exe`，供工作列、`Alt+Tab` 與系統預設 App 圖示使用。
- `<Resource>`：將 `Assets\Lumina.ico` 與 `Assets\Lumina_logo.png` 內嵌為 WPF 資源。
- `<CopyToOutputDirectory>PreserveNewest</CopyToOutputDirectory>`：將 `Assets\Lumina_document.ico` 複製至輸出目錄 `Assets\` 子資料夾。

### B. 視窗與介面內部 Logo
- **`src\Lumina\Views\MainWindow.xaml`**：
  - 視窗屬性設定 `Icon="/Assets/Lumina.ico"`。
  - `WelcomePanel` 歡迎畫面中央使用 `/Assets/Lumina_logo.png`（`Width="72" Height="72"`、`Stretch="Uniform"`、`RenderOptions.BitmapScalingMode="HighQuality"`）。
- **`src\Lumina\Views\SettingsWindow.xaml`**：
  - 視窗屬性設定 `Icon="/Assets/Lumina.ico"`。
- **`src\Lumina\Views\HudOverlayWindow.xaml`**：
  - `TopBar` 左上角使用 `/Assets/Lumina_logo.png`（`Width="18" Height="18"`、`Stretch="Uniform"`、`RenderOptions.BitmapScalingMode="HighQuality"`、`VerticalAlignment="Center"`），與標題文字垂直置中對齊。

### C. Windows 檔案關聯與右鍵選單（`src\Lumina\Services\FileAssociationService.cs`）
- **檔案總管內已關聯檔案的圖示（`DefaultIcon`）**：
  - 各副檔名獨立 ProgID（例如 `Lumina.jpg`、`Lumina.mp4`）的 `DefaultIcon` 指向程式同目錄下的 `Assets\Lumina_document.ico,0`；若找不到該檔案，則自動退回 `Lumina.exe,0`。
- **右鍵選單「用 Lumina 在新視窗開啟」圖示**：
  - 維持使用 App 主圖示 `"{exePath}",0`（即 `Lumina.ico`），與文件圖示區分。

---

## 3. 重新產生圖示與打包流程

### 1) 重新產生多尺寸 `.ico`（Python + Pillow）
若日後更新根目錄的 `Lumina_logo.png` 或 `Lumina_documentIcon.png`，以透明底置中補齊正方形並輸出 7 種尺寸（`16 / 24 / 32 / 48 / 64 / 128 / 256 px`）至 `src\Lumina\Assets\` 即可。

### 2) Release 建置與輸出綠色版至 `dist\Lumina`
```powershell
$dotnet = "$env:LOCALAPPDATA\Microsoft\dotnet\dotnet.exe"
if (-not (Test-Path $dotnet)) { $dotnet = "dotnet" }

& $dotnet build "src\Lumina\Lumina.csproj" -c Release -r win-x64 --no-incremental
& $dotnet publish "src\Lumina\Lumina.csproj" -c Release -r win-x64 --no-self-contained -o "dist\Lumina"
```

### 3) 刷新 Windows 檔案總管圖示快取
1. 執行新打包的 `dist\Lumina\Lumina.exe`。
2. 開啟「設定與檔案關聯」視窗，重新點擊一次 **「註冊檔案關聯與右鍵選單」**，即可透過 `SHChangeNotify` 通知檔案總管刷新為最新的文件與右鍵圖示。
