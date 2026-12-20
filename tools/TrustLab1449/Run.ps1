#requires -Version 7.2
. "$PSScriptRoot/Guard.ps1"
$os = Get-CimInstance Win32_OperatingSystem
Write-Host "P0 VM $($os.Caption) $($os.Version) image $env:ImageVersion"
Write-Host "P0 UAC=$((Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System').EnableLUA) identity=$([Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator))"
Get-Service AppXSvc,StateRepository | Format-Table Name,Status,StartType
New-Item -ItemType Directory -Path $work | Out-Null
function Get-VerifiedPortable([string]$build,[string]$digest) {
    $zip = "$work\$build.zip"
    curl.exe -fsSL --proto '=https' --proto-redir '=https' --retry 2 -o $zip "https://github.com/peterkuo/BlinkView/releases/download/v0.99.$build/BlinkView-v0.99.$build-win64-public-portable.zip"
    if ($LASTEXITCODE -or (Get-FileHash $zip).Hash -cne $digest) { throw "Unverified Portable $build" }
    Write-Host "PASS verified $build $digest"
}
$sha49 = '3CC70EE29E647848A934FED732257AE65B69FF22CF385850C68466146B652989'
Get-VerifiedPortable '1449' $sha49
Expand-Archive -LiteralPath "$work\1449.zip" -DestinationPath "$work\base"
$exe = @(Get-ChildItem "$work\base" -Filter BlinkView.exe -Recurse)
if ($exe.Count -ne 1 -or (Get-FileHash $exe[0].FullName).Hash -cne 'BC2C58584996948563B43FDB88FDFFFC375574AFDFB3C390D85049444B050DAA') { throw 'Unexpected EXE' }
& "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /langversion:5 /platform:x64 /r:System.Drawing.dll /r:System.IO.Compression.dll "/out:$work\Probe.exe" "$PSScriptRoot\Probe.cs"
if ($LASTEXITCODE) { throw 'Compile' }
if (!$fresh) {
    foreach ($kind in 'jpg','png','cbz','pdf') {
        & "$work\Probe.exe" $kind $exe[0].FullName
        if ($LASTEXITCODE) { throw "Portable $kind failed" }
    }
    & "$work\Probe.exe" scope portable $exe[0].FullName
    Get-Content "$work\portable.result"
    if ($LASTEXITCODE) { throw 'Portable catalog' }
}
$sdk = "$work\sdk.nupkg"
curl.exe -fsSL --proto '=https' --proto-redir '=https' --retry 2 -o $sdk 'https://api.nuget.org/v3-flatcontainer/microsoft.windows.sdk.buildtools/10.0.28000.3231/microsoft.windows.sdk.buildtools.10.0.28000.3231.nupkg'
if ($LASTEXITCODE) { throw 'Download SDK' }
function New-VerifiedMsix([string]$build,[string]$digest) {
    & "$PSScriptRoot/../MsixPreflight/Check.ps1" -SdkPackage $sdk -PortableZip "$work\$build.zip" -PortableSha256 $digest -Build $build -KeepRun
    $reports = @(Get-ChildItem "$env:GITHUB_WORKSPACE/tmp/results/msix-$build-*/summary.json")
    if ($reports.Count -ne 1) { throw "No unique preflight $build" }
    $meta = Get-Content -LiteralPath $reports[0].FullName -Raw | ConvertFrom-Json
    if ($meta.PortableFilesMatched -ne 180 -or !$meta.BlocksMatched -or $meta.SourceSHA256 -ne $digest) { throw 'Preflight failed' }
    Copy-Item -LiteralPath $meta.UnsignedPackage -Destination "$work\$build.msix"
}
$sha48 = 'F5BA24EE8A41E7922D6D09CF92D18EB331507D98895C413187EE4C044AD00229'
if (!$fresh) {
    Get-VerifiedPortable '1448' $sha48
    Expand-Archive -LiteralPath "$work\1448.zip" -DestinationPath "$work\old"
    New-VerifiedMsix 1448 $sha48
}
New-VerifiedMsix 1449 $sha49
& "$env:windir\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -File "$PSScriptRoot\Install.ps1"
if ($LASTEXITCODE) { throw 'AppX test failed' }
