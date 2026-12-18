#requires -Version 7.0
param([string]$Toolchain)
$ErrorActionPreference='Stop'
$root=(Resolve-Path "$PSScriptRoot/../..").Path
if (!$Toolchain) { $Toolchain="$root/tmp/results/rs3rebuild-1ad8/llvm-mingw-20251216-ucrt-x86_64" }
$cc=(Resolve-Path "$Toolchain/bin/clang++.exe").Path
$objdump=(Resolve-Path "$Toolchain/bin/llvm-objdump.exe").Path
$tar="$root/BlinkView/licenses/libraw/LibRaw-0.22.3.tar.gz"
$dll="$root/BlinkView/native/libraw.dll"
$source="$PSScriptRoot/Sensor.cpp"
if ((Get-FileHash $cc).Hash -ne 'F1377BD9C4E35669930D0FB2EBDC51CAC1D1F4CA16638C0ED0D77C113BC195D3' -or
    (Get-FileHash $tar).Hash -ne '789F3C33466210A1A0907F747A97C715D21BBF4AF712F257FCBBD90111B227E4' -or
    (Get-FileHash $dll).Hash -ne '2C4DF36D9011267FD3FFD5C23E80D69D5F42C3D503F03AC02448F5C8A7FE0FA2') {
    throw 'Expected LLVM-MinGW 20251216 UCRT x64 and official LibRaw 0.22.3 Win64.'
}
$build=(New-Item -ItemType Directory -Path "$root/tmp/results/sensor1447-build-$([guid]::NewGuid().ToString('N'))").FullName
Write-Output $build
$out=(New-Item -ItemType Directory -Path "$build/BlinkView/plugins/photo-info").FullName
$native=(New-Item -ItemType Directory -Path "$build/BlinkView/native").FullName
& tar.exe -xf $tar -C $build LibRaw-0.22.3/libraw
if ($LASTEXITCODE) { throw 'LibRaw header extraction failed' }
$exe="$out/BlinkViewSensor.exe"
$flags=@('-std=c++17','-O2','-DNDEBUG','-static','-s','-municode','-mwindows','-fno-rtti',
    '-Wl,--no-insert-timestamp','-Wl,--dynamicbase','-Wl,--nxcompat',"-I$build/LibRaw-0.22.3",'-o',$exe,$source)
$flags | Set-Content -LiteralPath "$build/options.txt"
& $cc @flags 2>&1 | Tee-Object -FilePath "$build/build.log" | Out-Host
if ($LASTEXITCODE) { throw 'Sensor compilation failed' }
& $objdump -p $exe | Set-Content -LiteralPath "$build/pe.txt"
if ($LASTEXITCODE) { throw 'Unable to inspect helper imports' }
$pe=Get-Content -LiteralPath "$build/pe.txt" -Raw
if ($pe -notmatch 'Subsystem\s+00000002' -or $pe -match 'DLL Name:\s+(?!KERNEL32.dll|api-ms-win-crt-|ucrtbase.dll)\S') {
    throw "Unexpected imports or subsystem, see $build/pe.txt"
}
Copy-Item -LiteralPath $dll -Destination $native
if ((Get-FileHash "$native/libraw.dll").Hash -ne (Get-FileHash $dll).Hash) { throw 'DLL copy mismatch' }
$headers=(Get-ChildItem -LiteralPath "$build/LibRaw-0.22.3/libraw" -File).FullName
Get-FileHash -LiteralPath (@($cc,$objdump,$tar,$dll,$source,$PSCommandPath,"$build/options.txt",$exe,"$native/libraw.dll")+$headers) |
    Export-Csv -LiteralPath "$build/inputs.csv" -Encoding UTF8
