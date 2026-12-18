# Optional Bayer and X-Trans workers for BlinkView Portable

This directory accompanies `native/bayer/`. The original LibRaw and RAF
builds in the parent notices remain available. The accelerated public
candidate and local Portable include this source bundle. Lite and
the original non-accelerated public package omit it. CPU use does not
require a compiler or NVIDIA driver. A compatible system driver and GPU
are required for the optional CUDA paths.

## Licensing and changes

The three modified shared libraries and the X-Trans CUDA port are supplied under [GNU LGPL
2.1](../raf/LICENSE.LGPL), without warranty. You may modify BlinkView
for personal use and reverse engineer it to debug such modifications.
You may replace the shared libraries with compatible modified versions.
The hash checks in the release tools verify the publisher's builds.
They do not enforce publisher DLL hashes at runtime. For the X-Trans
kernel, rebuild the matching DLL and PTX as a pair. The separate AHD
kernel has a host-side integrity check described below.
The root MIT terms cover original BlinkView code. The following components
retain their own licenses. [SOURCE.json](SOURCE.json) records SHA-256
values of the builds, notices and build inputs.

* `bvraw.dll` uses LibRaw 0.22.3, copyright 2008–2025 LibRaw LLC.
  See [COPYRIGHT](../COPYRIGHT) and the [component notices](../COMPONENT-NOTICES.txt).
  BlinkView changes dated 2026-12-18 include OpenMP postprocessing,
  histogram and image-output passes, 256-pixel AHD tiles, optional
  AHD callbacks, decoder selection and region entry points. The 1440
  revision (2026-12-18) qualifies specific E-M1 Mark II, DC-G9, GR and
  Pixel 7 Pro encodings with LibRaw unpack. G9 and Pixel use full frames.
  Revision 1443 (2026-12-18) adds CPU-only, full-frame processing for
  specific Canon EOS 7D sRAW and iPhone13,3 back camera linear DNG
  layouts. See `BayerNative/Passes.ps1`, `GpuAhd/Bridge.inc` and `Native1438/`.
* `libraw.dll` is a separate x64 build of LibRaw 0.22.3 for X-Trans,
  copyright 2008–2025 LibRaw LLC, with the same copyright and component
  notices as `bvraw.dll`. BlinkView changes dated 2026-12-18 parallelize
  scaling, color conversion, histogram accumulation and RGB output.
  The three-pass X-Trans interpolator keeps 512-pixel tiles and uses
  a three-channel CIELAB calculation, vectorized 3×3 homogeneity tests
  and separable 5×5 integer sums. See `BayerNative/Passes.ps1`,
  `Xtrans1441/Box.inc` and `Xtrans1442/` under `tools/Raw/`. This build
  uses the LLVM OpenMP runtime below and runs independently of RawSpeed.
  Revision 1443 (2026-12-18) adds an optional CUDA path for selected
  X-Trans layouts. The adapter in `XtransNative1443/Driver.cpp` loads
  the system NVIDIA driver on demand and checks the PTX before use.
  The DLL retains the CPU interpolator.
* `xtrans.ptx` is compiled from `GpuAhd/Lab.cu` and
  `XtransGpu1443/Xtrans.cu`. The latter adapts LibRaw's
  [three-pass X-Trans interpolator](https://github.com/LibRaw/LibRaw/blob/0.22.3/src/demosaic/xtrans_demosaic.cpp)
  (copyright 2019–2025 LibRaw LLC, adapted 2026-12-18) to CUDA.
  See the [upstream copyright notice](../COPYRIGHT) and [LGPL 2.1](../raf/LICENSE.LGPL).
* `RawSpeed3.dll` contains [RawSpeed](https://github.com/darktable-org/rawspeed/tree/de70ef5fbc62cde91009c8cff7a206272abe631e),
  copyright 2009–2014 Klaus Post and contributors
  ([credits](RawSpeed-CREDITS.txt), [license](RawSpeed-LICENSE.txt)),
  and the LibRaw 0.22.3 C wrapper. BlinkView changes dated 2026-12-18
  apply the LibRaw CameraMeta patch in reverse and the Makernotes patch
  forward, adapt the pugixml include, generate configuration and embed
  the original database. The lossless build bypasses curve processing
  for Nikon Huffman tables 2 and 5. See `RawSpeed/Rebuild.ps1`.
  The [camera database](https://github.com/darktable-org/rawspeed/blob/de70ef5fbc62cde91009c8cff7a206272abe631e/data/cameras.xml)
  by the RawSpeed contributors remains under [CC BY-SA 3.0](https://creativecommons.org/licenses/by-sa/3.0/).
  A copy is in `archives/rs.zip` under `data/cameras.xml`.
  [pugixml 1.15](https://github.com/zeux/pugixml/tree/v1.15) is compiled
  in under its [MIT license](pugixml-LICENSE.md).
* `libomp.dll` comes unchanged from the x64 UCRT [LLVM-MinGW
  20251216 release](https://github.com/mstorsjo/llvm-mingw/releases/tag/20251216).
  See [LLVM 21.1.8](LLVM-LICENSE.txt) (Apache 2.0 with LLVM exceptions),
  [OpenMP and C++ runtime notices](LLVM-RUNTIME.txt),
  [MinGW-w64 runtime](MinGW-runtime.txt) and
  [winpthreads](MinGW-winpthreads.txt) for the runtime and linked code.
* `ahd.ptx` is compiled from `GpuAhd/Lab.cu` and `GpuAhd/Ahd.cu`.
  Both PTX modules target compute capability 7.5 with fused multiply-add
  disabled. Obtain the [NVIDIA CUDA 12.9 tools](https://docs.nvidia.com/cuda/archive/12.9.1/eula/index.html)
  separately. The package includes the PTX output and kernel sources.

### Additional RawSpeed notices

* GoPro [table17.inc](https://github.com/gopro/gpr/blob/d2d78d1b236a278a13ed5abee6870af2b490c89f/source/lib/vc5_common/table17.inc)
  and [vlc.h](https://github.com/gopro/gpr/blob/a513701afce7b03173213a2f67dfd9dd28fa1868/source/lib/vc5_decoder/vlc.h)
  (VC-5 table and RLV structure). (C) Copyright 2018 GoPro Inc (http://gopro.com/).
  MIT chosen from the upstream alternatives.
* TiffTag.h by Larry Ewing. Copyright (C) 2004 - 2006 Novell, Inc (http://www.novell.com).
* DeflateDecompressor.cpp, decodeFPDeltaRow(). Copyright 2014 Javier Celaya.
  Source provided even when built without zlib.

MIT terms for the above contributions

Permission is hereby granted, free of charge, to any person obtaining
a copy of this software and associated documentation files (the
"Software"), to deal in the Software without restriction, including
without limitation the rights to use, copy, modify, merge, publish,
distribute, sublicense, and/or sell copies of the Software, and to
permit persons to whom the Software is furnished to do so, subject to
the following conditions:

The above copyright notice and this permission notice shall be
included in all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND,
EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF
MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND
NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE
LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION
OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION
WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.

### Reproducing these modifications

The source bundle contains the unchanged upstream releases. The build
scripts generate the modified files with dated notices (2026-12-18
changes, additional file notices 2026-12-19). The RawSpeed script
reverses LibRaw patch 01, applies 02, configures x64, adjusts the
pugixml include, embeds the camera database and modifies lossless
Nikon unpacking. The Bayer scripts create LibRaw source overlays for
tiling, OpenMP passes and optional AHD callbacks. No original notices
are removed. Please identify and date your own changes too.

## Rebuild or replace the DLLs

Use x64 Windows, PowerShell 7, Git and 7-Zip (`7z.exe` on PATH). Extract
[sources.zip](sources.zip) into a new, short writable directory outside
other Git checkouts and run the commands there. The archive includes
the unmodified upstream ZIP files for [LibRaw](https://github.com/LibRaw/LibRaw/tree/0.22.3),
RawSpeed and pugixml, along with the scripts, modifications and wrapper
sources. The build applies changes in a temporary tree. The clean Git
repository lets the patch paths resolve relative to the build root.

Download the [compiler archive](https://github.com/mstorsjo/llvm-mingw/releases/download/20251216/llvm-mingw-20251216-ucrt-x86_64.zip)
as `archives/tool.zip`. The first script verifies all four archive hashes.
Choose a fresh tag for each Bayer build.

### Bayer and RawSpeed

```powershell
git init
& ./tools/Raw/RawSpeed/Rebuild.ps1 -Tag worker1 -Archives ./archives
& ./tools/Raw/Native1438/Build.ps1 -Workspace ./tmp/results/worker1
```

The second script prints the new `tmp/results/native1438-build-…`
directory containing `bvraw.dll`, `RawSpeed3.dll` and `libomp.dll`.
It uses the **lossless** RawSpeed build. The unpack comparison program
and intermediate libraries are build artifacts only. When developing
a modified library, update the corresponding reference hashes in
the build scripts after inspecting your changes. Close the viewer and
its workers before replacing compatible DLLs in your own copy of
`BlinkView/native/bayer/`. Keep the filenames, architecture, exported
functions and ABI compatible. The runtime checks the ABI. The packaging
hashes identify the tested release builds.

### X-Trans CPU stage

This build needs only the LibRaw archive and the compiler archive.
Run the following in the extracted source directory. The compiler is
extracted alongside `archives/lr.zip`. Use a clean directory for each
extraction.

```powershell
$expected = '2D96A4B758F7F8DEAEC5065833FE025AA53CFC5F704D0524002510984DA0CCF4'
if ((Get-FileHash ./archives/tool.zip).Hash -ne $expected) { throw 'Unexpected LLVM-MinGW archive' }
& 7z.exe x ./archives/tool.zip -o./archives
if ($LASTEXITCODE) { throw 'Compiler extraction failed' }
$core = & ./tools/Raw/Xtrans1442/Core.ps1 -Workspace ./archives
$cpu = & ./tools/Raw/Xtrans1442/Build.ps1 -Core $core
```

This produces the CPU reference DLL in `$cpu/F` and the build inputs for
the next step. Keep the same PowerShell session. The X-Trans build uses
the same `libomp.dll` as the Bayer worker.

### X-Trans worker and CUDA kernels

Rebuilding the shipped X-Trans DLL generates its matching PTX first.
Use the x64 .NET Framework C# compiler and the DLLs from the
[Windows x64 NVIDIA NVRTC 12.9.86 wheel](https://pypi.org/project/nvidia-cuda-nvrtc-cu12/12.9.86/).
Extract the wheel separately into `./wheel`. An NVIDIA GPU is optional
for the build. The Windows archive is
`nvidia_cuda_nvrtc_cu12-12.9.86-py3-none-win_amd64.whl`, SHA-256
`72972ebdcf504d69462d3bcd67e7b81edd25d0fb85a2c46d3ea3517666636349`.
Verify this before extraction. The scripts check both DLLs separately.
This is the Windows toolchain for RAW, independent of the JPEG build.
NVRTC and the NVIDIA driver are not shipped in this module. See the
terms included with the wheel and the [CUDA agreement](https://docs.nvidia.com/cuda/archive/12.9.1/eula/index.html).

```powershell
$nv = './wheel/nvidia/cuda_nvrtc/bin'
$gpu = & ./tools/Raw/XtransNative1443/Build.ps1 -Core $core -Cpu $cpu -NvrtcDir $nv
Get-FileHash "$gpu/libraw.dll", "$gpu/xtrans.ptx"
# Rebuild the separate Bayer AHD kernel.
& ./tools/Raw/Cuda1438/Build.ps1 -NvrtcDir $nv
```

For an unmodified build, compare the hashes with [SOURCE.json](SOURCE.json).
Close the viewer and its workers before replacing `libraw.dll` and
`xtrans.ptx` together in `BlinkView/native/bayer/`. The build embeds the
X-Trans PTX size and SHA-256 in this DLL. Keep the standard
`BlinkView/native/libraw.dll` and the OpenMP fallback
`BlinkView/native/raf/libraw.dll` in their own directories.

The AHD build script checks the generated `ahd.ptx` against a known hash.
For modified AHD kernels, review the PTX pin in both the script and the
managed viewer source. Replacing compatible LGPL DLLs needs no change to
the AHD kernel.

Revision 1445 (2026-12-18), BlinkView. The optional CUDA X-Trans path
computes the bounds for the green channel in greenRange, reading the
original mosaic and writing the existing second device plane. The hook
in the modified LibRaw source runs before the sequential bounds scan.
When unsupported or unsuccessful, the host still computes the bounds
and runs the original interpolation. Build without -TracePrep for the
distribution. The reproduction steps and licenses above still apply.
