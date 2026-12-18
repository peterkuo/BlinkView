# Requires the Windows x64 nvidia-cuda-nvrtc-cu12 12.9.86 DLLs only at build time.
# No NVIDIA GPU is needed to regenerate the PTX. Use -Install to restore a
# missing module in a source checkout. Never overwrite a different artifact.
param([Parameter(Mandatory=$true)][string]$NvrtcDir, [switch]$Install)
$ErrorActionPreference='Stop'
$root=(Resolve-Path "$PSScriptRoot/../../..").Path
$dir=(Resolve-Path -LiteralPath $NvrtcDir).Path
$sources=@("$PSScriptRoot/../GpuAhd/Lab.cu","$PSScriptRoot/../GpuAhd/Ahd.cu")
$inputs=@("$dir/nvrtc-builtins64_129.dll","$dir/nvrtc64_120_0.dll")
if((Get-FileHash -LiteralPath $inputs[0]).Hash -ne 'C405226B0B394ED8BDC593BB1419B94A989F93248ED2873E8F2E0E27C1688CA1' -or
   (Get-FileHash -LiteralPath $inputs[1]).Hash -ne '0CC63349FEDFFEEC1660B30955E8028B6E4E4C26CF1E41C56DC4569FD5ECA82C'){
    throw 'Unexpected NVRTC components. Supply the Windows x64 12.9.86 wheel bin directory.'
}
$job=New-Item -ItemType Directory -Path "$root/tmp/results/cuda1438-$([guid]::NewGuid().ToString('N'))"
$exe="$job\Generate.exe"
$ptx="$job\ahd.ptx"
$compiler="$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
& $compiler /nologo /platform:x64 /langversion:5 /optimize+ "/out:$exe" "$PSScriptRoot\Generate.cs"
if($LASTEXITCODE){throw 'NVRTC helper build failed'}
if(!('ReaderDesktop' -as [type])){Add-Type -Path "$root/tools/ReaderDesktop.cs"}
$command='"{0}" "{1}" "{2}" "{3}" "{4}"' -f $exe,$dir,$sources[0],$sources[1],$ptx
if([ReaderDesktop]::Run($exe,$command) -ne 0){throw "PTX build failed. See $job"}
Get-FileHash -LiteralPath ($inputs+$sources+@($PSCommandPath,"$PSScriptRoot/Generate.cs",$compiler,$exe,$ptx)) |
    Export-Csv -NoTypeInformation "$job/hashes.csv"
$expected='B0A6226399895F7C7939951F79029F03BF07F1356D0269243D4BA9F72F855597'
if((Get-FileHash -LiteralPath $ptx).Hash -ne $expected){throw "PTX changed. Check $job and rerun the full RGB comparison before adopting it."}
$target="$root/BlinkView/native/bayer/ahd.ptx"
if($Install -and !(Test-Path -LiteralPath $target)){
    [void][IO.Directory]::CreateDirectory((Split-Path $target))
    [IO.File]::Copy($ptx,$target,$false)
}
if((Test-Path -LiteralPath $target) -and (Get-FileHash -LiteralPath $target).Hash -ne $expected){
    throw 'Unexpected installed PTX. Inspect it before replacing.'
}
Get-FileHash -LiteralPath $ptx
