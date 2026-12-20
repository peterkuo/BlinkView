#requires -Version 5.1
# Inputs are extracted from the hash-verified 1449 source and unmodified Portable.
# The host workflow may supply the read-only copies in an installed lab MSIX.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Source,
    [Parameter(Mandatory)][string]$Portable,
    [Parameter(Mandatory)][string]$Work,
    [string]$Samples,
    [switch]$Candidate
)
. "$PSScriptRoot\Lab.ps1"
$Work = New-RebuildDirectory $Work
$Source = (Resolve-Path -LiteralPath $Source).ProviderPath.TrimEnd('\')
$Portable = (Resolve-Path -LiteralPath $Portable).ProviderPath.TrimEnd('\')

function Assert-RebuildHash([string]$Path,[string]$Hash) {
    if ((Get-FileHash -LiteralPath $Path).Hash -cne $Hash) { throw "Wrong 1449 input $Path" }
}
function Get-RebuildTree([string]$Path) {
    $tree = @{}
    foreach ($file in Get-ChildItem -LiteralPath $Path -File -Recurse -Force) {
        $relative = $file.FullName.Substring($Path.Length+1)
        $tree.Add($relative,(Get-FileHash -LiteralPath $file.FullName).Hash)
    }
    return $tree
}

# Verify before invoking anything from the copied tree.
Assert-RebuildHash "$Source\BlinkView\Build.cmd" '616BB9841276BF6D5F13A9103EA88CBEC84A5856C3476DECA1C66D963D1F3827'
Assert-RebuildHash "$Source\BlinkView\Restore-Nvidia.ps1" '33A4E894D95FF169319EF39FDDE15F6378E60EB30D6872C119ED801BC97162FB'
Assert-RebuildHash "$Source\tools\reuse_shortcut.ps1" '9D9A374B4418609C9A3154368EBFABBA23914D70F0F99BB12BB8DFADA16B6F06'
if (!$Candidate) { Assert-RebuildHash "$Portable\BlinkView.exe" 'BC2C58584996948563B43FDB88FDFFFC375574AFDFB3C390D85049444B050DAA' }
$sourceFiles = Get-RebuildTree $Source
$portableFiles = Get-RebuildTree $Portable
$shared = 0
foreach ($key in $portableFiles.Keys) {
    $other = "BlinkView\$key"
    if ($sourceFiles.ContainsKey($other)) {
        if ($portableFiles[$key] -cne $sourceFiles[$other]) { throw "Different common input $key" }
        ++$shared
    }
}
$expected = if ($Candidate) {477} else {472}
if ($shared -ne 159 -or $sourceFiles.Count -ne $expected) {
    throw "Expected 159 common files and $expected source files. Found $shared and $($sourceFiles.Count)."
}
Write-Host "PASS 1449 source=$expected identical=$shared portableRootFiles=$($portableFiles.Count)"

$build = Join-Path $Work 'src'
$app = Join-Path $build 'BlinkView'
$original = Join-Path $Work 'original'
$inputs = Join-Path $Work 'inputs'
foreach ($dir in $build,$original,$inputs,"$Work\empty") {
    $null = New-Item -ItemType Directory -Path $dir
}
foreach ($item in Get-ChildItem -LiteralPath $Source -Force) {
    Copy-Item -LiteralPath $item.FullName -Destination $build -Recurse -Force
}
foreach ($key in $sourceFiles.Keys) { Assert-RebuildHash "$build\$key" $sourceFiles[$key] }
foreach ($entry in $labInputs) {
    if ($Samples -and (Test-RebuildSample "$Samples\$($entry.File)" $entry)) {
        Copy-Item -LiteralPath "$Samples\$($entry.File)" -Destination $inputs
        Assert-RebuildHash "$inputs\$($entry.File)" $entry.Hash
    } else { Write-Warning "UNTESTED real camera $($entry.File)" }
}

# Ensure the build cannot borrow an EXE or invoke network retrieval. With missing
# NVIDIA DLLs Restore-Nvidia.ps1 would look in the empty local archive directory.
foreach ($target in 'BlinkView.exe','ExplorerShortcut.exe') {
    if (Test-Path -LiteralPath "$app\$target") { throw "Existing $target in rebuild" }
}
foreach ($dll in 'cudart64_12.dll','nvjpeg64_12.dll') {
    Copy-Item -LiteralPath "$Portable\native\$dll" -Destination "$app\native"
}
$before = $env:BLINKVIEW_NVIDIA_ARCHIVES
try {
    $env:BLINKVIEW_NVIDIA_ARCHIVES = "$Work\empty"
    & "$app\Build.cmd"
    if ($LASTEXITCODE) { throw "C# 1449 build failed $LASTEXITCODE" }
} finally {
    $env:BLINKVIEW_NVIDIA_ARCHIVES = $before
}
foreach ($target in 'BlinkView.exe','ExplorerShortcut.exe') {
    $result = Get-Item -LiteralPath "$app\$target"
    if ($target -eq 'BlinkView.exe' -and $result.VersionInfo.FileVersion -ne '0.99.1449.0') {
        throw "Unexpected app version $($result.VersionInfo.FileVersion)"
    }
    Write-Host "PASS compiled $target SHA256=$((Get-FileHash -LiteralPath $result.FullName).Hash)"
}

# Keep the installation pristine. Run only private command-line RAW entries
# on the disposable VM. The worker is part of BlinkView.exe, not a separate EXE.
foreach ($key in $portableFiles.Keys) {
    if ($key -notmatch '^(BlinkView\.exe(\.config)?|native\\(libraw\.dll|(bayer|raf)\\[^\\]+))$') { continue }
    $dest = Join-Path $original $key
    $null = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($dest))
    [IO.File]::Copy("$Portable\$key",$dest)
    Assert-RebuildHash $dest $portableFiles[$key]
    if ($key -ne 'BlinkView.exe') {
        if ($key -eq 'BlinkView.exe.config' -and !(Test-Path -LiteralPath "$app\$key")) {
            [IO.File]::Copy($dest,"$app\$key")
        }
        Assert-RebuildHash "$app\$key" $portableFiles[$key]
    }
}
& "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /langversion:5 /platform:x64 "/out:$Work\RawCheck.exe" "$PSScriptRoot\RawCheck.cs"
if ($LASTEXITCODE) { throw 'Could not build RAW checker' }

function Invoke-WorkerComparison([string]$Name,[string]$Tree) {
    Write-Host "RUN $Name"
    & "$Work\RawCheck.exe" $Tree $inputs "$Work\$Name.csv"
    if ($LASTEXITCODE) { throw "RAW comparison failed for $Name" }
    if ($Name -ne 'original') {
        $delta = Compare-Object (Get-Content -LiteralPath "$Work\original.csv") (Get-Content -LiteralPath "$Work\$Name.csv")
        if ($delta) { $delta | Out-Host; throw "RGB or route mismatch for $Name" }
        Write-Host "PASS $Name matched every original worker, geometry and RGB SHA-256"
    }
}
Invoke-WorkerComparison original $original
Invoke-WorkerComparison rebuilt $app

# Build a genuinely modified, ABI-compatible OpenMP LibRaw DLL using the
# upstream MSVC recipe in the included RAF source. No conda, JPEG or LCMS
# dependencies are needed for the uncompressed CFA and tested X70 input.
$tgz = "$app\licenses\libraw\raf\LibRaw-0.22.3-git.tar.gz"
Assert-RebuildHash $tgz '7EDF96C5B70CFF88980A02AB0FC8AF125CB6A4A377985573C654439D9D02355C'
& "$env:windir\System32\tar.exe" -xf $tgz -C $Work
if ($LASTEXITCODE) { throw 'LibRaw source extraction failed' }
$raw = Join-Path $Work 'LibRaw-0.22.3'
Add-Content -LiteralPath "$raw\src\libraw_c_api.cpp" -Encoding Ascii -Value @'

// BlinkView test-only change to verify relinking from supplied source.
extern "C" __declspec(dllexport) int blinkview_lab_variant_1449() { return 1449; }
'@
$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
$vs = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (!$vs -or $LASTEXITCODE) { throw 'MSVC x64 toolchain not found' }
$script = "$raw\BuildTest.cmd"
@"
@echo off
setlocal
call "$vs\VC\Auxiliary\Build\vcvars64.bat" || exit /b 1
cd /d "%~dp0" || exit /b 1
nmake.exe /nologo /s /f Makefile.msvc COPT_OPT=/openmp bin\libraw.dll || exit /b 1
dumpbin.exe /nologo /exports bin\libraw.dll | findstr.exe blinkview_lab_variant_1449 || exit /b 1
"@ | Set-Content -LiteralPath $script -Encoding Ascii
& $script
if ($LASTEXITCODE) { throw 'Modified LibRaw compilation or export verification failed' }
$replacement = "$raw\bin\libraw.dll"
$newHash = (Get-FileHash -LiteralPath $replacement).Hash
if ($newHash -in $portableFiles.Values) { throw 'Expected a different replacement DLL' }
Write-Host "PASS relinked RAF library with extra export SHA256=$newHash"
# Change only this lab copy. Do not touch the signed or Portable inputs.
[IO.File]::Copy($replacement,"$app\native\raf\libraw.dll",$true)
Assert-RebuildHash "$app\native\raf\libraw.dll" $newHash
Invoke-WorkerComparison modified $app

foreach ($key in $sourceFiles.Keys) { Assert-RebuildHash "$Source\$key" $sourceFiles[$key] }
foreach ($key in $portableFiles.Keys) { Assert-RebuildHash "$Portable\$key" $portableFiles[$key] }
Write-Host 'PASS input SHA-256 verification after all tests. No app installation altered.'
