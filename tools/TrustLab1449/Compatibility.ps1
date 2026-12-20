param([string]$Install,[string]$Family)
. "$PSScriptRoot/Guard.ps1"
# Inspect only published application files and VM-created test settings.
$mounted = "$Install\BlinkView"
$nv = Get-Content -LiteralPath "$mounted\NVIDIA-COMPONENTS.json" -Raw -Encoding UTF8 | ConvertFrom-Json
if ($nv.bundled.Count -ne 2 -or (Get-FileHash "$mounted\$($nv.license_file)").Hash -ne $nv.license_sha256) { throw 'Bundled CUDA terms' }
foreach ($dll in $nv.bundled) {
    if ((Get-FileHash "$mounted\$($dll.bundled_file)").Hash -ne $dll.dll_sha256) { throw 'CUDA payload mismatch' }
}
if (Test-Path "$env:windir\System32\nvcuda.dll") {throw 'Expected a driverless VM for the fallback test'}
$jpeg = [Reflection.Assembly]::LoadFrom("$mounted\BlinkView.exe").GetType('BlinkView.GpuJpeg',$true)
$failed = $false
$flags = [Reflection.BindingFlags]'Static,NonPublic'
try { $null = $jpeg.GetMethod('Initialize',$flags).Invoke($null, [object[]]@($null)) }
catch {
    if ($_.Exception.GetBaseException() -isnot [DllNotFoundException]) {throw}
    $failed = $true
}
if (!$failed -or !$jpeg.GetProperty('Unavailable',$flags).GetValue($null,$null) -or
    @([Diagnostics.Process]::GetCurrentProcess().Modules | Where-Object { $_.ModuleName -in 'nvjpeg64_12.dll','cudart64_12.dll' }).Count) {
    throw 'CUDA device check failed to stop before runtime initialization'
}
Write-Host 'PASS driver absent, explicit CUDA probe unavailable, 2 redistributables intact and not loaded'
$portable = "$work\base\BlinkView"
$installedIni = "$mounted\BlinkView.ini"
if (Test-Path $installedIni) { throw 'Unexpected settings in package' }
if (!$fresh -and !(Select-String -LiteralPath "$portable\BlinkView.ini" -Pattern '^WindowWidth=788$')) { throw 'Portable preference lost' }
$possible = @("$env:LOCALAPPDATA\BlinkView\BlinkView.ini")
$possible += @(Get-ChildItem -LiteralPath "$env:LOCALAPPDATA\Packages\$Family" -Filter BlinkView.ini -File -Recurse -Force | ForEach-Object FullName)
$found = @($possible | Where-Object { (Test-Path -LiteralPath $_) -and (Select-String -LiteralPath $_ -Pattern '^WindowWidth=814$') })
if ($found.Count -ne 1) { throw "Expected one MSIX settings file, found $($found.Count)" }
if ($found[0] -ne "$env:LOCALAPPDATA\Packages\$Family\LocalCache\BlinkView\BlinkView.ini") { throw 'Unscoped MSIX settings' }
Write-Host ('PASS P2 MSIX INI ' + $found[0].Substring($env:LOCALAPPDATA.Length))
foreach ($id in 'pdf-colors','pdf-text','pdf-fonts','google-translate','detail-view','photo-info') {
    $dir = "$mounted\plugins\$id"
    $manifest = Get-Content -LiteralPath "$dir\plugin.json" -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($manifest.id -ne $id -or !$manifest.entries.Count) { throw "Manifest $id" }
    $lib = [Reflection.Assembly]::LoadFrom("$dir\$id.dll")
    foreach ($entry in $manifest.entries) {
        if (!$lib.GetType($entry.type,$true)) { throw "Plugin type $id" }
    }
    Write-Host "PASS P2 manifest and DLL type $id"
}
Write-Host "P2 package-context command available=$([bool](Get-Command Invoke-CommandInDesktopPackage -ErrorAction SilentlyContinue))"
