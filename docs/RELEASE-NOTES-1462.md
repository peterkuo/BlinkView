# BlinkView 閃視 0.99.1462 · Public Beta

Windows x64 · .NET Framework 4.8 · 18 languages · Portable

**[Download Portable / 下載免安裝版](https://github.com/peterkuo/BlinkView/releases/download/v0.99.1462/BlinkView-v0.99.1462-win64-public-portable.zip)** · [SHA-256](https://github.com/peterkuo/BlinkView/releases/download/v0.99.1462/SHA256SUMS.txt)

## What's new since 0.99.1459 / 自 0.99.1459 以來的新增與強化

### Built-in BSD `libavif 1.3.0 + dav1d 1.5.5` native AVIF decoder / 內建純 BSD 原生 AVIF 解碼器
- Bundled a self-contained **BSD 2-Clause** AVIF decoder (`native/bv_avif.dll`, static `dav1d` with AVX2 ASM): opens 8/10/12-bit, alpha, `clap` crop box, `irot`/`imir` transforms, ICC profiles, and disguised `.jpg` AVIF files out of the box — with **no Microsoft Store AV1 Video Extension or FFmpeg required**.
- 內建純 **BSD 2-Clause** `libavif 1.3.0 + dav1d 1.5.5`（含 AVX2 組語）單一解碼元件，免安裝 Microsoft Store AV1 擴充與 FFmpeg，開箱即支援 8／10／12-bit、透明、`clap` 裁切盒、旋轉鏡射、ICC 與偽裝 `.jpg` 的 AVIF 圖片。

### Zero-flash zoomed page turns for image / scanned PDFs / 放大圖片／掃描漫畫 PDF 零糊變清翻頁
- Extended single-page zoomed reading lookahead (`UsesPdfReadingLookahead`) to cover image/scanned PDFs (`PdfDirectOriginal`) within the existing `PdfQualityBudget`, eliminating blurry→sharp flashes when reading zoomed manga or scanned books page by page.
- Verified across 100 random real-world PDFs (268 KiB–281 MiB, 297 sampled pages: **100% open & render success, 0 pages > 300 ms**) and a 10-book × 10-page 200% zoom smoothness stress test (**99 / 100 instant hi-res hits**, 9 books 10/10 zero-flash).
- 單頁放大高清預載納入圖片與掃描型 PDF，200% 縮放連翻不再反覆糊變清；實測 100 份本機隨機 PDF 開檔與渲染 100% 成功，10 本 200% 放大連翻 100 次達 **99/100 即時高清零閃爍**。

### PDF synthetic-bold (`FILL_STROKE`) title text conversion / PDF 偽粗體標題文字轉換支援
- Added support for `FPDF_TEXTRENDERMODE_FILL_STROKE` (`mode == 2`) synthetic-bold text (commonly exported by Word/WPS for CJK titles) in PDF text conversion and reading-font mode when stroke color matches fill color, while preserving contrasting outline art text natively.
- 支援 Word／WPS 常見的「填色＋同色描邊」偽粗體（`mode=2`）標題文字轉換並保留粗體外觀，同時避開異色外框藝術字不誤改，大幅提升中文 PDF 封面與標題的簡轉繁覆蓋率。

## Download / 下載

Open **Releases → 0.99.1462 → Assets** on the project page. To use BlinkView, choose the **Portable** ZIP.

| File / 檔案 | Purpose / 用途 |
| --- | --- |
| **`BlinkView-v0.99.1462-win64-public-portable.zip`** | Run BlinkView / 免安裝看圖軟體 |
| `SHA256SUMS.txt` | Check your download / 核對下載檔案 |
| `BlinkView-v0.99.1462-source.zip` | Build the viewer and plug-ins / 主程式與外掛原始碼、建置腳本 |
| `BlinkView-plugin-sdk-v1.zip` | Create a plug-in with three examples / 外掛開發工具及三個範例 |

## Check and run / 核對與啟動

```powershell
Get-FileHash .\BlinkView-v0.99.1462-win64-public-portable.zip -Algorithm SHA256
```

Extract the entire ZIP to a new writable folder and run `BlinkView\BlinkView.exe`. Press `F1` for help.
