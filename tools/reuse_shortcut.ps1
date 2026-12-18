# .NET Framework csc emits a fresh MVID even for an identical build. Only
# reuse a binary that made it to the accepted installation and whose exact
# compiler, build script, sources, references and icon match this build.
param([Parameter(Mandatory=$true)][string]$Binary,[Parameter(Mandatory=$true)][string]$Compiler)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$src=Join-Path $root 'BlinkView'
$live=Join-Path $root 'BlinkView-current\ExplorerShortcut.exe'
$cache=Join-Path $root 'tmp\shortcut-inputs'
$fx=Split-Path $Compiler -Parent
function Get-BuildDigest([string]$path) {
    $sha=[Security.Cryptography.SHA256]::Create()
    try {return [BitConverter]::ToString($sha.ComputeHash([IO.File]::ReadAllBytes($path))).Replace('-','')}
    finally {$sha.Dispose()}
}
try {
    $files=@($Compiler,$PSCommandPath)
    foreach($file in 'Build.cmd','ExplorerShortcut.cs','I18n.cs','SharpCompress.dll','Microsoft.Bcl.AsyncInterfaces.dll'){
        $files+=Join-Path $src $file
    }
    $icon=Join-Path $src 'Assets\Branding\BlinkView.ico'
    if([IO.File]::Exists($icon)){$files+=$icon}
    foreach($file in 'mscorlib.dll','System.dll','System.Core.dll','System.IO.Compression.dll','System.Security.dll',
        'System.Windows.Forms.dll','System.Drawing.dll','Microsoft.CSharp.dll','System.Web.Extensions.dll','csc.rsp'){
        $files+=Join-Path $fx $file
    }
    $inputs=($files | ForEach-Object {Get-BuildDigest $_}) -join ' '
    $null=[IO.Directory]::CreateDirectory($cache)
    $stamp=Join-Path $cache ((Get-BuildDigest $Binary)+'.txt')
    [IO.File]::WriteAllText($stamp,$inputs)
    if(![IO.File]::Exists($live)){return}
    $digest=Get-BuildDigest $live
    $old=Join-Path $cache ($digest+'.txt')
    if(![IO.File]::Exists($old) -or [IO.File]::ReadAllText($old) -cne $inputs){return}
} catch {
    Write-Warning "No shortcut reuse. Keeping fresh build. $_"
    return
}
if([IO.Path]::GetFullPath($Binary) -eq $live){return}
[IO.File]::Copy($live,$Binary,$true)
if((Get-BuildDigest $Binary) -ne $digest){throw 'Shortcut changed during reuse'}
Write-Host 'Reused accepted ExplorerShortcut.exe (unchanged build inputs).'
