# BlinkView 閃視 0.99.1459 · Public Beta

Windows x64 · .NET Framework 4.8 · 18 languages · Portable

**[Download Portable / 下載免安裝版](https://github.com/peterkuo/BlinkView/releases/download/v0.99.1459/BlinkView-v0.99.1459-win64-public-portable.zip)** · [SHA-256](https://github.com/peterkuo/BlinkView/releases/download/v0.99.1459/SHA256SUMS.txt)

## What's new since 0.99.1456 / 自 0.99.1456 以來的新增與強化

### Universal GPU RAW acceleration via FlashRaw (NVIDIA / AMD / Intel) / 內建 FlashRaw 全顯卡 RAW 加速
- Bundled **FlashRaw 0.7.1** (`native/flashraw/bv_flashraw.dll`, MIT / Apache-2.0, `wgpu` Vulkan/DX12 + runtime SIMD) in an isolated `--raw-flashraw` worker process, accelerating multi-brand Bayer and Fujifilm X-Trans RAW development by **2–6×** without requiring CUDA.
- Automatically falls back to **LibRaw** on any unsupported file or error, with a toggle in **Preferences → Performance**.
- RAW files with missing or tiny (`< 1024 px`) embedded JPEG previews now automatically use FlashRaw `HalfSize` preview instead of failing or showing a blurry thumbnail (normal embedded JPEG culling speed is unchanged).
- 內建 **FlashRaw 0.7.1**（MIT／Apache-2.0，`wgpu` Vulkan／DX12 + 執行期 SIMD）於獨立子程序，免 CUDA、NVIDIA／AMD／Intel 全顯卡皆可享 2–6× 多廠牌與富士 X-Trans RAW 加速；失敗自動回退 LibRaw，偏好設定可自由切換。無預覽或超小縮圖 RAW 自動改用 `HalfSize` 補位。

### Built-in BSD `libwebp` for static & animated WebP / 內建 BSD `libwebp` 靜態與動畫 WebP
- Bundled a self-contained 316 KB **libwebp 1.6.0** decoder/demuxer (`native/bv_webp.dll`, BSD 3-Clause): static and animated WebP now work out of the box even on Windows systems without WebP WIC or FFmpeg.
- Animated WebP playback now uses spec-compliant `WebPAnimDecoder` and properly preserves EXIF orientation (fixing rotated animated WebPs snapping back unrotated on playback).
- 內建 316 KB BSD 3-Clause `libwebp 1.6.0`：即使系統未安裝 Windows WebP 擴充與 FFmpeg 也能直接開啟靜態與動畫 WebP，並修正旋轉後動畫 WebP 播放彈回原方向的問題。

### Detail View 9.9× speedup + Natural Deblur / 細節檢視 9.9 倍多核加速與自然去模糊
- Parallelized `detail-view.dll` with `/unsafe+` pointers, `Parallel.For`, and whole-tile RL deconvolution — cutting 1080p denoise + RL defocus time by **9.9×** (`2,454 ms → 248 ms`) with bit-exact compatibility.
- Added **Natural deblur (Gaussian RL + ghost-free motion)** in the Deblur section, reducing focus ringing and motion-blur ghosting compared to linear Wiener.
- 細節檢視外掛啟用 `/unsafe+` 多核心並行與視口整塊運算，1080p 去雜訊＋失焦反卷積加速 **9.9 倍**；新增**自然去模糊（高斯反卷積＋無鬼影手震）**，大幅降低邊緣振鈴與黑白鬼影。

### HEIC / AVIF robustness fixes / HEIC／AVIF 穩健性修正
- Eliminated wasted 64 MiB double-reads for AVIF when FFmpeg is absent and added clear Microsoft Store **AV1 Video Extension** prompts (including disguised `.jpg` HEIC/AVIF files).
- Properly routes `clap`-cropped HEIC/AVIF and 10/12-bit or non-4:2:0 AVIF to WIC to preserve crop and color range/matrix accuracy.
- 消除無 FFmpeg 時開啟 AVIF 的重複讀檔並補上 **AV1 Video Extension** 缺件提示；含 `clap` 裁切盒與 10/12-bit 非 4:2:0 AVIF 自動導向 WIC 維持正確裁切與色彩。

## Download / 下載

Open **Releases → 0.99.1459 → Assets** on the project page. To use BlinkView, choose the **Portable** ZIP.

| File / 檔案 | Purpose / 用途 |
| --- | --- |
| **`BlinkView-v0.99.1459-win64-public-portable.zip`** | Run BlinkView / 免安裝看圖軟體 |
| `SHA256SUMS.txt` | Check your download / 核對下載檔案 |
| `BlinkView-v0.99.1459-source.zip` | Build the viewer and plug-ins / 主程式與外掛原始碼、建置腳本 |
| `BlinkView-plugin-sdk-v1.zip` | Create a plug-in with three examples / 外掛開發工具及三個範例 |

## Check and run / 核對與啟動

```powershell
Get-FileHash .\BlinkView-v0.99.1459-win64-public-portable.zip -Algorithm SHA256
```

Extract the entire ZIP to a new writable folder and run `BlinkView\BlinkView.exe`. Press `F1` for help.
