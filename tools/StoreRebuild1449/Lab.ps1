# Shared preconditions. Only create new work trees on disposable hosted Windows VMs.
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function New-RebuildDirectory([string]$Path) {
    if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or
        $env:RUNNER_OS -ne 'Windows' -or $env:GITHUB_REPOSITORY_ID -ne '1502487875' -or
        !$env:RUNNER_TEMP -or ![Environment]::Is64BitProcess -or
        (Get-CimInstance Win32_OperatingSystem).ProductType -ne 3) {
        throw 'Only for the disposable x64 GitHub-hosted Windows Server lab.'
    }
    $root = [IO.Path]::GetFullPath($env:RUNNER_TEMP).TrimEnd('\') + '\'
    $target = [IO.Path]::GetFullPath($Path).TrimEnd('\')
    if (!$target.StartsWith($root,[StringComparison]::OrdinalIgnoreCase) -or
        (Test-Path -LiteralPath $target)) { throw 'Use a new directory under RUNNER_TEMP.' }
    return (New-Item -ItemType Directory -Path $target).FullName
}

# CC0 camera inputs used by RAW regression RP2 in 1447. Never use private photos.
$labInputs = @(
    [pscustomobject]@{File='rpu1301.raf'; Length=33852416;
        Hash='4F9C33FDE578ADDEBDA991C37D26551B46FAB8F592C74F7192560A05EC08D577';
        Url='https://raw.pixls.us/getfile.php/1301/nice/Fujifilm%20-%20X70%20-%2014bit%2014bit%20uncompressed%20(3:2).RAF'}
    [pscustomobject]@{File='rpu3582.nef'; Length=30164134;
        Hash='C079345FC93F53A4F0D322F8DDAAE505F920C36015F25B58BEFCCAA61DB1AF31';
        Url='https://raw.pixls.us/getfile.php/3582/nice/Nikon%20-%20Z%206%20-%2014bit%2014bit%20lossless%20compressed%20(3:2).NEF'}
)
function Test-RebuildSample([string]$Path,$Sample) {
    return ((Test-Path -LiteralPath $Path -PathType Leaf) -and
        (Get-Item -LiteralPath $Path).Length -eq $Sample.Length -and
        (Get-FileHash -LiteralPath $Path).Hash -ceq $Sample.Hash)
}
