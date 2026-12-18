# 用公開 SDK 寫 BlinkView 外掛

適用於 Windows x64 的 BlinkView 0.99.1367 起。解壓 `BlinkView-plugin-sdk-v1.zip`，裡面有編譯腳本、三個完整專案、接口規格和授權。只需 Windows 的 .NET Framework 4.8 與 PowerShell。

## 十分鐘做一個右鍵查詞外掛

1. 複製 SDK 裡的 `examples/sample-lookup` 到自己的工作目錄。將 `plugin.json` 的 `id` 改成自己的套件 ID，例如 `my-dictionary`，並填入顯示名稱及用途。
2. 在 `Provider.cs` 修改 `BuildWebUrl` 的網址。參數依序是使用者指定的目標語言和選取文字。請分別編碼每個查詢參數。範例使用 Wiktionary，預設提供英文與法文。
3. 在 SDK 目錄執行以下指令。以下範例假設專案放在 `C:\dev\my-dictionary`，測試用 BlinkView 放在 `C:\Apps\BlinkView`。

```powershell
.\Build-Plugin.ps1 -Project C:\dev\my-dictionary -OutputDirectory C:\Apps\BlinkView
```

4. 重新啟動 BlinkView。在「偏好設定 → 外掛」找到自己的卡片，可以啟停及調整目標語言順序。在文字 PDF 選字後按右鍵，點該語言就會開啟網頁。單張和連續捲動都可使用。
5. 發給其他人時，把輸出中的 `plugins/my-dictionary` 連同前面的 `plugins` 目錄打包。對方解壓到 EXE 旁，重新開啟即可。卸除時移走這個套件目錄。

## 可以接到哪些地方

| 在哪裡使用 | 在 manifest 登記 | 外掛作者提供 |
| --- | --- | --- |
| PDF 選字右鍵 | `selection` | 選取文字與目標語言對應的網址。偏好設定、排序、右鍵項目及瀏覽器啟動由 BlinkView 處理。 |
| 顯示選項 → PDF 文字處理 | `text` | 可保留字位與段落的轉換規則。顯示文字連動選字、複製及資訊窗，全文搜尋使用原文。 |
| 顯示選項 → PDF 閱讀配色 | `palette` | 套用於頁面像素的配色函式。可用多個 entry 提供多種配色。 |
| 顯示選項 → PDF 閱讀字體 | `font` | 系統可用字族的名稱。多個供應者的清單會合併去重。 |
| I → 相片資訊 | `info` | 用欄位名稱和值回報中繼資料。展開才讀，固定基準後翻圖可比對差異。 |
| 單張圖片 → 顯示選項 | `image` | 處理指定像素區域的函式。可宣告強度滑桿，共用框選、原圖比較及另存副本。 |

`examples/sample-spelling` 將 `Alpha` 顯示成 `Bravo`。`examples/sample-bytes` 顯示照片檔案的位元組數。前者也示範只用 JSON 提供字族與夜間配色，後者另有可調亮度的紅色色版工具。三個專案合計涵蓋六種入口，使用同一個編譯指令。開發新的演算法可以沿用這六種入口。需要新增一種操作時機，例如音訊播放事件，要由主程式新增對應接口。

## 安裝與相容性

同一套件可登記多個 entry。更新套件時保留 ID 與 entry key，讓停用狀態、目標語言及預設文字規則能接續使用。既有的六份官方外掛也可以繼續用只有 `plugin.txt` 的舊包。安裝及更新應先關閉使用該 DLL 的 BlinkView 視窗。

外掛是受信任的程序內 .NET 程式碼，具有與 BlinkView 相同的使用者權限。請安裝來源可信的 DLL。編譯器會核對入口簽章。若卡片未出現，先核對目錄名稱、DLL 名稱、manifest 版本與 ID，再查 BlinkView 的 Plugin 日誌。

完整方法簽章及執行緒規約見 [SDK v1 接口參考](PLUGIN-DEVELOPMENT-AI.md)。

### 1447 選用的 RAW 手動讀取

SDK v1 的附加 `info` 項目可指定 `"target":"raw-manual"` 和 `label`。保留原有自動 EXIF 入口，手動項目另外使用 `public static Dictionary<string,string> ManualRead(string path, CancellationToken token)`。只在 RAW 檔案的 I → 相片資訊按下按鈕後，才於背景呼叫。這些欄位不加入拍攝設定的基準比較。封存成員的路徑限呼叫期間使用，取消時結束自己的工作。請勿為手動項目另加 `Read`，以免舊宿主把昂貴的工作納入一般讀取。參考 `photo-info` 的 `SensorHistogram` 和 `tools/Culling1447/Sensor.cpp`。
