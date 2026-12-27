# 閃視 BlinkView · Windows 高速看圖與 RAW 挑片

直接開資料夾，最多 **36 張照片**並排比較。放大檢查 RAW 對焦、評星，再回到多圖，剛才的位置和倍率都還在。免費開源、免安裝，免建圖庫、免訂閱。

**[試試看，這四張你會留哪張？](https://peterkuo.github.io/BlinkView/zh-TW/)** · [連拍挑片](https://peterkuo.github.io/BlinkView/zh-TW/photo-culling/) · [RAW 判焦](https://peterkuo.github.io/BlinkView/zh-TW/raw/) · [English](README.md)

<!-- portable:start -->

[![下載閃視 Windows 64 位元免安裝版 ZIP](docs/download-zh-TW.svg)](https://github.com/peterkuo/BlinkView/releases/download/v0.99.1472/BlinkView-v0.99.1472-win64-public-portable.zip)

**[v0.99.1472 公開測試版][release]** · Windows x64 · ZIP · 28.5 MiB · [SHA-256](https://github.com/peterkuo/BlinkView/releases/download/v0.99.1472/SHA256SUMS.txt)

[release]: https://github.com/peterkuo/BlinkView/releases/tag/v0.99.1472

<!-- portable:end -->

解壓縮整個 ZIP 到可寫入的資料夾，執行 `BlinkView\BlinkView.exe`。免安裝，內含六個官方外掛。

[下載指南][release] · [快捷鍵](docs/SHORTCUTS.md) · [官方外掛](BlinkView/PLUGINS.md) · [自己動手改](#自己動手改) · [開發故事](docs/STORY.zh-TW.md)

**都花錢買硬體了，看張照片還要等？** 按住 `→` 試試。你在看第 20 張，電腦就先準備第 21 張，順便留著剛才那張，免得你突然想回頭看。[翻圖的等待時間怎麼量？](https://peterkuo.github.io/BlinkView/zh-TW/benchmarks/)

## 閃視操作實錄

點預覽圖播放，每支不到 30 秒。實速錄製，繁中與英文字幕，無聲。

| [![紅鳥與黑鳥一起飛過](site/assets/demos/01-flight.webp)](https://peterkuo.github.io/BlinkView/demos/01-flight.mp4)<br>[▶ 高速連翻 · 0:16](https://peterkuo.github.io/BlinkView/demos/01-flight.mp4) | [![原尺寸查看貓頭鷹的眼睛](site/assets/demos/02-owl.webp)](https://peterkuo.github.io/BlinkView/demos/02-owl.mp4)<br>[▶ 從 36 格看單張 · 0:16](https://peterkuo.github.io/BlinkView/demos/02-owl.mp4) | [![兩張翠鳥照片並排](site/assets/demos/03-compare.webp)](https://peterkuo.github.io/BlinkView/demos/03-compare.mp4)<br>[▶ 固定照片比較 · 0:20](https://peterkuo.github.io/BlinkView/demos/03-compare.mp4) |
| :---: | :---: | :---: |
| [![David Revoy 的漫畫《Pepper&Carrot》](site/assets/demos/04-comic.webp)](https://peterkuo.github.io/BlinkView/demos/04-comic.mp4)<br>[▶ 漫畫連續捲動 · 0:26](https://peterkuo.github.io/BlinkView/demos/04-comic.mp4) | [![PDF 中的 Kingfisher 已標黃框](site/assets/demos/05-pdf.webp)](https://peterkuo.github.io/BlinkView/demos/05-pdf.mp4)<br>[▶ PDF 原文搜尋 · 0:21](https://peterkuo.github.io/BlinkView/demos/05-pdf.mp4) | [![Everything 找到四張翠鳥照片](site/assets/demos/06-everything.webp)](https://peterkuo.github.io/BlinkView/demos/06-everything.mp4)<br>[▶ Everything 開圖 · 0:21](https://peterkuo.github.io/BlinkView/demos/06-everything.mp4) |

[在官網看六支短片](https://peterkuo.github.io/BlinkView/zh-TW/#videos) · [錄影說明與素材來源](site/README.md#video-credits)

<details>
<summary>看四格挑片完整截圖</summary>

![四張臺灣風景照並排比較，左上角的照片有焦點框及勾選標記。](docs/preview.jpg)

</details>

## 鍵盤派，拿一組連拍試試

1. 開一張照片，按住 `←` 或 `→` 逐張看同資料夾的照片。按住 `Page Up` 或 `Page Down` 快速找位置，或用滾輪快速翻圖，載圖跟不上時可能跳過幾張。`X` 切換多圖排列，預設從單張按 `Shift+X` 直達 36 格。
2. 按 `Z` 單看焦點照片，`1` 看原尺寸，`A` 看全圖。再按 `Z` 回多圖，剛才的位置和倍率都還在。
3. `Shift+1`～`Shift+5` 評星，`Space` 勾選，`B` 集中看勾選的照片。星等和勾選分開。忘了按哪個就按 `F1`。

**幾千張裡只想看幾張？** 按 `Ctrl+L`，輸入 `(*.NEF OR *.CR3) AND NOT 測試`，只看這兩種 RAW，排除檔名含「測試」的照片。也能篩選完整路徑、用正規表示式，或依檔案大小、尺寸和相機型號寫公式。

<details>
<summary>兩張難分高下？固定一張，讓下一張來挑戰</summary>

- 「檢視 → 固定照片比較」用 `←` `→` 換候選，覺得這張更好就按 `↑`，讓它成為新基準。檢查本機 RAW 對焦時按 `1`，等兩邊都顯示「RAW · 完整解碼」再判斷。
- 多圖可同步放大、拖曳。按住 `Alt` 拖曳能單獨對齊一張。`I` 可比較拍攝設定，支援的 RAW 還能看感光元件直方圖。`U` 檢查顯示影像的亮暗，`G` 提示高對比邊緣，請放大確認合焦。
- 「排序／篩選」可把同名 RAW 和 JPEG 顯示成一張。勾選視窗可複製配對檔、將星等寫入支援的 RAW 旁檔。主畫面的單檔操作只處理目前這張。

</details>

## 有些小地方，用過才知道

- **常用密碼不用一直打。** 在「偏好設定 → 圖片格式與來源 → 檔案密碼管理」開啟自動嘗試，壓縮檔和 PDF 可共用常用密碼。
  - **私人或機密檔案請勿儲存密碼。** 解鎖時兩項都不勾選，輸入的密碼就只供本次程式使用。已存密碼由目前 Windows 帳戶加密保護，但同一帳戶下的其他程式仍可能讀取。
  - 每次開啟管理視窗都會遮住密碼。從 TXT 匯入後，原檔仍含明文密碼，請妥善保管或自行刪除。
- **漫畫看到一半，下次接著看。** 連續捲動能記住長圖看到哪一段。按 `Ctrl+W` 切換單張與連續捲動，保留寬度和位置。`J` 可跳頁、跳 PDF 書籤目錄或 EPUB 章節。「顯示選項 → 漫畫文字增清」提供 GPU **線條重建（超清）**，低解析度漫畫也能零錯字銳化氣泡字。
- **PDF 閱讀與輕量處理一次完成。** 簡轉繁後仍能 `Ctrl+F` 搜原文；支援全文複製、免金鑰 Google 網頁翻譯、自訂 RGB 配色並命名儲存（含 iPhone 黑底閱讀），也能直接標註 PDF、擷取頁面與另存無密碼副本。實心矩形下的文字和影像仍可讀取，請勿用於隱藏敏感資料。貼上的簽名圖沒有數位簽章效力。翻譯會將文字帶入瀏覽器網址，請避免送出私密內容。

<details>
<summary>還能開哪些書？顯示卡和記憶體怎麼用？</summary>

可直接開 ZIP、CBZ、CBR、CB7、CBT、CBC、多頁 TIFF、圖片 EPUB／KEPUB，以及部分未加密的純圖 MOBI／AZW3。雙頁閱讀可分別設定左右頁順序、消除中縫和橫圖獨佔一頁。

閃視會看你翻圖的方向、速度和解碼耗時調整預載。背景工作拖慢眼前操作時就減量。可設定每個視窗的圖片快取上限。多圖能重用記憶體裡的預覽，支援的硬體可用 GPU 繪製，也可選用閒置顯示記憶體保留近期看過的多圖頁。

閃視依照片與螢幕的 ICC 描述檔顯示色彩，支援 Display P3 廣色域。

</details>

## 用 AI 寫了一套沒用到 AI 的軟體

看圖不用 AI 帳號。**該燒的 Token，我替大家燒過了。** 臺灣製作，支援 18 種介面語言。

**我想讓機器等我。** 同樣的速度，少用點資源。同樣的硬體，讓我少等一點。

三個月來，我一行程式碼都沒看過。最燒 Token 的一句話倒是我親自打的。**「還能不能再快一點？」** [讀完整開發故事](docs/STORY.zh-TW.md)

閃視永久免費，不收贊助。喜歡就幫忙推廣、點個 Star，也歡迎逛逛[我的其他專案](https://github.com/peterkuo?tab=repositories)。

— **TaiOne**

## 開始使用前

需要 Windows x64 和 .NET Framework 4.8。測試版未簽章，請先核對[下載來源與 SHA-256][release]。初次試用檔案操作請用副本。

內附 **FlashRaw** 全顯卡 GPU／AVX2 RAW 加速（NVIDIA／AMD／Intel 免 CUDA）、NVIDIA nvJPEG 硬解，以及原生 BSD **libwebp**（靜態與動畫 WebP）與 **libavif + dav1d**（8/10/12-bit AVIF）開箱即用。

<details>
<summary>常看 iPhone 照片、用簡繁轉換或 RAW 顯影？看看要不要補裝元件</summary>

考量授權與再散布，GitHub 版未附 FFmpeg 和 Visual C++ 安裝程式。

- WebP 與 AVIF 皆已內建原生 BSD 解碼器開箱即用；JPEG XL 透過 Windows 11 WIC 或選用 FFmpeg 支援。部分 HEIC 需要 Microsoft Store 的 HEIF／HEVC 擴充或 FFmpeg（詳見偏好設定說明）。
- OpenCC 簡繁轉換與部分 RAW 顯影需要 Visual C++ x64。確認缺件時會保留原文或預覽，並提供[微軟官方下載](https://aka.ms/vc14/vc_redist.x64.exe)。安裝後請重開閃視。
- 在「偏好設定 → 外掛」管理[六個內附外掛](BlinkView/PLUGINS.md)。掃描頁沒有內建 OCR。

</details>

## 自己動手改

歡迎回報問題，維護隨緣。我可沒每一張顯卡、每一台相機。下載或使用卡關，把專案網址交給你的 AI，讓它順便挑挑我的 AI 的毛病。

想做自己的看圖軟體？底我打好了，算我幫你省了三個月。**接下來換你投 Token 啦。**

<details>
<summary>編譯、外掛範例與給 AI 的開發指引</summary>

下載[原始碼][release]，在 `BlinkView` 資料夾開啟命令提示字元。主程式與外掛使用 .NET Framework 編譯器，免裝 Visual Studio，也不用還原 NuGet 套件。

```bat
Build.cmd
BuildPlugins.cmd
```

原始碼包不附 NVIDIA 專有的 CUDA Runtime 和 nvJPEG DLL。初次建置會向 NVIDIA 下載並核對雜湊。重建原生 RAW 元件和直方圖工具另需編譯工具，詳見[離線建置與 RAW 重建說明](docs/RAW-PUBLIC-BUILD.md)。

想做自己的外掛，請看 [SDK 範例](plugin-sdk/examples)、[開發指南](docs/PLUGIN-DEVELOPMENT.md)及[給 AI 的外掛開發指引](docs/PLUGIN-DEVELOPMENT-AI.md)。

</details>

## 授權與商標聲明

Copyright © 2026 **TaiOne**。本專案自有程式碼與建置腳本採 [MIT 授權](LICENSE)，第三方元件依[各自授權](BlinkView/THIRD-PARTY.md)散布。

「閃視」與「BlinkView」的品牌名稱、原始 Logo 和應用程式圖示由 TaiOne 保留權利。散布衍生版本或第三方重新打包的版本時，請使用可清楚區別的名稱與獨立圖稿。若要沿用原品牌或使用易混淆的識別，須先取得書面許可。在符合第三方條款的前提下，歡迎完整分享保留聲明的官方版本，也可以如實標註來源與連結。

品牌圖稿存放於 `BlinkView/Assets/Branding`。編譯時可將 `Assets/Branding/BlinkView.ico` 換成自己的圖示，或移除圖示再編譯。發行修改版時，也請更換程式顯示名稱與發行資訊。
