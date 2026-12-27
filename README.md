# BlinkView · Fast Windows image viewer & RAW photo culling

Open a folder and compare up to **36 photos** side by side. Inspect RAW focus, rate a burst and jump back to the same spot in the grid. Free, open source and portable. No catalog import or subscription.

**[Try the photo demo](https://peterkuo.github.io/BlinkView/)** · [Culling guide](https://peterkuo.github.io/BlinkView/photo-culling/) · [Checking RAW focus](https://peterkuo.github.io/BlinkView/raw/) · [繁體中文](README.zh-TW.md)

<!-- portable:start -->

[![Download BlinkView for Windows x64 (Portable ZIP)](docs/download-en.svg)](https://github.com/peterkuo/BlinkView/releases/download/v0.99.1472/BlinkView-v0.99.1472-win64-public-portable.zip)

**[v0.99.1472 Public Beta][release]** · Windows x64 · ZIP · 28.5 MiB · [SHA-256](https://github.com/peterkuo/BlinkView/releases/download/v0.99.1472/SHA256SUMS.txt)

[release]: https://github.com/peterkuo/BlinkView/releases/tag/v0.99.1472

<!-- portable:end -->

Extract the entire ZIP to a writable folder and run `BlinkView\BlinkView.exe`. No installation required. All six official plug-ins are included.

[Download guide][release] · [Shortcuts (中文)](docs/SHORTCUTS.md) · [Plug-ins](BlinkView/PLUGINS.md) · [Build your own](#build-your-own) · [The story](docs/STORY.md)

**You paid for the hardware. Why wait for the next photo?** Hold `→` to browse. BlinkView uses your pace, direction and available memory to prepare upcoming shots and keep recent ones handy. [How we measure waiting time](https://peterkuo.github.io/BlinkView/benchmarks/)

## See BlinkView in action

Click a preview to play. Each demo runs under 30 seconds at real speed, with English and Traditional Chinese captions and no audio.

| [![Red and black birds in flight](site/assets/demos/01-flight.webp)](https://peterkuo.github.io/BlinkView/demos/01-flight.mp4)<br>[▶ Fast browsing · 0:16](https://peterkuo.github.io/BlinkView/demos/01-flight.mp4) | [![An owl at 100% zoom](site/assets/demos/02-owl.webp)](https://peterkuo.github.io/BlinkView/demos/02-owl.mp4)<br>[▶ From 36 shots to one · 0:16](https://peterkuo.github.io/BlinkView/demos/02-owl.mp4) | [![Two kingfishers side by side](site/assets/demos/03-compare.webp)](https://peterkuo.github.io/BlinkView/demos/03-compare.mp4)<br>[▶ Side by side · 0:20](https://peterkuo.github.io/BlinkView/demos/03-compare.mp4) |
| :---: | :---: | :---: |
| [![Pepper and Carrot by David Revoy](site/assets/demos/04-comic.webp)](https://peterkuo.github.io/BlinkView/demos/04-comic.mp4)<br>[▶ Comic scrolling · 0:26](https://peterkuo.github.io/BlinkView/demos/04-comic.mp4) | [![Kingfisher highlighted on a PDF page](site/assets/demos/05-pdf.webp)](https://peterkuo.github.io/BlinkView/demos/05-pdf.mp4)<br>[▶ PDF search · 0:21](https://peterkuo.github.io/BlinkView/demos/05-pdf.mp4) | [![Four matches in Everything](site/assets/demos/06-everything.webp)](https://peterkuo.github.io/BlinkView/demos/06-everything.mp4)<br>[▶ Everything · 0:21](https://peterkuo.github.io/BlinkView/demos/06-everything.mp4) |

[Watch all six on the website](https://peterkuo.github.io/BlinkView/#videos) · [Recording notes and credits](site/README.md#video-credits)

<details>
<summary>View the full four-photo screenshot</summary>

![Four Taiwan landscapes in a grid. The photo in the upper left has focus and is marked as a pick.](docs/preview.jpg)

</details>

## Pick your best shot without touching the mouse

1. In single-photo view, hold `←` or `→` to see each shot. Hold `Page Up` or `Page Down` or spin the mouse wheel to skim. Fast browsing may skip shots if loading falls behind. Use `X` to cycle layouts or `Shift+X` to jump from one shot to 36 by default.
2. Press `Z` to inspect the focused shot, `1` for actual size and `A` to fit. Another `Z` takes you back to the same spot and zoom in the grid.
3. Rate with `Shift+1` through `Shift+5`, pick with `Space` and review your picks with `B`. Ratings and picks are independent. Forgot a key? Press `F1`.

**Thousands of files?** Press `Ctrl+L` and try `(*.NEF OR *.CR3) AND NOT test` to keep those two RAW formats and skip filenames containing “test”. You can also match full paths, use regular expressions or write filters based on file size, dimensions and camera model.

<details>
<summary>Down to two favorites? Pin one and let the next shot challenge it.</summary>

- Choose **View → Pin photo for comparison**. Change challengers with `←` and `→`. If one wins, press `↑` to make it the new reference. To judge focus on local RAW files, press `1` and wait for both sides to say **RAW · Full decode**.
- Zoom or pan the grid together, or hold `Alt` and drag one photo into alignment. Press `I` to compare settings or see the sensor histogram for supported RAW files. `U` checks brightness in the displayed image. `G` marks high-contrast edges. Zoom in to confirm focus.
- **Sort / Filter** can show a matching RAW and JPEG as one shot. The picks window can copy pairs and write ratings to supported RAW sidecars. Single-file actions in the viewer affect only the current file.

</details>

## Little things I’d miss

- **Stop retyping passwords.** Under **Preferences → Formats & Sources → File Password Manager**, you can let BlinkView try your saved list for both archives and PDFs.
  - **Don't save passwords for private or confidential files.** Leave both boxes unchecked when unlocking a file to use the password only for this session. Windows encrypts saved passwords for your account, but other programs running under that account may still be able to read them.
  - Passwords are hidden each time you open the manager. Importing a TXT file leaves the original passwords in plain text. Keep that file secure or delete it yourself.
- **Pick up halfway down a long comic page.** Continuous reading remembers your spot. Switch views with `Ctrl+W` without losing your width or position. Press `J` to jump to a page, a PDF bookmark, or a mapped EPUB chapter. Under **View options → Comic Text Clarity**, turn on GPU **Line Rebuild (Ultra Clear)** to sharpen low-res manga bubbles without OCR typos.
- **Work with PDFs without switching apps.** Even after switching Simplified to Traditional Chinese, `Ctrl+F` searches the original text. Copy selected text or full-document text, send a page to Google Translate Web (no API key needed), pick or save custom RGB reading themes (including iPhone Dark), add annotations, extract pages or save unlocked copies. A filled rectangle leaves the underlying text and images recoverable. Never use it to hide sensitive data. A pasted signature is an image and provides no digital signature. Translation opens the text in a browser URL—avoid sending private text.

<details>
<summary>Book formats, color management and what happens to your RAM</summary>

Open ZIP, CBZ, CBR, CB7, CBT, CBC, multipage TIFF, image-based EPUB and KEPUB, and some DRM-free image-only MOBI and AZW3 books. Set two-page reading direction, remove the center gap or show wide pages on their own.

BlinkView adjusts preloading to your direction, pace and decode times. Background work yields to the current image. You can cap the image cache per window. Grids reuse previews in RAM and can use the GPU for display on supported systems. You can also keep recent grids in spare VRAM.

BlinkView uses photo and display ICC profiles, including Display P3 on a profiled wide-gamut display.

</details>

## I used AI to build an image viewer that doesn’t need it

No AI account needed. **I already burned through the tokens for you.** Made in Taiwan, with 18 interface languages.

**Let the computer wait for me.** My goals are the same speed with fewer resources and less waiting on the same hardware.

Three months in, I hadn’t read a line of code. The most expensive thing I typed? **“Can you make it any faster?”** [Read the full story](docs/STORY.md)

BlinkView is free and I don’t take donations. If you like it, tell a friend, leave a star or try [my other projects](https://github.com/peterkuo?tab=repositories).

— **TaiOne**

## Before you start

Requires Windows x64 and .NET Framework 4.8. This beta is unsigned. Check the [download source and SHA-256][release] and try file operations on copies first.

Portable includes **FlashRaw** GPU/AVX2 RAW acceleration (NVIDIA, AMD & Intel), NVIDIA nvJPEG acceleration, and built-in BSD **libwebp** (static & animated WebP) and **libavif + dav1d** (8/10/12-bit AVIF) decoders out of the box.

<details>
<summary>iPhone photos, Chinese text conversion or RAW development? Check optional components.</summary>

For licensing and redistribution reasons, the GitHub ZIP omits FFmpeg and the Visual C++ installer.

- WebP and AVIF work out of the box with built-in BSD decoders; JPEG XL works via Windows 11 WIC or optional FFmpeg. Some HEIC files require Microsoft Store HEIF/HEVC extensions or FFmpeg (see Preferences for FFmpeg notes).
- OpenCC Chinese conversion and some RAW decoders need Visual C++ x64. If BlinkView confirms it’s missing, it keeps the original text or preview and offers [Microsoft’s download](https://aka.ms/vc14/vc_redist.x64.exe). Restart BlinkView after installing.
- Manage the [six included plug-ins](BlinkView/PLUGINS.md) under **Preferences → Plug-ins**. Scanned pages have no built-in OCR.

</details>

## Build your own

Bug reports are welcome. I fix what I can, when I can. I don’t own every GPU and camera. Stuck downloading or using BlinkView? Give your AI the link to this repo and let it nitpick mine.

Want to build your own viewer? Here’s a three-month head start. **Your turn to buy the tokens.**

<details>
<summary>Build instructions, sample plug-ins and a guide for your AI</summary>

Open a Command Prompt in the `BlinkView` folder of the [source package][release]. The viewer and plug-ins use the .NET Framework compiler. No Visual Studio or NuGet restore required.

```bat
Build.cmd
BuildPlugins.cmd
```

The first build downloads CUDA Runtime and nvJPEG from NVIDIA and verifies their hashes. The source package excludes these two proprietary DLLs. See [offline setup and native RAW build instructions](docs/RAW-PUBLIC-BUILD.md) for the separate tools needed to rebuild native components and the sensor histogram helper.

For plug-ins, see the [SDK examples](plugin-sdk/examples), [developer walkthrough](docs/PLUGIN-DEVELOPMENT.md) and [AI development guide](docs/PLUGIN-DEVELOPMENT-AI.md).

</details>

## License and trademark

Copyright © 2026 **TaiOne**. BlinkView's first-party source code and build scripts are available under the [MIT License](LICENSE). Third-party components follow [their own licenses](BlinkView/THIRD-PARTY.md).

TaiOne reserves all rights in the BlinkView and 閃視 branding and the original logo and application icon. The original artwork is proprietary and is kept under `BlinkView/Assets/Branding` in the source tree. When distributing a modified build or a repackaged edition, use a distinct name and independent artwork unless TaiOne gives prior written permission. Subject to third-party terms, you may share unmodified official releases with their notices intact and identify or link to BlinkView without implying endorsement.

The build accepts a replacement `Assets/Branding/BlinkView.ico` in the build directory and also works without that file.
