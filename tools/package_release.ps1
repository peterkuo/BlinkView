param(
    [string]$Executable,
    [string]$ExplorerShortcut,
    [string]$OutputDirectory,
    [string]$ExpectedVersion,
    [string]$SensorExecutable,
    [string]$FullTrialRuntime,
    [switch]$LiteOnly,
    [switch]$PublicPortableOnly,
    [switch]$RawPublicCandidate,
    [switch]$UpdateCurrent
)

$ErrorActionPreference = 'Stop'
if ($FullTrialRuntime -and !$RawPublicCandidate) { throw 'The private trial must accompany a verified RAW review build.' }
if ($PublicPortableOnly -and $LiteOnly) { throw 'Choose one package type.' }
if ($RawPublicCandidate) {
    if (!$PublicPortableOnly -or $UpdateCurrent) { throw 'RAW review builds require PublicPortableOnly without UpdateCurrent.' }
    if (!$SensorExecutable) { throw 'Supply the reviewed photo-info sensor executable for the RAW candidate.' }
    if (!$OutputDirectory -or (Test-Path -LiteralPath $OutputDirectory)) { throw 'Use a new directory for the RAW review package.' }
}
$skipFfmpeg = ($LiteOnly -or $PublicPortableOnly) -and !$FullTrialRuntime
if ($UpdateCurrent -and $skipFfmpeg) { throw 'BlinkView-current requires the local portable package.' }
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$root = Split-Path -Parent $PSScriptRoot
$src = Join-Path $root 'BlinkView'
if (!$Executable) { $Executable = Join-Path $src 'BlinkView.exe' }
if (!$ExplorerShortcut) { $ExplorerShortcut = Join-Path $src 'ExplorerShortcut.exe' }
if (!$OutputDirectory) { $OutputDirectory = $root }
$Executable = (Resolve-Path -LiteralPath $Executable).Path
$ExplorerShortcut = (Resolve-Path -LiteralPath $ExplorerShortcut).Path

$assembly = Get-Content -LiteralPath (Join-Path $src 'AssemblyInfo.cs') -Raw -Encoding UTF8
if ($assembly -notmatch 'Display\s*=\s*"(\d+\.\d+\.\d+)"') { throw 'Cannot parse AppVersion.Display.' }
$version = $Matches[1]
# Local Portable includes the Bayer module since 1438 and X-Trans since 1442.
# Opt into a separate public review build. Never add RAW to Lite or turn on FFmpeg.
$includeBayer = $RawPublicCandidate -or (!$skipFfmpeg -and [version]$version -ge [version]'0.99.1438')
$bayerPaths = '^(native/bayer/|licenses/libraw/bayer/)'
if ($ExpectedVersion -and $ExpectedVersion -cne "v$version") { throw "Expected release $ExpectedVersion but source is v$version." }
if ((Get-Item -LiteralPath $Executable).VersionInfo.ProductVersion -cne $version) { throw 'Executable version does not match AppVersion.Display.' }

$sourceFiles = @{}
$hashes = @{}
$allFiles = @(Get-Content -LiteralPath (Join-Path $PSScriptRoot 'release_files.txt') |
    ForEach-Object { $_.Trim() } | Where-Object { $_ -and !($_.StartsWith('#')) })
foreach ($name in $allFiles) {
    if ($name -notmatch '^[a-zA-Z0-9_.-]+(/[a-zA-Z0-9_.-]+)*$' -or ($name.Split('/') -contains '..') -or
        ($name.Split('/') -contains '.') -or $name -match '^(plugins/|native/opencc/|BlinkView(\.plugins)?\.ini$)') {
        throw "Invalid release path: $name"
    }
    if ($skipFfmpeg -and $name.StartsWith('native/ffmpeg/',[StringComparison]::Ordinal)) { continue }
    if (!$includeBayer -and ($name.StartsWith('native/flashraw/',[StringComparison]::Ordinal) -or $name.StartsWith('licenses/flashraw/',[StringComparison]::Ordinal))) { continue }
    if (!$includeBayer -and $name -match $bayerPaths) { continue }
    if ($sourceFiles.ContainsKey($name)) { throw "Duplicate release path: $name" }
    $file = switch ($name) {
        'BlinkView.exe' { $Executable }
        'ExplorerShortcut.exe' { $ExplorerShortcut }
        default { Join-Path $src $name }
    }
    if (!(Test-Path -LiteralPath $file -PathType Leaf)) { throw "Missing release file: $file" }
    $sourceFiles[$name] = $file
    $hashes[$name] = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash
}

$verified = @{}
function Assert-ComponentHash([string]$Name, [string]$Hash) {
    $verified[$Name] = $true
    if (!$hashes.ContainsKey($Name) -or $hashes[$Name] -ine $Hash) { throw "Component inventory mismatch: $Name" }
}

foreach ($item in (Get-Content -LiteralPath $sourceFiles['ARCHIVE-COMPONENTS.json'] -Raw -Encoding UTF8 | ConvertFrom-Json)) {
    Assert-ComponentHash $item.file $item.sha256
}
$nvidia = Get-Content -LiteralPath $sourceFiles['NVIDIA-COMPONENTS.json'] -Raw -Encoding UTF8 | ConvertFrom-Json
& (Join-Path $src 'Restore-Nvidia.ps1') -VerifyOnly
Assert-ComponentHash 'licenses/NVIDIA-CUDA-12.9.1.txt' '213F2F1CC4BFECD53EB1579EDC89D6E3A024DDD2F77413B69B40E2BF3C114D84'
foreach ($item in $nvidia.bundled) { Assert-ComponentHash $item.bundled_file $item.dll_sha256 }
$nis = Get-Content -LiteralPath $sourceFiles['NIS-COMPONENTS.json'] -Raw -Encoding UTF8 | ConvertFrom-Json
foreach ($item in $nis.sha256.PSObject.Properties) { Assert-ComponentHash $item.Name $item.Value }
if (!$skipFfmpeg) {
    $ffmpeg = Get-Content -LiteralPath $sourceFiles['native/ffmpeg/SOURCE.json'] -Raw -Encoding UTF8 | ConvertFrom-Json
    foreach ($item in $ffmpeg.files) { Assert-ComponentHash ('native/ffmpeg/' + $item.name) $item.sha256 }
}
if ($FullTrialRuntime) {
    # Private trial only. Pin both the signed Microsoft offline installer and
    # the local FFmpeg inventory, corresponding sources and build recipes.
    $FullTrialRuntime = (Resolve-Path -LiteralPath $FullTrialRuntime).ProviderPath
    $trialRuntimeHash = '7ACA0477C32519E54D888102ECF02495C8C05F83D61858A73BF75958DDC29835'
    if ((Get-FileHash -LiteralPath $FullTrialRuntime).Hash -cne $trialRuntimeHash) { throw 'Unexpected VC++ installer.' }
    $signature = Get-AuthenticodeSignature -LiteralPath $FullTrialRuntime
    if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch '^CN=Microsoft Corporation,') {
        throw 'A valid Microsoft signature is required for the VC++ installer.'
    }
    Assert-ComponentHash 'native/ffmpeg/SOURCE.json' 'C2BEB52716623EBA6FB4DBA6865033C8544C1054386527401E3FCBCFF24189F5'
    Assert-ComponentHash 'native/ffmpeg/build-scripts-9acad4a9ef15.tar.gz' '27DCA8DB7B2466B6F5145168721264DE91DC9B56F50BEBC441249F92E4ACF548'
    Assert-ComponentHash 'native/ffmpeg/ffmpeg-source-f0c2c00a62.tar.gz' '5DEF94CBC0481515BD0AE26DA18CBE4ECC0415DE15B56DA770D2E380A51B7991'
}

# Include native image and PDF engines in the same binary audit as the archives.
Assert-ComponentHash 'native/libdeflate.dll' '4D027BA4267AD402508DE6C31E6B387BA1FAE87790E3C4B57AE36943D1093935'
Assert-ComponentHash 'native/libturbojpeg.dll' 'EF0D307EDED65E2057DDCE4FD155227C1B38C73D3D0AB8348D1B488E7C03E00F'
Assert-ComponentHash 'licenses/libjpeg-turbo/LICENSE.md' 'BA6BCEEBCBA0FDD35488477C2CCA8C4632CE82C74DBFBC87D886CE6FC4433579'
Assert-ComponentHash 'licenses/libjpeg-turbo/README.ijg' '75815E3BF6484201A3C3D17A1BBF10F2E8E3237F84DF10A2357EA896DB2A81D6'
Assert-ComponentHash 'native/libraw.dll' '2C4DF36D9011267FD3FFD5C23E80D69D5F42C3D503F03AC02448F5C8A7FE0FA2'
Assert-ComponentHash 'licenses/libraw/COMPONENT-NOTICES.txt' '0353E2CBD6548306F26FA3C108F4A5980B53AA007855060AE2090FB047873709'
Assert-ComponentHash 'licenses/libraw/COPYRIGHT' '574C88F5DD59414CFC896293A63DEFBC2D525A418ED413D7AB7DCC43CF79C509'
Assert-ComponentHash 'licenses/libraw/LICENSE.CDDL' '0E3098D2D54A12434715F6679EA408D57DA5E8D613C385C58ECC6FE5D30CC81F'
$librawSource = 'licenses/libraw/LibRaw-0.22.3.tar.gz'
Assert-ComponentHash $librawSource '789F3C33466210A1A0907F747A97C715D21BBF4AF712F257FCBBD90111B227E4'
$rafInventory = 'licenses/libraw/raf/SOURCE.json'
Assert-ComponentHash $rafInventory '42B802CE63062AC0B0CF6FC0FF7142101AC5960C75F3D3E2EC9C23F6B0311504'
$raf = Get-Content -LiteralPath $sourceFiles[$rafInventory] -Raw -Encoding UTF8 | ConvertFrom-Json
foreach ($item in $raf.files) { Assert-ComponentHash $item.file $item.sha256 }
if ($includeBayer) {
    $inventory = 'licenses/libraw/bayer/SOURCE.json'
    Assert-ComponentHash $inventory 'B2E154443E1C5829BF4A98F413F04CDA3E652E2708132E721C892B0877A190C2'
    $bayer = Get-Content -LiteralPath $sourceFiles[$inventory] -Raw -Encoding UTF8 | ConvertFrom-Json
    foreach ($item in $bayer.files) { Assert-ComponentHash $item.file $item.sha256 }
    foreach ($file in $sourceFiles.Keys) {
        if ($file -match $bayerPaths -and !$verified.ContainsKey($file)) { throw "Unverified Bayer asset: $file" }
    }
    foreach ($notice in 'licenses/libraw/bayer/REBUILD.md','native/bayer/libraw.dll','native/bayer/xtrans.ptx') {
        if (!(Select-String -LiteralPath $sourceFiles['THIRD-PARTY.md'] -SimpleMatch -CaseSensitive -Quiet -Pattern $notice)) {
            throw "Missing RAW component notice: $notice"
        }
    }
}
Assert-ComponentHash 'native/pdfium/pdfium.dll' 'B9324FE77556753E24443B8FF1D03B39A3AA01CCD6E56E7DEBB82922438E8965'
Assert-ComponentHash 'native/bv_webp.dll' 'F8F72427B77EEB1A27367658F09B841CCC358B7866B560A296AA2495052FB0BA'
Assert-ComponentHash 'native/bv_avif.dll' 'AECD721544F9C86ACB3BFFC1A5A96FF221E23538F0FE3800C11506535D93E9E4'
if ($includeBayer) { Assert-ComponentHash 'native/flashraw/bv_flashraw.dll' 'BCD568BFACC042D52DAB637979A16829A4CA69F20CA9AE04A36EB134E1052138' }
Assert-ComponentHash 'licenses/dotnet-maintenance-LICENSE.txt' 'CFC21F5E8BD655AE997EEC916138B707B1D290B83272C02A95C9F821B8C87310'
foreach ($name in $sourceFiles.Keys) {
    if ($name -match '\.(exe|dll)$' -and $name -notin 'BlinkView.exe','ExplorerShortcut.exe' -and !$verified.ContainsKey($name)) {
        throw "Unverified third-party binary: $name"
    }
}
$notices = @('LICENSE.txt','THIRD-PARTY.md','native/pdfium/LICENSE','native/pdfium/licenses/pdfium.txt',
    'licenses/libdeflate-LICENSE.txt','licenses/libwebp/COPYING','licenses/libavif/LICENSE-libavif.txt','licenses/libavif/COPYING-dav1d.txt','licenses/SharpDX-LICENSE.txt','licenses/NVIDIA-NIS-LICENSE.txt',
    'licenses/NVIDIA-NIS-third-party.txt','licenses/NVIDIA-CUDA-12.9.1.txt','licenses/sharpcompress/LICENSE.txt',
    'licenses/microsoft.bcl.asyncinterfaces/LICENSE.TXT','licenses/system.text.encoding.codepages/LICENSE.TXT',
    'licenses/system.threading.tasks.extensions/LICENSE.TXT')
if ($includeBayer) { $notices += 'licenses/flashraw/LICENSE.txt' }
if (!$skipFfmpeg) {
    $notices += 'native/ffmpeg/LICENSE.txt','native/ffmpeg/COPYING.LGPLv3','native/ffmpeg/COPYING.GPLv3',
        ('native/ffmpeg/ffmpeg-source-' + ($ffmpeg.ffmpeg_source.Split('/')[-1]) + '.tar.gz'),
        ('native/ffmpeg/build-scripts-' + $ffmpeg.build_scripts_snapshot.Substring(0,12) + '.tar.gz')
}
foreach ($name in $notices) {
    if (!$sourceFiles.ContainsKey($name) -or !(Get-Item -LiteralPath $sourceFiles[$name]).Length) {
        throw "Missing component notice or source: $name"
    }
}
if (!(Select-String -LiteralPath $sourceFiles['THIRD-PARTY.md'] -SimpleMatch -CaseSensitive -Quiet -Pattern 'This software is based in part on the work of the Independent JPEG Group.')) {
    throw 'Missing Independent JPEG Group acknowledgment.'
}
if (!(Select-String -LiteralPath $sourceFiles['THIRD-PARTY.md'] -SimpleMatch -CaseSensitive -Quiet -Pattern "($librawSource)")) {
    throw 'Missing link to the bundled LibRaw source.'
}
foreach ($link in $rafInventory,'licenses/libraw/raf/LICENSE.LGPL','licenses/libraw/raf/LibRaw-0.22.3-git.tar.gz') {
    if (!(Select-String -LiteralPath $sourceFiles['THIRD-PARTY.md'] -SimpleMatch -CaseSensitive -Quiet -Pattern "($link)")) {
        throw "Missing RAF component notice link: $link"
    }
}
if (Get-Content -LiteralPath $sourceFiles['links.ini'] | Where-Object { $_ -match '^\s*[^#\s]' }) {
    throw 'Only the unconfigured links.ini template can ship.'
}

function New-VerifiedZip([string]$Path, [string[]]$Names) {
    $zip = [IO.Compression.ZipFile]::Open($Path, 'Create')
    try {
        foreach ($name in $Names) {
            $entry = $zip.CreateEntry("BlinkView/$name", [IO.Compression.CompressionLevel]::Optimal)
            $entry.LastWriteTime = [DateTimeOffset]::new(2000, 1, 1, 0, 0, 0, [TimeSpan]::Zero)
            $inputStream = [IO.File]::OpenRead($sourceFiles[$name])
            try {
                $outputStream = $entry.Open()
                try { $inputStream.CopyTo($outputStream) } finally { $outputStream.Dispose() }
            } finally { $inputStream.Dispose() }
        }
    } finally { $zip.Dispose() }

    $zip = [IO.Compression.ZipFile]::OpenRead($Path)
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        if ($zip.Entries.Count -ne $Names.Count) { throw "Incorrect file count in $Path." }
        foreach ($name in $Names) {
            $entry = $zip.GetEntry("BlinkView/$name")
            if (!$entry) { throw "Missing $name in $Path." }
            $stream = $entry.Open()
            try { $hash = [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-', '') }
            finally { $stream.Dispose() }
            if ($hash -cne $hashes[$name]) { throw "Packaged file changed: $name" }
        }
    } finally {
        $sha.Dispose()
        $zip.Dispose()
    }
    Write-Host "$([IO.Path]::GetFileName($Path)): $($Names.Count) verified files"
}

$output = (New-Item -ItemType Directory -Path $OutputDirectory -Force:(!$RawPublicCandidate)).FullName
$stage = (New-Item -ItemType Directory -Path (Join-Path $output ('.blinkview-package-' + [Guid]::NewGuid().ToString('N')))).FullName
$cleanup = $true
try {
    [string[]]$names = @($sourceFiles.Keys)
    [Array]::Sort($names, [StringComparer]::Ordinal)
    $public = "BlinkView-v$version-win64-public-lite.zip"
    $portable = "BlinkView-v$version-win64-portable.zip"
    $packages = @()
    if (!$skipFfmpeg -and !$FullTrialRuntime) {
        New-VerifiedZip (Join-Path $stage $portable) $names
        $packages += $portable
    }
    $publicNames = @($names | Where-Object { !($_.StartsWith('native/ffmpeg/',[StringComparison]::Ordinal)) -and ($RawPublicCandidate -or $_ -notmatch $bayerPaths) })
    # Keep the upstream relative link working without changing the
    # local Portable inventory used by the existing in-place updater.
    $ijgLink = 'native/pdfium/licenses/README.ijg'
    $sourceFiles[$ijgLink] = Join-Path $src $ijgLink
    $hashes[$ijgLink] = (Get-FileHash -LiteralPath $sourceFiles[$ijgLink] -Algorithm SHA256).Hash
    if ($hashes[$ijgLink] -ne $hashes['native/pdfium/licenses/libjpeg_turbo.ijg']) {
        throw 'IJG notice does not match the upstream copy.'
    }
    $publicNames += $ijgLink
    if ($PublicPortableOnly) {
        $public = if ($RawPublicCandidate) { "BlinkView-v$version-win64-public-raw-rc.zip" }
                  else { "BlinkView-v$version-win64-public-portable.zip" }
        $maps = @(& (Join-Path $PSScriptRoot 'package_plugins.ps1') -SensorExecutable $SensorExecutable -FileMap)
        foreach ($map in $maps) {
            foreach ($entry in $map.GetEnumerator()) {
                $key = $entry.Key
                if ($sourceFiles.ContainsKey($key) -or !$key.StartsWith('plugins/')) { throw "Invalid plug-in entry: $key" }
                $sourceFiles[$key] = $entry.Value
                $hashes[$key] = (Get-FileHash -LiteralPath $entry.Value -Algorithm SHA256).Hash
                $publicNames += $key
            }
        }
    }
    New-VerifiedZip (Join-Path $stage $public) $publicNames
    $packages += $public
    if ($FullTrialRuntime) {
        $trial = "BlinkView-v$version-win64-full-trial.zip"
        $installer = 'prerequisites/VC_redist.x64.exe'
        $sourceFiles[$installer] = $FullTrialRuntime
        $hashes[$installer] = $trialRuntimeHash
        $trialNames = $publicNames + @($names | Where-Object { $_.StartsWith('native/ffmpeg/',[StringComparison]::Ordinal) }) + $installer
        New-VerifiedZip (Join-Path $stage $trial) $trialNames
        $packages += $trial
    }
    $sums = @($packages | ForEach-Object { (Get-FileHash -LiteralPath (Join-Path $stage $_) -Algorithm SHA256).Hash + "  $_" })
    Set-Content -LiteralPath (Join-Path $stage 'SHA256SUMS.txt') -Value $sums -Encoding ASCII

    $installed = New-Object 'System.Collections.Generic.List[string]'
    try {
        foreach ($name in $packages + 'SHA256SUMS.txt') {
            $target = Join-Path $output $name
            $candidate = Join-Path $stage $name
            if ([IO.File]::Exists($target)) { [IO.File]::Replace($candidate, $target, "$candidate.previous") }
            else { [IO.File]::Move($candidate, $target) }
            $installed.Add($name)
        }
    } catch {
        try {
            foreach ($name in $installed) {
                $target = Join-Path $output $name
                $backup = Join-Path $stage "$name.previous"
                if ([IO.File]::Exists($backup)) { [IO.File]::Replace($backup, $target, "$backup.rollback") }
                else { [IO.File]::Delete($target) }
            }
        } catch {
            $cleanup = $false
            throw "Package rollback failed. Recovery files are in $stage. $_"
        }
        throw
    }
    $sums | Write-Output
    if ($UpdateCurrent) {
        & (Join-Path $PSScriptRoot 'update_current.ps1') -Version $version -PackageDirectory $output
    }
} finally {
    if ($cleanup -and [IO.Directory]::GetParent($stage).FullName -eq $output -and
        [IO.Path]::GetFileName($stage) -match '^\.blinkview-package-[a-f0-9]{32}$') {
        Remove-Item -LiteralPath $stage -Recurse -Force
    }
}
