# BlinkView SDK v1 接口參考

目標環境為 BlinkView 0.99.1367 起、Windows x64、.NET Framework 4.8、C# 5。以 SDK 內的 `examples` 為起點，執行 `Build-Plugin.ps1 -Project <來源目錄> -OutputDirectory <發行目錄>`。輸出只有外掛目錄。所有 ABI 參數型別都來自 Framework 或 WPF，方法須為 public static，請給每個入口唯一的方法名稱。可獨立交付詞庫、模型和 x64 相依 DLL，從自己的 assembly 所在位置尋找資料。

## 套件與入口

```json
{
  "api": 1,
  "id": "my-dictionary",
  "name": "我的字典",
  "description": "在 PDF 選取文字後按右鍵查詞，可選目標語言。",
  "entries": [
    { "kind": "selection", "key": "lookup", "type": "MyCompany.Dictionary",
      "label": "字典查詢", "target": "zh-TW;en" }
  ]
}
```

安裝位置為 `plugins/<id>/plugin.json` 和 `plugins/<id>/<id>.dll`。ID 和套件內唯一的 key 可使用小寫英數、連字號，首字元為英數，最長 64 字元。manifest 為 UTF-8 JSON，上限 64 KiB。`type` 是完整類別名稱，`label` 省略時沿用套件名稱。`option` 是傳入該 entry 的整數，預設 0。相同函式可用不同 key / option 註冊多項。自己的 ID 應避開六個舊版官方 ID。套件與 entry 的穩定識別為 `id/key`。

| kind | 必要靜態方法 | 資料與生命週期 |
| --- | --- | --- |
| selection | `string BuildWebUrl(string target, string text)` | 點選才呼叫，回傳絕對 HTTP(S) 網址。初始目標語言以分號分隔，省略時跟隨介面語言。長文字先複製，再傳 null 要求空白查詢頁。只建構 URL，網路動作由使用者點選觸發。 |
| text | `string ConvertPage(int option, string text, CancellationToken token)` | 背景執行。傳入以 LF 分隔的段落，保留段落數及每段 UTF-16 長度，以便沿用原有字位。無法排版會退回原文。對不適用文字直接回傳原輸入。 |
| palette | `Action<byte[]> Create(int option, int ink, int paper)` | 回傳可重複、跨執行緒呼叫的像素處理函式，就地修改 BGRA 緩衝，保留 alpha。第三方命名預設從 option 取得配色，ink 和 paper 的預設值為 0。 |
| font | `string[] FamilyNames()` | 在選字體時提供 Windows 可解析的字族名稱。宿主會去重，保存選取的字族名稱，負責排版與畫面更新。 |
| info | `Dictionary<string,string> Read(string path, CancellationToken token)` | 背景按需讀取。封存檔成員的實體路徑在呼叫結束前有效。省略缺值。相同欄位使用穩定鍵，宿主在該 entry 的範圍內比較基準。 |
| image | `BitmapSource RenderAdvanced(BitmapSource source, Int32Rect output, Int32Rect selection, int[] levels, double dx, double dy, CancellationToken token)` | 來源像素座標，回傳尺寸剛好等於 output 的凍結點陣圖；另存整圖時，選區外需保留原像素。`sliders` 可宣告最多 8 個名稱，依序讀取 levels，初始 0、範圍 0–100。一般第三方工具的 dx、dy 為 0。 |

只提供配色或字族時可以省略 `type`。在 palette entry 填 `"ink":"#CCCCCC","paper":"#000000"`，或在 font entry 填 `"families":["Arial","Microsoft JhengHei"]`。若套件全部採用這兩種宣告，只需分發 plugin.json。

## 行為與失敗處理

- 在背景進行文字轉換、讀取相片和處理圖片時定期呼叫 `token.ThrowIfCancellationRequested()`。同一供應者可能同時處理目前頁與預載頁，請避免以全域變數保存目前頁、輸出陣列或取消狀態。
- DLL 載入後正常保留到程序結束。偏好設定沿用 `BlinkView.plugins.ini` 中的停用 ID；新的目標語言與文字規則以 entry 的穩定識別保存。失效的 manifest 會留下 Plugin 日誌，其他套件繼續探索。
- 字串轉換只影響可安全重畫的文字。PDF 原始搜尋、檔案內容及圖片不因套件改寫。圖片處理使用宿主原有的預覽、裁切與安全另存流程。
- 六個舊 ID 保留其原有預設值、選單與進階控制。無 manifest 時仍可依 `plugin.txt` 首行 `BlinkView plugin 1` 綁定舊入口。舊版主程式只認識已登記的六個 ID。
- 驗收請用全新解壓的 BlinkView。先計算 EXE 的 SHA-256，再用 SDK 編譯自己的套件、重新啟動、操作正常入口、停用後再重啟，最後核對同一 EXE 的 SHA-256。若需要新的 kind，先定義其觸發時機、輸入、輸出和取消行為，再擴充 SDK。

使用步驟見 [開發者入門](PLUGIN-DEVELOPMENT.md)。

### 1447 選用的 RAW 手動讀取

SDK v1 的附加 `info` 項目可指定 `"target":"raw-manual"` 和 `label`。保留原有自動 EXIF 入口，手動項目另外使用 `public static Dictionary<string,string> ManualRead(string path, CancellationToken token)`。只在 RAW 檔案的 I → 相片資訊按下按鈕後，才於背景呼叫。這些欄位不加入拍攝設定的基準比較。封存成員的路徑限呼叫期間使用，取消時結束自己的工作。請勿為手動項目另加 `Read`，以免舊宿主把昂貴的工作納入一般讀取。參考 `photo-info` 的 `SensorHistogram` 和 `tools/Culling1447/Sensor.cpp`。
