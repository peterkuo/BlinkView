#requires -Version 5.1
# Disposable MSIX lab only. No installer, service, default association or global input.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$AliasPath,
    [Parameter(Mandatory)][string]$Exe,
    [Parameter(Mandatory)][string]$Family,
    [Parameter(Mandatory)][ValidateSet('1448','1449')][string]$Version
)
. "$PSScriptRoot\..\TrustLab1449\Guard.ps1"
if (!$upgrade -or ![Environment]::Is64BitProcess) { throw 'Only the x64 upgrade job can run this probe.' }
$pkg = Get-AppxPackage -Name BlinkView.LocalPreflight
if (!$pkg -or $pkg.Status -ne 'Ok' -or $pkg.Version -ne "1.0.$Version.0" -or
    $pkg.PackageFamilyName -cne $Family -or $Exe -ne "$($pkg.InstallLocation)\BlinkView\BlinkView.exe" -or
    $AliasPath -ne "$env:LOCALAPPDATA\Microsoft\WindowsApps\BlinkViewStore.exe" -or
    !(Test-Path -LiteralPath $AliasPath) -or !(Test-Path -LiteralPath $Exe)) {
    throw 'Unexpected MSIX test identity or alias'
}
if (Get-Process -Name Everything,Everything64,BlinkView -ErrorAction SilentlyContinue) { throw 'Lab not idle' }
if (Get-Service -Name 'Everything*' -ErrorAction SilentlyContinue) { throw 'Expected a VM with no Everything service' }

# The current -1.5a download redirects to beta. Lock the older alpha itself.
# https://www.voidtools.com/forum/viewtopic.php?t=14152
# Both hashes measured from the fixed vendor release. Verify vendor signature too.
$archiveHash = '41A372703EF26DEAD7FD5245FA708791E5BB72C3532C0A44995324C6B54EE198'
$programHash = 'C7CF745B3145EB1D923734FE0AE11D816C9FA1A2CFD78B3701E7EF1BD85BDE01'
$zip = Join-Path $work 'Everything-1.5.0.1404a.x64.zip'
$dir = (New-Item -ItemType Directory -Path "$work\Everything-$Version").FullName
$program = Join-Path $dir 'Everything.exe'
if (!(Test-Path -LiteralPath $zip)) {
    Invoke-WebRequest -UseBasicParsing -Uri 'https://www.voidtools.com/Everything-1.5.0.1404a.x64.zip' -OutFile $zip -TimeoutSec 45
}
if ((Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash -cne $archiveHash) { throw 'Unexpected Everything 1.5a archive' }
Add-Type -AssemblyName System.IO.Compression.FileSystem
$opened = [IO.Compression.ZipFile]::OpenRead($zip)
try {
    if ($opened.Entries.Count -ne 1 -or $opened.Entries[0].FullName -cne 'Everything.exe') { throw 'Unexpected archive contents' }
    [IO.Compression.ZipFileExtensions]::ExtractToFile($opened.Entries[0], $program)
} finally { $opened.Dispose() }
if ((Get-FileHash -LiteralPath $program -Algorithm SHA256).Hash -cne $programHash) { throw 'Unexpected Everything 1.5a executable' }
$sig = Get-AuthenticodeSignature -FilePath $program
if ($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Subject -notmatch '^CN=voidtools PTY LTD,') {
    throw "Cannot verify Everything 1.5.0.1404a signature ($($sig.Status))"
}
Write-Host "PASS voidtools signed Everything 1.5.0.1404a x64 $programHash"
$probe = Join-Path $dir 'EverythingProbe.exe'
& "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /langversion:5 /codepage:65001 /target:exe /platform:x64 /r:System.Drawing.dll "/out:$probe" "$PSScriptRoot\EverythingProbe.cs"
if ($LASTEXITCODE) { throw 'Everything probe compilation failed' }
& $probe $AliasPath $Exe $Family $pkg.PackageFullName $Version
if ($LASTEXITCODE) { throw "Everything Custom Open 1 failed on $Version" }
if (Get-Service -Name 'Everything*' -ErrorAction SilentlyContinue) { throw 'Unexpected Everything service after test' }
if (Get-Process -Name Everything,Everything64,BlinkView -ErrorAction SilentlyContinue) { throw 'Unexpected remaining processes after test' }
