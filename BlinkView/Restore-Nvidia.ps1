# Windows PowerShell 5.1 / PowerShell 7. Build-time only. Never fetch the compiler or driver.
[CmdletBinding()]
param(
    [string]$ArchiveDirectory = $env:BLINKVIEW_NVIDIA_ARCHIVES,
    [switch]$VerifyOnly
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

function Assert-FileHash([string]$Path, [string]$Expected) {
    # Build.cmd may be invoked from pwsh with a different PSModulePath.
    $sha = [Security.Cryptography.SHA256]::Create()
    $stream = [IO.File]::OpenRead($Path)
    try { $actual = [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-', '') }
    finally { $stream.Dispose(); $sha.Dispose() }
    if ($actual -ne $Expected) {
        throw "NVIDIA SHA-256 mismatch for $Path. Expected $Expected, found $actual. Existing files will not be replaced."
    }
}

function Assert-Bytes([byte[]]$Bytes, [string]$Expected, [string]$Name) {
    $sha = [Security.Cryptography.SHA256]::Create()
    try { $actual = [BitConverter]::ToString($sha.ComputeHash($Bytes)).Replace('-', '') }
    finally { $sha.Dispose() }
    if ($actual -ne $Expected) { throw "NVIDIA SHA-256 mismatch for $Name. Expected $Expected, found $actual." }
}

function Read-Archive($Item) {
    if ($ArchiveDirectory) {
        $path = Join-Path $ArchiveDirectory $Item.filename
        if ([IO.FileInfo]::new($path).Length -ne $Item.size) { throw "Incorrect NVIDIA archive length for $path." }
        return ,([IO.File]::ReadAllBytes($path))
    }
    Write-Host "Downloading $($Item.url)"
    $client = [Net.Http.HttpClient]::new()
    try {
        $client.MaxResponseContentBufferSize = $Item.size
        return ,($client.GetByteArrayAsync($Item.url).GetAwaiter().GetResult())
    }
    catch { throw "Could not download $($Item.filename). For offline builds set BLINKVIEW_NVIDIA_ARCHIVES to the folder containing the official ZIP files. $_" }
    finally { $client.Dispose() }
}

function Read-Entry($Zip, [string]$Name, [string]$Expected) {
    $entry = $Zip.GetEntry($Name)
    if (!$entry) { throw "Missing entry in NVIDIA archive: $Name" }
    $stream = $entry.Open()
    $buffer = [IO.MemoryStream]::new()
    try {
        $stream.CopyTo($buffer)
        $bytes = $buffer.ToArray()
        Assert-Bytes $bytes $Expected $Name
        return ,$bytes
    }
    finally { $stream.Dispose(); $buffer.Dispose() }
}

$base = 'https://developer.download.nvidia.com/compute/cuda/redist'
$files = @{ libnvjpeg = 'nvjpeg64_12.dll'; cuda_cudart = 'cudart64_12.dll' }
$inventory = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'NVIDIA-COMPONENTS.json') -Raw -Encoding UTF8 | ConvertFrom-Json
if ($inventory.manifest_url -cne "$base/redistrib_12.9.1.json" -or
    $inventory.license_file -cne 'licenses/NVIDIA-CUDA-12.9.1.txt') { throw 'Unexpected NVIDIA release or license path.' }
Assert-FileHash (Join-Path $PSScriptRoot $inventory.license_file) $inventory.license_sha256
$native = Get-Item -LiteralPath (Join-Path $PSScriptRoot 'native') -Force
if (!$native.PSIsContainer -or ($native.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
    throw 'Expected a regular native directory in the source tree.'
}

# Check both local files before requesting either archive. Only fixed DLL destinations are writable.
$missing = @()
foreach ($item in $inventory.bundled) {
    $package = $item.package
    $dll = $files[$package]
    $name = "$package-windows-x86_64-$($item.version)-archive.zip"
    if (!$dll -or $item.version -notmatch '^[0-9]+(\.[0-9]+)+$' -or $item.filename -cne $name -or
        $item.url -cne "$base/$package/windows-x86_64/$name" -or $item.bundled_file -cne "native/$dll" -or
        $item.sha256 -notmatch '^[0-9a-f]{64}$' -or $item.dll_sha256 -notmatch '^[0-9a-f]{64}$') {
        throw "Invalid or duplicate NVIDIA component: $package"
    }
    $files.Remove($package)
    $target = Join-Path $native.FullName $dll
    if (Test-Path -LiteralPath $target) {
        Assert-FileHash $target $item.dll_sha256
    } elseif ($VerifyOnly) { throw "Missing $target. Run Build.cmd to restore the NVIDIA libraries." }
    else { $missing += $item }
}
if ($files.Count) { throw 'Incomplete NVIDIA component inventory.' }
if (!$missing.Count) { return }

Add-Type -AssemblyName System.IO.Compression
if ($ArchiveDirectory) { $ArchiveDirectory = (Resolve-Path -LiteralPath $ArchiveDirectory).ProviderPath }
else {
    Add-Type -AssemblyName System.Net.Http
    if ($PSVersionTable.PSVersion.Major -eq 5) { [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12 }
}

# Validate every missing package in memory before writing anything. Never extract a ZIP entry by path.
$pending = @{}
foreach ($item in $missing) {
    $bytes = Read-Archive $item
    if ($bytes.Length -ne $item.size) { throw "Incorrect NVIDIA archive length for $($item.filename)." }
    Assert-Bytes $bytes $item.sha256 $item.filename
    $prefix = [IO.Path]::GetFileNameWithoutExtension($item.filename)
    $dll = [IO.Path]::GetFileName($item.bundled_file)
    $zip = [IO.Compression.ZipArchive]::new([IO.MemoryStream]::new($bytes, $false))
    try {
        $null = Read-Entry $zip "$prefix/LICENSE" $inventory.license_sha256
        $pending[$dll] = Read-Entry $zip "$prefix/bin/$dll" $item.dll_sha256
    }
    finally { $zip.Dispose() }
}
foreach ($dll in $pending.Keys) {
    $path = Join-Path $native.FullName $dll
    $temp = "$path.$([guid]::NewGuid().ToString('N')).tmp"
    $stream = [IO.File]::Open($temp, [IO.FileMode]::CreateNew)
    try { $stream.Write($pending[$dll], 0, $pending[$dll].Length) }
    finally { $stream.Dispose() }
    [IO.File]::Move($temp, $path)
    Write-Host "Restored $dll from the verified NVIDIA archive."
}
