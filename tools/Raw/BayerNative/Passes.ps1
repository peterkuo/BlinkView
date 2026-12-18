# Local build overlay for a verified LibRaw 0.22.3 tree. No in-tree changes.
param([string]$Source,[string]$Dest,[int]$Tile,[switch]$Parallel)
$ErrorActionPreference='Stop'
$entries=@()
function Read-Input([string]$rel) {
    [IO.File]::ReadAllText((Resolve-Path "$Source/$rel").Path).Replace([string][char]13,'')
}
function Write-Overlay([string]$rel,[string]$content) {
    $copy=Join-Path $Dest (Split-Path -Leaf $rel)
    [IO.File]::WriteAllText($copy,$content)
    $orig=(Resolve-Path "$Source/$rel").Path
    $script:entries+=@{type='file';name=$orig.Replace('\','/');'external-contents'=$copy.Replace('\','/')}
}
if($Tile -ne 512){
    $f='libraw/libraw_const.h'
    $code=Read-Input $f
    if(!$code.Contains('#define LIBRAW_AHD_TILE 512')){throw 'Tile header changed'}
    Write-Overlay $f ($code.Replace('#define LIBRAW_AHD_TILE 512',"#define LIBRAW_AHD_TILE $Tile"))
}
if($Parallel){
    $f='src/postprocessing/postprocessing_utils.cpp'
    $code=Read-Input $f
    $start=$code.IndexOf('for (img =', $code.IndexOf('else if (imgdata.idata.colors == 3)'))
    $end=$code.IndexOf('else if (imgdata.idata.colors == 4)',$start)
    $chunk=$code.Substring($start,$end-$start)
    $body=$chunk.Substring($chunk.IndexOf('for (col ='),$chunk.LastIndexOf('}')-$chunk.IndexOf('for (col =')).Trim()
    $table='libraw_internal_data.output_data.histogram'
    if([regex]::Matches($body,[regex]::Escape($table)).Count -ne 3){throw 'Histogram code changed'}
    $header=@'
#pragma omp parallel private(img, col, out)
    {
      int counts[3][LIBRAW_HISTOGRAM_SIZE] = {};
#pragma omp for schedule(static) nowait
      for (int y = 0; y < S.height; ++y) {
        img = imgdata.image[size_t(y) * S.width];
'@
    $footer=@'
#pragma omp critical(bv_merge)
      {
        for (int k = 0; k < 3; ++k)
          for (int b = 0; b < LIBRAW_HISTOGRAM_SIZE; ++b)
            libraw_internal_data.output_data.histogram[k][b] += counts[k][b];
      }
    }
  }
'@
    $nl=[string][char]10
    $code=$code.Substring(0,$start)+$header+$nl+$body.Replace($table,'counts')+$nl+$footer+$nl+$code.Substring($end)
    $loop='for (unsigned i = 0; i < size; i++)'
    if([regex]::Matches($code,[regex]::Escape($loop)).Count -ne 3){throw 'Scale loops changed'}
    $code=$code.Replace($loop,"#pragma omp parallel for schedule(static)"+$nl+$loop)
    $code=$code.Replace("int val;"+$nl+'    #pragma omp parallel for schedule(static)',"int val;"+$nl+'    #pragma omp parallel for schedule(static) private(val)')
    if(!$code.Contains('private(val)')){throw 'Scale temporary not private'}
    Write-Overlay $f $code
    $f='src/postprocessing/mem_image.cpp'
    $code=Read-Input $f
    $a=$code.IndexOf('for (row = 0; row < S.height; row++, soff += rstep)')
    $b=$code.IndexOf('uchar *bufp',$a)
    $parallelRows=@'
#pragma omp parallel for schedule(static) private(c,col,soff,ppm,ppm2)
  for (row=0; row<S.height; ++row) {
    soff = flip_index(row,0);
'@
    Write-Overlay $f ($code.Substring(0,$a)+$parallelRows+$nl+$code.Substring($b))
}
@{version=0;roots=$entries}|ConvertTo-Json -Depth 5|Set-Content -Encoding utf8NoBOM "$Dest/overlay.json"
