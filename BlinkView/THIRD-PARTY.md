v0.36.1 更新四個 Microsoft 相依套件；精確版本／SHA-256 見 ARCHIVE-COMPONENTS.json，授權見 licenses/。

# v0.36 封存相依組件

0.99.1449 採用 SharpCompress 0.50.12（net48）及 ARCHIVE-COMPONENTS.json 所列 Microsoft 相依組件，MIT 授權。隨包 licenses/<套件名>/ 保留授權及 upstream 第三方聲明。套件 DLL 未修改；來源版本、官方 NuGet URL 與 SHA-256 見該清單。測試樣本來源及授權另見 tests/fixtures36/README.md。

.NET Framework 4.8 執行環境由 Windows 提供；建置工具／Linux 測試 runtime 未包含在發布包。

# Third-party components

## Microsoft maintenance packages

System.Memory 4.6.3 and System.Runtime.CompilerServices.Unsafe 6.1.2 use
https://github.com/dotnet/maintenance-packages/blob/f62ca0009b038cab4725a720f386623a969d73ad/LICENSE .
System.Buffers 4.6.1 and System.Numerics.Vectors 4.6.1 use
https://github.com/dotnet/maintenance-packages/blob/6b84308c9ad012f53240d72c1d716d7e42546483/LICENSE .
The NuGet packages identify Microsoft Corporation as copyright holder and specify MIT.
The two upstream license files are identical. A copy is included in
licenses/dotnet-maintenance-LICENSE.txt. Package URLs and DLL hashes are in ARCHIVE-COMPONENTS.json.

## NVIDIA CUDA Toolkit 12.9 Update 1

BlinkView uses two unmodified Windows x64 libraries from the [NVIDIA redistribution archives](https://developer.download.nvidia.com/compute/cuda/redist/redistrib_12.9.1.json). CUDA Runtime 12.9.79 (`native/cudart64_12.dll`) and nvJPEG 12.4.0.76 (`native/nvjpeg64_12.dll`) are proprietary. The [NVIDIA license](licenses/NVIDIA-CUDA-12.9.1.txt), including the CUDA supplement and Attachment A, governs these components. BlinkView's MIT grant excludes them. Use these libraries only with BlinkView on supported NVIDIA GPUs. Do not distribute them separately, remove proprietary notices, reverse engineer, decompile or disassemble the SDK. Keep the notices and comply with NVIDIA's distribution and export terms when sharing the application. NVIDIA does not sponsor or endorse this distribution.

The public source excludes both DLLs. [Component inventory](NVIDIA-COMPONENTS.json) records original URLs and hashes. BlinkView's own JPEG kernel (`gpu_preview.ptx` embedded in the executable) and the optional RAW kernels (`ahd.ptx`, `xtrans.ptx`) run through the NVIDIA driver. The CPU fallback does not translate CUDA output for other hardware. NVRTC is a build tool only. Neither it nor the system driver (`nvcuda.dll`, `nvcuvid.dll`) ships here. NVIDIA Image Scaling has separate MIT terms below. These CUDA restrictions do not restrict replacement or debugging rights for independently licensed LGPL libraries.

CUDA Runtime 與 nvJPEG DLL 僅供 BlinkView 在相容的 NVIDIA GPU 上使用，依隨附的 NVIDIA 專有條款授權。請勿抽出單獨散布、移除權利聲明或逆向工程。分享本程式時須遵守各元件的再散布與出口條款。

## Microsoft Visual C++ x64 Redistributable

Only the full trial contains the unmodified [Microsoft installer](https://aka.ms/vc14/vc_redist.x64.exe) under `prerequisites/`. Microsoft supplies its own license at installation. BlinkView's MIT grant does not cover that installer. It is optional for ordinary viewing and needed for OpenCC and some RAW paths.

## FFmpeg

Windows x64 **LGPL shared** binaries supplied by BtbN/FFmpeg-Builds, a Windows build provider linked from https://ffmpeg.org/download.html .
Version: N-127197-gf0c2c00a62-20261004.
Unmodified EXEs/DLLs and hashes are recorded in `native/ffmpeg/SOURCE.json`.
License texts: `native/ffmpeg/LICENSE.txt`, `COPYING.LGPLv3`, `COPYING.GPLv3`.
FFmpeg is dynamically loaded via P/Invoke from replaceable LGPL shared DLLs (`avcodec-63.dll`, `avutil-61.dll`) or invoked as a separate process; BlinkView does not statically link FFmpeg.
You may replace this runtime with a compatible LGPL shared build containing the required decoders/filters.

The local build with FFmpeg bundles the FFmpeg binaries and the `ffmpeg-source-f0c2c00a62.tar.gz` snapshot in the same directory. The GitHub Portable package includes six official plug-ins and omits the FFmpeg directory.
Corresponding upstream source: https://github.com/FFmpeg/FFmpeg/tree/f0c2c00a62
Build recipes and dependency-source references: https://github.com/BtbN/FFmpeg-Builds
A snapshot of those recipes is included as `build-scripts-*.tar.gz`; the snapshot commit is recorded in SOURCE.json and is informational, not a claim that it is the exact release-builder commit.
The build recipes identify upstream dependency sources and applied patches. The unmodified binaries were obtained from the URL recorded in SOURCE.json.
FFmpeg licensing details: https://ffmpeg.org/legal.html

BlinkView invokes local-file protocols only. No transcoded media is uploaded.
The conformance samples used during development are from https://github.com/nokiatech/heif_conformance and are not bundled in the application.


## v0.17 NIS GPU display

NVIDIA Image Scaling SDK 1.0.3 (MIT):
https://github.com/NVIDIAGameWorks/NVIDIAImageScaling
Official NIS_Main.hlsl, NIS_Scaler.h and NIS_Config.h are retained unchanged.
Coefficient .bin files contain the original float32 arrays. NisConfig is a C#
SDR port of NVScalerUpdateConfig; config-reference.cpp/bin supplies an independent
C++ oracle. BlinkView's Present.hlsl converts the compute result to premultiplied
BGRA for the WPF shared surface. Notices: licenses/NVIDIA-NIS-LICENSE.txt and
licenses/NVIDIA-NIS-third-party.txt.

SharpDX 4.2.0 (MIT), official NuGet packages SharpDX, SharpDX.Mathematics,
SharpDX.Direct3D11, SharpDX.Direct3D9, SharpDX.DXGI and SharpDX.D3DCompiler.
https://github.com/sharpdx/SharpDX
Notice: licenses/SharpDX-LICENSE.txt. Windows supplies D3DCompiler_47.dll and Direct3D.

## libdeflate

libdeflate 1.26 (MIT), official unmodified Windows x64 shared binary (`native/libdeflate.dll`):
https://github.com/ebiggers/libdeflate
Notice: licenses/libdeflate-LICENSE.txt.
SHA-256: 4D027BA4267AD402508DE6C31E6B387BA1FAE87790E3C4B57AE36943D1093935.

## FlashRaw

FlashRaw 0.7.1 (MIT OR Apache-2.0, including `flashraw-gpu` via `wgpu`), optional Windows x64 shared library (`native/flashraw/bv_flashraw.dll`):
https://github.com/ybouane/flashraw
Notice: licenses/flashraw/LICENSE.txt.
DLL SHA-256: BCD568BFACC042D52DAB637979A16829A4CA69F20CA9AE04A36EB134E1052138.

## libwebp

libwebp 1.6.0 (BSD 3-Clause), Windows x64 decoder & demuxer shared library (`native/bv_webp.dll`):
https://chromium.googlesource.com/webm/libwebp
Notice: licenses/libwebp/COPYING.
Source archive SHA-256: E4AB7009BF0629FD11982D4C2AA83964CF244CFFBA7347ECD39019A9E38C4564.
DLL SHA-256: F8F72427B77EEB1A27367658F09B841CCC358B7866B560A296AA2495052FB0BA.

## libavif & dav1d

libavif 1.3.0 (BSD 2-Clause) statically linked with dav1d 1.5.5 (BSD 2-Clause, MSYS2 UCRT64), Windows x64 decoder shared library (`native/bv_avif.dll`):
https://github.com/AOMediaCodec/libavif and https://code.videolan.org/videolan/dav1d
Notices: licenses/libavif/LICENSE-libavif.txt and licenses/libavif/COPYING-dav1d.txt.
libavif source SHA-256: 0A545E953CC049BF5BCF4EE467306A2F113A75110EDF59E61248873101CD26C1.
dav1d package SHA-256: 9C52B6D0BEB6F1B82107BE11D7F98BE5B8132B00C787949EBA59D5CDDC415B84.
DLL SHA-256: AECD721544F9C86ACB3BFFC1A5A96FF221E23538F0FE3800C11506535D93E9E4.

## libjpeg-turbo

This software is based in part on the work of the Independent JPEG Group.

The optional CPU scaled JPEG preview uses the unmodified `native/libturbojpeg.dll`
from [MSYS2 UCRT64 libjpeg-turbo 3.2.1-1](https://repo.msys2.org/mingw/ucrt64/mingw-w64-ucrt-x86_64-libjpeg-turbo-3.2.1-1-any.pkg.tar.zst).
The TurboJPEG API and the underlying JPEG library are covered by the
[Modified BSD license and upstream notices](licenses/libjpeg-turbo/LICENSE.md)
and the [IJG license](licenses/libjpeg-turbo/README.ijg).

- Package SHA-256 `8EED77C1E0D6DE7F8822687F7B1DFA32CDA09394806EF67B23399E63DE1A92A6`
- DLL SHA-256 `EF0D307EDED65E2057DDCE4FD155227C1B38C73D3D0AB8348D1B488E7C03E00F`

## LibRaw

Portable and Lite include the unmodified `native/libraw.dll` from the
[official LibRaw 0.22.3 Windows x64 package](https://www.libraw.org/data/LibRaw-0.22.3-Win64.zip).
BlinkView distributes this build under the [CDDL 1.0](licenses/libraw/LICENSE.CDDL).
See the [upstream copyright notice](licenses/libraw/COPYRIGHT) and the
[component notices](licenses/libraw/COMPONENT-NOTICES.txt).

Extract the [complete LibRaw source archive](licenses/libraw/LibRaw-0.22.3.tar.gz)
included in this package to obtain the corresponding source code and build files.
The same archive is available from [LibRaw](https://www.libraw.org/data/LibRaw-0.22.3.tar.gz).
The DLL requires the [Microsoft Visual C++ v14 x64 runtime](https://learn.microsoft.com/en-us/cpp/windows/latest-supported-vc-redist),
which is available separately.

- Windows package SHA-256 `4E2213A0B10E32199A30B9114A61376CDB40F94DF861262B4A6DCA659701276B`
- DLL SHA-256 `2C4DF36D9011267FD3FFD5C23E80D69D5F42C3D503F03AC02448F5C8A7FE0FA2`
- Source SHA-256 `789F3C33466210A1A0907F747A97C715D21BBF4AF712F257FCBBD90111B227E4`

### LibRaw with OpenMP for Fujifilm X-Trans RAF and compatible Canon CR3

BlinkView dynamically loads a second build of LibRaw 0.22.3, copyright
(C) 2008-2025 LibRaw LLC, for X-Trans RAF development and for compatible
Canon CR3 files in Performance mode. This library and its
use are covered by the [GNU LGPL version 2.1](licenses/libraw/raf/LICENSE.LGPL).
The [copyright](licenses/libraw/COPYRIGHT) and
[component notices](licenses/libraw/COMPONENT-NOTICES.txt) above also apply.
The conda-forge win-64 `raw_r.dll` is renamed to `native/raf/libraw.dll`
without changing its contents. The [inventory](licenses/libraw/raf/SOURCE.json)
lists package URLs, original filenames and SHA-256 hashes.

The complete corresponding source is included. For a Windows x64 rebuild,
extract the [LibRaw source](licenses/libraw/raf/LibRaw-0.22.3-git.tar.gz)
and [CMake files](licenses/libraw/raf/LibRaw-cmake-eb98e432.tar.gz) into
sibling directories named `libraw` and `cmake`, stripping the top directory
of each archive. Extract the [conda-forge recipe](licenses/libraw/raf/conda-recipe.tar.gz)
beside them. See `recipe/rendered_recipe.yaml` for the build and host packages.
With the VS 2022 x64 toolchain, CMake, Ninja and the recipe's host environment
active, set `LIBRARY_PREFIX` to the host environment's `Library` directory
and run `recipe\build.bat` from the common parent directory.

You may modify BlinkView for your own use and reverse engineer it to debug
such modifications. To use an interface-compatible modified library, close
BlinkView and replace `native/raf/libraw.dll` with the rebuilt
`%LIBRARY_PREFIX%\bin\raw_r.dll`, retaining the installed filename.

The CMake archive preserves the individual file notices and its BSD license.
Its `CMakeLists.txt` is covered by the [GPL version 2](licenses/libraw/raf/COPYING.GPLv2)
or later. The recipe includes `recipe-scripts-license.txt` (BSD-3-Clause).

The other unmodified conda-forge DLLs in `native/raf` are
[Little CMS 2.19.1](licenses/libraw/raf/lcms2-LICENSE.txt) (`lcms2.dll`),
[zlib 1.3.2](licenses/libraw/raf/zlib-LICENSE.txt) (`zlib.dll`) and
libjpeg-turbo 3.2.0 (`jpeg8.dll`, [license overview](licenses/libjpeg-turbo/LICENSE.md)
and [IJG notice](licenses/libjpeg-turbo/README.ijg)).
The system supplies `vcomp140.dll` through the separately installed
Microsoft Visual C++ x64 runtime.

### Optional Bayer and X-Trans workers in accelerated Portable builds

When the native/bayer directory is present, this package includes two modified OpenMP builds of LibRaw 0.22.3
(copyright 2008–2025 LibRaw LLC). The Bayer worker uses
`native/bayer/bvraw.dll` and a modified RawSpeed library
(copyright 2009–2014 Klaus Post and contributors) with the LibRaw
wrapper. The X-Trans worker uses `native/bayer/libraw.dll` and optionally
`native/bayer/xtrans.ptx`, a CUDA port of LibRaw's three-pass X-Trans
interpolator (copyright 2019–2025 LibRaw LLC, adapted 2026-12-18).
Both workers use the same LLVM OpenMP runtime in separate processes.
The three modified shared libraries and the X-Trans CUDA port are provided under the
[GNU LGPL 2.1](licenses/libraw/raf/LICENSE.LGPL), without warranty.
You may modify BlinkView for your own use and reverse engineer it to
debug such modifications. Interface-compatible DLLs are replaceable.
See `licenses/libraw/bayer/REBUILD.md` for the changes, credits, licenses,
and instructions for rebuilding from `licenses/libraw/bayer/sources.zip`.
The [RawSpeed camera database](https://github.com/darktable-org/rawspeed/blob/de70ef5fbc62cde91009c8cff7a206272abe631e/data/cameras.xml)
by RawSpeed contributors is embedded unchanged under
[CC BY-SA 3.0](https://creativecommons.org/licenses/by-sa/3.0/).
The modules include pugixml 1.15, LLVM OpenMP and MinGW-w64 runtime code.
The Bayer AHD kernel is in `native/bayer/ahd.ptx`. Both CUDA kernels are
optional. The NVIDIA driver is supplied separately. The package includes
the kernel sources and PTX output and omits the NVRTC compiler.
The accelerated public candidate and local Portable include the modules.
Lite and the earlier non-accelerated public package omit both. Additional
GoPro, Novell and Javier Celaya credits and MIT terms accompany the source
in `licenses/libraw/bayer/REBUILD.md`.

## PDFium and the optional PDF text plug-in

- PDFium Windows x64 160.0.8179.0, provided by bblanchon/pdfium-binaries at https://github.com/bblanchon/pdfium-binaries/releases/tag/chromium%2F8179 . The unmodified DLL has SHA-256 B9324FE77556753E24443B8FF1D03B39A3AA01CCD6E56E7DEBB82922438E8965. Build-provider and PDFium/dependency licenses are included in native/pdfium/LICENSE and native/pdfium/licenses/.
- The optional PDF text plug-in uses OpenCC 1.4.2 from the Windows x64 WinGet package BYVoid.OpenCC. The unmodified CLI has SHA-256 677A2854D3262E12727641BFFD7B3C9837EED70A480D52350965953BD1A2DE05. Its unmodified s2tw configuration and dictionaries are in `plugins/pdf-text/opencc/share/opencc`, with the Apache 2.0 license in `plugins/pdf-text/opencc/LICENSE.txt`. The Windows CLI uses the Microsoft Visual C++ Redistributable. [OpenCC 1.4.2](https://github.com/BYVoid/OpenCC/releases/tag/ver.1.4.2)
- The optional PDF text plug-in records the source revisions and licenses for the derived Japanese and European Portuguese dictionaries in `plugins/pdf-text/THIRD-PARTY.txt`.
- Both editions include PDFium for normal PDF rendering. PDF image extraction and the Windows.Data.Pdf fallback are also available. OpenCC and the derived dictionaries are distributed with the optional PDF text plug-in.

## AMD FidelityFX Contrast Adaptive Sharpening

The optional fine-text styles in ComicDetail.hlsl adapt the five-tap, no-scaling filter from [FidelityFX CAS v1.0.2](https://github.com/GPUOpen-Effects/FidelityFX-CAS/blob/9fabcc9a2c45f958aff55ddfda337e74ef894b7f/ffx-cas/ffx_cas.h) to WPF. The original license follows.

Copyright (c) 2017-2019 Advanced Micro Devices, Inc. All rights reserved.
Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation
files (the "Software"), to deal in the Software without restriction, including without limitation the rights to use, copy,
modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the
Software is furnished to do so, subject to the following conditions:
The above copyright notice and this permission notice shall be included in all copies or substantial portions of the
Software.
THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE
WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT.  IN NO EVENT SHALL THE AUTHORS OR
COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE,
ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
