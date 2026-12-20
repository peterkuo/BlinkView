param([string]$Install,[string]$Family)
. "$PSScriptRoot/Guard.ps1"
# Inspect only published application files and VM-created test settings.
$mounted = "$Install\BlinkView"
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
