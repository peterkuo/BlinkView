# BlinkView 閃視 0.99.1468 · Public Beta

Windows x64 · .NET Framework 4.8 · 18 languages · Portable

**[Download Portable / 下載免安裝版](https://github.com/peterkuo/BlinkView/releases/download/v0.99.1468/BlinkView-v0.99.1468-win64-public-portable.zip)** · [SHA-256](https://github.com/peterkuo/BlinkView/releases/download/v0.99.1468/SHA256SUMS.txt)

## What's new since 0.99.1466 / 自 0.99.1466 以來的新功能與核心審查加固

### 1. Photographer RAW culling GPU overlays (`v0.99.1468`) / 攝影師挑片即時 GPU 輔助檢視
- **Highlight / Shadow Clipping (`U`)**: Pure `ps_2_0` GPU shader (`PhotoInspect.hlsl`) highlighting blown highlights (`>=253`, red) and crushed shadows (`<=3`, blue) with zero extra RAM and zero decode latency.
- **Focus Peaking (`G`)**: Real-time pixel-level high-frequency edge overlay in neon green to judge sharp focus at a glance. Works independently or together with Clipping (`U`) across both single-photo view (including FlashRaw/LibRaw full decode and `SingleGpuView`) and side-by-side / multi-grid comparison.
- Available in **View options**, `F1` help, and all **18 languages**.
- 新增 **過曝／欠曝警告（`U`）** 與 **對焦峰值（`G`）** 純 `ps_2_0` GPU 即時疊層，零額外記憶體與解碼延遲，單張（含 FlashRaw/LibRaw）與多圖並排皆支援，18 語系同步上線。

### 2. Round 3 four-angle core engine audit (`v0.99.1467`, 14 confirmed fixes) / 第三輪核心引擎收官審查 14 項修補
- **PDF pipeline & annotator**: Unified `PdfAnnotator` and `PdfTraditional` onto a single exclusive PDFium lock to eliminate cross-thread native crashes (P0); caught managed exceptions inside the unmanaged `FPDF_SaveAsCopy` C callback with `.bvtmp` cleanup; waited for `PdfTraditional` and WinRT `openDocs` handles to release before overwrite-original `File.Replace`; sanitized embedded newlines in `keepNative` S2T runs.
- **Comic strip, archives & core `Loader`**: Cleared `ComicSurface.raster` on exiting Strip Mode to release pinned `BitmapSource`/`ShaderEffect` memory; recomputed tall-image `hasRows` after dynamic aspect updates and queued detail upgrades on non-smooth scroll/jump/drag end; added a 2 GiB per-volume cap on nested comic volumes; preserved `Recursive` in `AdvanceComicWindow`; enforced actual decompressed size via `BoundedReadStream` in `EpubCatalog`; cleaned up empty `ext-<guid>` temp directories on failed extraction; hardened `LruCache` visible-pin protection, `Rename` `visibleBytes` accounting, and `Loader` retired GPU texture handoff.
- 統一 `PdfAnnotator` 與 `PdfTraditional` 共用 PDFium 獨佔鎖（P0）、修正 PDF 覆寫原檔鎖檔與原生回呼例外、修正退出條漫釘住記憶體、補齊巢狀卷上限與 EPUB 實際解壓位元組驗證，以及 `LruCache`/`Loader` 邊界加固。

## Download / 下載

Open **Releases → 0.99.1468 → Assets** on the project page. To use BlinkView, choose the **Portable** ZIP.

| File / 檔案 | Purpose / 用途 |
| --- | --- |
| **`BlinkView-v0.99.1468-win64-public-portable.zip`** | Run BlinkView / 免安裝看圖軟體 |
| `SHA256SUMS.txt` | Check your download / 核對下載檔案 |
| `BlinkView-v0.99.1468-source.zip` | Build the viewer and plug-ins / 主程式與外掛原始碼、建置腳本 |
| `BlinkView-plugin-sdk-v1.zip` | Create a plug-in with three examples / 外掛開發工具及三個範例 |

## Check and run / 核對與啟動

```powershell
Get-FileHash .\BlinkView-v0.99.1468-win64-public-portable.zip -Algorithm SHA256
```

Extract the entire ZIP to a new writable folder and run `BlinkView\BlinkView.exe`. Press `F1` for help.
