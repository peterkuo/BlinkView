#requires -Version 5.1
. "$PSScriptRoot/Guard.ps1"
$name = 'BlinkView.LocalPreflight'
if (Get-AppxPackage -Name $name) { throw 'Existing package' }
function Report-LabState([string]$phase) {
    $context = [Microsoft.Win32.Registry]::GetValue('HKEY_CURRENT_USER\Software\Classes\Directory\shell\BlinkView\command','','')
    $reg = [Microsoft.Win32.Registry]::GetValue('HKEY_CURRENT_USER\Software\RegisteredApplications','BlinkView','')
    $pref = Test-Path "$env:LOCALAPPDATA\BlinkView\BlinkView.ini"
    $disabled = Test-Path "$env:LOCALAPPDATA\BlinkView\BlinkView.plugins.ini"
    $active = @(Get-Process -Name ExplorerShortcut -ErrorAction SilentlyContinue).Count
    Write-Host "P3 outside package $phase context=$([bool]$context) registration=$([bool]$reg) ini=$pref pluginIni=$disabled helperCount=$active"
    if ($phase -eq 'initial' -and ($context -or $reg -or $disabled -or $active)) { throw 'Pre-existing state' }
}
Report-LabState 'initial'
if ($fresh -and (Test-Path "$env:LOCALAPPDATA\BlinkView")) { throw 'Expected a clean profile' }
$sign = Get-ChildItem (Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Windows Kits\10\bin\10.*\x64\signtool.exe') | Sort-Object FullName -Descending | Select-Object -First 1
$auth = Get-AuthenticodeSignature $sign.FullName
if ($auth.Status -ne 'Valid' -or $auth.SignerCertificate.Subject -notmatch 'O=Microsoft Corporation') { throw 'Invalid SDK signer' }
function Test-Installed([string]$build) {
    $msix = "$work\$build.msix"
    & $sign.FullName sign /fd SHA256 /s My /sha1 $cert.Thumbprint $msix
    if ($LASTEXITCODE) { throw 'MSIX test signature failed' }
    & $sign.FullName verify /pa $msix
    if ($LASTEXITCODE) { throw 'MSIX test verification failed' }
    Write-Host "PASS VM test signature $build"
    Add-AppxPackage -Path $msix
    $pkg = Get-AppxPackage -Name $name
    if ($pkg.Version -ne "1.0.$build.0" -or $pkg.Status -ne 'Ok' -or $pkg.Publisher -ne $cert.Subject) { throw "Wrong package $build" }
    $bin = "$($pkg.InstallLocation)\BlinkView\BlinkView.exe"
    $source = if ($build -eq '1448') { 'old' } else { 'base' }
    if ((Get-FileHash $bin).Hash -ne (Get-FileHash "$work\$source\BlinkView\BlinkView.exe").Hash) { throw 'Installed EXE differs' }
    Write-Host "PASS installed $build, exact EXE"
    $formats = if ($fresh) { 'jpg','png','cbz','pdf' } elseif ($build -eq '1448') { 'jpg' } else { 'png','cbz','pdf','jpg' }
    foreach ($kind in $formats) {
        & "$work\Probe.exe" $kind $bin "$($pkg.PackageFamilyName)!BlinkView" $pkg.PackageFullName
        if ($LASTEXITCODE) { throw "App activation $build $kind" }
    }
    & "$PSScriptRoot\Compatibility.ps1" -Install $pkg.InstallLocation -Family $pkg.PackageFamilyName
    [IO.File]::WriteAllText("$work\vm-scope.txt", "$env:COMPUTERNAME|$($pkg.PackageFullName)|$bin")
    $phases = if ($fresh) { 'set','read' } elseif ($build -eq '1448') { 'set' } else { 'read' }
    foreach ($phase in $phases) {
        $result = "$work\$phase.result"
        Invoke-CommandInDesktopPackage -PackageFamilyName $pkg.PackageFamilyName -AppId BlinkView -Command "$work\Probe.exe" -Args ('scope ' + $phase + ' "' + $bin + '" ' + $pkg.PackageFullName)
        for ($i=0; $i -lt 120 -and !(Test-Path $result); $i++) { Start-Sleep -Milliseconds 150 }
        if (!(Test-Path $result)) { throw "No package diagnostic $phase" }
        $line = Get-Content -LiteralPath $result -Raw
        Write-Host $line
        if ($line -notlike "PASS context $phase *") { throw "Package diagnostic $phase" }
        if ($line -notmatch 'raw=[0-9A-F]{64}$') { throw 'RAW result missing' }
        if (!$fresh -and ($line -split 'raw=')[-1] -cne ((Get-Content "$work\portable.result" -Raw) -split 'raw=')[-1]) { throw 'RAW bytes differ' }
    }
}
$cert = New-SelfSignedCertificate -Type Custom -Subject 'CN=BlinkView Local Preflight' -KeyUsage DigitalSignature -TextExtension @('2.5.29.37={text}1.3.6.1.5.5.7.3.3','2.5.29.19={text}') -KeyExportPolicy NonExportable -CertStoreLocation Cert:\CurrentUser\My -NotAfter (Get-Date).AddHours(3)
try {
    Export-Certificate -Cert $cert -FilePath "$work\lab.cer" | Out-Null
    Import-Certificate -FilePath "$work\lab.cer" -CertStoreLocation Cert:\LocalMachine\TrustedPeople | Out-Null
    if (!$fresh) {
        Test-Installed 1448
        Report-LabState '1448'
        $old = Get-AppxPackage -Name $name
    }
    Test-Installed 1449
    Report-LabState '1449'
    $new = Get-AppxPackage -Name $name
    if (!$fresh) {
        if ($new.PackageFamilyName -ne $old.PackageFamilyName -or $new.InstallLocation -eq $old.InstallLocation) { throw 'Identity or path transition' }
        Write-Host "PASS P3 family stable, changed executable path, old exe present=$(Test-Path -LiteralPath ($old.InstallLocation+'\BlinkView\BlinkView.exe'))"
    }
} finally {
    $owned = Get-AppxPackage -Name $name | Where-Object { $_.Publisher -eq $cert.Subject }
    if ($owned) { Remove-AppxPackage -Package $owned.PackageFullName }
    foreach ($store in 'LocalMachine\TrustedPeople','CurrentUser\My') {
        $path = "Cert:\$store\$($cert.Thumbprint)"
        if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path }
        if (Test-Path -LiteralPath $path) { throw 'Certificate remains' }
    }
    if (Get-AppxPackage -Name $name) { throw 'Package remains' }
    Write-Host 'PASS lab package and certificate entries absent'
}
Report-LabState 'removed'
if ($fresh) {
    & "$work\Probe.exe" jpg "$work\base\BlinkView\BlinkView.exe"
    if ($LASTEXITCODE) { throw 'Post-uninstall first Portable' }
}
& "$work\Probe.exe" png "$work\base\BlinkView\BlinkView.exe"
if ($LASTEXITCODE) { throw 'Portable did not survive removal' }
& "$work\Probe.exe" scope after "$work\base\BlinkView\BlinkView.exe"
Get-Content "$work\after.result"
if ($LASTEXITCODE) { throw 'Portable recheck failed' }
