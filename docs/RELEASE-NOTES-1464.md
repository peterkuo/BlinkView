# BlinkView 閃視 0.99.1464 · Public Beta

Windows x64 · .NET Framework 4.8 · 18 languages · Portable

**[Download Portable / 下載免安裝版](https://github.com/peterkuo/BlinkView/releases/download/v0.99.1464/BlinkView-v0.99.1464-win64-public-portable.zip)** · [SHA-256](https://github.com/peterkuo/BlinkView/releases/download/v0.99.1464/SHA256SUMS.txt)

## What's new since 0.99.1463 / 自 0.99.1463 以來的安全與穩定性全面加固

This release fixes **18 confirmed issues (5 P0, 6 P1, 7 P2)** discovered by a 4-angle static security, concurrency, malformed-input, and subprocess-lifecycle audit:

### Security & malformed-file hardening / 安全與畸形檔案防禦
- **Archive executable blocklist hardening**: `ClassifyOther` and `ExtractOtherToTemp` now sanitize trailing dots and spaces before checking blocked executable extensions (`payload.exe.` / `payload.bat `).
- **Crash & infinite-loop protection on crafted PDF / CR3 / HEIC files**:
  - Added cycle detection and recursion depth cap (64) to `FastPdfParser.ReadIndirectObject` to prevent `StackOverflowException` on cyclic indirect objects, plus 32-bit overflow checks on theme/overlay buffers, negative `/W` xref widths, and PNG predictor parameters.
  - Replaced signed 64-bit extended box size checks with unsigned remaining-length checks in `ScanCr3` and `HeicContainer` (preventing infinite loops on high-bit 64-bit sizes), added CR3 recursion depth limit (32), and hardened `ParseIloc`/`ReadItemBytes` against invalid field sizes and zero-stride extent amplification.
- 壓縮檔可執行檔黑名單改於清理尾端點號與空白後再檢查；補齊惡意循環 PDF 堆疊溢位、CR3／HEIC 64-bit Box 長度有號溢位死迴圈與多處 32-bit 溢位防護。

### Concurrency, WPF & worker subprocess reliability / 並行安全與子程序防孤兒
- Fixed two `async void` `ObjectDisposedException` crash races in `ViewerRaw` (`QueuePreparedFocus` and promoted `PrepareRawNeighbor`) by passing value-type `CancellationToken`.
- Hardened window `Closing` async cleanup (`try/catch/finally` prevents `closingAfterExport` lockup) and guarded `LoadedPicture` against post-`Closed` stale deliveries; eliminated `CS4014` fire-and-forget warning in `ViewerClipboardImage` and observed faulted `Task.Exception` in `ViewerInspector`.
- Attached a Windows Job Object (`JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`) to all RAW worker subprocesses, added `ProcessExit` disposal and a 30-second timeout to `flashRawPreview`, fixed `opencc.exe` orphan leak on unpaired UTF-16 surrogates (`pdf-text.dll`), and hardened `BlinkViewSensor.exe` termination (`photo-info.dll`).
- 修正 RAW 快速切圖 `ObjectDisposedException` 閃退、關窗鎖死與殘留回寫；所有 RAW 工作子程序改綁定 Windows Job Object（主程式異常退出即自動清場），並修正 `opencc.exe` 與 `BlinkViewSensor.exe` 邊界清理。

## Download / 下載

Open **Releases → 0.99.1464 → Assets** on the project page. To use BlinkView, choose the **Portable** ZIP.

| File / 檔案 | Purpose / 用途 |
| --- | --- |
| **`BlinkView-v0.99.1464-win64-public-portable.zip`** | Run BlinkView / 免安裝看圖軟體 |
| `SHA256SUMS.txt` | Check your download / 核對下載檔案 |
| `BlinkView-v0.99.1464-source.zip` | Build the viewer and plug-ins / 主程式與外掛原始碼、建置腳本 |
| `BlinkView-plugin-sdk-v1.zip` | Create a plug-in with three examples / 外掛開發工具及三個範例 |

## Check and run / 核對與啟動

```powershell
Get-FileHash .\BlinkView-v0.99.1464-win64-public-portable.zip -Algorithm SHA256
```

Extract the entire ZIP to a new writable folder and run `BlinkView\BlinkView.exe`. Press `F1` for help.
