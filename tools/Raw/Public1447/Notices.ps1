#requires -Version 7.0
# Run after the public source build. Fail if future generation drops the file notices.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Build)
$ErrorActionPreference='Stop'
$b=Get-Content -LiteralPath $Build -Raw | ConvertFrom-Json
$rs=$b.rs
$source="$rs/rawspeed-de70ef5fbc62cde91009c8cff7a206272abe631e"
$targets=@(
    "$source/src/librawspeed/metadata/CameraMetaData.h",
    "$source/src/librawspeed/tiff/TiffIFD.cpp",
    "$rs/rawspeedconfig.h","$rs/rawspeed3_capi.cpp","$rs/lossless/NikonDecompressor.cpp",
    "$($b.avx)/libraw_const.h","$($b.avx)/mem_image.cpp","$($b.avx)/postprocessing_utils.cpp",
    "$($b.bayer)/ahd.cpp",
    "$($b.core)/mem_image.cpp","$($b.core)/postprocessing_utils.cpp",
    "$($b.cpu)/xtrans.cpp","$($b.gpu)/xtrans.cpp"
)
foreach($path in $targets) {
    if(!(Select-String -LiteralPath $path -Pattern 'BlinkView.*2026-12-18' -Quiet)){throw "Missing modification notice in $path"}
}
if(!(Select-String -LiteralPath "$rs/cameras.cpp" -SimpleMatch -Quiet -Pattern 'https://creativecommons.org/licenses/by-sa/3.0/')){
    throw 'Missing database notice'
}
$xml="$source/data/cameras.xml"
if((Get-FileHash -LiteralPath $xml).Hash -ne 'FB11AE06085D661F225467231973149CE299D19F9608BF385E7556CC2A971DC7'){
    throw 'Camera database changed'
}
"Checked $($targets.Count) generated file notices and the original camera database."
