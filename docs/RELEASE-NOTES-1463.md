# BlinkView 閃視 0.99.1463 · Public Beta

Windows x64 · .NET Framework 4.8 · 18 languages · Portable

**[Download Portable / 下載免安裝版](https://github.com/peterkuo/BlinkView/releases/download/v0.99.1463/BlinkView-v0.99.1463-win64-public-portable.zip)** · [SHA-256](https://github.com/peterkuo/BlinkView/releases/download/v0.99.1463/SHA256SUMS.txt)

## What's new since 0.99.1462 / 自 0.99.1462 以來的新增與強化

### Faster FlashRaw previews & 2-way overlap preloading for Fujifilm X-Trans / FlashRaw 螢幕縮圖減重與富士雙路預載
- Upgraded bundled **FlashRaw** (`bv_flashraw.dll`, ABI 1463, MIT / Apache-2.0) with single-pass `bv_flashraw_decode_sized` downscaling so high-megapixel RAW previews fit the viewport edge directly (cutting Fuji `.raf` preview transfer by **82.5%**, 8.0 MiB in 83.8 ms on RTX 5060).
- Enabled **2-way overlap RAW preloading** for Fujifilm `.raf` X-Trans and all FlashRaw-supported formats when FlashRaw is active.
- Added an **Auto-load RAW histogram in background** checkbox in the `I` Info panel (`Photo Info` section, off by default, remembered once enabled): view instant embedded JPEGs while BlinkView computes real sensor histograms in the background.
- 升級內建 FlashRaw 支援單趟視窗邊長縮圖減重，並開放富士 `.raf` 等 FlashRaw 格式使用雙路重疊預載；於 `I` 面板新增「自動背景讀取 RAW 直方圖」開關，瀏覽 RAW 時先秒顯內嵌 JPEG 同時於背景自動分析真實感光元件直方圖。

### Keyless Google Translate Web button in PDF Info panel & signature memory / PDF 免金鑰網頁翻譯與標註簽名記憶
- Added one-click **Translate to…** buttons directly inside the `I` Info panel's PDF page text section (Original & Display) — **no API key required** (long pages automatically copy to clipboard and open Google Translate Web).
- PDF Annotator now remembers your last used signature/stamp image path and folder, adding a one-click **Last signature** toolbar button for fast multi-page signing.
- `I` 面板的 PDF 本頁文字區新增免金鑰「翻譯成…」網頁翻譯按鈕；PDF 標註模式自動記憶上次使用的簽名／印章圖檔並提供工具列一鍵「上次簽名」。

## Download / 下載

Open **Releases → 0.99.1463 → Assets** on the project page. To use BlinkView, choose the **Portable** ZIP.

| File / 檔案 | Purpose / 用途 |
| --- | --- |
| **`BlinkView-v0.99.1463-win64-public-portable.zip`** | Run BlinkView / 免安裝看圖軟體 |
| `SHA256SUMS.txt` | Check your download / 核對下載檔案 |
| `BlinkView-v0.99.1463-source.zip` | Build the viewer and plug-ins / 主程式與外掛原始碼、建置腳本 |
| `BlinkView-plugin-sdk-v1.zip` | Create a plug-in with three examples / 外掛開發工具及三個範例 |

## Check and run / 核對與啟動

```powershell
Get-FileHash .\BlinkView-v0.99.1463-win64-public-portable.zip -Algorithm SHA256
```

Extract the entire ZIP to a new writable folder and run `BlinkView\BlinkView.exe`. Press `F1` for help.
