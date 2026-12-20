#requires -Version 5.1
# Optional online preparation. Rebuild.ps1 does not download files.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Work)
. "$PSScriptRoot\Lab.ps1"
$Work = New-RebuildDirectory $Work
foreach ($item in $labInputs) {
    $dest = Join-Path $Work $item.File
    $pending = "$dest.pending"
    & curl.exe --disable --fail --silent --show-error --location --max-redirs 3 --max-time 65 --connect-timeout 12 --max-filesize $item.Length --proto '=https' --proto-redir '=https' --output $pending $item.Url
    if ($LASTEXITCODE -eq 0 -and (Test-RebuildSample $pending $item)) {
        [IO.File]::Move($pending,$dest)
        Write-Host "PASS CC0 $($item.File) $($item.Hash)"
    } else {
        Write-Warning "UNAVAILABLE $($item.File) no verified download. Will report missing camera coverage."
    }
}
# Do not let the optional last curl exit code mask the offline tests.
exit 0
