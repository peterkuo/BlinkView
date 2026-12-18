#requires -Version 7.0
# Compile common objects serially, without changing the input tree.
param([string]$Workspace='tmp/results/rs3-d850-e81a')
$ErrorActionPreference='Stop'
$root=(Resolve-Path -LiteralPath "$PSScriptRoot/../../..").Path
$base=(Resolve-Path -LiteralPath $Workspace).Path
$compiler="$base/llvm-mingw-20251216-ucrt-x86_64"
$cc="$compiler/bin/clang++.exe"
$overlay=(Resolve-Path "$PSScriptRoot/../BayerNative/Passes.ps1").Path
$inputs=@{
    "$base/lr.zip"='EA2F0DF6FF1CE7FD4D9A21780385A8BA4B195C95173FCEBE7E543D5AD7C0DB5E'
    $cc='F1377BD9C4E35669930D0FB2EBDC51CAC1D1F4CA16638C0ED0D77C113BC195D3'
    "$compiler/bin/llvm-readobj.exe"='0C2C0945B5747F460569B4519B027A990A5AF7D6F76538396D68C77D0B8317FD'
    "$compiler/bin/libomp.dll"='6E358BC2939E2CC2481D84DAEC836BA03D7EBFBD660BC1D0908F7AB917E671F9'
    "$compiler/x86_64-w64-mingw32/lib/libomp.dll.a"='DD569CB9BE121B8D0F33AAF56970F3D67349BA793F53C5B6AFEA2CDD90FA6EDC'
    $overlay='9ACAC236AE31D2DAA04299A51335336C0A7CAE6A2A36091D258DCEB948FD60DF'
}
foreach($file in $inputs.Keys){
    $hash=(Get-FileHash -LiteralPath $file).Hash
    # The source ZIP contains LF. A Windows checkout of *.ps1 uses CRLF.
    if($file -eq $overlay -and $hash -eq '2C19DB06D23D533821EBD2C13E1D640C5FA7637B73F80A2D093B70364BA0807E'){continue}
    if($hash -ne $inputs[$file]){throw "Unexpected input $file"}
}
$dest=(New-Item -ItemType Directory -Path "$root/tmp/results/xtrans1442-core-$([guid]::NewGuid().ToString('N'))").FullName
$dest
$null=New-Item -ItemType Directory -Path "$dest/obj"
[IO.Compression.ZipFile]::ExtractToDirectory("$base/lr.zip",$dest)
$src="$dest/LibRaw-0.22.3"
$make=([IO.File]::ReadAllText("$src/Makefile.mingw") -split 'LR_INCLUDES=')[0]
$files=@(Get-ChildItem "$src/src" -Filter '*.cpp' -Recurse -File | Where-Object {$make.Contains('object/'+$_.BaseName+'.o')} | Sort-Object FullName)
if($files.Count -ne 79){throw 'Unexpected LibRaw source list'}
& $overlay -Source $src -Dest $dest -Tile 512 -Parallel
$changed=@("$dest/mem_image.cpp","$dest/postprocessing_utils.cpp")
foreach($file in $changed){
    [IO.File]::WriteAllText($file,'// BlinkView 1442 (2026-12-18) parallel postprocessing via BayerNative/Passes.ps1'+[char]10+[IO.File]::ReadAllText($file))
}
$opts=@('-std=c++17','-O3','-DNDEBUG','-D_USE_MATH_DEFINES=','-fopenmp','-DLIBRAW_FORCE_OPENMP','-ffp-contract=off',"-I$src",'-ivfsoverlay',"$dest/overlay.json")
$opts | Set-Content "$dest/options.txt"
$headers=@((Get-ChildItem "$src/libraw","$src/internal" -File -Filter '*.h' | Sort-Object FullName).FullName)
Get-FileHash -LiteralPath (@($PSCommandPath,"$dest/options.txt","$dest/overlay.json") + @($inputs.Keys) + $files.FullName + $changed + $headers) |
    Export-Csv "$dest/inputs.csv"
foreach($file in $files){
    & $cc @opts -c $file.FullName -o "$dest/obj/$($file.BaseName).o" 2>>"$dest/compiler.log"
    if($LASTEXITCODE){Get-Content "$dest/compiler.log" -Tail 24;throw "Compile failed $($file.BaseName)"}
}
Get-ChildItem "$dest/obj" -File -Filter '*.o' | Sort-Object Name | Get-FileHash | Export-Csv "$dest/objects.csv"
