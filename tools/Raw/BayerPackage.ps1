#requires -Version 7.0
# Validate the local Bayer and X-Trans modules. -Archives stages a candidate for
# review only. Never overwrite the pinned sources or change the release gate.
[CmdletBinding()]
param([string]$Archives,[string]$PackageDirectory)
$ErrorActionPreference='Stop'
$root=(Resolve-Path "$PSScriptRoot/../..").Path
$app="$root/BlinkView"
$prefix='licenses/libraw/bayer'
$out="$app/$prefix"
$manifest="$prefix/SOURCE.json"
$names=@(Get-Content "$root/tools/release_files.txt" | Where-Object { $_ -match '^(native/bayer/|licenses/libraw/bayer/)' })
$sources=@(
    'LICENSE','tools/ReaderDesktop.cs',
    'tools/Raw/RawSpeed/Rebuild.ps1','tools/Raw/RawSpeed/Probe.cpp',
    'tools/Raw/BayerNative/Build.ps1','tools/Raw/BayerNative/Passes.ps1','tools/Raw/BayerNative/Experiment.cpp',
    'tools/Raw/Native1438/Build.ps1','tools/Raw/Native1438/Policy.cpp','tools/Raw/Native1438/Region.cpp',
    'tools/Raw/Xtrans1441/Box.inc','tools/Raw/Xtrans1442/Core.ps1','tools/Raw/Xtrans1442/Build.ps1',
    'tools/Raw/Xtrans1442/Kernel.inc',
    'tools/Raw/XtransNative1443/Build.ps1','tools/Raw/XtransNative1443/Driver.cpp',
    'tools/Raw/XtransGpu1443/Xtrans.cu',
    'tools/Raw/GpuAhd/Bridge.inc','tools/Raw/GpuAhd/Ahd.cu','tools/Raw/GpuAhd/Lab.cu',
    'tools/Raw/Cuda1438/Build.ps1','tools/Raw/Cuda1438/Generate.cs'
)
$rs='rawspeed-de70ef5fbc62cde91009c8cff7a206272abe631e'
$tool='llvm-mingw-20251216-ucrt-x86_64'
$mingw="$tool/x86_64-w64-mingw32/share/mingw32"
$notices=@(
    @('rs.zip',"$rs/LICENSE",'RawSpeed-LICENSE.txt'),
    @('rs.zip',"$rs/credits.txt",'RawSpeed-CREDITS.txt'),
    @('pugixml.zip','pugixml-1.15/LICENSE.md','pugixml-LICENSE.md'),
    @('tool.zip',"$tool/LICENSE.TXT",'LLVM-LICENSE.txt'),
    @('tool.zip',"$mingw/COPYING.MinGW-w64-runtime.txt",'MinGW-runtime.txt'),
    @('tool.zip',"$mingw/COPYING.winpthreads.txt",'MinGW-winpthreads.txt')
)
$expected=[ordered]@{
    'lr.zip'='EA2F0DF6FF1CE7FD4D9A21780385A8BA4B195C95173FCEBE7E543D5AD7C0DB5E'
    'rs.zip'='01D8EF617E447DE359C67F6BCD41BCEA5BBE862AB5A432A832C45AAAA4BB864E'
    'pugixml.zip'='0DD4DC16E38BBC1C889D3A59660072450127BAC7D19415F3CF5D5D6B25C58B35'
    'tool.zip'='2D96A4B758F7F8DEAEC5065833FE025AA53CFC5F704D0524002510984DA0CCF4'
}
function Get-SourceBytes([string]$File) {
    # Normalize Git checkouts, including *.ps1 which use CRLF on Windows.
    $text=[IO.File]::ReadAllText("$root/$File").Replace("`r`n","`n")
    return ,([Text.Encoding]::UTF8.GetBytes($text))
}
function Add-SourceEntry($Zip,[string]$Path,[byte[]]$Content) {
    $entry=$Zip.CreateEntry($Path,[IO.Compression.CompressionLevel]::NoCompression)
    $entry.LastWriteTime=[DateTimeOffset]::new(2000,1,1,0,0,0,[TimeSpan]::Zero)
    $s=$entry.Open()
    try { $s.Write($Content,0,$Content.Length) } finally { $s.Dispose() }
}
function Assert-Entry($Zip,[string]$Path,[string]$Hash) {
    $entry=$Zip.GetEntry($Path)
    if(!$entry) { throw "Missing $Path" }
    $s=$entry.Open()
    try { $actual=(Get-FileHash -InputStream $s).Hash } finally { $s.Dispose() }
    if ($Hash -cne $actual) { throw "Stale contents: $Path" }
}
if ($Archives) {
    if ($PackageDirectory) { throw 'Stage and verify packages separately.' }
    $Archives=(Resolve-Path -LiteralPath $Archives).Path
    foreach ($name in $expected.Keys) {
        if ((Get-FileHash -LiteralPath "$Archives/$name").Hash -cne $expected[$name]) { throw "Unexpected $name" }
    }
    $stage=(New-Item -ItemType Directory -Path "$root/tmp/results/bayer-sources-$([guid]::NewGuid().ToString('N'))").FullName
    Copy-Item -LiteralPath "$out/REBUILD.md","$out/LLVM-RUNTIME.txt" -Destination $stage
    $out=$stage
    foreach ($notice in $notices) {
        $zip=[IO.Compression.ZipFile]::OpenRead("$Archives/$($notice[0])")
        try { [IO.Compression.ZipFileExtensions]::ExtractToFile($zip.GetEntry($notice[1]),"$out/$($notice[2])") }
        finally { $zip.Dispose() }
    }
    $zip=[IO.Compression.ZipFile]::Open("$out/sources.zip",'Create')
    try {
        foreach ($name in $expected.Keys) {
            if ($name -ne 'tool.zip') { Add-SourceEntry $zip "archives/$name" ([IO.File]::ReadAllBytes("$Archives/$name")) }
        }
        foreach ($name in $sources) { Add-SourceEntry $zip $name (Get-SourceBytes $name) }
    } finally { $zip.Dispose() }
}
$files=@(foreach ($name in $names) {
    if ($name -eq $manifest) { continue }
    $path=if ($name.StartsWith("$prefix/")) { "$out/$(Split-Path $name -Leaf)" } else { "$app/$name" }
    [ordered]@{file=$name;sha256=(Get-FileHash -LiteralPath $path).Hash}
})
if ($Archives) {
    $json=[ordered]@{rebuild='REBUILD.md';archives=$expected;files=$files} | ConvertTo-Json -Depth 4
    [IO.File]::WriteAllText("$out/SOURCE.json",$json.Replace("`r`n","`n")+"`n")
    Write-Output "Review $out and the new manifest SHA-256, then update the local Portable pins together."
}
$inventory=Get-Content -LiteralPath "$out/SOURCE.json" -Raw | ConvertFrom-Json -AsHashtable
$pin=(Get-FileHash -LiteralPath "$out/SOURCE.json").Hash
if (!$Archives -and !(Select-String -LiteralPath "$root/tools/package_release.ps1" -SimpleMatch -Quiet -Pattern "Assert-ComponentHash `$inventory '$pin'")) {
    throw 'Bayer manifest SHA-256 is not pinned by package_release.ps1.'
}
if ($files.Count -ne $inventory.files.Count) { throw 'Unexpected Bayer inventory' }
foreach ($item in $files) {
    $rows=@($inventory.files | Where-Object { $_.file -ceq $item.file })
    if ($rows.Count -ne 1 -or $item.sha256 -cne $rows[0].sha256) { throw "Bayer component mismatch: $($item.file)" }
}
$zip=[IO.Compression.ZipFile]::OpenRead("$out/sources.zip")
try {
    if ($zip.Entries.Count -ne $sources.Count+3) { throw 'Unexpected source inventory' }
    foreach ($name in $expected.Keys) {
        if ($inventory.archives[$name] -cne $expected[$name]) { throw "Wrong archive pin for $name" }
        if ($name -ne 'tool.zip') { Assert-Entry $zip "archives/$name" $expected[$name] }
    }
    foreach ($name in $sources) {
        $s=[IO.MemoryStream]::new((Get-SourceBytes $name))
        try { Assert-Entry $zip $name (Get-FileHash -InputStream $s).Hash } finally { $s.Dispose() }
    }
} finally { $zip.Dispose() }
Write-Output "Verified $($names.Count) Bayer/X-Trans paths, $($sources.Count) source/build files and 3 upstream archives. Manifest $pin"
if ($PackageDirectory) {
    $folder=(Resolve-Path -LiteralPath $PackageDirectory).Path
    $assembly=Get-Content -LiteralPath "$app/AssemblyInfo.cs" -Raw
    if ($assembly -notmatch 'Display\s*=\s*"(\d+\.\d+\.\d+)"') { throw 'Cannot determine package version' }
    $version=$Matches[1]
    foreach ($kind in 'portable','public-lite') {
        $zip=[IO.Compression.ZipFile]::OpenRead("$folder/BlinkView-v$version-win64-$kind.zip")
        try {
            if ($kind -eq 'portable') {
                foreach ($item in $files) { Assert-Entry $zip "BlinkView/$($item.file)" $item.sha256 }
                Assert-Entry $zip "BlinkView/$manifest" $pin
            } elseif ($zip.Entries.FullName -match '^BlinkView/(native/bayer|licenses/libraw/bayer)/') {
                throw 'Local Bayer or X-Trans module leaked into Lite.'
            }
            foreach ($base in 'native/libraw.dll','native/raf/libraw.dll') {
                Assert-Entry $zip "BlinkView/$base" (Get-FileHash -LiteralPath "$app/$base").Hash
            }
        } finally { $zip.Dispose() }
    }
    Write-Output "Verified local $version Portable and Lite."
}
