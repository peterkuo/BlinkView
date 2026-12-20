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
$srcDigest = '15F029604F8D4826CF2C105046C7F38497EF73C9D6B55B9F1B816636D8A4B68E'
curl.exe -fsSL --proto '=https' --proto-redir '=https' --retry 2 -o "$work/source.zip" 'https://github.com/peterkuo/BlinkView/releases/download/v0.99.1449/BlinkView-v0.99.1449-source.zip'
if ($LASTEXITCODE -or (Get-FileHash "$work/source.zip").Hash -cne $srcDigest) { throw 'Unverified 1449 source' }
Expand-Archive -LiteralPath "$work\1449.zip" -DestinationPath "$work\base"
$exe = @(Get-ChildItem "$work\base" -Filter BlinkView.exe -Recurse)
if ($exe.Count -ne 1 -or (Get-FileHash $exe[0].FullName).Hash -cne 'BC2C58584996948563B43FDB88FDFFFC375574AFDFB3C390D85049444B050DAA') { throw 'Unexpected EXE' }
& "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /langversion:5 /platform:x64 /r:System.Drawing.dll /r:System.IO.Compression.dll "/out:$work\Probe.exe" "$PSScriptRoot\Probe.cs"
if ($LASTEXITCODE) { throw 'Compile' }
'public static class LabProvider { public static string Echo(string s){return "verified:"+s;} }' | Set-Content -Encoding ascii "$work\module49.cs"
& "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /langversion:5 /target:library "/out:$work\module49.dll" "$work\module49.cs"
if ($LASTEXITCODE) { throw 'Compile lab extension' }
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
$tools = "$PSScriptRoot/../MsixPreflight"
& "$PSScriptRoot/Candidate.ps1"
function New-LabTemplate {
    $tools = (New-Item -ItemType Directory -Path "$env:GITHUB_WORKSPACE/tools/TrustLabExtensions").FullName
    Copy-Item "$PSScriptRoot/../MsixPreflight/Check.ps1" -Destination $tools
    $xml = Get-Content "$PSScriptRoot/../MsixPreflight/AppxManifest.template.xml" -Raw
    $xml = $xml.Replace('<Resource Language="en-US" />','<Resource Language="en-US" /><Resource Language="zh-TW" />')
    $xml = $xml.Replace('DisplayName="BlinkView Local Preflight" Description="Local packaging test"', 'DisplayName="BlinkView" Description="Photo, comic and PDF viewer"')
    $xml = $xml.Replace('<DisplayName>BlinkView Local Preflight</DisplayName>', '<DisplayName>BlinkView</DisplayName>')
    $xml = $xml.Replace('<!-- Local structure test only. No Store identity, associations or automatic startup. -->','')
    $xml = $xml.Replace('<Package xmlns=', '<Package xmlns:com="http://schemas.microsoft.com/appx/manifest/com/windows10" xmlns:desktop4="http://schemas.microsoft.com/appx/manifest/desktop/windows10/4" xmlns:desktop5="http://schemas.microsoft.com/appx/manifest/desktop/windows10/5" IgnorableNamespaces="com desktop4 desktop5" xmlns=')
    $fragment = [xml](Get-Content -LiteralPath "$work/candidate-source/tools/StoreShell1449/Extensions.xml" -Raw)
    $verbs = $fragment.DocumentElement.InnerXml
    $asm = [Reflection.Assembly]::LoadFrom("$work/candidate/BlinkView/BlinkView.exe")
    $list = $asm.GetType('BlinkView.WindowsIntegration').GetField('DefaultFormats','Static,NonPublic').GetValue($null)
    if ($list.Count -ne 32 -or $list -contains '.zip' -or ($list|Where-Object {$_ -notmatch '^\.[a-z0-9]+$'})) { throw 'Invalid association list' }
    $formats = ($list | ForEach-Object { "<uap:FileType>$_</uap:FileType>" }) -join ''
    $extensions = @'
      <Extensions xmlns:uap3="http://schemas.microsoft.com/appx/manifest/uap/windows10/3"
                  xmlns:desktop="http://schemas.microsoft.com/appx/manifest/desktop/windows10">
        <uap3:Extension Category="windows.appExecutionAlias" EntryPoint="Windows.FullTrustApplication" Executable="BlinkView\BlinkView.exe">
          <uap3:AppExecutionAlias>
            <desktop:ExecutionAlias Alias="BlinkViewStore.exe"/>
          </uap3:AppExecutionAlias>
        </uap3:Extension>
        <uap:Extension Category="windows.fileTypeAssociation">
          <uap:FileTypeAssociation Name="blinkviewfiles">
            <uap:SupportedFileTypes>FORMATS</uap:SupportedFileTypes>
          </uap:FileTypeAssociation>
        </uap:Extension>
        <desktop:Extension Category="windows.startupTask" Executable="BlinkView\ExplorerShortcut.exe" EntryPoint="Windows.FullTrustApplication">
          <desktop:StartupTask TaskId="BlinkViewExplorerShortcut" Enabled="false" DisplayName="BlinkView Ctrl+Q" />
        </desktop:Extension>
        SHELL
      </Extensions>
    </Application>
'@
    $extensions = $extensions.Replace('FORMATS',$formats).Replace('SHELL',$verbs)
    $xml.Replace('    </Application>',$extensions) | Set-Content "$tools/AppxManifest.template.xml" -Encoding utf8NoBOM
    return $tools
}
$tools = New-LabTemplate
$shellHash = (Get-FileHash "$work/shell-build/BlinkViewShell.dll").Hash
$digest = (Get-FileHash "$work/candidate.zip").Hash
$srcDigest = (Get-FileHash "$work/candidate-source.zip").Hash
[IO.File]::WriteAllText("$work/source.sha256",$srcDigest)
# Both installation versions contain the exact same 1449 lab build. Only MSIX version changes.
function New-VerifiedMsix([string]$build) {
    & "$tools/Check.ps1" -SdkPackage $sdk -PortableZip "$work\candidate.zip" -PortableSha256 $digest -Build 1449 -WrapperBuild $build -KeepRun -AccompanySource "$work/candidate-source.zip" -SourceSha256 $srcDigest -ShellSha256 $shellHash
    $reports = @(Get-ChildItem "$env:GITHUB_WORKSPACE/tmp/results/msix-$build-*/summary.json")
    if ($reports.Count -ne 1) { throw "No unique preflight $build" }
    $meta = Get-Content -LiteralPath $reports[0].FullName -Raw | ConvertFrom-Json
    if ($meta.PortableFilesMatched -ne 181 -or !$meta.BlocksMatched -or $meta.SourceSHA256 -ne $digest) { throw 'Preflight failed' }
    [xml]$manifest = [IO.File]::ReadAllText("$($meta.Work)/unpacked/AppxManifest.xml")
    if ($manifest.Package.Properties.DisplayName -cne 'BlinkView' -or
        $manifest.Package.Applications.Application.VisualElements.DisplayName -cne 'BlinkView' -or
        ($manifest.Package.Resources.Resource.Language -join ',') -cne 'en-US,zh-TW') {throw 'Unexpected Store listing resources'}
    if ($build -eq '1449') {
        Write-Host 'PASS bilingual layout, BlinkView application, 181 payload files'
    }
    Copy-Item -LiteralPath $meta.UnsignedPackage -Destination "$work\$build.msix"
}
if ($upgrade) { New-VerifiedMsix 1448 }
New-VerifiedMsix 1449
if ($env:BV_LAB_MODE -eq 'coexist') {
    # Only in this disposable lab. Never bundled, distributed, or fetched at app startup.
    $name='ffmpeg-N-130314-g0fdbea2f63-win64-lgpl-shared'
    $url="https://github.com/FFmpeg-Builds/FFmpeg-Builds/releases/download/autobuild-2026-12-19-13-21/$name.zip"
    $archive="$work\ffmpeg-test.zip"
    & curl.exe --disable -fsSL --proto '=https' --proto-redir '=https' --max-time 90 --max-filesize 83201612 --retry 1 -o $archive $url
    if ($LASTEXITCODE -or (Get-FileHash -LiteralPath $archive).Hash -ine '5249041bc48cda53338b3b3e815f57e391597ecb215a4e87b35a4512b2bb5e3b') {throw 'Unverified test FFmpeg'}
    Expand-Archive -LiteralPath $archive -DestinationPath "$work\ff-test"
    $bin="$work\ff-test\$name\bin"
    $null=New-Item -ItemType Directory -Path "$work\media-test"
    foreach ($file in 'avcodec-63.dll','avutil-61.dll','swscale-10.dll','swresample-7.dll') {
        Copy-Item -LiteralPath "$bin\$file" -Destination "$work\media-test"
    }
    & "$bin\ffmpeg.exe" -hide_banner -nostdin -v error -f lavfi -i 'color=c=blue:s=640x480' -frames:v 1 -c:v libwebp -lossless 1 "$work\media-test.webp"
    if ($LASTEXITCODE) {throw 'Synthetic WebP failed'}
    Write-Host "PASS FFmpeg lab fixture from verified $name"
}
if ($fresh) {
    & "$PSScriptRoot/TestIdentity.ps1" -Template "$tools/AppxManifest.template.xml" -SdkPackage $sdk -ArchiveDigest $digest -SourceDigest $srcDigest -ShellDigest $shellHash
}
& "$env:windir\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -File "$PSScriptRoot\Install.ps1"
if ($LASTEXITCODE) { throw 'AppX test failed' }
if ($fresh -and $env:BV_SEAL -eq 'true') {
    Copy-Item -LiteralPath "$tools/AppxManifest.template.xml" -Destination "$work/layout.xml"
    & "$PSScriptRoot/Seal.ps1"
}
