#requires -Version 7.0
# Run from a Git checkout. Only the reviewed snapshot enters the build.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Destination,
    [string]$Tree = 'HEAD',
    [string]$Python = 'python',
    [Parameter(Mandatory)][string]$Toolchain,
    [string]$WebpTestArchive
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$Toolchain = (Resolve-Path -LiteralPath $Toolchain).Path
if ($WebpTestArchive) { $WebpTestArchive = (Resolve-Path -LiteralPath $WebpTestArchive).Path }
$assembly = git -C $root show "${Tree}:BlinkView/AssemblyInfo.cs"
if ($LASTEXITCODE -or ($assembly -join "`n") -notmatch 'Display\s*=\s*"(0\.99\.\d{4})"') { throw 'Cannot read version from the selected Git tree' }
$version = $Matches[1]
$prefix = "BlinkView-v$version"
$dest = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination)
if (Test-Path -LiteralPath $dest) { throw "Use a new destination: $dest" }
$run = (New-Item -ItemType Directory -Path (Join-Path $root ('tmp/beta-' + [guid]::NewGuid().ToString('N').Substring(0,8)))).FullName
$work = Join-Path $run 'src'
$stage = (New-Item -ItemType Directory -Path (Join-Path $run 'assets')).FullName
Write-Host "Validation workspace: $run"
function Assert-NativeSuccess([string]$Step) {
    if ($LASTEXITCODE -ne 0) { throw "$Step failed with exit code $LASTEXITCODE" }
}
Push-Location $root
try {
    $source = Join-Path $stage "$prefix-source.zip"
    & $Python -B tools/export_source.py $source --tree $Tree
    Assert-NativeSuccess 'Public source export'
    (Get-FileHash -LiteralPath $source).Hash | Set-Content -LiteralPath "$run/source.sha256" -Encoding ascii
    Expand-Archive -LiteralPath $source -DestinationPath $work
    Set-Location -LiteralPath $work
    & .\BlinkView\Build.cmd
    Assert-NativeSuccess 'Application build'
    & .\BlinkView\BuildPlugins.cmd
    Assert-NativeSuccess 'Plug-in build'
    & .\tools\Raw\BayerPackage.ps1
    $sensor = & .\tools\Culling1447\SensorBuild.ps1 -Toolchain $Toolchain
    $helper = Join-Path $sensor 'BlinkView/plugins/photo-info/BlinkViewSensor.exe'
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tools\validate_lang.ps1
    Assert-NativeSuccess 'Language validation'
    # The SDK tests need a host with no providers installed. Keep it out of the release.
    $fixture = Join-Path $run 'sdk-fixture'
    & .\tools\package_release.ps1 -LiteOnly -ExpectedVersion "v$version" -OutputDirectory $fixture
    # RAW packaging intentionally requires a fresh directory. Publish only the
    # checked universal build, never the SDK fixture or the private trial.
    $raw = Join-Path $run 'raw'
    & .\tools\package_release.ps1 -PublicPortableOnly -RawPublicCandidate -SensorExecutable $helper -ExpectedVersion "v$version" -OutputDirectory $raw
    & .\tools\package_plugin_sdk.ps1 -OutputDirectory $stage
    $portable = Join-Path $stage "$prefix-win64-public-portable.zip"
    Copy-Item -LiteralPath "$raw/$prefix-win64-public-raw-rc.zip" -Destination $portable
    $sdk = Join-Path $stage 'BlinkView-plugin-sdk-v1.zip'
    $unpack = Join-Path $run 'portable'
    Expand-Archive -LiteralPath $portable -DestinationPath $unpack
    $app = Join-Path $unpack 'BlinkView'
    if ((Get-FileHash "$app/BlinkView.exe").Hash -ne (Get-FileHash .\BlinkView\BlinkView.exe).Hash) { throw 'Portable executable mismatch' }
    $cc = "$app/plugins/pdf-text/opencc"
    [IO.File]::WriteAllText("$run/input.txt",([string][char]0x6c49 + [char]0x8bed))
    & "$cc/bin/opencc.exe" -c "$cc/share/opencc/s2tw.json" -i "$run/input.txt" -o "$run/result.txt"
    Assert-NativeSuccess 'Bundled OpenCC'
    if ([IO.File]::ReadAllText("$run/result.txt").Trim() -cne ([string][char]0x6f22 + [char]0x8a9e)) { throw 'OpenCC output mismatch' }
    Write-Host 'PASS bundled OpenCC s2tw'
    # The animation fixtures require ffmpeg.exe even when WIC supports WebP.
    # Both test roots are disposable. All distributable archives are sealed
    # before extracting the pinned codec. Desktop probes unpack the original ZIP.
    if ($WebpTestArchive) {
        $package = 'ffmpeg-N-129410-g7deb6639f9-win64-lgpl-shared'
        if ((Get-FileHash -LiteralPath $WebpTestArchive).Hash -ne 'DAC96D65FE5FD1DA67489BF0502AC1CD5507D39898603E54EE51EE5FCBD9BE9C') {
            throw 'WebP test dependency hash mismatch'
        }
        $codecDir = (New-Item -ItemType Directory -Path "$app/native/ffmpeg").FullName
        $reviewCodec = (New-Item -ItemType Directory -Path "$work/BlinkView/native/ffmpeg").FullName
        $zip = [IO.Compression.ZipFile]::OpenRead($WebpTestArchive)
        try {
            foreach ($file in 'ffmpeg.exe','ffprobe.exe','avcodec-63.dll','avdevice-63.dll','avfilter-12.dll','avformat-63.dll','avutil-61.dll','swresample-7.dll','swscale-10.dll') {
                $entry = $zip.GetEntry("$package/bin/$file")
                if (!$entry) { throw "Missing WebP test dependency $file" }
                [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $codecDir $file))
                Copy-Item -LiteralPath (Join-Path $codecDir $file) -Destination $reviewCodec
            }
        } finally { $zip.Dispose() }
        Write-Host 'WebP fixtures and self-test with FFmpeg in disposable test copies only'
    }
    $started = Get-Date
    & .\BlinkView\TestReview64.cmd --pdfium | Tee-Object -FilePath "$run/review.log"
    $reviewExit = $LASTEXITCODE
    if ($reviewExit) {
        if ($env:GITHUB_ACTIONS -eq 'true') {
            # Diagnostic only on the disposable CI runner. Do not print paths.
            $filter = @{LogName='Application'; ProviderName='Application Error'; Id=1000; StartTime=$started}
            foreach ($event in (Get-WinEvent -FilterHashtable $filter -ErrorAction SilentlyContinue)) {
                $fields = $event.Properties
                if ($fields.Count -gt 6 -and $fields[0].Value -eq 'TestReview64.exe') {
                    Write-Host "Core check fault module $($fields[3].Value), exception $($fields[6].Value)"
                }
            }
        }
        throw "Core checks failed with exit code $reviewExit"
    }
    if (!(Select-String -LiteralPath "$run/review.log" -Pattern '^Review64Checks PASS \(\d+ checks\)$')) {
        throw 'Incomplete core checks. Supply the pinned WebpTestArchive for animated WebP fixtures.'
    }
    & .\BlinkView\TestReview64.exe --adaptive
    Assert-NativeSuccess 'Adaptive replay'
    if (!('ReaderDesktop' -as [type])) { Add-Type -Path .\tools\ReaderDesktop.cs }
    $code = [ReaderDesktop]::Run("$app\BlinkView.exe",('"{0}\BlinkView.exe" --self-test' -f $app))
    $result = Join-Path $app 'self-test-result.txt'
    if (!(Test-Path -LiteralPath $result -PathType Leaf)) { throw "No Portable self-test report (exit $code)" }
    $lines = @(Get-Content -LiteralPath $result -Encoding utf8 -TotalCount 16)
    $lines | ForEach-Object { Write-Host "Self-test: $_" }
    if ($code -or !$lines.Count -or $lines[0] -cnotlike 'PASS:*') { throw "Portable self-test failed ($code)" }
    & .\tools\test_beta_desktop.ps1 -Portable $portable -Lite "$fixture/$prefix-win64-public-lite.zip" -Sdk $sdk
    & .\tools\test_language_layout.ps1 -CandidateZip $portable

    $names = @("$prefix-win64-public-portable.zip","$prefix-source.zip",'BlinkView-plugin-sdk-v1.zip')
    $notes = Get-Content -LiteralPath ".\docs\RELEASE-NOTES-$($version.Split('.')[-1]).md" -Encoding UTF8 -Raw
    $documented = [regex]::Matches($notes,'BlinkView-[\w.-]+\.zip').Value | Sort-Object -Unique
    if (Compare-Object $names $documented -CaseSensitive) { throw 'Unexpected download list' }
    $paths = @($names | ForEach-Object { Join-Path $stage $_ })
    & $Python -B .\tools\audit_release.py @paths
    Assert-NativeSuccess 'Archive audit'
    $hashes = foreach ($name in $names) { (Get-FileHash -LiteralPath (Join-Path $stage $name)).Hash + '  ' + $name }
    Set-Content -LiteralPath (Join-Path $stage 'SHA256SUMS.txt') -Value $hashes -Encoding ASCII
    & .\tools\verify_beta.ps1 -Directory $stage -ExpectedVersion $version
    $null = New-Item -ItemType Directory -Path $dest
    foreach ($name in $names + 'SHA256SUMS.txt') { Copy-Item -LiteralPath (Join-Path $stage $name) -Destination $dest }
    & .\tools\verify_beta.ps1 -Directory $dest -ExpectedVersion $version
    Write-Host "Private candidate ready for review: $dest"
} finally {
    Pop-Location
}
