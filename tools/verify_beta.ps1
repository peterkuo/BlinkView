#requires -Version 7.0
param([Parameter(Mandatory)][string]$Directory,
      [ValidatePattern('^0\.99\.\d{4}$')][string]$ExpectedVersion)
$ErrorActionPreference = 'Stop'
if (!$ExpectedVersion) {
    $assembly = Get-Content -LiteralPath "$PSScriptRoot/../BlinkView/AssemblyInfo.cs" -Raw -Encoding UTF8
    if ($assembly -notmatch 'Display\s*=\s*"(0\.99\.\d{4})"') { throw 'Missing release version' }
    $ExpectedVersion = $Matches[1]
}
$prefix = "BlinkView-v$ExpectedVersion"
$portable = "$prefix-win64-public-portable.zip"
$expected = @('BlinkView-plugin-sdk-v1.zip',"$prefix-source.zip",$portable)
$items = Get-ChildItem -LiteralPath $Directory -Force
if (Compare-Object ($expected + 'SHA256SUMS.txt') $items.Name -CaseSensitive) { throw 'Unexpected artifact inventory' }
$seen = foreach ($line in Get-Content -LiteralPath (Join-Path $Directory 'SHA256SUMS.txt')) {
    if ($line -cnotmatch '^([A-Fa-f0-9]{64})  ([\w.-]+\.zip)$') { throw 'Invalid checksum line' }
    $hash = $Matches[1]
    $name = $Matches[2]
    if ($name -cnotin $expected) { throw "Unexpected archive: $name" }
    if ((Get-FileHash -LiteralPath (Join-Path $Directory $name) -Algorithm SHA256).Hash -ne $hash) { throw "Checksum mismatch: $name" }
    $name
}
if (Compare-Object $expected $seen -CaseSensitive) { throw 'Incomplete or duplicate checksums' }
Add-Type -AssemblyName System.IO.Compression.FileSystem
$source = @(Get-Content -LiteralPath "$PSScriptRoot/public_files.txt" -Encoding utf8)
if ($source -match '/(nv[^/]*|cudart[^/]*)\.dll$') { throw 'Proprietary NVIDIA DLL in source manifest' }
$main = @(foreach ($file in (Get-Content -LiteralPath "$PSScriptRoot/release_files.txt")) {
    if ($file -and $file -notmatch '^(#|native/ffmpeg/)') { "BlinkView/$file" }
})
$main += 'BlinkView/native/pdfium/licenses/README.ijg'
$main += @($source -clike 'BlinkView/plugins/*')
foreach ($id in 'pdf-colors','pdf-text','pdf-fonts','google-translate','detail-view','photo-info') {
    $main += "BlinkView/plugins/$id/$id.dll","BlinkView/plugins/$id/LICENSE.txt"
}
$main += 'BlinkView/plugins/photo-info/BlinkViewSensor.exe'
foreach ($notice in 'LLVM-LICENSE.txt','LLVM-RUNTIME.txt','MinGW-runtime.txt','MinGW-winpthreads.txt') {
    $main += "BlinkView/plugins/photo-info/licenses/$notice"
}
$sdk = @('LICENSE','PLUGIN-DEVELOPMENT.md','PLUGIN-DEVELOPMENT-AI.md') + @($source -clike 'plugin-sdk/*' -replace '^plugin-sdk/','')
function Assert-ZipContents([string]$File, [string[]]$Inventory) {
    $zip = [IO.Compression.ZipFile]::OpenRead((Join-Path (Resolve-Path -LiteralPath $Directory).Path $File))
    try {
        $diff = Compare-Object $Inventory @($zip.Entries.FullName) -CaseSensitive
        if ($diff) { throw "Unexpected ZIP inventory in $File ($($diff[0].InputObject))" }
        foreach ($entry in $zip.Entries) {
            if (!$entry.Length) { throw "Empty entry in $File ($($entry.FullName))" }
        }
        if ($File -ceq "$prefix-source.zip") {
            $reader = [IO.StreamReader]::new($zip.GetEntry('BlinkView/AssemblyInfo.cs').Open())
            try {
                if (!$reader.ReadToEnd().Contains(('Display = "{0}"' -f $ExpectedVersion))) { throw 'Source version mismatch' }
            } finally { $reader.Dispose() }
        }
    } finally { $zip.Dispose() }
}
Assert-ZipContents $portable $main
Assert-ZipContents "$prefix-source.zip" $source
Assert-ZipContents 'BlinkView-plugin-sdk-v1.zip' $sdk
Write-Host "PASS $ExpectedVersion SHA-256 and exact inventories: Portable $($main.Count), source $($source.Count), SDK $($sdk.Count)"
