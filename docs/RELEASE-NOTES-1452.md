# BlinkView 閃視 0.99.1452 · Public Beta

Windows x64 · .NET Framework 4.8 · 18 languages · Portable

**[Download Portable / 下載免安裝版 (22.1 MiB)](https://github.com/peterkuo/BlinkView/releases/download/v0.99.1452/BlinkView-v0.99.1452-win64-public-portable.zip)** · [SHA-256](https://github.com/peterkuo/BlinkView/releases/download/v0.99.1452/SHA256SUMS.txt)

## Browsing photos / 單張翻圖

**Hold ← or → to see each photo.** BlinkView waits for the current image to appear before advancing. To find a spot quickly, hold **Page Up / Page Down** or spin the wheel. If loading falls behind, some photos may pass without appearing. If the wheel is set to zoom, use **Ctrl + wheel** to browse.

**想逐張看，按住 ← 或 →。** 每張圖片顯示後才會再往下翻。想快速找位置，可以按住 **Page Up／Page Down** 或快速滾動滾輪。載圖跟不上時，可能會跳過幾張。若已把滾輪設為縮放，請用 **Ctrl＋滾輪** 翻圖。

F1 and the **Navigate** menu now explain these shortcuts. The controls work as before.

F1 和「瀏覽」選單補上了這些說明，原有操作方式不變。

## Reading comics / 漫畫閱讀

Open **View options → Comic text sharpening** to try **Darken fine text** or **Darken fine text (strong)** on faint lettering. The stronger setting can also darken short hatch marks. **Natural** remains the default and takes over if the GPU cannot use the new styles. Your reading position and source files stay untouched.

遇到細小、顏色偏淡的字，可到「顯示選項 → 漫畫文字增清」試試 **細字加深** 或 **細字加深（強）**。強版也可能讓短排線變深。預設仍是「自然」，顯卡不支援新風格時也會自動沿用「自然」。切換時保留閱讀位置，原圖不變。

## Download / 下載

Open **Releases → 0.99.1452 → Assets** on the project page. To use BlinkView, choose the **Portable** ZIP. It includes the app, all six official plug-ins, RAW acceleration and the sensor histogram tool.

到專案首頁的 **Releases → 0.99.1452 → Assets**，要看圖只需下載 **Portable** 這一包。內含主程式、六個官方外掛、RAW 加速元件與感光元件直方圖工具。

| File / 檔案 | Purpose / 用途 |
| --- | --- |
| **`BlinkView-v0.99.1452-win64-public-portable.zip`** | Run BlinkView / 免安裝看圖軟體 |
| `SHA256SUMS.txt` | Check your download / 核對下載檔案 |
| `BlinkView-v0.99.1452-source.zip` | Build the viewer and plug-ins / 主程式與外掛原始碼、建置腳本 |
| `BlinkView-plugin-sdk-v1.zip` | Create a plug-in with three examples / 外掛開發工具及三個範例 |

## Check and run / 核對與啟動

This beta is unsigned. Verify the download source. Run the command below in PowerShell in your downloads folder. Compare the result with the entry for the same filename in `SHA256SUMS.txt` from this release. Stop if they differ.

測試版未簽章。請先確認下載來源，在下載資料夾用 PowerShell 執行下列指令，與同版 `SHA256SUMS.txt` 的同名項目比對。若不一致，請勿執行。

```powershell
Get-FileHash .\BlinkView-v0.99.1452-win64-public-portable.zip -Algorithm SHA256
```

Extract the entire ZIP to a new writable folder and run `BlinkView\BlinkView.exe`. Drop in a folder of photos or a book. Press `F1` for help. Keep any previous version and settings, and try file operations on copies first.

完整解壓到新的可寫入資料夾，執行 `BlinkView\BlinkView.exe`，拖入相片資料夾或一本書。按 `F1` 查看操作說明。請保留舊版及設定，先用副本試用檔案操作。

## Try it / 試試看

| Task / 想做什麼 | Controls / 操作 |
| --- | --- |
| Compare a burst / 連拍挑片 | `X` cycles grid layouts up to 36 photos. Use `Z` to inspect one and return to the same spot. / 按 `X` 切換多圖版面，最多 36 張。按 `Z` 看單張，再按一次回原位。 |
| Check RAW focus / RAW 判焦 | In **View → Pin photo for comparison**, press `1` and wait for **RAW · Full decode** on both sides. / 在「檢視 → 固定照片比較」按 `1`，等兩側顯示「RAW · 完整解碼」再判焦。 |
| Keep favorites / 留下喜歡的照片 | `Shift+1` to `Shift+5` rate the current photo. `Space` picks it and `B` opens the picks window. / 按 `Shift+1`～`Shift+5` 評星，`Space` 勾選，`B` 集中檢視。 |
| Read a comic or PDF / 漫畫與 PDF | `Ctrl+W` toggles continuous scrolling while preserving reading width and position. `Ctrl+F` searches the original PDF text. / 按 `Ctrl+W` 切換連續捲動，保留閱讀寬度和位置。按 `Ctrl+F` 搜尋 PDF 原文。 |

## Plug-ins and compatibility / 外掛與相容性

- **Preferences → Plug-ins** manages PDF reading colors, text conversion, fonts, Google Translate, Detail View and Photo Information. Restart after enabling or disabling a plug-in. PDF text selection and search require a text layer. There is no built-in OCR. Choosing Google Translate sends the selection to Google in a browser URL.
- **偏好設定 → 外掛**可管理 PDF 閱讀配色、PDF 文字處理、PDF 閱讀字體、Google 翻譯、細節檢視及相片資訊。啟停外掛後請重開閃視。PDF 搜尋及選字需要文字層，沒有內建 OCR。點選 Google 翻譯指令會透過瀏覽器網址將所選文字送到 Google。
- GPU acceleration depends on the file and hardware. CPU decoding remains available. Some RAW files only show a camera preview. RAW histograms require supported Bayer or X-Trans files with reliable black and white levels. Some HEIC and AVIF files need other codecs. WebP requires a Windows WebP decoder or FFmpeg. Portable excludes FFmpeg.
- GPU 加速依檔案及硬體而定，仍可用 CPU 解碼。部分 RAW 只能看相機預覽。RAW 直方圖限能確認黑白位的支援機型與 Bayer、X-Trans 檔案。部分 HEIC 和 AVIF 需要額外解碼器。WebP 需要 Windows WebP 解碼器或 FFmpeg。Portable 未附 FFmpeg。

### Microsoft Visual C++ x64

OpenCC Chinese conversion and some full-resolution RAW decoders use this runtime. If it's already installed and compatible, no action is needed. When RAW development fails and BlinkView confirms a missing runtime, it keeps the preview and offers a download. This applies to both single-photo and pinned comparison views. Other RAW errors do not trigger this prompt. If OpenCC needs the runtime, the PDF remains readable in its original script.

OpenCC 簡繁轉換與部分 RAW 原尺寸顯影需要此執行階段。已有相容版本就不用重裝。在單張或固定照片比較時，若 RAW 顯影失敗並確認缺件，會保留目前預覽並提供下載。其他 RAW 解碼錯誤不會觸發此提示。OpenCC 缺件時仍可閱讀 PDF 原文。

Portable excludes the installer. If prompted, install the [official Microsoft Visual C++ v14 x64 runtime](https://aka.ms/vc14/vc_redist.x64.exe) and restart BlinkView.

Portable 未附安裝程式。收到提示時，可安裝[微軟官方 Visual C++ v14 x64 執行階段](https://aka.ms/vc14/vc_redist.x64.exe)，再重開閃視。

## Feedback / 回報問題

Include your Windows version, file format, steps, expected result and actual result. For RAW issues, include the camera model and whether you saw a preview or a full decode. Redact private details. Keep passwords, settings files and sensitive photos out of reports.

請附 Windows 版本、檔案格式、操作步驟、預期及實際結果。RAW 問題請補充相機型號，以及當時看到的是預覽或完整顯影。請遮掉私人資訊，勿附密碼、設定檔或私密照片。
