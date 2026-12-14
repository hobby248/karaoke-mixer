# 建置 Windows 客戶端

使用 Windows x64、.NET 8 SDK 和 PowerShell。首次建置需從 NuGet 還原套件。內建伴奏視窗使用 Microsoft Edge WebView2 Runtime。要載入 Rust 音訊模組，另備 Rust stable x86_64-pc-windows-msvc、Visual Studio C++ 建置工具及 Windows SDK。

## 建置與啟動

在 PowerShell 執行以下命令。

```powershell
git clone https://github.com/hobby248/karaoke-mixer.git
Set-Location karaoke-mixer
./build.ps1 -Test
./src/KaraokeMixer.App/bin/Release/net8.0-windows/KaraokeMixer.App.exe
```

也可以用 Visual Studio 開啟 `KaraokeMixer.sln`，將 `KaraokeMixer.App` 設為啟動專案。

## 選用 Rust

先關閉先前啟動的程式，再執行以下命令。

```powershell
./build.ps1 -Rust -Test
```

腳本將 `karaoke_pitch.dll` 複製到 Windows 程式與核心測試的輸出目錄。已建置的 DLL 會保留。程式預設使用 C#，可在開始混音前展開「進階調音」，分別啟用 Rust 混音和升降 Key。Key 為 0 時會略過變調。滑鼠移至總輸出音量表可查看使用中的引擎。

## 測試

四個測試專案為主控台程式。使用 `./build.ps1 -Test` 或在建置後單獨執行，例如 `dotnet run -c Release --no-build --project tests/KaraokeMixer.Tests`。

| 專案 | 驗證範圍 |
| --- | --- |
| KaraokeMixer.Tests | 合成音訊、雙軌錄音、設定、更新復原，以及 C# 和可用的 Rust 引擎 |
| KaraokeMixer.RemoteTests | 使用本機回送位址及暫時連接埠測試手機遙控 |
| KaraokeMixer.TuningTests | 使用模擬服務測試跨網調音客戶端 |
| KaraokeMixer.UpdateTests | 使用模擬 GitHub 回應測試版本選擇和下載規則 |

這些測試無法驗證實際 Discord 聽感或多人合唱。

## 自建版與官方下載版

- 自建版將設定寫入 `%LOCALAPPDATA%\KaraokeMixer-Community`，不沿用官方版的安裝識別碼及設定。錄音資料夾可自行選擇。
- 自建版沒有預設營運服務。一般本機混音、錄音與同區網遙控可獨立使用。跨網協助、合唱房、回報及統計需要相容的服務。若自行管理服務，將 `tests/KaraokeMixer.Tests/usage-service.example.json` 複製為執行檔旁的 `usage-service.json`，替換 HTTPS 網址、營運者資訊、保留期限等欄位。範例只供測試。請勿放入資料庫密碼或管理金鑰。NAS 後台及舊服務網域遷移設定未提供。
- 更新檢查仍指向本專案的官方 GitHub Releases。自行建置請使用 Git 取得新版並重建。自行散布修改版時，請同步調整更新來源、隱私告知及作者資訊。
- 需要虛擬音訊裝置時，可從 [VB-Audio](https://vb-audio.com/Cable/) 安裝 VB-CABLE。若需要在本機測試安裝按鈕，可將原廠未修改的 `VBCABLE_Driver_Pack45.zip` 放入根目錄的 `prerequisites/` 後重建。僅接受 [VbCablePackage.cs](src/KaraokeMixer.App/VbCablePackage.cs) 固定的檔案雜湊。請勿將驅動程式提交至 Git。
- 原始碼不含正式發布的混淆、私有部署作業或正式版更新清單。自行建置的檔案雜湊會與官方下載包不同。

## 授權與相依套件

本專案的 Windows 客戶端採用 [MIT](LICENSE)。第三方套件與驅動依各自條款使用。NAudio 2.2.1、SMB 變調演算法、QRCoder 1.8.1 與 Microsoft.Web.WebView2 1.0.3537.50 的相關聲明見 [third-party-licenses](third-party-licenses)。散布自行封裝的執行環境時，請一併保留隨附的第三方授權與聲明。
