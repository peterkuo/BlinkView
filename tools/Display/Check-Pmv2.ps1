param(
    [Parameter(Mandatory=$true)][string]$Candidate,
    [switch]$KeepRun
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath "$PSScriptRoot\..\..").Path
$exe = (Get-Item -LiteralPath $Candidate).FullName
$manifest = Join-Path (Split-Path $exe) 'BlinkView.pmv2.manifest'
if (!(Test-Path -LiteralPath $manifest) -or
    ![Text.Encoding]::UTF8.GetString([IO.File]::ReadAllBytes($exe)).Contains('PerMonitorV2,PerMonitor')) {
    throw 'Supply BlinkView.exe from Build.cmd <fresh output directory> --pmv2.'
}
$id = 'display-pmv2-' + [guid]::NewGuid().ToString('N')
$results = "$root\tmp\results\$id"
$job = "$root\tmp\$id"
New-Item -ItemType Directory -Path $results,$job | Out-Null
Write-Output "Report directory $results"
$files = @($exe,"$root\BlinkView\BlinkView.exe.config") +
    @(Get-ChildItem -LiteralPath "$root\BlinkView" -File -Filter '*.dll' | ForEach-Object { $_.FullName })
$copies = foreach ($file in $files) {
    $name = if ($file.EndsWith('.config')) { 'DisplayProbe.exe.config' } else { Split-Path $file -Leaf }
    [pscustomobject]@{ Source=$file; Copy="$job\$name"; Hash=(Get-FileHash -LiteralPath $file).Hash }
}
$copies | Export-Csv "$results\copies.csv" -NoTypeInformation -Encoding UTF8
foreach ($item in $copies) {
    [IO.File]::Copy($item.Source,$item.Copy,$false)
    if ((Get-FileHash -LiteralPath $item.Copy).Hash -ne $item.Hash) { throw 'Input copy mismatch.' }
}
$fx = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$probe = "$job\DisplayProbe.exe"
& "$fx\csc.exe" /nologo /langversion:5 /codepage:65001 /target:winexe /platform:x64 "/out:$probe" "/win32manifest:$manifest" /r:System.Xaml.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll "/r:$fx\WPF\WindowsBase.dll" "/r:$fx\WPF\PresentationCore.dll" "/r:$fx\WPF\PresentationFramework.dll" "$PSScriptRoot\DisplayProbe.cs"
if ($LASTEXITCODE) { throw 'Display probe compilation failed.' }
Get-FileHash -LiteralPath @($exe,$manifest,$probe,$PSCommandPath,"$PSScriptRoot\DisplayProbe.cs","$root\tools\ReaderDesktop.cs") |
    Export-Csv "$results\inputs.csv" -NoTypeInformation -Encoding UTF8
(Get-Item -LiteralPath $exe).VersionInfo.FileVersion | Set-Content -LiteralPath "$results\version.txt"
if (!('ReaderDesktop' -as [type])) { Add-Type -Path "$root\tools\ReaderDesktop.cs" }
$report = "$results\checks.txt"
Push-Location -LiteralPath $job
try {
    $rc = [ReaderDesktop]::Run($probe,('"{0}" "{1}"' -f $probe,$report),$null,45000)
} finally { Pop-Location }
if (Test-Path -LiteralPath $report) { Get-Content -LiteralPath $report }
if ($rc -ne 0 -or !(Test-Path -LiteralPath $report)) { throw "Display probe failed ($rc)." }
if ($KeepRun) { return }
if (!('VerifiedTestCopy' -as [type])) { Add-Type -Path "$root\tools\VerifiedTestCopy.cs" }
foreach ($item in $copies) {
    if ((Get-FileHash -LiteralPath $item.Source).Hash -ne $item.Hash) { throw 'Source changed. Retaining copies.' }
}
foreach ($item in $copies) {
    if ($item.Copy.EndsWith('.dll')) {
        [VerifiedTestCopy]::RemoveLibraryCopy($job,$item.Copy,$item.Source)
    } else {
        [VerifiedTestCopy]::Remove($job,$item.Copy,$item.Hash)
    }
}
