param([Parameter(Mandatory=$true)][string]$Candidate)
$ErrorActionPreference = 'Stop'
$exe = (Get-Item -LiteralPath $Candidate).FullName
$root = Split-Path $PSScriptRoot
$dir = Join-Path $root ('tmp\results\smoke-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $dir | Out-Null
$fx = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$probe = "$dir\Smoke.exe"
& "$fx\csc.exe" /nologo /langversion:5 /target:winexe /platform:x64 "/out:$probe" "$PSScriptRoot\Review1470\Smoke.cs"
if ($LASTEXITCODE) {throw 'Smoke build failed'}
if (!('ReaderDesktop' -as [type])) {Add-Type -Path "$PSScriptRoot\ReaderDesktop.cs"}
$report = "$dir\result.txt"
(Get-FileHash -LiteralPath $exe).Hash | Set-Content "$dir\sha256.txt"
$rc = [ReaderDesktop]::Run($probe,('"{0}" "{1}" "{2}"' -f $probe,$exe,$report),$null,40000)
if (Test-Path -LiteralPath $report) {Get-Content -LiteralPath $report}
if ($rc -ne 0 -or !(Test-Path -LiteralPath $report)) {throw "Smoke failed $rc ($dir)"}
