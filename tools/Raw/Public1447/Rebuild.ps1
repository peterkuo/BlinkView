#requires -Version 7.0
# Run with pwsh -NoProfile -File. Only the supplied, pinned package provides build sources.
[CmdletBinding()]
param([Parameter(Mandatory)][ValidatePattern('^[a-zA-Z0-9_-]{1,24}$')][string]$Tag,
      [Parameter(Mandatory)][string]$CompilerArchive,
      [Parameter(Mandatory)][string]$NvrtcDir,
      [string]$SourceDirectory="$PSScriptRoot/../../../BlinkView/licenses/libraw/bayer")
$ErrorActionPreference='Stop'
function Test-Pin([string]$Path,[string]$Pin) {
    if(!$Pin -or (Get-FileHash -LiteralPath $Path).Hash -ne $Pin){throw "Unexpected SHA-256 for $Path"}
}
$root=(Resolve-Path "$PSScriptRoot/../../..").Path
$dest="$root/tmp/results/$Tag"
$manifest="$SourceDirectory/SOURCE.json"
Test-Pin $manifest 'B2E154443E1C5829BF4A98F413F04CDA3E652E2708132E721C892B0877A190C2'
$m=Get-Content -Raw -LiteralPath $manifest|ConvertFrom-Json
$source="$SourceDirectory/sources.zip"
Test-Pin $source ($m.files|Where-Object file -like '*/sources.zip').sha256
Test-Pin $CompilerArchive $m.archives.'tool.zip'
$nvlibs=@{
    'nvrtc-builtins64_129.dll'='C405226B0B394ED8BDC593BB1419B94A989F93248ED2873E8F2E0E27C1688CA1'
    'nvrtc64_120_0.dll'='0CC63349FEDFFEEC1660B30955E8028B6E4E4C26CF1E41C56DC4569FD5ECA82C'
}
foreach($name in $nvlibs.Keys){Test-Pin "$NvrtcDir/$name" $nvlibs[$name]}
$null=New-Item -ItemType Directory -Path $dest
[IO.Compression.ZipFile]::ExtractToDirectory((Resolve-Path -LiteralPath $source).Path,$dest)
$null=New-Item -ItemType Directory -Path "$dest/nv","$dest/temp"
foreach($name in $nvlibs.Keys){Copy-Item -LiteralPath "$NvrtcDir/$name" -Destination "$dest/nv"}
Copy-Item -LiteralPath $CompilerArchive -Destination "$dest/archives/tool.zip"
foreach($archive in $m.archives.PSObject.Properties){Test-Pin "$dest/archives/$($archive.Name)" $archive.Value}
$process=[Diagnostics.Process]::GetCurrentProcess()
$priority=$process.PriorityClass
$saved=@{}
$vars=@('TMP','TEMP','GIT_CONFIG_NOSYSTEM','GIT_CONFIG_GLOBAL','INCLUDE','LIB','CPATH','CPLUS_INCLUDE_PATH','LIBRARY_PATH')+@(Get-ChildItem Env:GIT_* | ForEach-Object Name)
Push-Location $dest
try{
    foreach($k in ($vars|Sort-Object -Unique)){$saved[$k]=[Environment]::GetEnvironmentVariable($k);[Environment]::SetEnvironmentVariable($k,$null)}
    $env:TMP=$env:TEMP="$dest/temp"
    $env:GIT_CONFIG_NOSYSTEM='1'
    $env:GIT_CONFIG_GLOBAL='NUL'
    $process.PriorityClass='BelowNormal'
    git init -q
    if($LASTEXITCODE -or (git rev-parse --show-toplevel) -ne $dest.Replace('\','/')){throw 'Private patch worktree required'}
    & ./tools/Raw/RawSpeed/Rebuild.ps1 -Tag rs -Archives ./archives
    $rs=(Resolve-Path './tmp/results/rs').Path
    $bayer=@(& ./tools/Raw/Native1438/Build.ps1 -Workspace $rs)[0]
    $avx=[IO.File]::ReadAllText("$bayer/parent.txt")
    # Share only the compiler extracted in this clean run, no second toolchain copy.
    Copy-Item -LiteralPath ./archives/lr.zip -Destination "$rs/lr.zip"
    $core=& ./tools/Raw/Xtrans1442/Core.ps1 -Workspace $rs
    $cpu=& ./tools/Raw/Xtrans1442/Build.ps1 -Core $core
    $gpu=& ./tools/Raw/XtransNative1443/Build.ps1 -Core $core -Cpu $cpu -NvrtcDir ./nv
    $ahd=(& ./tools/Raw/Cuda1438/Build.ps1 -NvrtcDir ./nv).Path
    $paths=@{rs=$rs;bayer=$bayer;avx=$avx;core=$core;cpu=$cpu;gpu=$gpu;ahd=$ahd}
    $hashes=foreach($f in $m.files|Where-Object file -like 'native/bayer/*'){
        $name=Split-Path $f.file -Leaf
        $path=switch($name){
            'ahd.ptx'{$ahd}
            'xtrans.ptx'{"$gpu/$name"}
            'libraw.dll'{"$gpu/$name"}
            default{"$bayer/$name"}
        }
        Test-Pin $path $f.sha256
        Get-FileHash -LiteralPath $path
    }
    if($hashes.Count -ne 6){throw 'Incomplete runtime'}
    $hashes | Export-Csv -NoTypeInformation rebuilt.csv
    $paths | ConvertTo-Json | Set-Content build.json
    "Verified 6 runtime hashes in $dest"
}finally{
    Pop-Location
    $process.PriorityClass=$priority
    foreach($k in $saved.Keys){[Environment]::SetEnvironmentVariable($k,$saved[$k])}
}
