# Run in the throwaway VM. Do not import secrets, settings or a developer build tree.
# Every application change must be in this allow-list and in the exported sources.
. "$PSScriptRoot/Guard.ps1"
$tree = "$work\candidate-source"
$layout = "$work\candidate"
Expand-Archive -LiteralPath "$work\source.zip" -DestinationPath $tree
Expand-Archive -LiteralPath "$work\1449.zip" -DestinationPath $layout
$edits = @(
    'BlinkView/AppLog.cs'
    'BlinkView/ArchivePasswords.cs'
    'BlinkView/ArchiveSource.cs'
    'BlinkView/BlinkView.cs'
    'BlinkView/ClipboardFile.cs'
    'BlinkView/EngineHistory.cs'
    'BlinkView/FastImageDecoder.cs'
    'BlinkView/HeicHardware.cs'
    'BlinkView/PluginCatalog.cs'
    'BlinkView/FilterHistory.cs'
    'BlinkView/FormulaEngine.cs'
    'BlinkView/HeicFastDecoder.cs'
    'BlinkView/OptionalPlugins.cs'
    'BlinkView/PdfSource.cs'
    'BlinkView/RecentFolders.cs'
    'BlinkView/ViewerExchange.cs'
    'BlinkView/ViewerFilters.cs'
    'BlinkView/ViewerIncoming.cs'
    'BlinkView/ViewerRecent.cs'
    'BlinkView/WindowPeer.cs'
    'BlinkView/WindowsIntegration.cs'
    'BlinkView/ViewerPreferences.cs'
    'BlinkView/ViewerHelp.cs'
)
foreach ($f in $edits) {
    $in = Join-Path $env:GITHUB_WORKSPACE $f
    $dest = Join-Path $tree $f
    if (!(Test-Path -LiteralPath $dest -PathType Leaf)) { throw "Missing upstream file $f" }
    Copy-Item -LiteralPath $in -Destination $dest
}
$langs = @(Get-ChildItem -LiteralPath "$tree\BlinkView\lang" -Filter '*.json')
if ($langs.Count -ne 18) { throw 'Missing language pack' }
$keys = $null
foreach ($lang in $langs) {
    $inputPath = Join-Path "$env:GITHUB_WORKSPACE\BlinkView\lang" $lang.Name
    $strings = Get-Content -LiteralPath $inputPath -Encoding utf8 -Raw | ConvertFrom-Json -AsHashtable
    if (!$keys) { $keys = @($strings.Keys) }
    if ($strings.Count -lt 1716 -or (Compare-Object $keys @($strings.Keys) -CaseSensitive)) { throw "Mismatched language $lang" }
    Copy-Item -LiteralPath $inputPath -Destination $lang.FullName
    Copy-Item -LiteralPath $inputPath -Destination "$layout\BlinkView\lang"
}
Write-Host "PASS language keys $($keys.Count) x $($langs.Count)"
$shellRoot = (New-Item -ItemType Directory -Path "$tree\tools\StoreShell1449").FullName
foreach ($name in 'ShellCommon.h','BlinkViewShell.cpp','ShellProbe.cpp','Build.ps1','Extensions.xml') {
    Copy-Item -LiteralPath "$PSScriptRoot\..\StoreShell1449\$name" -Destination $shellRoot
}
& "$shellRoot\Build.ps1" -OutputDir "$work\shell-build"
Copy-Item -LiteralPath "$work\shell-build\BlinkViewShell.dll" -Destination "$layout\BlinkView"
$src = "$work\candidate-source.zip"
[IO.Compression.ZipFile]::CreateFromDirectory($tree,$src)
# Borrow only the two verified dependencies for the build, not the source archive.
foreach ($f in 'cudart64_12.dll','nvjpeg64_12.dll') {
    Copy-Item -LiteralPath "$layout\BlinkView\native\$f" -Destination "$tree\BlinkView\native"
}
$env:BLINKVIEW_NVIDIA_ARCHIVES = (New-Item -ItemType Directory -Path "$work\empty").FullName
& "$tree\BlinkView\Build.cmd" "$layout\BlinkView"
if ($LASTEXITCODE) { throw 'Candidate build' }
$zip = "$work\candidate.zip"
[IO.Compression.ZipFile]::CreateFromDirectory($layout,$zip)
Write-Host "PASS P5b build files=$($edits.Count) EXE=$((Get-FileHash "$layout\BlinkView\BlinkView.exe").Hash) source=$((Get-FileHash $src).Hash)"
