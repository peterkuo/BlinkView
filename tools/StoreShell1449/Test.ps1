# Windows PowerShell x64, only inside the installed TrustLab1449 test package's
# disposable VM. Exercise registered COM from an unpackaged caller.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$OutputDir,[Parameter(Mandatory)][string]$PackageName)
. "$PSScriptRoot\..\TrustLab1449\Guard.ps1"
if ($PackageName -cne 'BlinkView.LocalPreflight' -or ![Environment]::Is64BitProcess) { throw 'Wrong lab/bitness' }
$package = @(Get-AppxPackage -Name $PackageName)
if ($package.Count -ne 1 -or $package[0].Status -ne 'Ok' -or $package[0].Publisher -cne 'CN=BlinkView Local Preflight') {
    throw 'No unique MSIX lab package'
}
$package = $package[0]
$exe = Join-Path $package.InstallLocation 'BlinkView\BlinkView.exe'
$shellDll = Join-Path $package.InstallLocation 'BlinkView\BlinkViewShell.dll'
$marker = Join-Path $env:LOCALAPPDATA "Packages\$($package.PackageFamilyName)\LocalCache\BlinkView\ExplorerMenu.enabled"
$client = Join-Path $OutputDir 'ShellProbe.exe'
$manifest = Get-AppxPackageManifest -Package $package.PackageFullName
$classes = @($manifest.SelectNodes("//*[local-name()='Class' and @Path='BlinkView\BlinkViewShell.dll']"))
$verbs = @($manifest.SelectNodes("//*[local-name()='ItemType']/*[local-name()='Verb']"))
Write-Host "P5b shell $($package.PackageFullName) CLSIDs=$($classes.Id -join ',') verbs=$($verbs.Id -join ',') DLL=$shellDll marker=$marker"
if ($classes.Count -ne 2 -or $verbs.Count -ne 3) { throw 'Unexpected shell declarations' }
foreach ($v in $verbs) {
    if ($v.Clsid -notin $classes.Id) { throw "Unregistered class for $($v.Id)" }
}
if ((Get-FileHash -LiteralPath $shellDll).Hash -ne (Get-FileHash -LiteralPath "$OutputDir\BlinkViewShell.dll").Hash) {
    throw 'Unexpected shell DLL'
}
if (!(Test-Path -LiteralPath $marker -PathType Leaf)) { throw "Enable the opt-in before probing $marker" }
if (Get-Process -Name BlinkView -ErrorAction SilentlyContinue) { throw 'A viewer was already open' }

# Reuse the pixel oracle that already compared the installed viewer to Portable.
$probeType = [Reflection.Assembly]::LoadFrom("$work\Probe.exe").GetType('Probe',$true)
$waitImage = $probeType.GetMethod('WaitImage',[Reflection.BindingFlags]'Static,NonPublic,Public')
if (!$waitImage) { throw 'Missing TrustLab pixel check' }
$folder = (New-Item -ItemType Directory -Path "$work\shell $($package.Version)").FullName
$images = @(1..16 | ForEach-Object {
    $file = Join-Path $folder ("--append & 100% " + [char]0x5716 + (' {0:D2}.PNG' -f $_))
    Copy-Item -LiteralPath "$work\input png\image.png" -Destination $file
    $file
})
$book = "$work\input cbz\image.cbz"
$other = Join-Path $folder 'unsupported.txt'
[IO.File]::WriteAllText($other,'Not an image')

function Test-Command([string]$Mode,[string[]]$Files,[string]$Pixels) {
    if (Get-Process -Name BlinkView -ErrorAction SilentlyContinue) { throw 'Another viewer appeared' }
    & $client $Mode @Files
    if ($LASTEXITCODE -ne 0) { throw "COM probe $Mode failed ($LASTEXITCODE)" }
    if (!$Pixels) {
        if (Get-Process -Name BlinkView -ErrorAction SilentlyContinue) { throw "Unexpected $Mode launch" }
        return
    }
    $apps = @(Get-CimInstance -ClassName Win32_Process -Filter "Name='BlinkView.exe'")
    if ($apps.Count -ne 1 -or $apps[0].ExecutablePath -ne $exe) {
        throw "Expected one fresh $exe. Found $($apps.Count) viewer(s): $($apps.ExecutablePath)"
    }
    $app = $apps[0]
    $expected = '--explorer -- "' + ($Files -join '" "') + '"'
    # The activation manager can append whitespace after the last quoted argument.
    if (!$app.CommandLine.TrimEnd().EndsWith($expected,[StringComparison]::OrdinalIgnoreCase)) {
        throw "Unexpected argument list $($app.CommandLine), expected $expected"
    }
    & $client verify $app.ProcessId $package.PackageFullName
    if ($LASTEXITCODE -ne 0) { throw 'Unexpected package identity' }
    $process = [Diagnostics.Process]::GetProcessById($app.ProcessId)
    try {
        # Keep a handle while the process still exists. GetProcessById alone
        # cannot retrieve an exit code after Windows drops the process object.
        $handle = $process.Handle
        $waitImage.Invoke($null,[object[]]@($process,$Pixels))
        if (!$process.CloseMainWindow()) { throw 'No viewer window to close' }
        if (!$process.WaitForExit(13000)) { throw 'Timed out during viewer close' }
        if ($process.ExitCode -ne 0) { throw "Unexpected exit code $($process.ExitCode) for $handle" }
    } finally { $process.Dispose() }
    Write-Host "PASS registered shell $Mode count=$($Files.Count) argument order, identity, image, close"
}

& $client paths
if ($LASTEXITCODE -ne 0) { throw 'Path tests failed' }
# Preserve the exact opt-in created by the viewer. Never touch Portable or HKCU.
$off = "$marker.probe-$([Guid]::NewGuid().ToString('N'))"
[IO.File]::Move($marker,$off)
try { Test-Command 'off' @($images[0]) }
finally { [IO.File]::Move($off,$marker) }
Test-Command 'reject' @($other)
Test-Command 'reject' @($images[0],$other)
Test-Command 'wrong-background' @($images[0])
foreach ($count in 1,2,15,16) { Test-Command 'open' $images[0..($count-1)] 'png' }
Test-Command 'open' @($book) 'cbz'
Test-Command 'open' @($folder) 'png'
Test-Command 'background' @($folder) 'png'
if (!(Test-Path -LiteralPath $marker -PathType Leaf)) { throw 'Menu opt-in lost' }
Write-Host 'PASS shell COM activation and rejection cases. Real Explorer rendering and a site-only background still need Windows 11.'
