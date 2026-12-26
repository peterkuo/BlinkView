# BlinkView 閃視 0.99.1465 · Public Beta

Windows x64 · .NET Framework 4.8 · 18 languages · Portable

**[Download Portable / 下載免安裝版](https://github.com/peterkuo/BlinkView/releases/download/v0.99.1465/BlinkView-v0.99.1465-win64-public-portable.zip)** · [SHA-256](https://github.com/peterkuo/BlinkView/releases/download/v0.99.1465/SHA256SUMS.txt)

## What's new since 0.99.1464 / 自 0.99.1464 以來的 UI 與系統整合全面加固

This release fixes **17 confirmed issues (5 P1, 12 P2)** from our second-round 4-angle audit covering Windows OS integration, UI dialogs, and batch file operations:

### Windows integration & Explorer `Ctrl+Q` reliability / 系統整合與 `ExplorerShortcut.exe` 修復
- **Drive-root context menu fix**: Updated the `Directory\Background` shell verb from `"%V"` to `"%V\."` so right-clicking the empty background of drive roots (`C:\`, `D:\`) no longer fails on Windows trailing-backslash quote escaping.
- **Explorer `Ctrl+Q` UIPI & Lock Screen fix**: Hooked `EVENT_SYSTEM_FOREGROUND` to immediately unregister `Ctrl+Q` when leaving Explorer (preventing stuck hotkeys from swallowing `Ctrl+Q` in elevated windows), synced live modifier states via `GetAsyncKeyState` across `Win+L` / UAC, unregistered immediately when toggled off from the tray, guarded per-window COM enumeration against closing windows, and disposed `ManualResetEvent` / `ContextMenuStrip` cleanly.
- **Everything & Auto-Start fixes**: Escaped `$`, `(`, `)`, and `%` metacharacters in Everything `$exec(...)` commands and used `CreateSubKey` when enabling auto-start on fresh user profiles.
- 修正磁碟根目錄右鍵 `"%V"` 失效、修正 `Ctrl+Q` 進入提權視窗（UIPI）或鎖定螢幕後卡鍵／誤吞與 Explorer 關閉中視窗中斷列舉，並補齊 Everything 特殊字元跳脫與全新帳號開機啟動機碼建立。

### UI, dialogs & batch file edge-case fixes / 介面、對話框與批次檔案邊界加固
- **PDF Annotator**: Fixed pressing `Esc` in inline text annotations committing text via `LostFocus` instead of canceling.
- **Detail View & External Editors**: Fixed `IndexOutOfRangeException` for 8-slider third-party `image` plugins, guarded malformed legacy `ExternalEditor` INI paths from crashing menus/Preferences, and enforced `.exe`-only verification before launching external editors.
- **Clean shutdown & batch guards**: Stopped `hoverHideTimer` and `StripSurface.qualityTimer` on close/exit with `stripClosed` guard, added `try/catch` to Preferences `async void` handlers and `RefreshSubset`, re-checked folder/pick versions after confirmation modals, sanitized Windows reserved device names (`CON`, `NUL`, etc.) and invalid characters when copying from archives, and shortened case-only rename temp filenames with guarded rollback.
- 修正 PDF 文字標註按 `Esc` 誤送出、8 滑桿第三方外掛越界、舊版外部編輯器設定閃退與 `.exe` 啟動驗證、關窗殘留計時器停止，以及壓縮檔保留裝置名匯出清理與確認對話框返回後目錄重檢。

## Download / 下載

Open **Releases → 0.99.1465 → Assets** on the project page. To use BlinkView, choose the **Portable** ZIP.

| File / 檔案 | Purpose / 用途 |
| --- | --- |
| **`BlinkView-v0.99.1465-win64-public-portable.zip`** | Run BlinkView / 免安裝看圖軟體 |
| `SHA256SUMS.txt` | Check your download / 核對下載檔案 |
| `BlinkView-v0.99.1465-source.zip` | Build the viewer and plug-ins / 主程式與外掛原始碼、建置腳本 |
| `BlinkView-plugin-sdk-v1.zip` | Create a plug-in with three examples / 外掛開發工具及三個範例 |

## Check and run / 核對與啟動

```powershell
Get-FileHash .\BlinkView-v0.99.1465-win64-public-portable.zip -Algorithm SHA256
```

Extract the entire ZIP to a new writable folder and run `BlinkView\BlinkView.exe`. Press `F1` for help.
