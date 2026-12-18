#requires -Version 7.0
# F is the x64 worker DLL. -Controls additionally builds O (stock LLVM)
# and L (only the existing parallel postprocessing), each in its own folder.
param([Parameter(Mandatory)][string]$Core,[switch]$Controls)
$ErrorActionPreference='Stop'
$root=(Resolve-Path "$PSScriptRoot/../../..").Path
$base=(Resolve-Path -LiteralPath $Core).Path
$src="$base/LibRaw-0.22.3"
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
$read=Get-XtInput 'llvm-readobj.exe'
$opts=Get-Content "$base/options.txt"
if($objects.Count -ne 79 -or $opts -notcontains '-ffp-contract=off' -or $opts[-2] -ne '-ivfsoverlay' -or
    (Get-FileHash $cc).Hash -ne 'F1377BD9C4E35669930D0FB2EBDC51CAC1D1F4CA16638C0ED0D77C113BC195D3'){
    throw 'Unexpected object set or toolchain'
}
$standalone=$opts[0..($opts.Count-3)]
$job=(New-Item -ItemType Directory -Path "$root/tmp/results/xtrans1442-build-$([guid]::NewGuid().ToString('N'))").FullName
$job
$box=(Resolve-Path "$PSScriptRoot/../Xtrans1441/Box.inc").Path
$kernel="$PSScriptRoot/Kernel.inc"
$nl=[string][char]10
function Read-XtSource([string]$File) {
    [IO.File]::ReadAllText($File).Replace([string][char]13,'')
}
function Set-XtRange([string]$Begin,[string]$End,[string]$Replacement) {
    $a=$script:code.IndexOf($Begin)
    $b=$script:code.IndexOf($End,$a+1)
    if($a -lt 0 -or $b -le $a -or $script:code.IndexOf($Begin,$a+1) -ge 0){throw "Unexpected source $Begin"}
    $script:code=$script:code.Substring(0,$a)+$Replacement+$nl+$script:code.Substring($b)
}
function Invoke-XtCompiler {
    & $cc @args 2>>"$job/compiler.log"
    if($LASTEXITCODE){Get-Content "$job/compiler.log" -Tail 24;throw 'Build failed'}
}
# Expose the same 58 LibRaw C functions as the existing Windows RAF worker.
$exports=@(
    'COLOR','adjust_sizes_info_only','adjust_to_raw_inset_crop','cameraCount','cameraList','capabilities',
    'close','dcraw_clear_mem','dcraw_make_mem_image','dcraw_make_mem_thumb','dcraw_ppm_tiff_writer','dcraw_process',
    'dcraw_thumb_writer','free_image','get_cam_mul','get_color_maximum','get_decoder_info','get_iheight',
    'get_imgother','get_iparams','get_iwidth','get_lensinfo','get_pre_mul','get_raw_height','get_raw_width',
    'get_rgb_cam','init','open_bayer','open_buffer','open_file','open_wfile','raw2image','recycle','recycle_datastream',
    'set_adjust_maximum_thr','set_bright','set_dataerror_handler','set_demosaic','set_exifparser_handler',
    'set_fbdd_noiserd','set_gamma','set_highlight','set_makernotes_handler','set_no_auto_bright','set_output_bps',
    'set_output_color','set_output_tif','set_progress_handler','set_user_mul','strerror','strprogress','subtract_black',
    'unpack','unpack_function_name','unpack_thumb','unpack_thumb_ex','version','versionNumber'
) | ForEach-Object {'libraw_'+$_}
@('EXPORTS')+$exports | Set-Content -Encoding Ascii "$job/exports.def"
$target=Get-XtInput 'xtrans_demosaic.cpp'
$code='// BlinkView 1442 (2026-12-18) inline three-colour Lab, SIMD neighbourhoods and separable sums'+$nl+(Read-XtSource $target)
# Reuse the exact expressions from this LibRaw version. The function's
# initialization and lookup tables stay in LibRaw. No FMA or fast math.
$ahd=Read-XtSource (Get-XtInput 'ahd_demosaic.cpp')
$start=$ahd.IndexOf('  xyz[0] = xyz[1] = xyz[2] = 0.5;')
$end=$ahd.IndexOf('#ifndef LIBRAW_NOTHREADS',$start)
if($start -lt 0 -or $end -le $start){throw 'Unrecognized CIELab implementation'}
$lab=$ahd.Substring($start,$end-$start).Replace('FORCC','for (int c = 0; c < 3; ++c)')
$inline=@'
                        if (colors == 3)
                        {
                            auto convert = [this](const ushort *rgb, short *lab) {
                                float xyz[3];
                                const auto &xyz_cam = tls->ahd_data.xyz_cam;
                                const float *cbrt = tls->ahd_data.cbrt;
                                /* LIBRAW_LAB */
                            };
                            convert(rgb[d][row][col], lab[row][col]);
                        }
                        else
                            cielab(rgb[d][row][col], lab[row][col]);
'@
Set-XtRange '                        cielab(rgb[d][row][col], lab[row][col]);' '                for (int f = dir[d & 3]' ($inline.Replace('/* LIBRAW_LAB */',$lab))
Set-XtRange '            for (int row = 4; row < mrow - 4; row++)' '            /* Average the most homogeneous' (Read-XtSource $kernel)
Set-XtRange '            for (int row = MIN(top, 8);' '                    for (int d = 0; d < ndir - 4;' (Read-XtSource $box)
[IO.File]::WriteAllText("$job/xtrans.cpp",$code)
@{version=0; roots=@(@{type='file';name=$target.Replace('\','/');'external-contents'="$job/xtrans.cpp".Replace('\','/')})} |
    ConvertTo-Json -Depth 5 | Set-Content -Encoding utf8NoBOM "$job/overlay.json"
Invoke-XtCompiler @standalone -ivfsoverlay "$job/overlay.json" -c $target -o "$job/xtrans.o"
$variants=@('F')
if($Controls){
    # Optimization remarks put the absolute source path into OpenMP diagnostics.
    # Keep their object out of the link, including in a controls build.
    Invoke-XtCompiler @standalone -ivfsoverlay "$job/overlay.json" -Rpass=loop-vectorize -c $target -o "$job/remarks.o"
    $variants+=@('O','L')
    foreach($part in 'mem_image','postprocessing_utils'){
        Invoke-XtCompiler @standalone -c "$src/src/postprocessing/$part.cpp" -o "$job/$part.o"
    }
}
$bins=@(Get-XtInput 'libomp.dll')
foreach($v in $variants){
    $folder=(New-Item -ItemType Directory -Path "$job/$v").FullName
    $link=foreach($item in $objects){
        $name=Split-Path -Leaf $item.Path
        if($v -eq 'F' -and $name -eq 'xtrans_demosaic.o'){"$job/xtrans.o"}
        elseif($v -eq 'O' -and $name -in 'mem_image.o','postprocessing_utils.o'){"$job/$name"}
        else{$item.Path}
    }
    $dll="$folder/libraw.dll"
    Invoke-XtCompiler -shared -static -s '-Wl,--no-insert-timestamp' -o $dll "$job/exports.def" @link -lws2_32 $omp
    if([Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes($dll)) -match 'xtrans1442-(build|core)-[0-9a-f]{32}'){
        throw "Embedded build directory in $dll"
    }
    & $read --coff-exports $dll | Select-String 'Name: ' | Set-Content "$folder/exports.txt"
    foreach($fn in $exports){
        if(!(Select-String -Path "$folder/exports.txt" -Pattern "Name: $fn$")){throw "Missing export $fn"}
    }
    & $read --coff-imports $dll | Select-String 'Name: ' | Set-Content "$folder/imports.txt"
    if(!(Select-String -Path "$folder/imports.txt" -Pattern 'Name: libomp.dll$')){throw 'Missing OpenMP import'}
    $bins+=$dll
}
Get-FileHash -LiteralPath @($PSCommandPath,$box,$kernel,"$base/inputs.csv","$base/objects.csv","$job/exports.def","$job/xtrans.cpp","$job/overlay.json","$job/xtrans.o") |
    Export-Csv "$job/inputs.csv"
Get-FileHash -LiteralPath $bins | Export-Csv "$job/binaries.csv"
