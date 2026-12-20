#requires -Version 7.2
# Offline only. Provide the official .nupkg and a trusted release ZIP, never a running installation.
param(
    [Parameter(Mandatory)][string]$SdkPackage,
    [Parameter(Mandatory)][string]$PortableZip,
    [Parameter(Mandatory)][ValidatePattern('^[0-9A-Fa-f]{64}$')][string]$PortableSha256,
    [Parameter(Mandatory)][ValidateSet('1448','1449')][string]$Build,
    [string]$AccompanySource,
    [ValidatePattern('^[0-9A-Fa-f]{64}$')][string]$ShellSha256,
    [ValidateSet('1448','1449')][string]$WrapperBuild,
    [ValidatePattern('^[0-9A-Fa-f]{64}$')][string]$SourceSha256,
    [switch]$KeepRun,
    [hashtable]$ReservedProduct,
    [string]$BilingualTemplate,
    [ValidatePattern('^[0-9a-fA-F]{64}$')][string]$BilingualTemplateSha256
)
$ErrorActionPreference = 'Stop'
if (!$IsWindows -or ![Environment]::Is64BitProcess) { throw 'Requires Windows x64 PowerShell 7.' }
$root = (Get-Item -LiteralPath "$PSScriptRoot/../..").FullName
. "$PSScriptRoot/../ReleaseTestFiles.ps1"
Assert-ReleaseTestPath $root
foreach ($parent in 'tmp','tmp/results') {
    $folder = Join-Path $root $parent
    if (!(Test-Path -LiteralPath $folder)) { $null = New-Item -ItemType Directory -Path $folder }
    Assert-ReleaseTestPath $folder
}
if (!$WrapperBuild) { $WrapperBuild = $Build }
if ($PSBoundParameters.ContainsKey('ReservedProduct') -or $BilingualTemplate -or $BilingualTemplateSha256) {
    if (!$ReservedProduct -or !$ShellSha256 -or !$AccompanySource -or !$KeepRun -or $WrapperBuild -ne '1449' -or
        !$BilingualTemplate -or !$BilingualTemplateSha256) {throw 'Incomplete Store packaging inputs'}
    Assert-ReleaseTestPath $BilingualTemplate
    if ((Get-FileHash -LiteralPath $BilingualTemplate).Hash -ine $BilingualTemplateSha256) {throw 'Unexpected layout digest'}
    . "$PSScriptRoot/StoreIdentity.ps1"
}
if ($WrapperBuild -ne $Build -and !$AccompanySource) { throw 'Wrapper variation only for source delivery lab' }
$id = "msix-$WrapperBuild-" + [guid]::NewGuid().ToString('N')
$results = (New-Item -ItemType Directory -Path "$root/tmp/results/$id").FullName
$work = (New-Item -ItemType Directory -Path "$root/tmp/$id").FullName
$tools = (New-Item -ItemType Directory -Path "$work/sdk").FullName
$stage = (New-Item -ItemType Directory -Path "$work/layout").FullName
$unpack = Join-Path $work 'unpacked'
$msix = Join-Path $work "BlinkView-$Build-local-unsigned.msix"
if ($ReservedProduct) { $msix=Join-Path $work "BlinkView-$Build-store-unsigned.msix" }
Write-Host "Results $results"

# NuGet catalog 2026.12.01.23.47.39, Microsoft.Windows.SDK.BuildTools 10.0.28000.3231
$expected = 'fjJ0UNwTSh+NLxbmmwEaTjU/cN+FYxR0XanWqGZ5X1IDv0B3MzXiIU/EFTPyb3zq7GLHuGuHV2CzAHBDEg09Nw=='
$source = (Get-Item -LiteralPath $PortableZip).FullName
$sdk = (Get-Item -LiteralPath $SdkPackage).FullName
Assert-ReleaseTestPath $source
Assert-ReleaseTestPath $sdk
$inputSha = (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash
if ($inputSha -ne $PortableSha256 -or ($Build -eq '1448' -and
    $inputSha -ne 'F5BA24EE8A41E7922D6D09CF92D18EB331507D98895C413187EE4C044AD00229')) {
    throw 'Portable SHA-256 does not match the release'
}
$sha = (Get-FileHash -LiteralPath $sdk -Algorithm SHA512).Hash
if ([Convert]::ToBase64String([Convert]::FromHexString($sha)) -cne $expected) {
    throw 'SDK package SHA-512 does not match NuGet'
}
$kit = [IO.Compression.ZipFile]::OpenRead($sdk)
try {
    $signatures = foreach ($file in 'makeappx.exe','appxpackaging.dll','opcservices.dll') {
        $dest = Join-Path $tools $file
        [IO.Compression.ZipFileExtensions]::ExtractToFile($kit.GetEntry("bin/10.0.28000.0/x64/$file"),$dest)
        $sig = Get-AuthenticodeSignature -LiteralPath $dest
        if ($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Subject -notmatch '^CN=Microsoft Corporation,') {
            throw "Unexpected Authenticode status or publisher for $file"
        }
        [pscustomobject]@{ File=$file; Version=(Get-Item -LiteralPath $dest).VersionInfo.FileVersion
            SHA256=(Get-FileHash -LiteralPath $dest).Hash; Status=$sig.Status.ToString()
            Subject=$sig.SignerCertificate.Subject; Thumbprint=$sig.SignerCertificate.Thumbprint }
    }
    $signatures | Export-Csv -LiteralPath "$results/sdk.csv"
    # MakeAppx uses private side-by-side assemblies, so both DLL manifests must accompany the tools.
    foreach ($component in 'AppxPackaging','OpcServices') {
        $file = "Microsoft.Windows.Build.Appx.$component.dll.manifest"
        [IO.Compression.ZipFileExtensions]::ExtractToFile($kit.GetEntry("bin/10.0.28000.0/x64/$file"),"$tools/$file")
    }
} finally { $kit.Dispose() }

# Compute the reference inventory from the original ZIP, independently of the unpacked result.
$ref = @{}
$zip = [IO.Compression.ZipFile]::OpenRead($source)
try {
    foreach ($entry in $zip.Entries) {
        $key = $entry.FullName.Replace('/','\')
        if (!$entry.Name -or $key -cnotlike 'BlinkView\*' -or $ref.ContainsKey($key) -or
            $key -match '[:]|(^|\\)\.\.?(\\|$)') { throw "Unexpected release path $key" }
        $stream = $entry.Open()
        try { $ref.Add($key,(Get-FileHash -InputStream $stream -Algorithm SHA256).Hash) }
        finally { $stream.Dispose() }
    }
    if ($ShellSha256) {
        if (!$AccompanySource -or $ref.Count -ne 181 -or $ref['BlinkView\BlinkViewShell.dll'] -cne $ShellSha256) {
            throw 'Unexpected candidate shell DLL'
        }
    } elseif ($ref.Count -ne 180) { throw 'Expected a verified 1448 or 1449 public Portable archive.' }
    [IO.Compression.ZipFileExtensions]::ExtractToDirectory($zip,$stage)
} finally { $zip.Dispose() }
if ($AccompanySource) {
    if (!$KeepRun -or !$SourceSha256 -or $Build -ne '1449') { throw 'Source experiment needs a retained 1449 workspace and digest.' }
    Assert-ReleaseTestPath $AccompanySource
    if ((Get-FileHash -LiteralPath $AccompanySource).Hash -ne $SourceSha256) { throw 'Source digest mismatch' }
    $null = New-Item -ItemType Directory -Path "$stage/Sources"
    Copy-Item -LiteralPath $AccompanySource -Destination "$stage/Sources/BlinkView-source.zip"
}
if ([Diagnostics.FileVersionInfo]::GetVersionInfo("$stage/BlinkView/BlinkView.exe").FileVersion -ne "0.99.$Build.0") {
    throw 'Unexpected viewer build'
}
$components = Get-Content -LiteralPath "$stage/BlinkView/ARCHIVE-COMPONENTS.json" -Raw | ConvertFrom-Json
$sharp = @($components | Where-Object package -eq 'sharpcompress')
$expectedSharp = if ($Build -eq '1448') { '0.50.7' } else { '0.50.12' }
if ($sharp.Count -ne 1 -or $sharp[0].version -ne $expectedSharp -or
    $ref['BlinkView\SharpCompress.dll'] -ne $sharp[0].sha256) { throw 'Incorrect archive library' }

# Take the existing 256 px PNG from the project icon, without writing to branding assets.
$assets = (New-Item -ItemType Directory -Path "$stage/Assets").FullName
$ico = [IO.File]::ReadAllBytes("$root/BlinkView/Assets/Branding/BlinkView.ico")
$png = $null
for ($i=0; $i -lt [BitConverter]::ToUInt16($ico,4); $i++) {
    $pos = 6 + 16*$i
    if ($ico[$pos] -or $ico[$pos+1]) { continue }
    $png = [IO.MemoryStream]::new($ico,[BitConverter]::ToInt32($ico,$pos+12),[BitConverter]::ToInt32($ico,$pos+8),$false)
    break
}
if (!$png) { throw 'Missing 256 px icon' }
$icon = [Drawing.Image]::FromStream($png)
try {
    foreach ($size in 44,50,150) {
        $name = if ($size -eq 50) { 'StoreLogo' } else { "Square${size}x${size}Logo" }
        $bitmap = [Drawing.Bitmap]::new($icon,$size,$size)
        try { $bitmap.Save("$assets/$name.png",[Drawing.Imaging.ImageFormat]::Png) }
        finally { $bitmap.Dispose() }
    }
} finally { $icon.Dispose(); $png.Dispose() }
$expectedName='BlinkView.LocalPreflight'
$expectedPublisher='CN=BlinkView Local Preflight'
if ($ReservedProduct) {
    [xml]$document = ([IO.File]::ReadAllText((Get-Item -LiteralPath $BilingualTemplate).FullName)).Replace('1.0.BUILD.0',"1.0.$WrapperBuild.0")
    Set-BlinkStoreIdentity $document $ReservedProduct
    $manifest = $document.OuterXml
    $expectedName = $ReservedProduct.Name
    $expectedPublisher = $ReservedProduct.Publisher
} else {
    $manifest = (Get-Content -LiteralPath "$PSScriptRoot/AppxManifest.template.xml" -Raw).Replace('1.0.BUILD.0',"1.0.$WrapperBuild.0")
}
[IO.File]::WriteAllText("$stage/AppxManifest.xml",$manifest)

# No /nv or /l. Require MakeAppx semantic validation. Never execute any payload.
function Invoke-LocalMakeAppx([string]$Mode,[string]$Directory) {
    $start = [Diagnostics.ProcessStartInfo]::new("$tools/makeappx.exe")
    $start.WorkingDirectory = $tools
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    foreach ($arg in $Mode,'/d',$Directory,'/p',$msix) { $start.ArgumentList.Add($arg) }
    $proc = [Diagnostics.Process]::Start($start)
    try {
        $out = $proc.StandardOutput.ReadToEndAsync()
        $err = $proc.StandardError.ReadToEndAsync()
        $proc.WaitForExit()
        $out.Result + $err.Result | Set-Content -LiteralPath "$results/$Mode.log"
        if ($proc.ExitCode -ne 0) {
            Get-Content -LiteralPath "$results/$Mode.log" -Tail 12
            throw "MakeAppx $Mode failed, see $results/$Mode.log"
        }
    } finally { $proc.Dispose() }
}
Invoke-LocalMakeAppx pack $stage
Invoke-LocalMakeAppx unpack $unpack

# Match the whole package inventory and hash each uncompressed 64 KiB block.
$layout = @($ref.Keys) + @('AppxManifest.xml','Assets\Square44x44Logo.png','Assets\Square150x150Logo.png','Assets\StoreLogo.png')
if ($AccompanySource) {
    $layout += 'Sources\BlinkView-source.zip'
    if ((Get-FileHash -LiteralPath "$unpack/Sources/BlinkView-source.zip").Hash -ne $SourceSha256) { throw 'Unpacked sources differ' }
}
$zip = [IO.Compression.ZipFile]::OpenRead($msix)
try {
    $files = @($zip.Entries | ForEach-Object { $_.FullName.Replace('/','\') })
    if (Compare-Object ($layout + 'AppxBlockMap.xml' + '[Content_Types].xml') $files -CaseSensitive) {
        throw 'Unexpected MSIX file inventory'
    }
} finally { $zip.Dispose() }
[xml]$map = Get-Content -LiteralPath "$unpack/AppxBlockMap.xml" -Raw
if ($map.BlockMap.HashMethod -cne 'http://www.w3.org/2001/04/xmlenc#sha256' -or
    (Compare-Object $layout @($map.BlockMap.File.Name) -CaseSensitive)) { throw 'Unexpected block map' }
$blocks = 0
foreach ($item in $map.BlockMap.File) {
    $reader = [IO.BinaryReader]::new([IO.File]::OpenRead((Join-Path $unpack $item.Name)))
    try {
        foreach ($block in $item.Block) {
            $data = $reader.ReadBytes(65536)
            if (!$data.Length -or [Convert]::ToBase64String([Security.Cryptography.SHA256]::HashData($data)) -cne $block.Hash) {
                throw "Unexpected block hash in $($item.Name)"
            }
            $blocks++
        }
        if ($reader.BaseStream.Position -ne [long]$item.Size -or $reader.BaseStream.Position -ne $reader.BaseStream.Length) {
            throw "Unexpected file length in $($item.Name)"
        }
    } finally { $reader.Dispose() }
}

[xml]$manifestOut = Get-Content -LiteralPath "$unpack/AppxManifest.xml" -Raw
$identity = $manifestOut.Package.Identity
$app = $manifestOut.Package.Applications.Application
if ($ReservedProduct -and ($manifestOut.Package.Properties.PublisherDisplayName -cne $ReservedProduct.PublisherDisplayName -or
    [BlinkStoreIdentity]::GetFamily($identity.Name,$identity.Publisher) -cne $ReservedProduct.Family -or
    $manifestOut.OuterXml -cne $document.OuterXml)) {throw 'Product identity or manifest changed in transit'}
if ($identity.Name -cne $expectedName -or $identity.Publisher -cne $expectedPublisher -or
    $identity.ProcessorArchitecture -cne 'x64' -or $identity.Version -cne "1.0.$WrapperBuild.0" -or
    $app.Executable -cne 'BlinkView\BlinkView.exe' -or $app.RuntimeBehavior -cne 'packagedClassicApp' -or
    $app.TrustLevel -cne 'mediumIL' -or $manifestOut.Package.Capabilities.Capability.Name -cne 'runFullTrust' -or
    (Test-Path -LiteralPath "$unpack/AppxSignature.p7x")) { throw 'Unexpected package identity, signature or entry point' }

$names = @(Get-ChildItem -LiteralPath "$unpack/BlinkView" -Recurse -File -Force |
           ForEach-Object { [IO.Path]::GetRelativePath($unpack,$_.FullName) })
if (Compare-Object @($ref.Keys) $names -CaseSensitive) { throw 'Unpacked file names differ from Portable' }
$report = foreach ($key in ($names | Sort-Object)) {
    $hash = (Get-FileHash -LiteralPath (Join-Path $unpack $key)).Hash
    if ($hash -cne $ref[$key]) { throw "Unpacked file differs from Portable: $key" }
    [pscustomobject]@{ File=$key; Portable=$ref[$key]; Unpacked=$hash }
}
$report | Export-Csv -LiteralPath "$results/comparison.csv"
Get-Content -LiteralPath "$unpack/AppxManifest.xml" -Raw | Set-Content -LiteralPath "$results/manifest.xml"
[pscustomobject]@{
    Id=$id; Checked=(Get-Date -Format o); OS=[Environment]::OSVersion.VersionString
    SdkSHA512=$sha; Source=$source; SourceSHA256=$inputSha
    Build=$Build; PackageIdentity=$identity.Name; TestVersion=$identity.Version
    Work=$work; UnsignedPackage=$msix; Bytes=(Get-Item -LiteralPath $msix).Length
    MsixSHA256=(Get-FileHash -LiteralPath $msix).Hash
    SharpCompress=$expectedSharp; SharpSHA256=$ref['BlinkView\SharpCompress.dll']
    PortableFilesMatched=$report.Count; BlockFiles=$layout.Count; BlocksMatched=$blocks; Installed=$false
} | ConvertTo-Json | Set-Content -LiteralPath "$results/summary.json"
Write-Host "PASS unsigned pack and unpack 0.99.$Build, $($report.Count) Portable files, $blocks blocks matched. No installation."
if (!$KeepRun -and (Get-FileHash -LiteralPath $source).Hash -ceq $inputSha) {
    Complete-ReleaseTestFiles $stage $source
    Complete-ReleaseTestFiles $unpack $source
}
