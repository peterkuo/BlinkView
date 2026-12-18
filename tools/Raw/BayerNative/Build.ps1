#requires -Version 7.0
# Local experiment only. Input must be the verified unpack experiment build tree.
param([Parameter(Mandatory=$true)][string]$Workspace,[switch]$Avx2,
      [ValidateSet(128,192,256,512)][int]$Tile=512,[switch]$ParallelPasses)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent (Split-Path -Parent (Split-Path -Parent $PSScriptRoot))
$base=(Resolve-Path -LiteralPath $Workspace).Path
$dest=Join-Path $root ('tmp/results/bayer-omp-'+[guid]::NewGuid().ToString('N'))
$null=New-Item -ItemType Directory -Path "$dest/obj"
Write-Output $dest
$bin=Join-Path $base 'llvm-mingw-20251216-ucrt-x86_64/bin'
$cc="$bin/clang++.exe"
if((Get-FileHash -LiteralPath $cc).Hash -ne 'F1377BD9C4E35669930D0FB2EBDC51CAC1D1F4CA16638C0ED0D77C113BC195D3'){throw 'compiler mismatch'}
$src="$base/LibRaw-0.22.3"
$make=([IO.File]::ReadAllText("$src/Makefile.mingw") -split 'LR_INCLUDES=')[0]
$files=@(Get-ChildItem "$src/src" -Filter '*.cpp' -Recurse -File|Where-Object {$make.Contains('object/'+$_.BaseName+'.o')}|Sort-Object FullName)
if($files.Count -ne 79){throw 'Unexpected source list'}
$opts=@('-std=c++17','-O3','-DNDEBUG','-D_USE_MATH_DEFINES','-DLIBRAW_NOTHREADS','-DUSE_RAWSPEED3','-DUSE_RAWSPEED_BITS','-fopenmp','-DLIBRAW_FORCE_OPENMP','-ffp-contract=off',"-I$src/RawSpeed3/rawspeed3_c_api","-I$src")
if($Avx2){$opts+='-mavx2'}
if($ParallelPasses -or $Tile -ne 512){
    & "$PSScriptRoot/Passes.ps1" -Source $src -Dest $dest -Tile $Tile -Parallel:$ParallelPasses
    foreach($file in (Get-ChildItem -LiteralPath $dest -File | Where-Object Extension -in '.h','.cpp')){
        [IO.File]::AppendAllText($file.FullName,[char]10+"// Modified by BlinkView 2026-12-18 (AHD tile size or parallel output), notice added 2026-12-19. LGPL 2.1."+[char]10)
    }
    $opts+=@('-ivfsoverlay',"$dest/overlay.json")
}
$opts+="-DBV_TILE=$Tile"
$opts|Set-Content "$dest/build.txt"
$parts=@($files.FullName)+"$PSScriptRoot/Experiment.cpp"
$deps=@("$base/lossless/RawSpeed3.dll","$bin/libomp.dll")
if((Get-FileHash $deps[0]).Hash -notin @('9B67E33CDEEF3FCF0E8CFE625FFA84312C85343769AE110EA59025DAEABB73F0','18E4FB5E0E66048B01A68D816B992F57A575710D08AC5243A0CE3A06C52D479B') -or
   (Get-FileHash $deps[1]).Hash -ne '6E358BC2939E2CC2481D84DAEC836BA03D7EBFBD660BC1D0908F7AB917E671F9' -or
   (Get-FileHash "$base/librs3.a").Hash -ne 'A0F9098209FA04E604497AE2E93E3B99657914C045C40BA288A3AB39152427EC'){throw 'Unexpected dependency'}
$changes=@(Get-ChildItem $dest -File |Where-Object Extension -in '.h','.cpp','.json','.txt')
Get-FileHash -LiteralPath (@($PSCommandPath,"$PSScriptRoot/Passes.ps1")+$changes.FullName)|Export-Csv "$dest/changes.csv"
Get-FileHash -LiteralPath ($parts+$deps+$cc+"$base/librs3.a")|Export-Csv "$dest/sources.csv" -NoTypeInformation
foreach($f in $parts){
    $file=[IO.Path]::GetFileNameWithoutExtension($f)
    & $cc @opts -c $f -o "$dest/obj/$file.o" 2>>"$dest/compile.log"
    if($LASTEXITCODE){Get-Content "$dest/compile.log" -Tail 14;throw "Compile failed $file"}
}
$exports=@('EXPORTS','libraw_init','libraw_capabilities','libraw_versionNumber','libraw_open_buffer','libraw_open_wfile',
    'libraw_unpack','libraw_get_decoder_info','libraw_close','libraw_dcraw_process','libraw_dcraw_make_mem_image',
    'libraw_dcraw_clear_mem','libraw_recycle_datastream','libraw_get_raw_height','libraw_get_raw_width',
    'libraw_get_iheight','libraw_get_iwidth','libraw_unpack_function_name','libraw_get_iparams')
$exports | Set-Content -Encoding Ascii "$dest/exports.def"
$links=(Get-ChildItem "$dest/obj" -File -Filter '*.o').FullName
& $cc -shared -static -s -o "$dest/bvraw.dll" '-Wl,--no-insert-timestamp' "$dest/exports.def" @links "$base/librs3.a" -lws2_32 "$bin/../x86_64-w64-mingw32/lib/libomp.dll.a"
if($LASTEXITCODE){throw 'Link failed'}
foreach($file in $deps){
    Copy-Item -LiteralPath $file -Destination $dest
    if((Get-FileHash -LiteralPath $file).Hash -ne (Get-FileHash -LiteralPath (Join-Path $dest (Split-Path -Leaf $file))).Hash){throw 'copy mismatch'}
}
Get-ChildItem $dest -File -Filter '*.dll' |Get-FileHash|Export-Csv "$dest/dll.csv" -NoTypeInformation
& "$bin/llvm-readobj.exe" --coff-imports "$dest/bvraw.dll"|Select-String 'Name: ' | Set-Content "$dest/imports.txt"
Get-Content "$dest/imports.txt"
