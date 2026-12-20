# 閃視 BlinkView · Windows x64

**讓機器等我。 / Let the computer wait for me.**

同樣的速度，少用點資源。同樣的硬體，讓我少等一點。

My goal is the same speed with fewer resources and less waiting on the same hardware.

Windows x64 · .NET Framework 4.8 · 18 languages · Made in Taiwan by TaiOne

你看這張，閃視先準備下一張。拖入照片後按 `X` 切換多圖排列，最多同時比較 36 張。按 `Z` 看細節，再按一次回到剛才的位置。記憶體吃緊時，閃視會縮減快取。

While you look at one photo, BlinkView prepares the next. Press `X` to compare up to 36 shots, then `Z` to inspect one and return to the same spot. The cache shrinks under memory pressure.

可直接開啟 ZIP、CBZ、CBR、CB7、CBT、CBC、圖片 EPUB／KEPUB、未加密圖片 MOBI／AZW3、多頁 TIFF 和 PDF。CBC 合集可按 `[`、`]` 跳卷。

Open ZIP, CBZ, CBR, CB7, CBT, CBC, image-based EPUB and KEPUB, unencrypted image-based MOBI and AZW3, multipage TIFF and PDF. Press `[` or `]` to switch volumes in a CBC collection.

按 `J` 跳頁。可對應到頁碼的 EPUB／KEPUB 會列出章節。雙頁可依書內方向自動排列。右上「顯示選項 → 漫畫文字增清」預設「自然」。小字偏淡時可試「細字加深」或「細字加深（強）」，再調整強度。顯卡不支援時沿用自然。裁白邊和黑邊可在「效能與資源」的實驗性功能開啟，按 `1` 檢查原圖。

Press `J` to jump to a page or an available EPUB or KEPUB chapter. Two-page view can follow the book’s reading direction. Under Display options, comic text clarity defaults to Natural. For faint print, try Darken fine text or its strong variant and adjust the strength. Unsupported GPUs use Natural. Experimental margin trimming is off by default. Press `1` to inspect the original page.

## RAW 顯影 / RAW development

本機單張 RAW 按 `1` 檢查原尺寸，完整顯影準備好前會保留預覽。含 `native/bayer/` 的版本可在支援的相機和硬體上使用加速。沒有相容 NVIDIA 顯卡仍可使用 CPU。原始碼、授權和替換方式見 `licenses/libraw/bayer/REBUILD.md` 和 [第三方聲明](THIRD-PARTY.md)。

Press `1` on a local RAW photo to inspect it at full size. The preview stays visible during development. Packages with `native/bayer/` can accelerate supported cameras. CPU development remains available without a compatible NVIDIA GPU. See `licenses/libraw/bayer/REBUILD.md` in those packages and [third-party notices](THIRD-PARTY.md).

## 開始使用 / Quick start

1. 請使用與本版相符的壓縮檔與雜湊清單。Use the ZIP and checksum list from the same build.
2. 測試版未簽章。確認下載來源並將下方結果與 `SHA256SUMS.txt` 比對。Verify the source and checksum before running this unsigned beta. Stop if the hash differs.
3. 完整解壓到可寫入的新資料夾，執行 `BlinkView\BlinkView.exe`，拖入圖片或資料夾。Extract to a new writable folder, run BlinkView.exe and drop in a file or folder.

```powershell
Get-FileHash .\BlinkView-*.zip -Algorithm SHA256
```

一般看圖可直接執行 BlinkView.exe。OpenCC 簡繁轉換與部分 RAW 顯影需要 Visual C++ x64。看得到 RAW 預覽時，仍可能無法完整顯影。確認缺少執行階段時，閃視會保留畫面並提供[微軟官方下載](https://aka.ms/vc14/vc_redist.x64.exe)。安裝後請重開閃視。

Run BlinkView.exe for normal viewing. OpenCC and some RAW decoders require Visual C++ x64. RAW previews can still work when full development fails. If BlinkView confirms the runtime is missing, it keeps the current view and offers the [Microsoft download](https://aka.ms/vc14/vc_redist.x64.exe). Restart BlinkView after installation.

GitHub Portable 已附六個官方外掛，不附執行階段安裝程式或 FFmpeg。部分 HEIC、AVIF 照片需另備解碼器。WebP 需要 Windows WebP 解碼器或 FFmpeg。可在偏好設定查看 FFmpeg 說明。PDF 選字和搜尋需要文字層，影像掃描頁沒有 OCR。測試檔案操作時請用副本。

GitHub Portable includes all six official plug-ins and excludes the runtime installer and FFmpeg. Some HEIC and AVIF files need an additional decoder. WebP requires a Windows WebP decoder or FFmpeg. See FFmpeg in Preferences. PDF selection and search need a text layer. Scanned images have no OCR. Test file operations on copies.

若手邊的套件另有 `prerequisites/VC_redist.x64.exe`，可用它離線安裝。If your package includes `prerequisites/VC_redist.x64.exe`, you can use it to install the runtime offline.

## 常用操作 / Controls

`Ctrl+L` 可篩選檔名或完整路徑。試試 `(*.NEF OR *.CR3) AND NOT test`，只看這兩種 RAW，排除名稱含「test」的檔案。壓縮檔和 PDF 可在「偏好設定 → 檔案密碼管理」共用常用密碼。

Press `Ctrl+L` to filter filenames or full paths. Try `(*.NEF OR *.CR3) AND NOT test` to see those two RAW formats and skip names containing “test”. Save common passwords for archives and PDFs under **Preferences → File Password Manager**.

| 按鍵 / Key | 用途 / Action |
| --- | --- |
| `←` `→` | 上一張／下一張。單張看照片時，按住會等這張顯示再翻。 / Previous or next. Hold to see each photo before advancing in single view. |
| `Page Up` `Page Down` | 一般單張換圖，按住快速找位置，載圖跟不上時可能跳過幾張。連續捲動時約捲一屏。 / Previous or next photo. Hold to skim, possibly skipping slow-loading photos. In continuous view, scroll about one screen. |
| 滾輪 / Wheel | 單張快速滾動翻圖也可能跳過幾張。若滾輪設為縮放，改用 `Ctrl`＋滾輪翻圖。 / Spinning the wheel quickly can also skip photos. If the wheel zooms, use `Ctrl` + wheel to browse. |
| `X` · `Shift+X` | 正反向切換多圖排列 / Cycle grid layouts forward or backward |
| `Z` | 多圖與單張切換 / Inspect the focused image and return |
| `A` · `1` | 適合視窗（連續捲動時適合頁寬） · 100% / Fit · Actual size |
| `Ctrl+W` | 切換連續捲動 / Toggle continuous scrolling |
| `Ctrl+F` | 搜尋 PDF 原文或圖片檔名 / Search original PDF text or image filenames |
| `Space` · `B` | 勾選目前圖片 · 開勾選視窗 / Pick · Review picks |
| `I` · `F1` | 圖片或本頁資訊 · 操作說明 / Information · Help |

[偏好設定 → 外掛 / Preferences → Plug-ins](PLUGINS.md)

## 🌏 Made in Taiwan / 關於這份作品

**用 AI 寫了一套沒用到 AI 的軟體。** 你開始翻照片的時候，AI 早就下班了。[讀完整開發故事](https://github.com/peterkuo/BlinkView/blob/main/docs/STORY.zh-TW.md)

**I used AI to build an image viewer that doesn’t need it.** By the time you start flipping through photos, AI has already clocked out. [Read the full story](https://github.com/peterkuo/BlinkView/blob/main/docs/STORY.md)

閃視永久免費、開放原始碼，不收贊助。喜歡就幫忙分享。

BlinkView is free and open source. I don’t take donations. Tell a friend if you like it.

[專案首頁與原始碼 / Project and source](https://github.com/peterkuo/BlinkView) · [我的其他專案 / More projects](https://github.com/peterkuo?tab=repositories)

— **TaiOne**

---

## 📄 License

Copyright © 2026 **TaiOne**. BlinkView's first-party source code and build scripts are available under the **MIT License**. Third-party components follow their own licenses. See [LICENSE](LICENSE.txt) and [third-party notices](THIRD-PARTY.md).

### Trademark Notice / 商標聲明

TaiOne reserves all rights in the BlinkView and 閃視 branding and the original logo and application icon. The original artwork is proprietary and is kept under `BlinkView/Assets/Branding` in the source tree. When distributing a modified build or a repackaged edition, use a distinct name and independent artwork unless TaiOne gives prior written permission. Subject to third-party terms, you may share unmodified official releases with their notices intact and identify or link to BlinkView without implying endorsement.

「閃視」與「BlinkView」的品牌名稱、原始 Logo 和應用程式圖示由 TaiOne 保留權利。散布衍生版本或第三方重新打包的版本時，請使用可清楚區別的名稱與獨立圖稿。若要沿用原品牌或使用易混淆的識別，須事先取得書面許可。在符合第三方條款的前提下，歡迎完整分享保留聲明的官方版本，也可以如實標註來源與連結。

The build accepts a replacement `Assets/Branding/BlinkView.ico` in the build directory and also works without that file. / 可換成自己的圖示，或移除這個檔案再編譯。發行衍生版時，也請更換程式顯示名稱與發行資訊。
