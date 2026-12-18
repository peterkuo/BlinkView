# BlinkView · 閃視

<!-- portable:start -->

[![Download BlinkView for Windows x64 (Portable ZIP)](docs/download-en.svg)](https://github.com/peterkuo/BlinkView/releases/download/v0.99.1448/BlinkView-v0.99.1448-win64-public-portable.zip)

**[v0.99.1448 Public Beta][release]** · Windows x64 · ZIP · 22.0 MiB · [SHA-256](https://github.com/peterkuo/BlinkView/releases/download/v0.99.1448/SHA256SUMS.txt)

[release]: https://github.com/peterkuo/BlinkView/releases/tag/v0.99.1448

<!-- portable:end -->

Extract the entire ZIP to a writable folder and run `BlinkView\BlinkView.exe`. No installation required. All six official plug-ins are included.

**You paid for the hardware. Use it.**

BlinkView is a portable Windows image viewer. Compare up to **36 photos** at a time, inspect a RAW file at full resolution, or scroll through a comic or PDF. While you look at one image, BlinkView gets the next ones ready.

[繁體中文](README.zh-TW.md) · [Download guide][release] · [Plug-ins](BlinkView/PLUGINS.md) · [Build your own](#build-your-own)

18 languages · Free and open source · Made in Taiwan

![Four Taiwan landscapes in a grid. The photo in the upper left has focus and is marked as a pick.](docs/preview.jpg)

*Grid example. Press `Z` to inspect the selected photo and return to the same spot.*

## Why I built BlinkView

I paid for a fast CPU, a powerful GPU, plenty of RAM and an SSD. Then I'd sit there pressing the right arrow, watching the machine wait for me to ask for the next photo before it started working on it.

**Why the hell am I still waiting for a picture?**

I caught myself making the same mistake while building BlinkView. A cache limit I'd put in the code threw away pages I'd just read, even with memory to spare. One step back and I was waiting for the same page to render again.

If I've already flipped through twenty shots in order, there's a pretty good chance I'll want number twenty-one. Use the spare time to get it ready. If I turn around, keep the shots I just saw close by. And when another app needs the memory, give some back.

That's the idea behind BlinkView. **The computer should be waiting for me.**

## Try it on a burst of photos

1. Open one shot to browse its folder. Press `X` to cycle through grid layouts. Zoom and drag the whole grid together, or hold `Alt` and drag to align just one shot.
2. Press `Z` to inspect the focused shot. On a local RAW file, press `1` for full-resolution development. The camera preview stays visible while you wait. Press `Z` again to return to your spot in the grid.
3. Down to two favorites? Choose **View → Pin photo for comparison**. Use `←` and `→` to change the challenger. If it wins, press `↑` to keep it as your new reference and move on. For RAW focus checks, press `1` and wait for both sides to say **RAW · Full decode**.
4. Back in the viewer, rate photos with `Shift+1` through `Shift+5`. Press `Space` to pick a photo and `B` to review the batch. Ratings and picks are independent.

Shoot RAW + JPEG? **Sort / Filter** can show a matching pair as one shot. The picks window has separate commands to copy pairs and write ratings to supported RAW sidecars. Regular file actions still affect a single file.

## How it uses your hardware

| When you… | BlinkView… |
| --- | --- |
| Flip through a folder | Uses recent direction, pace and decoding time to decide how far ahead to load. |
| Zoom or pan a grid | Reuses in-memory previews. On supported hardware it can draw the grid on the GPU and optionally keep recently viewed grids in VRAM. |
| Open a JPEG | Can decode supported images on an NVIDIA GPU. CPU decoding is available too. |
| Switch to another demanding app | Reduces background work and trims the cache under memory pressure. You can also set a per-window image cache limit. |

The image on screen gets priority. If preloading starts getting in the way, BlinkView backs off.

## Photos, comics and PDFs

- **Check exposure.** Press `I` to compare shooting settings across photos or request a sensor histogram for a supported RAW file. BlinkView uses photo and display ICC profiles, including Display P3 on a profiled wide-gamut display.
- **Read across pages.** Press `Ctrl+W` to switch between single-page and continuous reading without losing your width or position. Press `J` to jump to a page or a mapped EPUB chapter. Two-page mode lets you set reading direction, remove the center gap and show wide pages on their own.
- **Find a passage.** In a PDF with a text layer, `Ctrl+F` searches the original text even when a plug-in changes the displayed script. Select text to copy it or right-click to send it to Google Translate. Under **View options**, choose reading colors, fonts and text conversion.

Open ZIP, CBZ, CBR, CB7, CBT, CBC, multipage TIFF and image-based EPUB or KEPUB. BlinkView can also read supported image-only MOBI and AZW3 books without DRM. Press `F1` in the viewer for controls.

## Before you start

Requires Windows x64 and .NET Framework 4.8. This beta is unsigned. Check the [download and checksum instructions][release] and try file operations on copies first.

- **GPU acceleration.** Portable includes NVIDIA acceleration for supported JPEG and RAW files. CPU decoding is available on other systems.
- **Optional components.** Some HEIC and AVIF photos need extra codecs. WebP requires a Windows WebP decoder or FFmpeg. Portable excludes FFmpeg and the Visual C++ installer. OpenCC Chinese conversion and some RAW development paths use Microsoft Visual C++ x64. If BlinkView confirms it is missing, you can keep the original PDF text or RAW preview and [get the runtime from Microsoft](https://aka.ms/vc14/vc_redist.x64.exe). Restart BlinkView after installing it.
- **Plug-ins.** Manage the [six included plug-ins](BlinkView/PLUGINS.md) under **Preferences → Plug-ins**. The Google Translate command puts the selection in a browser URL. Avoid sending private text. Scans without a text layer have no built-in OCR.

## Build your own

From the [source package][release], open a Command Prompt in the `BlinkView` folder. The viewer and plug-ins use the .NET Framework compiler. No Visual Studio or NuGet restore is required.

```bat
Build.cmd
BuildPlugins.cmd
```

The first build downloads CUDA Runtime and nvJPEG from NVIDIA and verifies their hashes. The source package excludes these two proprietary DLLs. See [offline setup and native RAW build instructions](docs/RAW-PUBLIC-BUILD.md) for the separate tools needed to rebuild native components and the sensor histogram helper.

For a plug-in of your own, start with the [SDK examples](plugin-sdk/examples), [developer walkthrough](docs/PLUGIN-DEVELOPMENT.md) and [AI development guide](docs/PLUGIN-DEVELOPMENT-AI.md).

## Made in Taiwan

BlinkView is free, open source and accepts no donations. If it helps you out, I hope it makes you like Taiwan just a little bit more.

This is my small gift to the world. If you'd like to give something back, pass a little kindness on to someone else.

— **TaiOne**

## License and trademark

Copyright © 2026 **TaiOne**. BlinkView's first-party source code and build scripts are available under the [MIT License](LICENSE). Third-party components follow [their own licenses](BlinkView/THIRD-PARTY.md).

TaiOne reserves all rights in the BlinkView and 閃視 branding and the original logo and application icon. The original artwork is proprietary and is kept under `BlinkView/Assets/Branding` in the source tree. When distributing a modified build or a repackaged edition, use a distinct name and independent artwork unless TaiOne gives prior written permission. Subject to third-party terms, you may share unmodified official releases with their notices intact and identify or link to BlinkView without implying endorsement.

The build accepts a replacement `Assets/Branding/BlinkView.ico` in the build directory and also works without that file.
