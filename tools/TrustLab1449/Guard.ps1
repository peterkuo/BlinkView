$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or
    $env:RUNNER_OS -ne 'Windows' -or $env:GITHUB_REPOSITORY_ID -ne '1502487875' -or
    $env:GITHUB_REF -cne 'refs/heads/codex/msix-lab-1449' -or
    $env:GITHUB_JOB -ne 'lab' -or !$env:RUNNER_TEMP -or !$env:GITHUB_WORKSPACE -or
    (Get-CimInstance Win32_OperatingSystem).ProductType -ne 3) {
    throw 'Only for the dedicated GitHub-hosted Windows Server VM.'
}
$work = Join-Path $env:RUNNER_TEMP 'blink-trust-1449'
if ($env:BV_LAB_MODE -notin 'fresh','upgrade','coexist') { throw 'Unknown test profile' }
$fresh = $env:BV_LAB_MODE -eq 'fresh'
$upgrade = $env:BV_LAB_MODE -eq 'upgrade'
