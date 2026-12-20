#requires -Version 5.1
param(
    [Parameter(Mandatory)][string]$Exe,
    [Parameter(Mandatory)][string]$PackageFullName,
    [Parameter(Mandatory)][string]$Aumid,
    [Parameter(Mandatory)][string]$Output
)
. "$PSScriptRoot/Guard.ps1"
if (!$fresh -or (Get-CimInstance Win32_OperatingSystem).Caption -notlike '*Server 2025*') {
    throw 'Artwork is restricted to the disposable fresh Windows Server 2025 lab.'
}
$app = Get-AppxPackage -Name BlinkView.LocalPreflight
if ($app.Version -ne '1.0.1449.0' -or $PackageFullName -cne $app.PackageFullName -or
    $Aumid -cne "$($app.PackageFamilyName)!BlinkView" -or $Exe -ine "$($app.InstallLocation)\BlinkView\BlinkView.exe" -or
    (Get-FileHash -LiteralPath $Exe).Hash -cne (Get-FileHash -LiteralPath "$work\candidate\BlinkView\BlinkView.exe").Hash) {
    throw 'Unexpected artwork candidate'
}
if (!(Test-Path -LiteralPath $Output)) { New-Item -ItemType Directory -Path $Output | Out-Null }
if (!(Test-Path -LiteralPath $Output -PathType Container) -or (Get-ChildItem -LiteralPath $Output -Force)) {
    throw 'Use a separate empty artifact directory'
}
$capture = (New-Item -ItemType Directory -Path "$work\art-$([guid]::NewGuid().ToString('N'))").FullName
$fx = "$env:windir\Microsoft.NET\Framework64\v4.0.30319"
& "$fx\csc.exe" /nologo /langversion:5 /platform:x64 /r:System.Drawing.dll /r:System.Xaml.dll "/r:$fx\WPF\PresentationCore.dll" "/r:$fx\WPF\WindowsBase.dll" "/out:$capture\Artwork.exe" "$PSScriptRoot\Artwork.cs" "$PSScriptRoot\ArtworkSamples.cs"
if ($LASTEXITCODE) { throw 'Artwork compile' }
# Compatibility.ps1 verified this VM-only package path and initial window placement.
$ini = "$env:LOCALAPPDATA\Packages\$($app.PackageFamilyName)\LocalCache\BlinkView\BlinkView.ini"
if ((Get-Process -Name BlinkView -ErrorAction SilentlyContinue) -or
    !(Select-String -LiteralPath $ini -Pattern '^WindowWidth=814$')) { throw 'Unexpected viewer or lab settings' }
$backup = [IO.File]::ReadAllBytes($ini)
$originalHash = (Get-FileHash -LiteralPath $ini).Hash
$settings = @([IO.File]::ReadAllLines($ini) | Where-Object { $_ -cnotmatch '^\s*Language\s*=' })
# This runs only on the above verified ephemeral hosted Windows Server VM.
# The WPF compositor can clip an off-desktop HWND even when its client rectangle is correct.
Add-Type -AssemblyName System.Windows.Forms
$bounds=[Windows.Forms.Screen]::PrimaryScreen.Bounds
Write-Host "Artwork VM desktop $bounds"
$resize=Get-Command Set-DisplayResolution -ErrorAction SilentlyContinue
$restore=$false
try {
    if ($resize -and ($bounds.Width -lt 1640 -or $bounds.Height -lt 960)) {
        Set-DisplayResolution -Width 1920 -Height 1080 -Force
        $restore=$true
        Start-Sleep -Seconds 1
        Write-Host "Artwork temporary desktop $([Windows.Forms.Screen]::PrimaryScreen.Bounds)"
    }
    foreach ($locale in 'en-US','zh-TW') {
        $language = if ($locale -eq 'en-US') { 'en' } else { 'zh-TW' }
        $destination = (New-Item -ItemType Directory -Path (Join-Path $Output $locale)).FullName
        try {
            [IO.File]::WriteAllLines($ini,[string[]]($settings + "Language=$language"))
            & "$capture\Artwork.exe" $Exe $PackageFullName $Aumid $destination $locale
            if ($LASTEXITCODE) { throw "Artwork capture $locale" }
        } finally {
            [IO.File]::WriteAllBytes($ini,$backup)
            if ((Get-FileHash -LiteralPath $ini).Hash -cne $originalHash) { throw "Restore lab settings $locale" }
            Write-Host "PASS restored original package settings after $locale"
        }
    }
    foreach ($name in '01-grid.png','02-single.png') {
        if ((Get-FileHash -LiteralPath "$Output\en-US\$name").Hash -ceq (Get-FileHash -LiteralPath "$Output\zh-TW\$name").Hash) {
            throw "Identical locale screenshots for $name"
        }
    }
} finally {
    if ($restore) {
        Set-DisplayResolution -Width $bounds.Width -Height $bounds.Height -Force
        Start-Sleep -Seconds 1
        if ([Windows.Forms.Screen]::PrimaryScreen.Bounds -ne $bounds) {throw 'VM resolution not restored'}
    }
}
foreach ($file in Get-ChildItem -LiteralPath $Output -Recurse -File -Filter '*.png') {
    Write-Host "PASS Store artwork $($file.Directory.Name)/$($file.Name) bytes=$($file.Length) SHA256=$((Get-FileHash -LiteralPath $file.FullName).Hash)"
}
