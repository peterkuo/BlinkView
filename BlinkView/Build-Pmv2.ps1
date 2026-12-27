# Invoked by Build.cmd <fresh-output-directory> --pmv2 only.
$ErrorActionPreference = 'Stop'
if (!$env:OUT -or !$env:FX -or !$env:WPF) { throw 'Run Build.cmd with the --pmv2 option.' }
$outDir = (Get-Item -LiteralPath $env:OUT).FullName
$manifest = Join-Path $outDir 'BlinkView.pmv2.manifest'
if ($outDir -eq $PSScriptRoot -or (Test-Path -LiteralPath $manifest) -or
    (Test-Path -LiteralPath "$outDir\BlinkView.exe") -or
    (Test-Path -LiteralPath "$outDir\ExplorerShortcut.exe")) {
    throw 'Use a fresh output directory for the PMv2 candidate.'
}

# Keep the older Windows fallback and all non-DPI declarations byte-for-byte.
$source = [IO.File]::ReadAllText("$PSScriptRoot\app.manifest")
$legacy = '<dpiAware xmlns="http://schemas.microsoft.com/SMI/2005/WindowsSettings">true</dpiAware>'
$modern = '<dpiAwareness xmlns="http://schemas.microsoft.com/SMI/2016/WindowsSettings">PerMonitorV2,PerMonitor</dpiAwareness>'
if ([regex]::Matches($source,[regex]::Escape($legacy)).Count -ne 1 -or $source.Contains('<dpiAwareness')) {
    throw 'Review the DPI declarations in app.manifest before building this candidate.'
}
$candidate = $source.Replace($legacy,$legacy+$modern)
[void]([xml]$candidate)
[IO.File]::WriteAllText($manifest,$candidate,[Text.UTF8Encoding]::new($false))

# Several experiment scripts already consume this exact compiler command.
# Reuse it without executing the batch text or maintaining another source list.
$line = @(Get-Content -LiteralPath "$PSScriptRoot\Build.cmd" -Encoding UTF8 |
    Where-Object { $_.StartsWith('"%FX%\csc.exe" ') -and $_.Contains('"/out:%OUT%\BlinkView.exe"') })
if ($line.Count -ne 1) { throw 'Check the main compiler command in Build.cmd.' }
$tokens = [regex]::Matches($line[0], '(?:"[^"]*"|[^\s"]+)+') |
    ForEach-Object { $_.Value.Replace('"','') } | Select-Object -Skip 1
if (@($tokens -eq '/win32manifest:app.manifest').Count -ne 1) { throw 'Check the default manifest option.' }
$options = foreach ($token in $tokens) {
    switch ($token) {
        '/win32manifest:app.manifest' { "/win32manifest:$manifest"; '/define:BLINKVIEW_PMV2' }
        '/out:%OUT%\BlinkView.exe' { "/out:$outDir\BlinkView.exe" }
        '%BRAND_ICON%' { if ($env:BRAND_ICON) { $env:BRAND_ICON } }
        default { $token.Replace('%WPF%',$env:WPF).Replace('%FX%',$env:FX) }
    }
}
Write-Output "PMv2 candidate manifest: $manifest"
& "$env:FX\csc.exe" @options
if ($LASTEXITCODE -ne 0) { throw "PMv2 compiler failed ($LASTEXITCODE)." }
