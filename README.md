# BlinkView · 閃視

<!-- portable:start -->

[![Download BlinkView for Windows x64 (Portable ZIP)](docs/download-en.svg)](https://github.com/peterkuo/BlinkView/releases/download/v0.99.1448/BlinkView-v0.99.1448-win64-public-portable.zip)

**[v0.99.1448 Public Beta][release]** · Windows x64 · ZIP · 22.0 MiB · [SHA-256](https://github.com/peterkuo/BlinkView/releases/download/v0.99.1448/SHA256SUMS.txt)

[release]: https://github.com/peterkuo/BlinkView/releases/tag/v0.99.1448

<!-- portable:end -->

Extract the entire ZIP to a writable folder and run `BlinkView\BlinkView.exe`. No installation required. All six official plug-ins are included.

[繁體中文](README.zh-TW.md) · [Download guide][release] · [Shortcuts (中文)](docs/SHORTCUTS.md) · [Plug-ins](BlinkView/PLUGINS.md) · [Build your own](#build-your-own)

## I paid good money for this PC. Why the hell am I waiting for a photo?

If I’ve flipped through 20 shots in a row, is it too much to ask for number 21 to be ready? And hang on to 19. I go back a lot. 😄

**Let the computer wait for me.** My goals are the same speed with fewer resources and less waiting on the same hardware.

BlinkView is a portable Windows image viewer. Compare up to **36 photos** at once, check RAW focus or read comics and PDFs. 18 languages. Free and open source. Made in Taiwan.

![Four Taiwan landscapes in a grid. The photo in the upper left has focus and is marked as a pick.](docs/preview.jpg)

## Pick your best shot without touching the mouse

1. Open one shot and browse its folder with `←` and `→`. Press `X` to cycle through grid layouts.
2. Press `Z` to inspect the focused shot, `1` for actual size and `A` to fit. Another `Z` takes you back to the same spot and zoom in the grid.
3. Rate with `Shift+1` through `Shift+5`, pick with `Space` and review your picks with `B`. Ratings and picks are independent. Forgot a key? Press `F1`.

**Thousands of files?** Press `Ctrl+L` and try `(*.NEF OR *.CR3) AND NOT test` to keep those two RAW formats and skip filenames containing “test”. You can also match full paths, use regular expressions or write filters based on file size, dimensions and camera model.

<details>
<summary>Down to two favorites? Pin one and let the next shot challenge it.</summary>

- Choose **View → Pin photo for comparison**. Change challengers with `←` and `→`. If one wins, press `↑` to make it the new reference. To judge focus on local RAW files, press `1` and wait for both sides to say **RAW · Full decode**.
- Zoom or pan the grid together, or hold `Alt` and drag one photo into alignment. Press `I` to compare settings or see the sensor histogram for supported RAW files.
- **Sort / Filter** can show a matching RAW and JPEG as one shot. The picks window can copy pairs and write ratings to supported RAW sidecars. Single-file actions in the viewer affect only the current file.

</details>

## Little things I’d miss

- **Stop retyping passwords.** Save common passwords under **Preferences → File Password Manager** and turn on automatic attempts for both archives and PDFs.
- **Pick up halfway down a long comic page.** Continuous reading remembers your spot. Switch views with `Ctrl+W` without losing your width or position. Press `J` to jump to a page or a mapped EPUB chapter.
- **Search the original PDF text.** Even if you’ve switched from Simplified to Traditional Chinese, `Ctrl+F` finds the original wording. Copy selected text or right-click to send it to Google Translate. Change colors, fonts or text conversion under **View options**. Translation puts the selection in a browser URL. Avoid sending private text.

<details>
<summary>Book formats, color management and what happens to your RAM</summary>

Open ZIP, CBZ, CBR, CB7, CBT, CBC, multipage TIFF, image-based EPUB and KEPUB, and some DRM-free image-only MOBI and AZW3 books. Set two-page reading direction, remove the center gap or show wide pages on their own.

BlinkView adjusts preloading to your direction, pace and decode times. Background work yields to the current image. You can cap the image cache per window. Grids reuse previews in RAM and can use the GPU for display on supported systems. You can also keep recent grids in spare VRAM.

BlinkView uses photo and display ICC profiles, including Display P3 on a profiled wide-gamut display.

</details>

## I get to nitpick. We all get some time back.

I just wanted to see how well AI could code. I got hooked and kept upgrading my subscription. Let’s call it three months of in-app purchases in a game called *Run Your Own Software Company*.

I never read a line of code. AI even runs the GitHub repo. As the boss, I’d issue orders at bedtime.

> You’ve got 20% of this week’s token budget. Make flipping through RAW photos faster. Figure it out. Don’t bother me until morning.

“Make it faster” was the most expensive thing I could say. Some nights AI tried everything and got nowhere. Other mornings I’d wake up and, damn, it really was faster.

If 10,000 people save a minute a day for 240 days, that’s 40,000 hours a year. Now imagine the whole world using it. That’s what kept me buying tokens to build something I’d give away for free.

AI kept cheering me on. I was about to ship the very thing the whole world was waiting for! **Hang on. I’m the boss. How did my only employee talk me into giving it a raise?** 😂

I’ve used so much free software other people shared. My turn. **I can’t afford to feed this thing anymore, so I’m putting it up for adoption.**

BlinkView is free and I don’t take donations. If you like it, tell a friend, leave a star or try [my other AI-assisted projects](https://github.com/peterkuo?tab=repositories). If you end up a little fonder of Taiwan, even better.

— **TaiOne**

## Before you start

Requires Windows x64 and .NET Framework 4.8. This beta is unsigned. Check the [download source and SHA-256][release] and try file operations on copies first.

Portable includes NVIDIA acceleration for supported JPEG and RAW files. CPU decoding is available too.

<details>
<summary>iPhone photos, Chinese text conversion or RAW development? Check optional components.</summary>

For licensing and redistribution reasons, the GitHub ZIP omits FFmpeg and the Visual C++ installer.

- Some HEIC and AVIF files need extra codecs. WebP requires a Windows WebP decoder or FFmpeg. Browse a lot of iPhone photos? See the FFmpeg notes in Preferences.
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
