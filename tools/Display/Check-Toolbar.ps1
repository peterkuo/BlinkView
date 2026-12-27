param(
    [Parameter(Mandatory=$true)][string]$Candidate,
    [switch]$KeepRun
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath "$PSScriptRoot\..\..").Path
$exe = (Get-Item -LiteralPath $Candidate).FullName
$manifest = "$root\BlinkView\app.manifest"
$id = 'display-toolbar-' + [guid]::NewGuid().ToString('N')
$results = "$root\tmp\results\$id"
$job = "$root\tmp\$id"
New-Item -ItemType Directory -Path $results,$job,"$job\lang" | Out-Null
Write-Output "Report directory $results"
$files = @($exe,"$root\BlinkView\BlinkView.exe.config") +
    @(Get-ChildItem -LiteralPath "$root\BlinkView" -File -Filter '*.dll' | ForEach-Object { $_.FullName })
$languages = @(Get-ChildItem -LiteralPath "$root\BlinkView\lang" -File -Filter '*.json')
if ($languages.Count -ne 18) { throw 'Expected all 18 language packs.' }
$files += $languages.FullName
$copies = foreach ($file in $files) {
    $name = if ($file.EndsWith('.config')) { 'ToolbarProbe.exe.config' } elseif ($file.EndsWith('.json')) { 'lang\' + (Split-Path $file -Leaf) } else { Split-Path $file -Leaf }
    [pscustomobject]@{ Source=$file; Copy="$job\$name"; Hash=(Get-FileHash -LiteralPath $file).Hash }
}
$copies | Export-Csv "$results\copies.csv" -NoTypeInformation -Encoding UTF8
foreach ($item in $copies) {
    [IO.File]::Copy($item.Source,$item.Copy,$false)
    if ((Get-FileHash -LiteralPath $item.Copy).Hash -ne $item.Hash) { throw 'Input copy mismatch.' }
}
# No settings or existing media are copied into the test process.
@('Language=zh-TW','PinActionBar=0','RememberFolder=0','ReadOnlyReview=1','WindowMaximized=0',
  'FullscreenAutoHide=1','FullscreenIdleSeconds=2','UseGpuJpeg=0','DisableBackgroundPreload=1') |
    Set-Content -LiteralPath "$job\BlinkView.ini" -Encoding ASCII
[IO.File]::Copy("$job\BlinkView.ini","$results\initial.ini")
$fx = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$probe = "$job\ToolbarProbe.exe"
& "$fx\csc.exe" /nologo /langversion:5 /codepage:65001 /target:winexe /platform:x64 "/out:$probe" "/win32manifest:$manifest" /r:System.Xaml.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll "/r:$fx\WPF\WindowsBase.dll" "/r:$fx\WPF\PresentationCore.dll" "/r:$fx\WPF\PresentationFramework.dll" "$PSScriptRoot\ToolbarProbe.cs"
if ($LASTEXITCODE) { throw 'Toolbar probe compilation failed.' }
Get-FileHash -LiteralPath @($exe,$manifest,$probe,$PSCommandPath,"$PSScriptRoot\ToolbarProbe.cs","$root\tools\ReaderDesktop.cs") |
    Export-Csv "$results\inputs.csv" -NoTypeInformation -Encoding UTF8
(Get-Item -LiteralPath $exe).VersionInfo.FileVersion | Set-Content -LiteralPath "$results\version.txt"
if (!('ReaderDesktop' -as [type])) { Add-Type -Path "$root\tools\ReaderDesktop.cs" }
# Compare in memory only. If a file changes concurrently, preserve the run for review.
function Get-ProtectedSettingState {
    foreach ($dir in @("$root\BlinkView","$root\BlinkView-current","$env:LOCALAPPDATA\BlinkView")) {
        foreach ($name in @('BlinkView.ini','BlinkView.plugins.ini','links.ini','recent-folders.txt','archive-passwords.dat')) {
            $path = Join-Path $dir $name
            if (Test-Path -LiteralPath $path -PathType Leaf) { (Get-FileHash -LiteralPath $path).Hash }
            else { 'absent' }
        }
    }
}
$before = Get-ProtectedSettingState
$report = "$results\checks.txt"
Push-Location -LiteralPath $job
try {
    $rc = [ReaderDesktop]::Run($probe,('"{0}" "{1}"' -f $probe,$report),$null,90000)
} finally {
    Pop-Location
    $after = Get-ProtectedSettingState
    if (($before -join ',') -cne ($after -join ',')) {
        throw 'Protected settings changed during the probe. Inspect this run before drawing conclusions.'
    }
    'PASS unchanged settings and reading history in the development, current and LocalAppData folders' |
        Set-Content -LiteralPath "$results\protected.txt"
}
if (Test-Path -LiteralPath $report) { Get-Content -LiteralPath $report }
if ($rc -ne 0 -or !(Test-Path -LiteralPath $report)) { throw "Toolbar probe failed ($rc)." }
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
