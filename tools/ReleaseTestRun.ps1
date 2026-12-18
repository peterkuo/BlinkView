# Both release probes have many successful early returns. Run their checks
# in a child scope so only a normal return reaches cleanup. No finally sweep.
param(
    [Parameter(Mandatory=$true)][ValidateSet('desktop','pdf')][string]$Suite,
    [Parameter(Mandatory=$true)][string]$CandidateZip,
    [switch]$KeepRun,
    [Parameter(Mandatory=$true)][scriptblock]$Checks
)
$ErrorActionPreference='Stop'

. "$PSScriptRoot\ReleaseTestFiles.ps1"
$sourceZip=(Resolve-Path -LiteralPath $CandidateZip).ProviderPath
$base=Split-Path -Parent $PSScriptRoot
Assert-ReleaseTestPath $base
$parts=@('tmp')
if($Suite -eq 'pdf'){$parts+='pdfs'}
foreach($part in $parts) {
    $base=Join-Path $base $part
    $null=[IO.Directory]::CreateDirectory($base)
    Assert-ReleaseTestPath $base
}
# Never adopt an existing run, even on a GUID prefix collision.
$run=Join-Path $base ("$Suite-release-"+[guid]::NewGuid().ToString('N').Substring(0,8))
$null=New-Item -ItemType Directory -Path $run
Assert-ReleaseTestPath $run
Expand-Archive -LiteralPath $sourceZip -DestinationPath $run
& $Checks $run
if($KeepRun){return}

Complete-ReleaseTestFiles $run $sourceZip
