param([Parameter(Mandatory=$true)][string]$Project,[string]$OutputDirectory='.')
$ErrorActionPreference='Stop'
$projectPath=(Resolve-Path -LiteralPath $Project).Path
$manifest=Join-Path $projectPath 'plugin.json'
$p=Get-Content -LiteralPath $manifest -Encoding UTF8 -Raw | ConvertFrom-Json
if ($p.api -ne 1 -or $p.id -cnotmatch '^[a-z0-9][a-z0-9-]{0,63}$' -or !$p.name -or !$p.entries) {throw 'Invalid v1 manifest'}
$fx=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$files=@(Get-ChildItem -LiteralPath $projectPath -Filter '*.cs' -File | ForEach-Object FullName)

$dir=Join-Path $OutputDirectory ('plugins\'+$p.id)
[void][IO.Directory]::CreateDirectory($dir)
$dll=Join-Path $dir ($p.id+'.dll')
# Check declared methods against the public signatures as part of the build.
$signature=@{
    text=@('Func<int,string,CancellationToken,string>','ConvertPage')
    selection=@('Func<string,string,string>','BuildWebUrl')
    info=@('Func<string,CancellationToken,Dictionary<string,string>>','Read')
    font=@('Func<string[]>','FamilyNames')
    palette=@('Func<int,int,int,Action<byte[]>>','Create')
    image=@('Func<BitmapSource,Int32Rect,Int32Rect,int[],double,double,CancellationToken,BitmapSource>','RenderAdvanced')
}
$checks=@('using System; using System.Threading; using System.Collections.Generic; using System.Windows; using System.Windows.Media.Imaging;',
    'internal static class BlinkViewSdkBindings {')
$keys=@{}
foreach($entry in $p.entries) {
    $dataOnly=!$entry.type -and (($entry.kind -eq 'font' -and $entry.families) -or
        ($entry.kind -eq 'palette' -and $entry.ink -match '^#?[a-f0-9]{6}$' -and $entry.paper -match '^#?[a-f0-9]{6}$'))
    $binding=$signature[$entry.kind]
    if (!$binding -or (!$dataOnly -and $entry.type -cnotmatch '^[A-Za-z_][\w]*(\.[A-Za-z_][\w]*)*$') -or
        $entry.key -cnotmatch '^[a-z0-9][a-z0-9-]{0,63}$' -or $keys.ContainsKey($entry.key)) {throw 'Invalid entry kind, type or key'}
    $keys[$entry.key]=$true
    if($dataOnly){continue}
    $checks+='internal static readonly '+$binding[0]+' Provider'+$keys.Count+' = global::'+$entry.type+'.'+$binding[1]+';'
}
if ($checks.Count -eq 2) {
    Copy-Item -LiteralPath $manifest -Destination (Join-Path $dir 'plugin.json') -Force
    Write-Output (Resolve-Path -LiteralPath $dir).Path
    return
}
if (!$files.Count){throw 'No C# sources beside plugin.json'}
$checks+='}'
$checkFile=[IO.Path]::GetTempFileName()
try {
    [IO.File]::WriteAllLines($checkFile,$checks)
    & "$fx\csc.exe" /nologo /langversion:5 /codepage:65001 /optimize+ /target:library "/out:$dll" "/r:$fx\WPF\WindowsBase.dll" "/r:$fx\WPF\PresentationCore.dll" @files $checkFile
    if ($LASTEXITCODE){throw 'Plug-in build failed. Check the declared methods and signatures.'}
} finally {[IO.File]::Delete($checkFile)}
Copy-Item -LiteralPath $manifest -Destination (Join-Path $dir 'plugin.json') -Force
Write-Output (Resolve-Path -LiteralPath $dir).Path
