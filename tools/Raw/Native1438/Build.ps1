#requires -Version 7.0
# Rebuild from a verified RawSpeed3 workspace. -Build may reuse the exact
# LLVM object inventory for local iterations. No research entry points from
# Experiment.cpp are linked. -Deploy only writes the three worker DLLs.
[CmdletBinding(DefaultParameterSetName='Fresh')]
param([Parameter(Mandatory,ParameterSetName='Fresh')][string]$Workspace,
      [Parameter(Mandatory,ParameterSetName='Reuse')][string]$Build,
      [switch]$Deploy)
$ErrorActionPreference='Stop'
$root=(Resolve-Path "$PSScriptRoot/../../..").Path
$cpu="$PSScriptRoot/../BayerNative"
if(!$Build){
    $base=@(& "$cpu/Build.ps1" -Workspace $Workspace -Avx2 -Tile 256 -ParallelPasses)
    $Build=$base[0]
}
$build=(Resolve-Path $Build).Path
$job=New-Item -ItemType Directory -Path "$root/tmp/results/native1438-build-$([guid]::NewGuid().ToString('N'))"
$job.FullName
$metadata=Import-Csv "$build/sources.csv"
$cc=($metadata|Where-Object Path -like '*\clang++.exe').Path
$bin=Split-Path $cc
$workspace=Split-Path (Split-Path $bin)
$target="$workspace/LibRaw-0.22.3/src/demosaic/ahd_demosaic.cpp"
$opts=Get-Content "$build/build.txt"
$omp="$bin/../x86_64-w64-mingw32/lib/libomp.dll.a"
if((Get-FileHash $cc).Hash -ne 'F1377BD9C4E35669930D0FB2EBDC51CAC1D1F4CA16638C0ED0D77C113BC195D3' -or
    (Get-FileHash $target).Hash -ne '5445B43A06543F2117CC3A0123E14C7B136CDC7FD92DC64D9AF63671A66A6688' -or
    (Get-FileHash $omp).Hash -ne 'DD569CB9BE121B8D0F33AAF56970F3D67349BA793F53C5B6AFEA2CDD90FA6EDC' -or
    (Get-FileHash "$workspace/librs3.a").Hash -ne 'A0F9098209FA04E604497AE2E93E3B99657914C045C40BA288A3AB39152427EC' -or
    (Get-FileHash "$build/exports.def").Hash -ne '73A43D3B3C7076102BAAEDD977700966E50B7BB7EEEAB20FC676A763972CB583' -or
    (Get-FileHash "$build/libraw_const.h").Hash -ne '8D89CE7D0BFA4E977A808E3744CA41216B3DAD4C14767CEC876EDC9F782EFABE' -or
    $opts -notcontains '-ffp-contract=off' -or $opts -notcontains '-DBV_TILE=256'){throw 'Unexpected LibRaw inputs'}
$src=[IO.File]::ReadAllText($target).Replace([string][char]13,'')
function Insert-BeforeAnchor([string]$needle,[string]$hook) {
    if([regex]::Matches($script:src,[regex]::Escape($needle)).Count -ne 1){throw "anchor changed $needle"}
    $script:src=$script:src.Replace($needle,$hook+"`n"+$needle)
}
Insert-BeforeAnchor 'void LibRaw::cielab(' ([IO.File]::ReadAllText("$PSScriptRoot/../GpuAhd/Bridge.inc"))
Insert-BeforeAnchor "    return;`n  }`n  xyz[0]" '    bvCurve = cbrt; bvMatrix = &xyz_cam[0][0];'
Insert-BeforeAnchor '  int terminate_flag = 0;' '  if(bvHook) bvHook(0,nullptr,0,0,0,nullptr,nullptr);'
Insert-BeforeAnchor '    int buffer_count = omp_get_max_threads();' @'
    if (bvHook) {
        int status = bvHook(1,image,width,height,filters,bvCurve,bvMatrix);
        if (status < 0) throw LIBRAW_EXCEPTION_CANCELLED_BY_CALLBACK;
        if (status > 0) return;
    }
'@
Insert-BeforeAnchor '    free_omp_buffers(buffers, buffer_count);' '    if(bvHook) bvHook(2,nullptr,0,0,0,nullptr,nullptr);'
$src+=[char]10+"// Modified by BlinkView 2026-12-18 (optional AHD hooks), notice added 2026-12-19. LGPL 2.1."+[char]10
[IO.File]::WriteAllText("$job/ahd.cpp",$src)
@{version=0;roots=@(@{type='file';name=$target.Replace('\','/');'external-contents'="$job/ahd.cpp".Replace('\','/')})}|
    ConvertTo-Json -Depth 4|Set-Content -Encoding utf8NoBOM "$job/overlay.json"
& $cc @opts -ivfsoverlay "$job/overlay.json" -c $target -o "$job/ahd.o" 2>"$job/build.log"
if($LASTEXITCODE){Get-Content "$job/build.log" -Tail 20;throw 'AHD compile failed'}
$objs=@((Get-ChildItem "$build/obj" -Filter '*.o'|Where-Object Name -NotIn 'ahd_demosaic.o','Experiment.o'|Sort-Object Name).FullName)
$lines=@(Get-FileHash -LiteralPath $objs|ForEach-Object {$_.Hash+' '+(Split-Path $_.Path -Leaf)})
$sha=[Security.Cryptography.SHA256]::Create()
try{$hash=[BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes(($lines -join [char]10)))).Replace('-','')}
finally{$sha.Dispose()}
if($objs.Count -ne 78 -or $hash -ne 'AB63B7405BFA85F39B9ECD7E5F525579BD1BF0FA1669C4DA0FCDEB4522330B75'){throw 'Unexpected LibRaw object set'}
if((Get-FileHash "$build/RawSpeed3.dll").Hash -ne '18E4FB5E0E66048B01A68D816B992F57A575710D08AC5243A0CE3A06C52D479B' -or
   (Get-FileHash "$build/libomp.dll").Hash -ne '6E358BC2939E2CC2481D84DAEC836BA03D7EBFBD660BC1D0908F7AB917E671F9'){throw 'Unexpected dependency'}
$exports=@('bv_lab','bv_hook','bv_setup','bv_used','bv_lanes','bv_select','bv_abi','bv_region_init','bv_can_region','bv_region','bv_roi_data')+
    @(Get-Content "$build/exports.def" | Select-Object -Skip 1)
foreach($part in 'Policy','Region'){
    & $cc @opts -c "$PSScriptRoot/$part.cpp" -o "$job/$part.o" 2>>"$job/build.log"
    if($LASTEXITCODE){Get-Content "$job/build.log" -Tail 20;throw "$part compile failed"}
    $objs+="$job/$part.o"
}
& $cc -shared -static -s -o "$job/bvraw.dll" '-Wl,--no-insert-timestamp' "$build/exports.def" @objs "$job/ahd.o" "$workspace/librs3.a" -lws2_32 $omp
if($LASTEXITCODE){throw 'AHD link failed'}
& "$bin/llvm-readobj.exe" --coff-exports "$job/bvraw.dll" | Select-String 'Name: ' | Set-Content "$job/exports.txt"
foreach($export in $exports){
    if(!(Select-String -Path "$job/exports.txt" -Pattern "Name: $export$")){throw "Missing export $export"}
}
[IO.File]::WriteAllText("$job/parent.txt",$build)
foreach($file in 'RawSpeed3.dll','libomp.dll'){
    Copy-Item -LiteralPath "$build/$file" -Destination "$job/$file"
    if((Get-FileHash "$build/$file").Hash -ne (Get-FileHash "$job/$file").Hash){throw 'dependency copy failed'}
}
Get-ChildItem $job -Filter '*.dll'|Get-FileHash|Export-Csv "$job/dll.csv" -NoTypeInformation
$inputs=@($PSCommandPath,"$PSScriptRoot/Policy.cpp","$PSScriptRoot/Region.cpp","$PSScriptRoot/../GpuAhd/Bridge.inc",
          "$cpu/Build.ps1","$cpu/Passes.ps1","$cpu/Experiment.cpp","$job/ahd.cpp","$job/ahd.o","$workspace/librs3.a",
          "$build/exports.def","$build/build.txt","$build/sources.csv","$build/changes.csv",$target,$cc,$omp)+$objs
Get-FileHash -LiteralPath $inputs |Export-Csv "$job/hashes.csv" -NoTypeInformation
& "$bin/llvm-readobj.exe" --coff-imports "$job/bvraw.dll"|Select-String 'Name: ' | Set-Content "$job/imports.txt"
if($Deploy){
    $dest="$root/BlinkView/native/bayer"
    if(!(Test-Path -LiteralPath $dest)){$null=New-Item -ItemType Directory -Path $dest}
    foreach($file in 'bvraw.dll','libomp.dll','RawSpeed3.dll'){
        Copy-Item -LiteralPath "$job/$file" -Destination "$dest/$file"
        if((Get-FileHash "$job/$file").Hash -ne (Get-FileHash "$dest/$file").Hash){throw "Deployment failed $file"}
    }
}
Get-Content "$job/dll.csv"
