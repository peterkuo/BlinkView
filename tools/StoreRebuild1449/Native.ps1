#requires -Version 7.2
# Run as a separate GitHub-hosted Windows Server job, timeout-minutes: 30.
# The scripts we test come from the signed-off 1449 release inputs, not HEAD.
[CmdletBinding()]
param()
. "$PSScriptRoot/Lab.ps1"
$work = New-RebuildDirectory "$env:RUNNER_TEMP\bv49n"
$clock = [Diagnostics.Stopwatch]::StartNew()
$env:TMP = $env:TEMP = $work

function Get-PinnedArchive([string]$File,[string]$Uri,[string]$Digest,[long]$Size) {
    $out = Join-Path $work $File
    & curl.exe --disable -fsSL --proto '=https' --proto-redir '=https' --max-time 90 --max-filesize $Size -o $out $Uri
    if ($LASTEXITCODE -or (Get-FileHash -LiteralPath $out).Hash -ine $Digest) {
        throw "Missing or unverified $File"
    }
    Write-Host "PASS verified $File SHA256=$Digest"
}

$url='https://github.com/peterkuo/BlinkView/releases/download/v0.99.1449'
Get-PinnedArchive 'source.zip' "$url/BlinkView-v0.99.1449-source.zip" '15F029604F8D4826CF2C105046C7F38497EF73C9D6B55B9F1B816636D8A4B68E' 40000000
Get-PinnedArchive 'portable.zip' "$url/BlinkView-v0.99.1449-win64-public-portable.zip" '3CC70EE29E647848A934FED732257AE65B69FF22CF385850C68466146B652989' 40000000
Get-PinnedArchive 'compiler.zip' 'https://github.com/mstorsjo/llvm-mingw/releases/download/20251216/llvm-mingw-20251216-ucrt-x86_64.zip' '2D96A4B758F7F8DEAEC5065833FE025AA53CFC5F704D0524002510984DA0CCF4' 181343612
Get-PinnedArchive 'nvrtc.whl' 'https://files.pythonhosted.org/packages/52/de/823919be3b9d0ccbf1f784035423c5f18f4267fb0123558d58b813c6ec86/nvidia_cuda_nvrtc_cu12-12.9.86-py3-none-win_amd64.whl' '72972EBDCF504D69462D3BCD67E7B81EDD25D0FB85A2C46D3EA3517666636349' 76408187
foreach ($file in 'source.zip','portable.zip','nvrtc.whl') {
    [IO.Compression.ZipFile]::ExtractToDirectory("$work\$file",(Join-Path $work ([IO.Path]::GetFileNameWithoutExtension($file))))
}
$src = "$work\source"
$recipe = 'tools\Raw\Public1447\Rebuild.ps1'
if ((Get-FileHash -LiteralPath "$src\$recipe").Hash -cne 'BE86EF01AC88236253B310EE03FD97550E5A44AF5432620EDEBA939953A890D0') {
    throw 'Unexpected 1449 rebuild script'
}
# Keep the native working tree separate from the original 472 input files.
$null=New-Item -ItemType Directory -Path "$work\tools\Raw\Public1447"
Copy-Item -LiteralPath "$src\$recipe" -Destination "$work\$recipe"
Push-Location $work
try {
    # 1449 uses the same public rebuild recipe as 1447. This also checks
    # nested sources, compiler, runtime and individual DLL/PTX digests.
    $argsBuild = @('-NoProfile','-NonInteractive','-File',$recipe,'-Tag','n',
                   '-SourceDirectory', '.\source\BlinkView\licenses\libraw\bayer',
                   '-CompilerArchive', '.\compiler.zip','-NvrtcDir','.\nvrtc\nvidia\cuda_nvrtc\bin')
    $job = Start-Process -FilePath "$PSHOME\pwsh.exe" -ArgumentList $argsBuild -WorkingDirectory $work -WindowStyle Hidden -PassThru -RedirectStandardOutput "$work\build.stdout" -RedirectStandardError "$work\build.stderr"
    $result = "$work\tmp\results\n"
    while (!$job.WaitForExit(45000)) {
        Write-Host "Native elapsed $([int]$clock.Elapsed.TotalSeconds)s"
        if ($clock.Elapsed.TotalMinutes -gt 24) {
            if (!$job.HasExited) { $job.Kill($true) }
            throw 'Native build exhausted the disposable job budget'
        }
    }
    $job.WaitForExit()
    Get-Content -LiteralPath "$work\build.stdout" -Tail 10
    if ($job.ExitCode -ne 0) {
        Get-Content -LiteralPath "$work\build.stderr" -Tail 18
        if (Test-Path "$result\tmp\results\rs\build.log") {
            Get-Content -LiteralPath "$result\tmp\results\rs\build.log" -Tail 6 | ForEach-Object { $_.Substring(0,[Math]::Min(400,$_.Length)) }
        }
        throw "Native rebuild failed $($job.ExitCode)"
    }
    foreach ($row in Import-Csv -LiteralPath "$result\rebuilt.csv") {
        $file = [IO.Path]::GetFileName($row.Path)
        $official = "$work\portable\BlinkView\native\bayer\$file"
        if ((Get-FileHash -LiteralPath $official).Hash -cne $row.Hash) { throw "Different native result $file" }
        Write-Host "PASS native $file SHA256=$($row.Hash)"
    }
    $build = Get-Content -Raw -LiteralPath "$result\build.json" | ConvertFrom-Json
    $links = @(& "$PSScriptRoot\Relink.ps1" -Build $build -Destination "$work\variant")
    if ($links.Count -ne 3) { throw 'Expected three replacement DLLs' }
    foreach ($item in $links) {
        Write-Host "PASS relinked $($item.Name) kept $($item.OriginalExports) exports plus marker SHA256=$($item.NewSHA256)"
    }

    # Repeat the self-contained offline managed rebuild test in this VM.
    # Never transport compiled artifacts across jobs or upload them.
    & "$PSHOME\pwsh.exe" -NoProfile -File "$PSScriptRoot\GetSamples.ps1" -Work "$work\samples"
    if ($LASTEXITCODE) { throw 'Sample preparation failed' }
    $test = "$work\managed"
    & powershell.exe -NoProfile -NonInteractive -File "$PSScriptRoot\Rebuild.ps1" -Source $src -Portable "$work\portable\BlinkView" -Work $test -Samples "$work\samples"
    if ($LASTEXITCODE) { throw 'Managed/RAF rebuild failed' }
    $app = "$test\src\BlinkView"
    foreach ($link in $links) {
        $dst = "$app\native\bayer\$($link.Name)"
        if ((Get-FileHash -LiteralPath $dst).Hash -cne $link.OldSHA256) { throw "Incorrect initial DLL $dst" }
        [IO.File]::Copy("$work\variant\$($link.Name)",$dst,$true)
        if ((Get-FileHash -LiteralPath $dst).Hash -cne $link.NewSHA256) { throw "Wrong replacement $dst" }
    }
    & "$test\RawCheck.exe" $app "$test\inputs" "$test\variant.csv"
    if ($LASTEXITCODE) { throw 'Native worker comparison failed' }
    if (Compare-Object (Get-Content "$test\original.csv") (Get-Content "$test\variant.csv")) {
        throw 'Native variant changed the tested RGB or geometry'
    }
    $routes = (Import-Csv "$test\variant.csv").Mode
    foreach ($mode in '--raw-session-raf','--raw-session-xtrans','--raw-bayer') {
        if ($mode -notin $routes) { Write-Warning "UNTESTED actual worker $mode" }
    }
    Write-Host "PASS native CPU variants matched tested inputs. Seconds=$([int]$clock.Elapsed.TotalSeconds). GPU execution not tested."
} finally { Pop-Location }
