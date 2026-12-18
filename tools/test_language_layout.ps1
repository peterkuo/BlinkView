param([Parameter(Mandatory=$true)][string]$CandidateZip)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$run = Join-Path $root ('tmp/lang-layout-' + [Guid]::NewGuid().ToString('N').Substring(0,8))
New-Item -ItemType Directory -Path $run | Out-Null
Expand-Archive -LiteralPath $CandidateZip -DestinationPath $run
$dir = Join-Path $run 'BlinkView'
$probe = Join-Path $dir 'LanguageLayoutProbe.exe'
$log = Join-Path $run 'layout.log'
Write-Host "Layout log: $log"
$fx = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$refs = 'WindowsBase','PresentationCore','PresentationFramework' | ForEach-Object { '/reference:' + (Join-Path $fx "WPF\$_.dll") }
& "$fx\csc.exe" /nologo /langversion:5 /codepage:65001 /platform:x64 "/out:$probe" @refs "/reference:$fx\System.Xaml.dll" "$PSScriptRoot\LanguageLayoutProbe.cs"
if ($LASTEXITCODE -ne 0) { throw 'Could not compile language probe.' }
Copy-Item -LiteralPath "$dir\BlinkView.exe.config" -Destination "$probe.config"
if (-not ('ReaderDesktop' -as [type])) { Add-Type -Path "$PSScriptRoot\ReaderDesktop.cs" }
$code = [ReaderDesktop]::Run($probe,('"{0}" "{1}"' -f $probe,$log),$null,240000)
Get-Content -LiteralPath $log -Encoding UTF8
if ($code -ne 0) { throw "Language probe failed ($code)" }
