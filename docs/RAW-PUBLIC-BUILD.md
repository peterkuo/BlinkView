# Build BlinkView 0.99.1449 with RAW support on Windows x64

These steps build locally. For a ready-to-run copy, see the [Portable download guide](RELEASE-NOTES-1449.md). Work in a new directory on a short path. Use PowerShell 7 and the built-in .NET Framework 4.8 compiler. The viewer and plug-ins do not need the native compiler at run time.

## Build the viewer and six plug-ins

Run from the extracted source root. The snapshot contains the pinned native RAW workers and their corresponding sources. It excludes NVIDIA's proprietary CUDA Runtime and nvJPEG DLLs. Windows x64 with .NET Framework 4.8 is required. The optional OpenCC converter and some RAW paths also use the [Microsoft Visual C++ x64 runtime](https://aka.ms/vc14/vc_redist.x64.exe). The installer is a separate download.

### NVIDIA libraries

Read the [NVIDIA license](../BlinkView/licenses/NVIDIA-CUDA-12.9.1.txt) before building. The first build uses Windows PowerShell to fetch the two missing Windows x64 archives from [NVIDIA CUDA 12.9 Update 1](https://developer.download.nvidia.com/compute/cuda/redist/redistrib_12.9.1.json). [The inventory](../BlinkView/NVIDIA-COMPONENTS.json) pins the download links, lengths, SHA-256 digests, original license and DLL hashes. Build.cmd checks the archives and their embedded licenses and restores only the two DLLs under BlinkView/native. An existing mismatched file stops the build. Check the cause before moving that file aside. Verified files can be reused offline.

For an offline first build, download the two ZIP files listed under `bundled` without renaming or unzipping them. Set `$env:BLINKVIEW_NVIDIA_ARCHIVES` to their absolute directory before running Build.cmd. Run `./BlinkView/Restore-Nvidia.ps1 -VerifyOnly` to check existing files without downloading. The compiler under `build_only_nvrtc` is unrelated to this download. End users of a packaged viewer do not perform this step. Only the NVIDIA path uses CUDA. CPU processing remains available on other machines.

### Commands

```powershell
./BlinkView/Build.cmd
./BlinkView/BuildPlugins.cmd
./tools/Raw/BayerPackage.ps1
```

The last check compares the native files and notices with the manifest and compares the source ZIP with the scripts here. Stop on any error. The managed compiler may generate different assembly IDs between builds.

## Rebuild the optional RAW modules

Follow [the native build notes](../BlinkView/licenses/libraw/bayer/REBUILD.md) for Git, 7-Zip, LLVM-MinGW, the Windows NVRTC wheel, URLs and checksums. Put the downloaded toolchain archive and extracted NVRTC files outside the viewer. After adjusting the two example paths, run the following from the source root in a normal interactive Windows session. A separate desktop is used for the compiler helper. A CUDA device is not needed to compile the PTX.

```powershell
$compiler = 'C:\build-tools\llvm-mingw-20251216-ucrt-x86_64.zip'
$nv = 'C:\build-tools\wheel\nvidia\cuda_nvrtc\bin'
pwsh -NoProfile -File tools/Raw/Public1447/Rebuild.ps1 -Tag clean01 -CompilerArchive $compiler -NvrtcDir $nv
if ($LASTEXITCODE) { throw 'Native rebuild failed' }
$build = 'tmp/results/clean01/build.json'
./tools/Raw/Public1447/Notices.ps1 -Build $build
$paths = Get-Content $build -Raw | ConvertFrom-Json
$toolchain = Join-Path $paths.rs 'llvm-mingw-20251216-ucrt-x86_64'
```

Use a new tag each time. The script never installs binaries. A successful clean build matches the six runtime hashes, including the unchanged LLVM OpenMP runtime from the compiler distribution. The release checks protect the reference package. To modify a library, use the individual build steps in the native notes and review any input or object pins affected by your change. Retain the original notices. Replace compatible DLLs in a separate copy of the viewer after closing it and its workers. For X-Trans GPU changes, replace the modified DLL and its matching PTX together. The separate AHD kernel is pinned by the host. You do not need to rebuild that kernel to replace compatible DLLs.

## Test the native components in a local Portable build

The photo-info sensor helper uses the same verified LLVM-MinGW compiler and Windows tar.exe. Pass the actual path to its rebuilt EXE. Use a fresh output directory. Do not copy build tools into the viewer.

```powershell
$sensor = & ./tools/Culling1447/SensorBuild.ps1 -Toolchain $toolchain
$helper = Join-Path $sensor 'BlinkView/plugins/photo-info/BlinkViewSensor.exe'
./tools/package_release.ps1 -PublicPortableOnly -RawPublicCandidate -ExpectedVersion v0.99.1449 `
    -SensorExecutable $helper -OutputDirectory ./tmp/review-01
```

This builds a separate ZIP and SHA256SUMS.txt. It includes the fallback LibRaw libraries, the accelerated workers, the source bundle, notices and six plug-ins. No FFmpeg, NVRTC or NVIDIA driver is added. See [third-party terms](../BlinkView/THIRD-PARTY.md) and the [license and trademark notice](../LICENSE) before redistributing any material.

## Verify the release set from a Git checkout

Run the following in a clean Git checkout with Python 3, PowerShell 7 and the verified LLVM-MinGW toolchain above. Use a short path, a new destination and a Windows session that allows an isolated desktop for UI tests. The script exports only the files in the public manifest at the selected commit. It builds the application, six plug-ins and sensor helper, validates bundled RAW modules, exercises the viewer, and checks the Portable, source and plug-in SDK archives against the release notes and checksums. It never creates a remote or publishes a release.

```powershell
./tools/prepare_beta.ps1 -Tree HEAD -Toolchain $toolchain -Destination ./release
./tools/verify_beta.ps1 -Directory ./release
```
