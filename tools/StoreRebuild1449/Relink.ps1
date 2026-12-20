#requires -Version 7.0
# Isolated CPU comparison derived from tools/Raw/Public1447/ReplacementLink.ps1.
# Preserve the PTX and the matching driver objects. No GPU is assumed on the VM.
# A new C export is observable in each DLL. No edits to the shipped PE files.
param([Parameter(Mandatory)]$Build,[Parameter(Mandatory)][string]$Destination)
$ErrorActionPreference='Stop'
$rs=$Build.rs
$cpu=$Build.avx
$bayer=$Build.bayer
$gpu=$Build.gpu
$bin="$rs/llvm-mingw-20251216-ucrt-x86_64/bin"
$cc="$bin/clang++.exe"
$omp="$bin/../x86_64-w64-mingw32/lib/libomp.dll.a"
if((Get-FileHash -LiteralPath $cc).Hash -ne 'F1377BD9C4E35669930D0FB2EBDC51CAC1D1F4CA16638C0ED0D77C113BC195D3' -or
   (Get-FileHash -LiteralPath $omp).Hash -ne 'DD569CB9BE121B8D0F33AAF56970F3D67349BA793F53C5B6AFEA2CDD90FA6EDC'){
    throw 'Unexpected 1447 build toolchain'
}
$rest=@((Get-ChildItem -LiteralPath "$rs/obj" -Filter '*.o' -File | Where-Object Name -ne NikonDecompressor.o).FullName)
$avx=@((Get-ChildItem -LiteralPath "$cpu/obj" -Filter '*.o' -File |
    Where-Object Name -NotIn 'ahd_demosaic.o','Experiment.o' | Sort-Object Name).FullName)
$xt=@((Import-Csv -LiteralPath "$($Build.core)/objects.csv" | Where-Object Path -notlike '*\xtrans_demosaic.o').Path)
if(!$rest.Count -or $avx.Count -ne 78 -or $xt.Count -ne 78){throw 'Unexpected P1 object sets'}
$null=New-Item -ItemType Directory -Path $Destination
$marker='zz_bv_replacement_probe'
'extern "C" __declspec(dllexport) unsigned zz_bv_replacement_probe(void) { return 1449; }' |
    Set-Content -LiteralPath "$Destination/marker.cpp" -Encoding ascii
function Get-ExportNames([string]$Path) {
    $names=& "$bin/llvm-readobj.exe" --coff-exports $Path
    if($LASTEXITCODE){throw "Inspecting exports failed for $Path"}
    $names | ForEach-Object { if($_ -match '^\s*Name: (\S+)$'){$Matches[1]} }
}
function New-Variant([string]$Original,[string[]]$Objects,[string]$OutDir=$Destination) {
    $name=Split-Path $Original -Leaf
    $file="$OutDir/$name"
    # llvm-mingw understands response files. Keep the command below Windows' limit.
    $rsp="$OutDir/$name.rsp"
    $Objects | ForEach-Object {'"'+$_.Replace('\','/')+'"'} | Set-Content -LiteralPath $rsp -Encoding utf8NoBOM
    & $cc -shared -static -s '-Wl,--no-insert-timestamp,--threads=1' -o $file "@$rsp" "$Destination/marker.o"
    if($LASTEXITCODE){throw "Relinking $name failed"}
    $before=@(Get-ExportNames $Original)
    $after=@(Get-ExportNames $file)
    $old=(Get-FileHash -LiteralPath $Original).Hash
    $new=(Get-FileHash -LiteralPath $file).Hash
    if(!$before.Count -or $old -eq $new -or $before -ccontains $marker -or
       (($before + $marker) -join ',') -cne ($after -join ',')){
        throw "Unexpected export order, marker or SHA-256 for $name"
    }
    [pscustomobject]@{Name=$name;OldSHA256=$old;NewSHA256=$new;OriginalExports=$before.Count;AddedExport=$marker}
}
$oldPath=$env:Path
try {
    $env:Path="$bin;$oldPath"
    & $cc -O2 -c "$Destination/marker.cpp" -o "$Destination/marker.o"
    if($LASTEXITCODE){throw 'Replacement marker did not compile'}
    New-Variant "$rs/lossless/RawSpeed3.dll" (@("$rs/rs3.def")+$rest+"$rs/lossless/NikonDecompressor.o")
    New-Variant "$bayer/bvraw.dll" (@("$cpu/exports.def")+$avx+@(
        "$bayer/Policy.o","$bayer/Region.o","$bayer/ahd.o","$rs/librs3.a",'-lws2_32',$omp))
    New-Variant "$gpu/libraw.dll" (@("$gpu/exports.def")+$xt+@(
        "$gpu/xtrans.o","$gpu/driver.o",'-lws2_32','-lbcrypt',$omp))
} finally {
    $env:Path=$oldPath
}
