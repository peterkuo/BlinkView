# Build-only. Use the x64 toolchain/SDK in the Windows runner, no regsvr32 or installed runtime.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$OutputDir)
$ErrorActionPreference = 'Stop'
$locator = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio\Installer\vswhere.exe'
$vs = & $locator -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if ($LASTEXITCODE -ne 0 -or !$vs) { throw 'The x64 MSVC toolchain is required.' }
if (!(Test-Path -LiteralPath $OutputDir)) { New-Item -ItemType Directory -Path $OutputDir | Out-Null }
$out = (Get-Item -LiteralPath $OutputDir).FullName
foreach ($name in 'BlinkViewShell.dll','ShellProbe.exe','BlinkViewShell.obj','ShellProbe.obj','BlinkViewShell.lib','BlinkViewShell.exp') {
    if (Test-Path -LiteralPath (Join-Path $out $name)) { throw "Use an empty build directory ($name exists)." }
}
# Capture vcvars inside the child only. Fixed command, no untrusted path on the cmd command line.
Push-Location -LiteralPath "$vs\VC\Auxiliary\Build"
try { $vars = & "$env:SystemRoot\System32\cmd.exe" /d /s /c 'call vcvars64.bat >nul && set'
      if ($LASTEXITCODE -ne 0) { throw 'vcvars64 failed' } }
finally { Pop-Location }
$prior = @{}
Push-Location -LiteralPath $out
try {
    foreach ($line in $vars) {
        if ($line -match '^(PATH|INCLUDE|LIB|LIBPATH)=(.+)$') {
            $name = $Matches[1]
            $prior[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
            [Environment]::SetEnvironmentVariable($name,$Matches[2],'Process')
        }
    }
    $cl = (Get-Command cl.exe -CommandType Application | Select-Object -First 1).Source
    if (!$cl.StartsWith("$vs\VC\Tools\MSVC\",[StringComparison]::OrdinalIgnoreCase) -or $cl -notmatch '\\Hostx64\\x64\\cl\.exe$') {
        throw "Wrong compiler $cl"
    }
    $common = @('/nologo','/std:c++20','/permissive-','/EHsc','/W4','/utf-8','/O2','/MT','/Zc:__cplusplus',
                '/DUNICODE','/D_UNICODE','/D_WIN32_WINNT=0x0A00','/guard:cf')
    $link = @('/link','/GUARD:CF','/DYNAMICBASE','/NXCOMPAT','/CETCOMPAT','/Brepro',
              'ole32.lib','shell32.lib','shlwapi.lib','uuid.lib','windowsapp.lib','user32.lib')
    & $cl @common /LD "$PSScriptRoot\BlinkViewShell.cpp" @link /EXPORT:DllCanUnloadNow /EXPORT:DllGetClassObject /OUT:BlinkViewShell.dll
    if ($LASTEXITCODE -ne 0) { throw 'Building BlinkViewShell.dll failed.' }
    & $cl @common "$PSScriptRoot\ShellProbe.cpp" @link /OUT:ShellProbe.exe
    if ($LASTEXITCODE -ne 0) { throw 'Building ShellProbe.exe failed.' }
    foreach ($name in 'BlinkViewShell.dll','ShellProbe.exe') {
        Write-Host "P5b $name $((Get-FileHash -LiteralPath $name -Algorithm SHA256).Hash)"
    }
} finally {
    foreach ($entry in $prior.GetEnumerator()) {
        [Environment]::SetEnvironmentVariable($entry.Key,$entry.Value,'Process')
    }
    Pop-Location
}
