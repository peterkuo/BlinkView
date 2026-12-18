#requires -Version 7.0
# Keep the entire test tree (including SDK startup and all WPF children)
# on an isolated desktop. Fail closed if Windows cannot create one.
param([Parameter(Mandatory)][string]$Portable,
      [Parameter(Mandatory)][string]$Lite,
      [Parameter(Mandatory)][string]$Sdk)
$ErrorActionPreference='Stop'
$runner = Join-Path $PSHOME 'pwsh.exe'
if (!('ReaderDesktop' -as [type])) { Add-Type -Path "$PSScriptRoot/ReaderDesktop.cs" }
$log = Join-Path (Split-Path -Parent $Lite) ("isolated-" + [guid]::NewGuid().ToString('N') + ".log")
$script = [IO.Path]::ChangeExtension($log, '.ps1')
@'
param($Tools,$Portable,$Lite,$Sdk,$Log)
$ErrorActionPreference='Stop'
Start-Transcript -LiteralPath $Log
try {
    & "$Tools/test_desktop_release.ps1" -CandidateZip $Portable -BundledPlugins
    & "$Tools/test_desktop_release.ps1" -CandidateZip $Portable -PdfRuntimeOnly
    & "$Tools/test_desktop_release.ps1" -CandidateZip $Portable -UxReviewOnly
    & "$Tools/test_desktop_release.ps1" -CandidateZip $Lite -PublicPluginSdk $Sdk
    Write-Host 'PASS isolated beta desktop suite'
} catch {
    Write-Host $_.Exception.Message
    Write-Host $_.ScriptStackTrace
    exit 1
} finally { Stop-Transcript }
'@ | Set-Content -LiteralPath $script -Encoding utf8
$argsLine = '"{0}" -NoLogo -NoProfile -NonInteractive -File "{1}" "{2}" "{3}" "{4}" "{5}" "{6}"' -f $runner,$script,$PSScriptRoot,$Portable,$Lite,$Sdk,$log
$code = [ReaderDesktop]::Run($runner,$argsLine,$null,600000)
$output = Get-Content -LiteralPath $log -Encoding utf8
$output | Where-Object { $_ -match '^PASS|^Isolated desktop:|^Desktop validation output:' }
if ($code -or $output -notcontains 'PASS isolated beta desktop suite') {
    $output | Select-Object -Last 18
    throw "Isolated release tests failed ($code). See $log"
}
