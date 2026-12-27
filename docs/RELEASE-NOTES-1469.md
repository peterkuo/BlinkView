# BlinkView 閃視 0.99.1469 · Local candidate / 本機候選

Windows x64 · .NET Framework 4.8 · 18 languages

## 候選檔案 / Candidate files

- `BlinkView-v0.99.1469-win64-public-portable.zip` · 免安裝版，含六個官方外掛與 RAW 顯影，不含 FFmpeg / Portable with six official plug-ins and RAW development. FFmpeg is optional and distributed separately.
- `BlinkView-v0.99.1469-source.zip` · 公開原始碼 / Source code
- `BlinkView-plugin-sdk-v1.zip` · 外掛開發工具 / Plug-in SDK

## 相較於 1468

- **PDF 實心矩形仍保留底下內容。** 別用來隱藏個資。簽名圖僅供貼圖，不提供數位簽章。存檔前會提醒，輸出重開檢查失敗或儲存途中目的檔遭其他程式變更時停止替換。
- 預載略過雲端佔位檔，移除「預先下載下一張」選項。首圖、續讀、可見頁與主動開檔仍可能下載。網路暫時斷線後可再試。
- 新安裝開圖後有底部操作列，收起後移到下緣可再固定。既有設定沿用原先浮現方式。全螢幕仍會自動隱藏。
- 挑片交件分列完成、略過、失敗、未處理與代表原因。取消讀入星等不會匯入一半的結果。請以原尺寸確認合焦。
- 意外例外紀錄只保留精簡技術資訊，存放在本機，不自動傳送。分享其他診斷檔前仍請檢查隱私。

## Changes since 1468

- **Filled PDF rectangles leave the original content recoverable.** Never use them to hide personal data. Pasted signatures are images without digital verification. Saving now warns about these limits and checks both the annotations and any concurrent edits to the destination before replacement.
- Speculative loading skips online-only files. Opening, resuming and displaying pages can still download data. Temporary network failures can be retried.
- Fresh installations show a collapsible bottom toolbar. Existing installations retain their edge controls. Full screen still auto-hides the bar.
- Photo handoff separates completed, skipped, failed and pending groups. Cancelling a rating import discards the partial import. Zoom in to confirm focus.
- Unexpected exception reports contain limited technical data and stay on the device. Check other diagnostic files before sharing them.

Per-monitor DPI is a separate test build. The regular build retains system DPI. / 每螢幕 DPI 仍在獨立測試，一般版沿用系統 DPI。
