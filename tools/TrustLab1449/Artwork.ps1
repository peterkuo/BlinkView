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
& "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /langversion:5 /platform:x64 /r:System.Drawing.dll "/out:$capture\Artwork.exe" "$PSScriptRoot\Artwork.cs" "$PSScriptRoot\ArtworkSamples.cs"
if ($LASTEXITCODE) { throw 'Artwork compile' }
& "$capture\Artwork.exe" $Exe $PackageFullName $Aumid (Get-Item -LiteralPath $Output).FullName
if ($LASTEXITCODE) { throw 'Artwork capture' }
foreach ($file in Get-ChildItem -LiteralPath $Output -File -Filter '*.png') {
    Write-Host "PASS Store artwork $($file.Name) bytes=$($file.Length) SHA256=$((Get-FileHash -LiteralPath $file.FullName).Hash)"
}
