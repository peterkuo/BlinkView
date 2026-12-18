#requires -Version 7.0
# Use the verified 1442 Core and CPU builds. All generated files are private.
param([Parameter(Mandatory)][string]$Core,[Parameter(Mandatory)][string]$Cpu,
      [Parameter(Mandatory)][string]$NvrtcDir,[switch]$TracePrep)
$ErrorActionPreference='Stop'
$root=(Resolve-Path "$PSScriptRoot/../../..").Path
$base=(Resolve-Path -LiteralPath $Core).Path
$cpu=(Resolve-Path -LiteralPath $Cpu).Path
$nv=(Resolve-Path -LiteralPath $NvrtcDir).Path
$lab=(Resolve-Path "$PSScriptRoot/../GpuAhd/Lab.cu").Path
$generator=(Resolve-Path "$PSScriptRoot/../Cuda1438/Generate.cs").Path
$files=Import-Csv "$base/inputs.csv"
$objects=Import-Csv "$base/objects.csv"
foreach($entry in @($files)+@($objects)){
    if((Get-FileHash -LiteralPath $entry.Path).Hash -ne $entry.Hash){throw "Changed build input $($entry.Path)"}
}
function Get-XtInput([string]$Name) {
    $found=@($files | Where-Object {(Split-Path -Leaf $_.Path) -eq $Name})
    if($found.Count -ne 1){throw "Unexpected input count for $Name"}
    $found[0].Path
}
$cc=Get-XtInput 'clang++.exe'
$omp=Get-XtInput 'libomp.dll.a'
$runtime=Get-XtInput 'libomp.dll'
$opts=Get-Content "$base/options.txt"
$target=Get-XtInput 'xtrans_demosaic.cpp'
$pins=@{
    $cc='F1377BD9C4E35669930D0FB2EBDC51CAC1D1F4CA16638C0ED0D77C113BC195D3'
    $runtime='6E358BC2939E2CC2481D84DAEC836BA03D7EBFBD660BC1D0908F7AB917E671F9'
    "$cpu/F/libraw.dll"='7CD1CC66B4525FEC0BC7D181DA1B4F9EE2299AD572643722501CD9DCA16E2CAD'
    "$nv/nvrtc-builtins64_129.dll"='C405226B0B394ED8BDC593BB1419B94A989F93248ED2873E8F2E0E27C1688CA1'
    "$nv/nvrtc64_120_0.dll"='0CC63349FEDFFEEC1660B30955E8028B6E4E4C26CF1E41C56DC4569FD5ECA82C'
}
foreach($path in $pins.Keys){if((Get-FileHash $path).Hash -ne $pins[$path]){throw "Unexpected $path"}}
$src=[IO.File]::ReadAllText("$cpu/xtrans.cpp").Replace("`r`n","`n")
$hash=[Security.Cryptography.SHA256]::Create()
try{$srcHash=[BitConverter]::ToString($hash.ComputeHash([Text.Encoding]::UTF8.GetBytes($src))).Replace('-','')}
finally{$hash.Dispose()}
if($srcHash -ne 'B64E305E433C1B3B4D9A833A072E1E2780686D62250CB246DC63E1E1FE4770F7'){throw 'Changed 1442 CPU source'}
if($objects.Count -ne 79 -or $opts -notcontains '-ffp-contract=off' -or $opts[-2] -ne '-ivfsoverlay'){throw 'Wrong CPU build'}
$job=(New-Item -ItemType Directory -Path "$root/tmp/results/xt1443-native-$([guid]::NewGuid().ToString('N'))").FullName
$job
$kernel=(Resolve-Path "$PSScriptRoot/../XtransGpu1443/Xtrans.cu").Path
$ptx="$job\xtrans.ptx"
$gen="$job\Generate.exe"
$csc="$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
& $csc /nologo /langversion:5 /platform:x64 /optimize+ "/out:$gen" $generator
if($LASTEXITCODE){throw 'Build of NVRTC helper failed'}
if(!('ReaderDesktop' -as [type])){Add-Type -Path "$root/tools/ReaderDesktop.cs"}
$cmd='"{0}" "{1}" "{2}" "{3}" "{4}"' -f $gen,$nv,$lab,$kernel,$ptx
if([ReaderDesktop]::Run($gen,$cmd)){Get-Content "$ptx.log";throw 'NVRTC build failed'}
$module=[IO.File]::ReadAllBytes($ptx)
if($module.Length -lt 1024 -or $module.Length -gt 1048576 -or [Array]::IndexOf($module,[byte]0) -ne $module.Length-1){
    throw 'Unexpected PTX shape'
}
$sha=(Get-FileHash -LiteralPath $ptx).Hash
$digest=(0..31 | ForEach-Object {'0x'+$sha.Substring(2*$_,2)}) -join ','
@("constexpr int ptxBytes=$($module.Length);","constexpr unsigned char ptxDigest[32]={$digest};") |
    Set-Content -Encoding Ascii "$job/Ptx.h"
$declare='extern "C" bool xt_try(libraw_data_t*,const char*,const void*,int,int,const float*,const float*) noexcept;'
$anchor='  size_t buffer_size = LIBRAW_AHD_TILE * LIBRAW_AHD_TILE * (ndir * 11 + 6);'
$hook=@'
  // BlinkView 1443 (2026-12-18). CUDA is optional. Failure preserves image.
  if (passes == 3 && colors == 3 && width == iwidth && height == iheight &&
      !error_count() && !is_fuji_rotated() &&
      xt_try(&imgdata,unpack_function_name(),allhex,sgrow,sgcol,
             tls->ahd_data.cbrt,&tls->ahd_data.xyz_cam[0][0]))
  {
      border_interpolate(8);
      return;
  }
'@
if($src.IndexOf($anchor) -lt 0 -or $src.IndexOf($anchor) -ne $src.LastIndexOf($anchor)){throw 'CPU anchor changed'}
if($TracePrep){
    # Time only the original green-extrema scan. The extra export stays out of release builds.
    $declare += [char]10+'extern "C" double omp_get_wtime(void); static thread_local double prep_ms; extern "C" double bv_green_ms(void) {return prep_ms;}'
    $stop='  for (int row = 3; row < 9 && row < height - 3; row++)'
    if(!$src.Contains('  int retrycount = 0;') -or !$src.Contains($stop)){throw 'Scan anchors'}
    $src=$src.Replace('  int retrycount = 0;', '  double prep_begin=omp_get_wtime(); int retrycount = 0;').
        Replace($stop,'  prep_ms=1000.*(omp_get_wtime()-prep_begin);'+[char]10+$stop)
}
if(!$TracePrep){
    # 1445. Run the independent displacement validation before attempting CUDA.
    # Keep the original serial scan intact for a miss, failed driver or CPU.
    $scan=$src.IndexOf('  int retrycount = 0;')
    $idx=$src.IndexOf('  for (int row = 3; row < 9 && row < height - 3; row++)')
    if($scan -lt 0 -or $idx -le $scan){throw 'Missing host scan'}
    $hostScan=$src.Substring($scan,$idx-$scan)
    $src=$src.Remove($scan,$idx-$scan)
    $hook+=[char]10+$hostScan
}
$src=$src.Replace('void LibRaw::xtrans_interpolate(int passes)',$declare+[char]10+'void LibRaw::xtrans_interpolate(int passes)')
[IO.File]::WriteAllText("$job/xtrans.cpp",$src.Replace($anchor,$hook.Replace("`r`n","`n")+[char]10+$anchor))
@{version=0;roots=@(@{type='file';name=$target.Replace('\','/');'external-contents'="$job/xtrans.cpp".Replace('\','/')})} |
    ConvertTo-Json -Depth 5 | Set-Content -Encoding utf8NoBOM "$job/overlay.json"
$exports=@(Get-Content "$cpu/exports.def") + @('bv_xt_gpu','bv_xt_result')
if($exports.Count -ne 61 -or $exports[0] -ne 'EXPORTS'){throw 'Unexpected CPU exports'}
if($TracePrep){$exports+="bv_green_ms"}
$exports | Set-Content -Encoding Ascii "$job/exports.def"
$link=@(($objects | Where-Object Path -notlike '*\xtrans_demosaic.o').Path)
if($link.Count -ne 78){throw 'Wrong object list'}
$opts=$opts[0..($opts.Count-3)]
$dll="$job/libraw.dll"
& $cc @opts -ivfsoverlay "$job/overlay.json" -c $target -o "$job/xtrans.o" 2>"$job/compiler.log"
if(!$LASTEXITCODE){& $cc @opts "-I$job" -c "$PSScriptRoot/Driver.cpp" -o "$job/driver.o" 2>>"$job/compiler.log"}
if(!$LASTEXITCODE){
    & $cc -shared -static -s '-Wl,--no-insert-timestamp' -o $dll "$job/exports.def" @link "$job/xtrans.o" "$job/driver.o" -lws2_32 -lbcrypt $omp 2>>"$job/compiler.log"
}
if($LASTEXITCODE){Get-Content "$job/compiler.log" -Tail 24;throw 'Native build failed'}
if([Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes($dll)) -match '(xt1443-native|xtrans1442-core)-[0-9a-f]{32}'){
    throw 'Embedded build path'
}
$read=Get-XtInput 'llvm-readobj.exe'
& $read --coff-exports $dll | Select-String 'Name: ' | Set-Content "$job/exports.txt"
foreach($fn in $exports | Select-Object -Skip 1){
    if(!(Select-String -Path "$job/exports.txt" -Pattern "Name: $fn$")){throw "Missing export $fn"}
}
& $read --coff-imports $dll | Select-String 'Name: ' | Set-Content "$job/imports.txt"
if(!(Select-String -Path "$job/imports.txt" -Pattern 'Name: libomp.dll$') -or
    (Select-String -Path "$job/imports.txt" -Pattern 'nvcuda|nvrtc|vcomp')){throw 'Unexpected native imports'}
Get-FileHash -LiteralPath (@($PSCommandPath,$kernel,$lab,$generator,$csc,$gen,"$PSScriptRoot/Driver.cpp","$job/Ptx.h",
    "$cpu/xtrans.cpp","$job/xtrans.cpp","$job/overlay.json","$base/inputs.csv","$base/objects.csv","$cpu/exports.def","$job/exports.def",
    "$job/xtrans.o","$job/driver.o",$omp,$read) + @($pins.Keys)) | Export-Csv "$job/inputs.csv"
Get-FileHash -LiteralPath $dll,$ptx,$runtime | Export-Csv "$job/binaries.csv"
