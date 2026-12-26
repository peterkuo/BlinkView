# BlinkView 閃視 0.99.1466 · Public Beta

Windows x64 · .NET Framework 4.8 · 18 languages · Portable

**[Download Portable / 下載免安裝版](https://github.com/peterkuo/BlinkView/releases/download/v0.99.1466/BlinkView-v0.99.1466-win64-public-portable.zip)** · [SHA-256](https://github.com/peterkuo/BlinkView/releases/download/v0.99.1466/SHA256SUMS.txt)

## What's new since 0.99.1465 / 自 0.99.1465 以來的漫畫與電子書文字增清升級

This release upgrades the GPU comic-text enhancement pipeline with zero external dependencies, zero extra RAM overhead, and zero OCR typo risk:

### 1. Upgraded `ComicDetail` shader (styles 1 & 2) / 升級既有多尺度細字強化著色器
- **White-bubble JPEG de-ringing**: Smoothly pulls mild gray JPEG mosquito noise (`0.82–0.985` luminance) inside white speech bubbles back to clean paper white without eroding thin strokes or screentones.
- **Colored-bubble & dark-background white-text support**: Relaxed the dark-text darkening gate for tinted speech bubbles and added a bright-stroke lift path for white text on dark narration boxes, while preserving `crossed`/`periodic` halftone screentone protection.
- 新增白底對話框 JPEG 去蚊噪清理，並擴充彩底氣泡深色字加深與黑底白字／暗色旁白框提亮路徑，完整保留網點保護不生摩爾紋。

### 2. New `線條重建（超清）` (`ComicRebuild`) GPU shader (style 3) / 全新「線條重建（超清）」GPU 著色器
- **Sobel-guided line reconstruction (`ps_3_0`, MIT)**: Combines Sobel gradient tangent smoothing (anti-aliasing jagged edges), normal-direction morphological stroke thinning/reconstruction (de-blurring bloated low-res strokes), 3×3 extrema clamping (zero ringing halos), white-bubble de-ringing, and halftone protection.
- **Available across all 18 languages**: Selectable under **Comic / Manga → Text Enhancement → Line Rebuild (Ultra Clear)** (`線條重建（超清）`).
- 基於 Sobel 梯度切線平滑與法線形態學收細重建筆畫，3×3 極值夾限零光暈；零外部相依、零額外記憶體與零 OCR 錯字風險，18 語系同步上線。

## Download / 下載

Open **Releases → 0.99.1466 → Assets** on the project page. To use BlinkView, choose the **Portable** ZIP.

| File / 檔案 | Purpose / 用途 |
| --- | --- |
| **`BlinkView-v0.99.1466-win64-public-portable.zip`** | Run BlinkView / 免安裝看圖軟體 |
| `SHA256SUMS.txt` | Check your download / 核對下載檔案 |
| `BlinkView-v0.99.1466-source.zip` | Build the viewer and plug-ins / 主程式與外掛原始碼、建置腳本 |
| `BlinkView-plugin-sdk-v1.zip` | Create a plug-in with three examples / 外掛開發工具及三個範例 |

## Check and run / 核對與啟動

```powershell
Get-FileHash .\BlinkView-v0.99.1466-win64-public-portable.zip -Algorithm SHA256
```

Extract the entire ZIP to a new writable folder and run `BlinkView\BlinkView.exe`. Press `F1` for help.
