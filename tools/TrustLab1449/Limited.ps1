#requires -Version 5.1
. "$PSScriptRoot/Guard.ps1"
if (!$fresh -or (Get-CimInstance Win32_OperatingSystem).Caption -notlike '*Server 2025*') {
    throw 'Limited probe requires the fresh Windows Server 2025 lab'
}
$package = Get-AppxPackage -Name BlinkView.LocalPreflight
if ($package.Version -ne '1.0.1449.0' -or $package.Status -ne 'Ok' -or $package.Publisher -ne 'CN=BlinkView Local Preflight') {
    throw 'Unexpected package for process token check'
}
$viewer = "$($package.InstallLocation)\BlinkView\BlinkView.exe"
if ((Get-FileHash -LiteralPath $viewer).Hash -cne (Get-FileHash -LiteralPath "$work\candidate\BlinkView\BlinkView.exe").Hash) {
    throw 'Unexpected installed viewer for process token check'
}
# Reuse the existing synthetic PNG after the normal activation checks.
$image = "$work\input png\image.png"
if (!(Test-Path -LiteralPath $image -PathType Leaf)) { throw 'Run the PNG check first' }
$dir = (New-Item -ItemType Directory -Path "$work\limited-$([guid]::NewGuid().ToString('N'))").FullName
& "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /langversion:5 /platform:x64 /r:System.Drawing.dll "/out:$dir\Limited.exe" "$PSScriptRoot\Limited.cs"
if ($LASTEXITCODE) { throw 'Limited probe compile' }
& "$dir\Limited.exe" $viewer $package.PackageFullName "$($package.PackageFamilyName)!BlinkView" $image
if ($LASTEXITCODE) { throw 'Limited probe could not verify the activated viewer' }
