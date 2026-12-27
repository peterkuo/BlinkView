# BlinkView 閃視 0.99.1456 · Public Beta

Windows x64 · .NET Framework 4.8 · 18 languages · Portable

**[Download Portable / 下載免安裝版](https://github.com/peterkuo/BlinkView/releases/download/v0.99.1456/BlinkView-v0.99.1456-win64-public-portable.zip)** · [SHA-256](https://github.com/peterkuo/BlinkView/releases/download/v0.99.1456/SHA256SUMS.txt)

## What's new since 0.99.1452 / 自 0.99.1452 以來的新增與修正

### PDF annotation & practical tools / PDF 簡易標註與五大實用工具
- **PDF Annotate mode** (**Actions → PDF Annotate (draw / text / rectangle / signature image)...**): draw with pen or translucent highlighter, add Chinese/Unicode vector text notes (click to place, drag to move, optional white backdrop for dark/busy pages, right-click to delete), cover a region visually (original content remains recoverable), paste transparent signature/stamp images (drag to move, wheel to resize), `Ctrl+Z` undo, and navigate across multiple pages (`PageUp` / `PageDown`) before saving once. Defaults to **Save As** with overwrite protection for encrypted or read-only files.
- **PDF 標註模式**（「操作 → PDF 標註（塗鴉／文字／矩形／簽名圖）…」）：支援畫筆、半透明螢光筆、中文向量文字（可開啟「白底」背板、點擊放置、拖曳移動、右鍵刪除）、實心矩形（原內容仍可讀取）、貼上透明簽名圖（拖曳移動、滾輪縮放）、`Ctrl+Z` 復原，並可在同一視窗以 `PageUp`／`PageDown` 連續標註多頁後一次存檔。預設另存新檔並提供加密／唯讀防覆寫保護。
- **PDF Bookmarks (TOC)** in the `J` jump dialog, plus **Copy all PDF text**, **Extract PDF pages to a new file** (e.g. `1,3-5,8`), and **Save unlocked PDF copy** for already-unlocked encrypted PDFs.
- `J` 跳頁視窗支援 **PDF 書籤目錄（TOC）** 快速跳章節；「操作」選單新增 **複製 PDF 全文**、**擷取 PDF 頁面另存**（支援單頁與區間如 `1,3-5,8`）與 **另存無密碼 PDF 副本**。

### Better PDF original-font Simplified → Traditional conversion / PDF 原字體簡轉繁大幅強化
- Automatically resolves PostScript font names without spaces or with style suffixes (such as `MicrosoftYaHeiUI`, `Calibri-Bold`, `ArialMT`, `TimesNewRomanPSMT`) and separates total text object limits from decoration limits.
- Uses per-run best-effort fallback when a page contains Emoji, complex Form objects, or wide gaps: only that single element stays on the native page while the rest of the text converts normally.
- 自動對應常見無空白與樣式後綴的 PDF PostScript 字體名，並改採逐段 best-effort 策略：頁面含 Emoji、複雜 Form 物件或行內寬間距時，僅將該單一物件保留於原生底圖，其餘正文照常轉換，不再整頁退回。

### JPEG XL (`.jxl`) & 100MP grid memory protection / JPEG XL 與超大圖多格記憶體防護
- Added **JPEG XL (`.jxl`)** viewing support via Windows 11 WIC (and optional FFmpeg `libjxl` when installed).
- Capped cold-start CPU decode transient memory in 25/36-cell grid views for 100MP progressive JPEGs (> 12 MB), cutting peak private memory by over 50% without slowing normal photos.
- 新增 **JPEG XL (`.jxl`)** 瀏覽支援（支援 Windows 11 WIC，以及選用 FFmpeg `libjxl`）；補齊 1 億畫素漸進式 JPEG 在多格冷啟動的暫存記憶體上限保護，將純 CPU 峰值私用記憶體壓低逾半且不影響一般相片並行速度。

## Download / 下載

Open **Releases → 0.99.1456 → Assets** on the project page. To use BlinkView, choose the **Portable** ZIP. It includes the app, all six official plug-ins, RAW acceleration and the sensor histogram tool.

到專案首頁的 **Releases → 0.99.1456 → Assets**，要看圖只需下載 **Portable** 這一包。內含主程式、六個官方外掛、RAW 加速元件與感光元件直方圖工具。

| File / 檔案 | Purpose / 用途 |
| --- | --- |
| **`BlinkView-v0.99.1456-win64-public-portable.zip`** | Run BlinkView / 免安裝看圖軟體 |
| `SHA256SUMS.txt` | Check your download / 核對下載檔案 |
| `BlinkView-v0.99.1456-source.zip` | Build the viewer and plug-ins / 主程式與外掛原始碼、建置腳本 |
| `BlinkView-plugin-sdk-v1.zip` | Create a plug-in with three examples / 外掛開發工具及三個範例 |

## Check and run / 核對與啟動

This beta is unsigned. Verify the download source. Run the command below in PowerShell in your downloads folder. Compare the result with the entry for the same filename in `SHA256SUMS.txt` from this release. Stop if they differ.

測試版未簽章。請先確認下載來源，在下載資料夾用 PowerShell 執行下列指令，與同版 `SHA256SUMS.txt` 的同名項目比對。若不一致，請勿執行。

```powershell
Get-FileHash .\BlinkView-v0.99.1456-win64-public-portable.zip -Algorithm SHA256
```

Extract the entire ZIP to a new writable folder and run `BlinkView\BlinkView.exe`. Drop in a folder of photos or a book. Press `F1` for help. Keep any previous version and settings, and try file operations on copies first.

完整解壓到新的可寫入資料夾，執行 `BlinkView\BlinkView.exe`，拖入相片資料夾或一本書。按 `F1` 查看操作說明。請保留舊版及設定，先用副本試用檔案操作。

## Plug-ins and compatibility / 外掛與相容性

- **Preferences → Plug-ins** manages PDF reading colors, text conversion, fonts, Google Translate, Detail View and Photo Information. Restart after enabling or disabling a plug-in. PDF text selection and search require a text layer. There is no built-in OCR. Choosing Google Translate sends the selection to Google in a browser URL.
- **偏好設定 → 外掛**可管理 PDF 閱讀配色、PDF 文字處理、PDF 閱讀字體、Google 翻譯、細節檢視及相片資訊。啟停外掛後請重開閃視。PDF 搜尋及選字需要文字層，沒有內建 OCR。點選 Google 翻譯指令會透過瀏覽器網址將所選文字送到 Google。
- GPU acceleration depends on the file and hardware. CPU decoding remains available. Portable excludes FFmpeg and the Visual C++ installer. If prompted for Visual C++ x64 (for OpenCC or some full-resolution RAW decoders), install the [official Microsoft Visual C++ v14 x64 runtime](https://aka.ms/vc14/vc_redist.x64.exe) and restart BlinkView.
- GPU 加速依檔案及硬體而定，仍可用 CPU 解碼。Portable 未附 FFmpeg 與 Visual C++ 安裝程式。收到提示時可安裝[微軟官方 Visual C++ v14 x64 執行階段](https://aka.ms/vc14/vc_redist.x64.exe)，再重開閃視。
