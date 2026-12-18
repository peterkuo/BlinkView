param(
  [ValidateSet('pdf-fonts','pdf-text','google-translate','pdf-colors','detail-view','photo-info')]
  [string[]]$Plugin = @('pdf-fonts','pdf-text','google-translate','pdf-colors','detail-view','photo-info'),
  [string]$OutputDirectory,
  [string]$SensorExecutable,
  [switch]$FileMap
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$root = Split-Path -Parent $PSScriptRoot
$app = Join-Path $root 'BlinkView'
$assembly = Get-Content (Join-Path $app 'AssemblyInfo.cs') -Raw -Encoding UTF8
if ($assembly -notmatch 'Display\s*=\s*"([^"]+)"') { throw 'Cannot read BlinkView version' }
$version = $Matches[1]
$packages = if ($OutputDirectory) { $OutputDirectory } else { Join-Path $root 'output\plugins' }
if (!$FileMap) { New-Item -ItemType Directory -Path $packages -Force | Out-Null }
foreach ($id in $Plugin) {
  $folder = Join-Path $app ('plugins\' + $id)
  $files = @('plugin.json','plugin.txt',($id + '.dll'))
  $manifest = Get-Content -LiteralPath (Join-Path $folder 'plugin.json') -Raw -Encoding UTF8 | ConvertFrom-Json
  if ($manifest.id -cne $id -or $manifest.api -ne 1) { throw "Unexpected plug-in manifest: $id" }
  if ($id -eq 'pdf-text') {
    $files += @('ja.tsv','pt-pt.tsv','THIRD-PARTY.txt','Portuguese-LICENSE.txt',
        'opencc/LICENSE.txt','opencc/bin/opencc.exe')
    $files += @('CJK_Compatibility_Ideographs','STCharacters','STPhrases','STPhrases_GeneratedFromRegionalPhrases',
        'TSCharacters','TSCharactersExt','TSPhrases','TWPhrases','TWVariants','TWVariantsPhrases',
        'TWVariantsRev','TWVariantsRevPhrases') | ForEach-Object { "opencc/share/opencc/$_.ocd2" }
    $files += @('s2tw','s2twp','tw2s') | ForEach-Object { "opencc/share/opencc/$_.json" }
    if ((Get-FileHash -LiteralPath (Join-Path $folder 'opencc/bin/opencc.exe')).Hash -ne
        '677A2854D3262E12727641BFFD7B3C9837EED70A480D52350965953BD1A2DE05') { throw 'Unexpected OpenCC executable' }
  }
  $entries = [ordered]@{}
  foreach ($file in $files) {
    $entries["plugins/$id/$file"] = Join-Path $folder $file
  }
  if ($id -eq 'photo-info') {
    # Never pair the new manifest with a previous build of the plug-in.
    $dir = New-Item -ItemType Directory -Path (Join-Path $root ("tmp/results/photo-info-" + [guid]::NewGuid().ToString("N")))
    $fx = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
    $dll = Join-Path $dir.FullName 'photo-info.dll'
    & "$fx\csc.exe" /nologo /langversion:5 /codepage:65001 /target:library /optimize+ "/out:$dll" `
      "/reference:$fx\WPF\WindowsBase.dll" "/reference:$fx\WPF\PresentationCore.dll" "/reference:$fx\System.Xaml.dll" `
      "$app\PluginSources\PhotoInfo.cs" | Out-Host
    if ($LASTEXITCODE -or !(Test-Path -LiteralPath $dll -PathType Leaf)) { throw 'Could not build the photo-info provider' }
    $entries["plugins/$id/photo-info.dll"] = $dll
    if ($SensorExecutable) {
      $tool = (Resolve-Path -LiteralPath $SensorExecutable).Path
      if ((Get-FileHash -LiteralPath $tool).Hash -ne 'CA044DAF3830115D38AD0A861A7195B001FBA713F41585D4085F71E5FDB82E39') {
        throw 'Unexpected sensor worker. Check SensorBuild.ps1 and SensorTest.ps1.'
      }
      $entries["plugins/$id/BlinkViewSensor.exe"] = $tool
      foreach ($notice in 'LLVM-LICENSE.txt','LLVM-RUNTIME.txt','MinGW-runtime.txt','MinGW-winpthreads.txt') {
        $entries["plugins/$id/licenses/$notice"] = Join-Path $app "licenses/libraw/bayer/$notice"
      }
    } else {
      # C#-only builds still support the older metadata entry and both image overlays.
      $manifest.entries = @($manifest.entries | Where-Object { $_.target -ne 'raw-manual' })
      $trimmed = Join-Path $dir.FullName 'plugin.json'
      [IO.File]::WriteAllText($trimmed,($manifest | ConvertTo-Json -Depth 8))
      $entries["plugins/$id/plugin.json"] = $trimmed
    }
    Get-FileHash -LiteralPath @("$app\PluginSources\PhotoInfo.cs",$dll,$entries["plugins/$id/plugin.json"]) | Export-Csv -LiteralPath (Join-Path $dir.FullName 'build.csv') -NoTypeInformation
  }
  $entries["plugins/$id/LICENSE.txt"] = Join-Path $root 'LICENSE'
  foreach ($source in $entries.Values) {
    if (!(Get-Item -LiteralPath $source).Length) { throw "Empty plug-in file: $source" }
  }
  # Share the exact audited entries with the public Portable build.
  if ($FileMap) { Write-Output $entries; continue }
  $name = "BlinkView-v$version-$id.zip"
  $path = Join-Path $packages $name
  $temp = $path + '.' + [guid]::NewGuid().ToString('N')
  try {
    $zip = [IO.Compression.ZipFile]::Open($temp,'Create')
    try {
      foreach ($key in $entries.Keys) {
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,$entries[$key],$key)
      }
    } finally { $zip.Dispose() }
    $zip = [IO.Compression.ZipFile]::OpenRead($temp)
    try {
      if ($zip.Entries.Count -ne $entries.Count) { throw "Wrong entry count: $name" }
      foreach ($key in $entries.Keys) {
        $inputStream = $zip.GetEntry($key).Open()
        try {
          if ((Get-FileHash -InputStream $inputStream).Hash -ne (Get-FileHash -LiteralPath $entries[$key]).Hash) {
            throw "Archive mismatch: $key"
          }
        } finally { $inputStream.Dispose() }
      }
    } finally { $zip.Dispose() }
    if ([IO.File]::Exists($path)) { [IO.File]::Replace($temp,$path,[NullString]::Value) }
    else { [IO.File]::Move($temp,$path) }
  } finally { if ([IO.File]::Exists($temp)) { [IO.File]::Delete($temp) } }
  Write-Output "$name ($($entries.Count) verified files)"
}
