#requires -Version 7.3
param([Parameter(Mandatory)][string]$App)
. "$PSScriptRoot/Guard.ps1"
if (!$fresh) {throw 'Only inspect the clean install'}

# WACK #89 names four .tar.gz archives. Keep the original sources byte for
# byte. Read headers and member contents in memory without extracting them.
$archives = @{
    'LibRaw-0.22.3.tar.gz'='789F3C33466210A1A0907F747A97C715D21BBF4AF712F257FCBBD90111B227E4'
    'raf\LibRaw-0.22.3-git.tar.gz'='7EDF96C5B70CFF88980A02AB0FC8AF125CB6A4A377985573C654439D9D02355C'
    'raf\LibRaw-cmake-eb98e432.tar.gz'='3CD218BF6D1254DE86E27269541277FBFC5BAE57A9002CE0B46FBE2A97088B43'
    'raf\conda-recipe.tar.gz'='6C43964CD344784F052F84AAC3DD3EDAEF8B4F089E04458AF00849B1DC6F7FC9'
}
foreach ($rel in $archives.Keys) {
    $file = Join-Path "$App\licenses\libraw" $rel
    if ((Get-FileHash -LiteralPath $file).Hash -cne $archives[$rel]) {throw "Different archive $rel"}
    $members=0
    $files=0
    $stream=[IO.File]::OpenRead($file)
    try {
        $gzip=[IO.Compression.GZipStream]::new($stream,[IO.Compression.CompressionMode]::Decompress)
        $tar=[System.Formats.Tar.TarReader]::new($gzip)
        try {
            while ($null -ne ($entry=$tar.GetNextEntry())) {
                $members++
                # git archive includes a PAX global metadata record (commit id).
                # Identify it by the parsed type, not by a spoofable file name.
                if ($entry -is [System.Formats.Tar.PaxGlobalExtendedAttributesTarEntry]) {
                    if ($null -ne $entry.DataStream) {throw 'Unexpected global PAX data stream'}
                    continue
                }
                if ($entry.EntryType -eq 'Directory') {continue}
                if ($entry.EntryType -notin 'RegularFile','V7RegularFile') {throw "Review special member $($entry.Name)"}
                $files++
                if ($entry.Name -match '\.(exe|dll|scr|ocx|com|sys|msi|cab|zip|7z|tar|gz|xz|rar)$') {throw "Review member $($entry.Name)"}
                if ($entry.Length -lt 2) {continue}
                $s=$entry.DataStream
                $b0=$s.ReadByte()
                $b1=$s.ReadByte()
                if ($b0 -lt 0 -or $b1 -lt 0) {throw "Truncated member $($entry.Name)"}
                if ($b0 -eq 0x4D -and $b1 -eq 0x5A) {throw "Review MZ header $($entry.Name)"}
                $s.CopyTo([IO.Stream]::Null)
            }
        } finally {$tar.Dispose()}
    } finally {$stream.Dispose()}
    if (!$files) {throw "No files in $rel"}
    Write-Host "PASS WACK89 evidence $rel matches SHA256 members=$members regular=$files MZ=0"
}

# WACK #92 reports it could not parse the binary. Read the installed PE's
# manifest resource with the SDK and compare it to the runtime observations.
$mt = Get-ChildItem (Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Windows Kits\10\bin\10.*\x64\mt.exe') |
    Sort-Object FullName -Descending | Select-Object -First 1
if (!$mt) {throw 'Missing SDK manifest tool'}
$out = "$work\installed-app.manifest"
& $mt.FullName '-nologo' "-inputresource:$App\BlinkView.exe;#1" "-out:$out"
if ($LASTEXITCODE -or !(Test-Path -LiteralPath $out)) {throw 'Manifest extraction failed'}
$manifest = [xml](Get-Content -LiteralPath $out -Raw)
$dpi = $manifest.SelectSingleNode("//*[local-name()='dpiAware' and namespace-uri()='http://schemas.microsoft.com/SMI/2005/WindowsSettings']")
$level = $manifest.SelectSingleNode("//*[local-name()='requestedExecutionLevel']")
if (!$dpi -or $dpi.InnerText.Trim() -ne 'true' -or $level.level -ne 'asInvoker' -or $level.uiAccess -ne 'false') {throw 'Check DPI and UAC declaration'}
Write-Host 'PASS WACK92 evidence installed manifest dpiAware=true asInvoker uiAccess=false'
