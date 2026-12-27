# BlinkView 閃視 0.99.1472 · Public Beta

Windows x64 · .NET Framework 4.8 · 18 languages

**[Download Portable / 下載免安裝版](https://github.com/peterkuo/BlinkView/releases/download/v0.99.1472/BlinkView-v0.99.1472-win64-public-portable.zip)** · [SHA-256](https://github.com/peterkuo/BlinkView/releases/download/v0.99.1472/SHA256SUMS.txt)

## 自 1468 以來的改善

- **搬檔、刪除與復原。** 其他程式若把同名檔案換掉，BlinkView 會核對原件，無法確認就停止或略過。跨磁碟移動後可連續復原及重做。檔案被占用時，解除占用後可重試。
- **複製與外部編輯。** 從 BlinkView 複製圖片再貼回會採用當時的畫面和方向。貼上圖送外部編輯前會先請你選擇儲存位置，立即關窗也會等交接完成。貼到檔案總管仍按檔案路徑處理。
- **挑片與裁切。** 改善星等、勾選和進度存檔。配對不明的 RAW 與 JPEG 會略過並告知原因。即使正在看縮小預覽，仍可按原圖尺寸裁切。
- **閱讀與開圖。** 修正漫畫跨卷、雙頁焦點與 PDF 搜尋跳頁。新安裝提供可收合的底部操作列。背景預載略過僅在雲端的檔案，開啟或顯示時仍可能下載。

**回收後建議在原視窗按 Ctrl+Z 復原原名。** 為降低誤回收同名檔的風險，Windows 資源回收桶會顯示帶 `.bv-…` 的暫名，直接從 Windows 還原可能要手動改名。跨磁碟復原已測本機 NTFS。網路磁碟與雲端同步環境仍待驗證。

**PDF 實心矩形無法刪除底下的內容。** 請勿用它遮蔽個資。貼上的簽名圖片也不具數位簽章的驗證功能。

## Changes since 1468

- **Move, delete and undo.** BlinkView checks file identity when another app replaces a file under the same name. If it cannot verify the file, it stops or skips the operation. Undo and redo now follow moves across drives. Retry a locked file after the other app releases it.
- **Copy and edit.** Paste back into BlinkView to get the image and orientation you copied. When you send a pasted image to an external editor, choose a permanent copy first. Closing the window waits for the handoff. File Explorer still receives file paths.
- **Cull and crop.** More reliable ratings, picks and saved sessions. Ambiguous RAW and JPEG pairs are skipped with an explanation. Crop at original resolution even from a scaled preview.
- **Read and browse.** Fixes for multi-volume comics, two-page focus and PDF search navigation. New installations show a collapsible bottom toolbar. Background prefetch skips online-only files. Opening or displaying a file can still download it.

**Use Ctrl+Z in the same window to restore the original filename.** To reduce the risk of recycling a replacement file, BlinkView uses a unique `.bv-…` name in the Windows Recycle Bin. Restoring directly from Windows may require renaming it. Cross-drive undo was tested on local NTFS drives. Network and cloud storage still need testing.

**Filled rectangles in PDFs leave the underlying content recoverable.** Never use them to redact sensitive information. Pasted signatures are images with no digital verification.

## Downloads / 下載

- `BlinkView-v0.99.1472-win64-public-portable.zip` · 免安裝版，含六個官方外掛與 RAW 顯影 / Portable viewer with six official plug-ins and RAW development
- `BlinkView-v0.99.1472-source.zip` · 公開原始碼與建置腳本 / Reviewed source snapshot and build scripts
- `BlinkView-plugin-sdk-v1.zip` · 外掛開發工具 / Plug-in SDK
- `SHA256SUMS.txt` · 下載檔案核對清單 / File checksums

解壓縮整個 ZIP 到可寫入的資料夾，執行 `BlinkView\BlinkView.exe`。FFmpeg 和 Visual C++ x64 執行階段安裝程式需另行取得。使用特定功能時若缺少必要元件，請依提示安裝。

Extract the entire ZIP to a writable folder and run `BlinkView\BlinkView.exe`. FFmpeg and the Visual C++ x64 runtime installer are distributed separately. Follow the in-app instructions if a feature needs a missing component.
