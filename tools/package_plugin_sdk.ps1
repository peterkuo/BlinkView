param([string]$OutputDirectory)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$root=Split-Path -Parent $PSScriptRoot
if (!$OutputDirectory){$OutputDirectory=Join-Path $root 'output/plugins'}
[void][IO.Directory]::CreateDirectory($OutputDirectory)
$sdk=Join-Path $root 'plugin-sdk'
$file=Join-Path $OutputDirectory 'BlinkView-plugin-sdk-v1.zip'
$stream=[IO.File]::Create($file)
try {
    $zip=New-Object IO.Compression.ZipArchive($stream,[IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach($item in Get-ChildItem -LiteralPath $sdk -Recurse -File) {
            $relative=$item.FullName.Substring($sdk.Length+1).Replace('\','/')
            if ($relative -eq 'Build-Plugin.ps1' -or $relative -match '^examples/[\w-]+/(Provider\.cs|plugin\.json)$') {
                [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,$item.FullName,$relative)
            }
        }
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,(Join-Path $root 'LICENSE'),'LICENSE')
        foreach($doc in 'PLUGIN-DEVELOPMENT.md','PLUGIN-DEVELOPMENT-AI.md') {
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,(Join-Path $root "docs/$doc"),$doc)
        }
    } finally {$zip.Dispose()}
} finally {$stream.Dispose()}
Write-Output (Resolve-Path -LiteralPath $file).Path
