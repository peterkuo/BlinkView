# 閃視 BlinkView

<!-- portable:start -->

[![下載閃視 Windows 64 位元免安裝版 ZIP](docs/download-zh-TW.svg)](https://github.com/peterkuo/BlinkView/releases/download/v0.99.1448/BlinkView-v0.99.1448-win64-public-portable.zip)

**[v0.99.1448 公開測試版][release]** · Windows x64 · ZIP · 22.0 MiB · [SHA-256](https://github.com/peterkuo/BlinkView/releases/download/v0.99.1448/SHA256SUMS.txt)

[release]: https://github.com/peterkuo/BlinkView/releases/tag/v0.99.1448

<!-- portable:end -->

將整個 ZIP 解壓縮到可寫入的資料夾，執行 `BlinkView\BlinkView.exe` 即可。內含六個官方外掛。

**硬體都花錢買了，就讓它發揮實力。**

閃視是 Windows 免安裝看圖軟體。一次最多比較 **36 張照片**，能用 RAW 原尺寸判焦，也能連續捲動讀漫畫和 PDF。你在看這張時，閃視就先準備後面幾張。

[English](README.md) · [下載指南][release] · [快捷鍵](docs/SHORTCUTS.md) · [官方外掛](BlinkView/PLUGINS.md)

18 種語言 · 免費開源 · 臺灣製作

![四張臺灣風景照並排比較，左上角的照片有焦點框及勾選標記。](docs/preview.jpg)

*多圖挑片示意。按 `Z` 檢視焦點照片，再按一次就能回到原位。*

## 為什麼我要寫閃視？

**老子花了那麼多錢買電腦，看張照片還要等？**

CPU、顯示卡、記憶體、高速 SSD，該買的都買了。結果我按下右方向鍵，照片沒出來。看了一眼工作管理員，CPU 和 GPU 還很閒，記憶體也空著一大截。

我最不甘心的，就是硬體明明還有餘裕，軟體卻先替它畫了一條線。

這件事連我自己寫閃視時也犯過。明明還有記憶體可用，卻因為程式裡寫死的上限，把剛看過的畫面丟了。往回翻一頁，又得算一次。

如果我已經一路看了二十張，趁我還在看第二十張的時候，先把第二十一張準備好，這要求很過分嗎？

**我希望按下下一張的時候，電腦已經在等我了。**

## 拿一組連拍試試看

1. 開一張照片，就能翻同資料夾的其他照片。按 `X` 切換多圖排列。整組一起放大、拖曳，按住 `Alt` 拖曳能單獨對齊其中一張。
2. 按 `Z` 看焦點照片。本機 RAW 按 `1` 顯影到原尺寸，等待時仍看得到相機預覽。再按 `Z` 回多圖，剛才的位置和倍率都還在。
3. 兩張難分高下？用「檢視 → 固定照片比較」，按 `←`、`→` 換候選。覺得候選更好，就按 `↑` 讓它成為新基準，再比下一張。檢查 RAW 對焦時，按 `1` 後等兩邊都顯示「RAW · 完整解碼」再判斷。
4. 回到主畫面，按 `Shift+1`～`Shift+5` 評星。按 `Space` 勾選要一起處理的照片，按 `B` 集中檢視。星等和勾選彼此獨立。

同時拍 RAW 和 JPEG？在「排序／篩選」可以把同名配對顯示成一張。勾選視窗能複製配對檔案，也能把星等寫到支援的 RAW 旁檔。主畫面的單檔操作仍只處理一個檔案。

## 哪些等待可以省下來？

| 你在做什麼 | 閃視怎麼準備 |
| --- | --- |
| 一路往前翻 | 參考近期翻圖方向、速度與解碼耗時，調整預載距離。 |
| 回頭比較、放大多圖 | 重用記憶體裡的預覽圖。硬體支援時可用 GPU 繪製多圖，也可選用閒置顯示記憶體保留近期看過的多圖頁。 |
| 開啟 JPEG | 支援的 NVIDIA 顯示卡可以協助解碼，其他情況也有 CPU 解碼。 |
| 同時開了其他吃資源的程式 | 系統記憶體吃緊時縮減快取。也可以自己設定每個視窗的圖片快取上限。 |

眼前這張最重要。背景預載拖慢操作時，就讓背景工作退讓。

## 照片、漫畫和 PDF

- **檢查曝光**　按 `I` 比較前後照片的拍攝設定，支援的 RAW 還能讀取感光元件直方圖。閃視依照片與螢幕的 ICC 描述檔顯示色彩，支援 Display P3 廣色域。
- **跨頁閱讀**　按 `Ctrl+W` 切換單張與連續捲動，保留閱讀寬度和位置。按 `J` 跳頁，EPUB 有對應頁碼時也能跳章節。雙頁閱讀能分別設定左右頁順序、消除中縫和橫圖獨佔一頁。
- **找一段文字**　PDF 有文字層時，按 `Ctrl+F` 搜尋原文，換了簡繁顯示也一樣。選字後能複製，或按右鍵送到 Google 翻譯網頁。右上「顯示選項」可換配色、字體和文字轉換方式。

可直接開啟 ZIP、CBZ、CBR、CB7、CBT、CBC、多頁 TIFF、圖片型 EPUB 和 KEPUB，也支援部分未加密的純圖 MOBI、AZW3。程式內按 `F1` 就有操作說明。

## 開始使用前

需要 Windows x64 與 .NET Framework 4.8。測試版未簽章，請先查看[下載與雜湊核對方式][release]。初次試用檔案操作時，請先用副本。

- **顯示卡加速**　Portable 已附 NVIDIA 加速元件，可用於支援的 JPEG 和 RAW。其他電腦仍可用 CPU 解碼。
- **選用元件**　部分 HEIC、AVIF 照片需要額外解碼器。WebP 需要 Windows WebP 解碼器或 FFmpeg。Portable 未附 FFmpeg 或 Visual C++ 安裝程式。OpenCC 簡繁轉換與部分 RAW 顯影會用到 Microsoft Visual C++ x64。確認缺件時，閃視會保留 PDF 原文或 RAW 預覽並提供[微軟官方下載](https://aka.ms/vc14/vc_redist.x64.exe)。安裝後請重開閃視。
- **外掛**　到「偏好設定 → 外掛」管理[六個內附外掛](BlinkView/PLUGINS.md)。點選 Google 翻譯指令時，選取的文字會放進瀏覽器網址，請避免傳送私密內容。掃描頁沒有內建 OCR。

## 自己動手改

下載[原始碼][release]，在 `BlinkView` 資料夾開啟命令提示字元。主程式與外掛使用 .NET Framework 編譯器，免裝 Visual Studio，也不用還原 NuGet 套件。

```bat
Build.cmd
BuildPlugins.cmd
```

原始碼包不附 NVIDIA 專有的 CUDA Runtime 和 nvJPEG DLL。初次建置會向 NVIDIA 下載並核對雜湊。重建原生 RAW 元件和直方圖工具另需編譯工具，詳見[離線建置與 RAW 重建說明](docs/RAW-PUBLIC-BUILD.md)。

想做自己的外掛，可以從 [SDK 範例](plugin-sdk/examples)和[開發指南](docs/PLUGIN-DEVELOPMENT.md)開始。也可以把 [AI 開發指引](docs/PLUGIN-DEVELOPMENT-AI.md)交給你的 AI 程式助理。

## Made in Taiwan

閃視永久免費、開放原始碼，不收贊助。如果閃視幫上了你的忙，希望你能因此喜歡臺灣多那麼一點。

這是我送給世界的一份小小禮物。如果你真的想回饋，就心存善念，隨心順手讓這個世界更美好吧。

— **TaiOne**

## 授權與商標聲明

Copyright © 2026 **TaiOne**。本專案自有程式碼與建置腳本採 [MIT 授權](LICENSE)，第三方元件依[各自授權](BlinkView/THIRD-PARTY.md)散布。

「閃視」與「BlinkView」的品牌名稱、原始 Logo 和應用程式圖示由 TaiOne 保留權利。散布衍生版本或第三方重新打包的版本時，請使用可清楚區別的名稱與獨立圖稿。若要沿用原品牌或使用易混淆的識別，須先取得書面許可。在符合第三方條款的前提下，歡迎完整分享保留聲明的官方版本，也可以如實標註來源與連結。

品牌圖稿存放於 `BlinkView/Assets/Branding`。編譯時可將 `Assets/Branding/BlinkView.ico` 換成自己的圖示，或移除圖示再編譯。發行修改版時，也請更換程式顯示名稱與發行資訊。
