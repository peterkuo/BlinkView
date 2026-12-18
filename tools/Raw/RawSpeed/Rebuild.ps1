#requires -Version 7.0
# Reproduce the x64 builds. No installation, product changes or Git index changes.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^[a-zA-Z0-9_-]{1,48}$')][string]$Tag,
    [string]$Archives,
    [switch]$Download
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot/../../..").Path
$relative = "tmp/results/$Tag"
$job = Join-Path $root $relative
if ($Archives) { $Archives = (Resolve-Path -LiteralPath $Archives).Path }
elseif (!$Download) { throw 'Supply -Archives <verified zip directory> or -Download' }
if ($Download -and $Archives) { throw 'Use one source of archives' }
New-Item -ItemType Directory -Path $job | Out-Null
if ($Download) { $Archives = $job }
$commit = 'de70ef5fbc62cde91009c8cff7a206272abe631e'
$rs = "rawspeed-$commit"
$tool = 'llvm-mingw-20251216-ucrt-x86_64'
$urls = @(
    @('rs.zip', "https://codeload.github.com/darktable-org/rawspeed/zip/$commit", '01D8EF617E447DE359C67F6BCD41BCEA5BBE862AB5A432A832C45AAAA4BB864E'),
    @('lr.zip', 'https://codeload.github.com/LibRaw/LibRaw/zip/refs/tags/0.22.3', 'EA2F0DF6FF1CE7FD4D9A21780385A8BA4B195C95173FCEBE7E543D5AD7C0DB5E'),
    @('pugixml.zip', 'https://codeload.github.com/zeux/pugixml/zip/refs/tags/v1.15', '0DD4DC16E38BBC1C889D3A59660072450127BAC7D19415F3CF5D5D6B25C58B35'),
    @('tool.zip', "https://github.com/mstorsjo/llvm-mingw/releases/download/20251216/$tool.zip", '2D96A4B758F7F8DEAEC5065833FE025AA53CFC5F704D0524002510984DA0CCF4')
)
function Invoke-ProbeBuild([string]$Program, [string[]]$Options) {
    "$Program $Options" | Add-Content build.log
    & $Program @Options >>build.log 2>&1
    if ($LASTEXITCODE) { throw "$Program failed. See $job/build.log" }
}
$proc = [Diagnostics.Process]::GetCurrentProcess()
$oldPriority = $proc.PriorityClass
$oldTmp, $oldTemp, $oldPath = $env:TMP, $env:TEMP, $env:PATH
Push-Location -LiteralPath $job
try {
    $proc.PriorityClass = 'BelowNormal'
    $env:TMP = $env:TEMP = $job
    foreach ($entry in $urls) {
        $zip = Join-Path $Archives $entry[0]
        if ($Download) { Invoke-ProbeBuild curl.exe @('-fsSL','--retry','2','--max-time','180',$entry[1],'-o',$zip) }
        $digest = Get-FileHash -LiteralPath $zip
        if ($digest.Hash -ne $entry[2]) { throw "Unexpected archive $zip" }
        $digest | Export-Csv archives.csv -Append
        $opts = @('x',$zip,'-bso0','-bsp0','-mmt=1')
        if ($entry[0] -eq 'tool.zip') {
            $opts += @("$tool/bin/*","$tool/lib/*","$tool/include/*","$tool/x86_64-w64-mingw32/*")
        }
        Invoke-ProbeBuild 7z.exe $opts
    }
    $cc = "$job/$tool/bin/clang++.exe"
    $env:PATH = "$job/$tool/bin;$oldPath"
    $api = 'LibRaw-0.22.3/RawSpeed3/rawspeed3_c_api'
    $patch = 'LibRaw-0.22.3/RawSpeed3/patches'
    # 01 in this release adds 'final' to an already-final class. Reverse it for the wrapper subclass.
    Invoke-ProbeBuild git.exe @('apply','--reverse',"--directory=$relative/$rs","$patch/01.CameraMeta-extensibility.patch")
    Invoke-ProbeBuild git.exe @('apply',"--directory=$relative/$rs","$patch/02.Makernotes-processing.patch")
    $cfg = Get-Content "$rs/src/config.h.in" -Raw
    $cfg.Replace('@RAWSPEED_CACHELINESIZE@','64').Replace('@RAWSPEED_PAGESIZE@','4096') `
        -replace '#cmakedefine (WITH_SSE2|HAVE_PUGIXML|HAVE_CXX_THREAD_LOCAL|HAVE_ALIGNED_MALLOC)', '#define $1' `
        -replace '#cmakedefine .*','' | Set-Content -Encoding ascii rawspeedconfig.h
    (Get-Content "$api/rawspeed3_capi.cpp" -Raw).Replace('../pugixml/pugixml.hpp','pugixml.hpp') |
        Set-Content -Encoding ascii rawspeed3_capi.cpp
    $xml = Get-Content "$rs/data/cameras.xml" -Raw -Encoding utf8
    ('const char *_rawspeed3_data_xml = R"cameras('+$xml+')cameras";') | Set-Content -Encoding utf8NoBOM cameras.cpp
    New-Item -ItemType Directory -Path obj,lr_obj,lossless | Out-Null
    $common = @('-std=c++17','-O3','-DNDEBUG')
    $inc = @("-I$api",'-ILibRaw-0.22.3')
    $opts = $common + @('-I.',"-I$rs/src/librawspeed","-I$rs/src/external",'-Ipugixml-1.15/src') + $inc
    foreach ($header in 'cstdint','limits','algorithm','string','array') { $opts += @('-include',$header) }
    $opts | Set-Content opts.txt
    $nikon = "$rs/src/librawspeed/decompressors/NikonDecompressor.cpp"
    $unit = Get-Content $nikon -Raw
    $needle = 'RawImageCurveGuard curveHandler(&mRaw, curve, uncorrectedRawValues);'
    if (!$unit.Contains($needle)) { throw 'Nikon decoder changed' }
    $unit.Replace($needle,'RawImageCurveGuard curveHandler(&mRaw, curve, uncorrectedRawValues || huffSelect == 2 || huffSelect == 5);') |
        Set-Content -Encoding utf8NoBOM lossless/NikonDecompressor.cpp
    # Leave upstream line numbers intact. The original upstream archives are unchanged.
    $changes = @{
        "$rs/src/librawspeed/metadata/CameraMetaData.h" = 'allow the LibRaw wrapper subclass'
        "$rs/src/librawspeed/tiff/TiffIFD.cpp" = 'LibRaw makernote patch'
        'rawspeedconfig.h' = 'configure x64 RawSpeed build'
        'rawspeed3_capi.cpp' = 'use external pugixml include path'
        'lossless/NikonDecompressor.cpp' = 'preserve raw Nikon lossless tables 2 and 5'
    }
    foreach ($file in $changes.Keys) {
        Add-Content -LiteralPath $file -Encoding utf8NoBOM -Value ("`n// Modified by BlinkView 2026-12-18 ($($changes[$file])), notice added 2026-12-19. LGPL 2.1.")
    }
    Add-Content -LiteralPath cameras.cpp -Encoding utf8NoBOM -Value '// Embedded by BlinkView 2026-12-18. Unchanged cameras.xml by RawSpeed contributors, https://creativecommons.org/licenses/by-sa/3.0/'
    foreach ($source in $nikon, 'lossless/NikonDecompressor.cpp', 'rawspeed3_capi.cpp', 'cameras.cpp', 'pugixml-1.15/src/pugixml.cpp') {
        $out = if ($source.StartsWith('lossless/')) { 'lossless' } else { 'obj' }
        Invoke-ProbeBuild $cc ($opts + @('-c',$source,'-o',"$out/$([IO.Path]::GetFileNameWithoutExtension($source)).o"))
    }
    Invoke-ProbeBuild $cc ($opts + @('-x','c++-header',"$rs/src/librawspeed/RawSpeed-API.h",'-o','api.pch'))
    foreach ($file in (Get-ChildItem "$rs/src/librawspeed" -File -Filter '*.cpp' -Recurse | Sort-Object FullName)) {
        if ($file.Name -eq 'NikonDecompressor.cpp') { continue }
        # Clang embeds lambda locations in __PRETTY_FUNCTION__. Keep those paths relative.
        $source = $file.FullName.Substring($job.Length + 1).Replace('\','/')
        Invoke-ProbeBuild $cc ($opts + @('-include-pch','api.pch','-c',$source,'-o',"obj/$($file.BaseName).o"))
    }
    'EXPORTS','rawspeed3_initdefault','rawspeed3_init','rawspeed3_decodefile','rawspeed3_clearresult',
        'rawspeed3_close','rawspeed3_release' | Set-Content rs3.def -Encoding ascii
    $link = @('-shared','-static','-s','-Wl,--no-insert-timestamp,--threads=1')
    $objs = Get-ChildItem obj/*.o
    Invoke-ProbeBuild $cc ($link + @('-o','RawSpeed3.dll','-Wl,--out-implib,librs3.a','rs3.def') + $objs.FullName)
    $rest = ($objs | Where-Object Name -ne 'NikonDecompressor.o').FullName
    Invoke-ProbeBuild $cc ($link + @('-o','lossless/RawSpeed3.dll','rs3.def') + $rest + 'lossless/NikonDecompressor.o')
    $expected = '18E4FB5E0E66048B01A68D816B992F57A575710D08AC5243A0CE3A06C52D479B'
    if ((Get-FileHash lossless/RawSpeed3.dll).Hash -ne $expected) { throw 'Unexpected lossless RawSpeed3 build' }

    $lr = $common + @('-DLIBRAW_NOTHREADS','-DUSE_RAWSPEED3','-DUSE_RAWSPEED_BITS') + $inc
    $lr | Set-Content lropts.txt
    $make = (Get-Content LibRaw-0.22.3/Makefile.mingw -Raw).Split("LR_INCLUDES=")[0]
    foreach ($file in (Get-ChildItem LibRaw-0.22.3/src -File -Filter '*.cpp' -Recurse | Sort-Object FullName)) {
        if (!$make.Contains("object/$($file.BaseName).o")) { continue }
        $argsLR = $lr
        if ($file.Name -eq 'decoders_dcraw.cpp') { $argsLR += '-D_USE_MATH_DEFINES' }
        Invoke-ProbeBuild $cc ($argsLR + @('-c',$file.FullName,'-o',"lr_obj/$($file.BaseName).o"))
    }
    'EXPORTS','libraw_init','libraw_capabilities','libraw_versionNumber','libraw_open_buffer','libraw_open_wfile',
        'libraw_unpack','libraw_get_decoder_info','libraw_close','libraw_dcraw_process','libraw_dcraw_make_mem_image',
        'libraw_dcraw_clear_mem' | Set-Content lr.def -Encoding ascii
    $objects = (Get-ChildItem lr_obj/*.o).FullName
    Invoke-ProbeBuild $cc ($link + @('-o','lrtest.dll','lr.def') + $objects + @('librs3.a','-lws2_32'))
    foreach ($exe in 'rs3probe.exe', 'lossless/rs3probe.exe') {
        Invoke-ProbeBuild $cc ($lr + @('-static','-s','-municode','-Wl,--no-insert-timestamp,--threads=1','-o',$exe,"$PSScriptRoot/Probe.cpp",'librs3.a','-lbcrypt','-lpsapi'))
    }
    Get-FileHash RawSpeed3.dll,lrtest.dll,rs3probe.exe,lossless/RawSpeed3.dll,lossless/rs3probe.exe |
        Export-Csv artifacts.csv
    Write-Output "Ready in $job"
} finally {
    Pop-Location
    $proc.PriorityClass = $oldPriority
    $env:TMP, $env:TEMP, $env:PATH = $oldTmp, $oldTemp, $oldPath
}
