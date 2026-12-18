param(
    [Parameter(Mandatory=$true)][string]$CandidateZip,
    [switch]$QuickStartOnly,
    [switch]$GridTargetsOnly,
    [switch]$UxReviewOnly,
    [switch]$CornerCasesOnly,
    [string]$PdfCopySample,
    [switch]$UndoMemoryOnly,
    [switch]$OtherFilesOnly,
    [switch]$ExplorerShortcutOnly,
    [string]$FolderBenchmarkRoot,
    [switch]$CheckFolderReplacement,
    [switch]$FolderFirstDrawOnly,
    [ValidateRange(1,200)][int]$FolderTrials=5,
    [switch]$FileAndSettingsOnly,
    [ValidatePattern('^0\.99\.\d{4}$')][string]$PreferenceUpgradeFrom,
    [switch]$ReadingProgressOnly,
    [switch]$JpegThumbnailOnly,
    [switch]$PluginHelpOnly,
    [string]$PhotoColorFixture,
    [int]$ColorTrials=3,
    [switch]$VerifyPhotoColor,
    [string]$PublicPluginSdk,
    [string]$LegacyPluginVersion,
    [switch]$BundledPlugins,
    [switch]$PdfRuntimeOnly,
    [switch]$DetailViewOnly,
    [string]$DetailPhoto,
    [switch]$InspectorOnly,
    [switch]$PdfSelectionOnly,
    [switch]$ExerciseMouse,
    [switch]$PdfSearchOnly,
    [string]$PdfSearchSample,
    [string]$PdfSearchHandbook,
    [string[]]$RawSample,
    [string]$RawGridFolder,
    [switch]$IsolatedDesktop,
    [switch]$KeepRun
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
& "$PSScriptRoot\ReleaseTestRun.ps1" -Suite desktop -CandidateZip $CandidateZip -KeepRun:$KeepRun -Checks {
param($run)
$fixtures = Join-Path $run 'fixtures'
New-Item -ItemType Directory -Path $fixtures | Out-Null
$appDir = Join-Path $run 'BlinkView'
$app = Join-Path $appDir 'BlinkView.exe'
$probe = Join-Path $appDir 'DesktopReleaseProbe.exe'
Write-Host "Desktop validation output: $run"
Write-Host ('Candidate BlinkView ' + (Get-Item -LiteralPath $app).VersionInfo.ProductVersion)

$fx = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$refs = 'WindowsBase','PresentationCore','PresentationFramework' | ForEach-Object { '/reference:' + (Join-Path $fx "WPF\$_.dll") }
$source = Join-Path $PSScriptRoot 'DesktopReleaseProbe.cs'
& "$fx\csc.exe" /nologo /langversion:5 /codepage:65001 /platform:x64 "/out:$probe" @refs "/reference:$fx\System.Windows.Forms.dll" "/reference:$fx\System.Drawing.dll" "/reference:$fx\System.Xaml.dll" "/reference:$fx\System.IO.Compression.dll" $source
if ($LASTEXITCODE -ne 0) { throw 'Could not build the desktop probe.' }
Copy-Item -LiteralPath "$app.config" -Destination "$probe.config"

if($UxReviewOnly) {
    Add-Type -Path "$PSScriptRoot\ReaderDesktop.cs"
    if ($PdfSearchHandbook) { $PdfSearchHandbook = (Get-Item -LiteralPath $PdfSearchHandbook).FullName }
    $code=[ReaderDesktop]::Run($probe,('"{0}" "{1}" "{2}" ux-review "{3}"' -f $probe,$app,$fixtures,$PdfSearchHandbook))
    Get-Content -Encoding UTF8 -LiteralPath "$fixtures/interaction.log"
    if($code){throw "UX review failed ($code)"}
    return
}

if($PreferenceUpgradeFrom) {
    Add-Type -Path "$PSScriptRoot\ReaderDesktop.cs"
    $bin=(New-Item -ItemType Directory -Path "$run\tools").FullName
    Copy-Item -LiteralPath "$PSScriptRoot\update_current.ps1","$PSScriptRoot\release_files.txt" -Destination $bin
    $target="$run\BlinkView-current"
    $version=(Get-Item -LiteralPath $app).VersionInfo.ProductVersion
    $package=Split-Path (Resolve-Path -LiteralPath $CandidateZip).ProviderPath -Parent
    if((Split-Path $CandidateZip -Leaf) -ne "BlinkView-v$version-win64-portable.zip"){throw 'Use a Portable release with SHA256SUMS.txt'}
    & "$bin\update_current.ps1" -Version $PreferenceUpgradeFrom -PackageDirectory "$root\output\BlinkView-v$PreferenceUpgradeFrom"
    Copy-Item -LiteralPath $probe,"$probe.config" -Destination $target
    [IO.File]::WriteAllLines("$target\BlinkView.ini",@('ResourceMode=0','CacheMiB=4096','RememberFolder=0','FuturePreference=keep'))
    [IO.File]::WriteAllText("$target\BlinkView.plugins.ini",'# fixture')
    $runner="$target\DesktopReleaseProbe.exe"
    foreach($mode in 'upgrade-seed','upgrade-before','upgrade-retry','upgrade-read') {
        if($mode -eq 'upgrade-retry'){
            $prior=(Get-FileHash "$target\BlinkView.ini").Hash
            & "$bin\update_current.ps1" -Version $version -PackageDirectory $package
            if((Get-FileHash "$target\BlinkView.ini").Hash -ne $prior -or
                (Get-FileHash "$target\BlinkView.exe").Hash -ne (Get-FileHash $app).Hash){throw 'Upgrade changed preferences or missed candidate'}
        }
        $code=[ReaderDesktop]::Run($runner,('"{0}" "{1}\BlinkView.exe" "{2}" {3}' -f $runner,$target,$fixtures,$mode))
        Get-Content "$fixtures/interaction.log" | Tee-Object -FilePath "$run/desktop-report.txt" -Append
        if($code){throw "Preference probe failed $mode $code"}
    }
    return
}

function Run-Check([string]$Exe,[string]$Arguments,[string]$Name,[int]$Seconds) {
    $start = New-Object System.Diagnostics.ProcessStartInfo
    $start.FileName = $Exe
    $start.Arguments = $Arguments
    $start.WorkingDirectory = $appDir
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.StandardOutputEncoding = [Text.Encoding]::UTF8
    $start.StandardErrorEncoding = [Text.Encoding]::UTF8
    $start.EnvironmentVariables['TMP'] = $fixtures
    $start.EnvironmentVariables['TEMP'] = $fixtures
    $process = [Diagnostics.Process]::Start($start)
    try {
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        if (!$process.WaitForExit($Seconds * 1000)) {
            $process.Kill()
            throw "$Name timed out after $Seconds seconds."
        }
        if ($stdout.Result) { $stdout.Result.TrimEnd() | Tee-Object -FilePath "$run/desktop-report.txt" -Append }
        if ($process.ExitCode -ne 0) { throw "$Name exited with $($process.ExitCode). $($stderr.Result)" }
    } finally { $process.Dispose() }
}

if ($PhotoColorFixture) {
    $fixture=(Resolve-Path -LiteralPath $PhotoColorFixture).Path
    foreach($trial in 1..$ColorTrials) {
        foreach($type in 'p3','untagged') {
            foreach($engine in 'cpu','gpu') {
                $verify=if ($VerifyPhotoColor -and $trial -eq 1 -and $type -eq 'p3'){'verify'}else{'bench'}
                Write-Host "$type trial $trial"
                Run-Check $probe ('"{0}" "{1}" photo-color "{2}" {3} {4}' -f $app,$fixtures,(Join-Path $fixture $type),$engine,$verify) 'Photo color and paging' 90
            }
        }
    }
    return
}
if ($PdfRuntimeOnly) {
    foreach ($scenario in 'normal','missing','missing-strip','bad-config') {
        if ($scenario -eq 'bad-config') {
            # Corrupt the configuration only in this newly extracted test copy.
            Set-Content -LiteralPath "$appDir/plugins/pdf-text/opencc/share/opencc/s2tw.json" -Encoding ASCII -Value '{}'
        }
        Run-Check $probe ('"{0}" "{1}" pdf-runtime {2}' -f $app,$fixtures,$scenario) "OpenCC $scenario" 60
    }
    return
}
if ($BundledPlugins) {
    Run-Check $probe ('"{0}" "{1}" photo-info enabled' -f $app,$fixtures) 'Built-in photo plug-in' 50
    Set-Content -LiteralPath (Join-Path $appDir 'BlinkView.ini') -Encoding ASCII -Value @('PdfGoogleTargets=fr;en','PdfReadingTheme=3','PdfReadingFont=2','PdfTextDefaultRule=2')
    Run-Check $probe ('"{0}" "{1}" legacy-plugins' -f $app,$fixtures) 'Six bundled providers and saved preferences' 60
    Set-Content -LiteralPath (Join-Path $appDir 'BlinkView.plugins.ini') -Value 'photo-info' -Encoding ASCII
    Run-Check $probe ('"{0}" "{1}" photo-info disabled' -f $app,$fixtures) 'Disabled photo plug-in' 40
    return
}
if ($LegacyPluginVersion -and !$DetailViewOnly) {
    if ($LegacyPluginVersion -notmatch '^0\.99\.\d{4}$'){throw 'Invalid legacy version'}
    foreach ($id in 'pdf-fonts','pdf-text','google-translate','pdf-colors','detail-view','photo-info') {
        Expand-Archive -LiteralPath (Join-Path $root "output/plugins/BlinkView-v$LegacyPluginVersion-$id.zip") -DestinationPath $appDir -Force
    }
    Set-Content -LiteralPath (Join-Path $appDir 'BlinkView.ini') -Encoding ASCII -Value @('PdfGoogleTargets=fr;en','PdfReadingTheme=3','PdfReadingFont=2','PdfTextDefaultRule=2')
    Run-Check $probe ('"{0}" "{1}" legacy-plugins' -f $app,$fixtures) 'Legacy DLLs and preferences' 60
    return
}
if ($PublicPluginSdk) {
    $sdk=Join-Path $run 'sdk'
    Expand-Archive -LiteralPath $PublicPluginSdk -DestinationPath $sdk
    $before=(Get-FileHash -LiteralPath $app).Hash
    Run-Check $probe ('"{0}" "{1}" photo-info missing' -f $app,$fixtures) 'Before installing SDK examples' 60
    foreach ($project in Get-ChildItem -LiteralPath (Join-Path $sdk 'examples') -Directory) {
        & (Join-Path $sdk 'Build-Plugin.ps1') $project.FullName $appDir
    }
    Set-Content -LiteralPath (Join-Path $appDir 'BlinkView.ini') -Encoding ASCII -Value @('PdfGoogleTargets=fr;en','PdfReadingTheme=3','PdfReadingFont=2','PdfTextDefaultRule=sample-spelling/main','PluginTargets.sample-lookup/main=ja;ko')
    $child=Start-Process -FilePath $app -ArgumentList '--safe-settings' -WorkingDirectory $appDir -WindowStyle Hidden -PassThru
    try {
        if (!$child.WaitForInputIdle(15000) -or $child.HasExited){throw 'Installed viewer failed to start'}
    } finally {
        if (!$child.HasExited -and (!$child.CloseMainWindow() -or !$child.WaitForExit(5000))){$child.Kill()}
        $child.Dispose()
    }
    Run-Check $probe ('"{0}" "{1}" public-plugins' -f $app,$fixtures) 'PDF rule, original search, selection, web link' 90
    Run-Check $probe ('"{0}" "{1}" photo-info public' -f $app,$fixtures) 'Custom photo field and baseline' 60
    Set-Content -LiteralPath (Join-Path $appDir 'BlinkView.plugins.ini') -Value @('sample-bytes','sample-lookup','sample-spelling') -Encoding ASCII
    Run-Check $probe ('"{0}" "{1}" photo-info disabled' -f $app,$fixtures) 'Third-party photo disabled' 60
    Run-Check $probe ('"{0}" "{1}" pdf-selection disabled' -f $app,$fixtures) 'Third-party PDF disabled' 60
    $after=(Get-FileHash -LiteralPath $app).Hash
    if ($before -ne $after){throw 'Host executable changed'}
    Write-Output "PASS SDK v1. Host SHA256 before=$before after=$after"
    return
}
if ($DetailViewOnly) {
    $version=(Get-Item -LiteralPath $app).VersionInfo.ProductVersion
    if ($LegacyPluginVersion) {
        if ($LegacyPluginVersion -notmatch '^0\.99\.\d{4}$'){throw 'Invalid legacy version'}
        $version=$LegacyPluginVersion
    }
    Expand-Archive -LiteralPath (Join-Path $root "output/plugins/BlinkView-v$version-detail-view.zip") -DestinationPath $appDir
    if ($IsolatedDesktop) {
        Add-Type -Path "$PSScriptRoot\ReaderDesktop.cs"
        if ($DetailPhoto) {
            New-Item -ItemType Directory -Path "$fixtures\detail-real" | Out-Null
            Copy-Item -LiteralPath $DetailPhoto -Destination "$fixtures\detail-real\sample.png"
        }
        $scenario=if ($LegacyPluginVersion){'detail-legacy'}else{'detail-coordinates'}
        foreach ($test in @($scenario,'detail-off')) {
            if ($test -eq 'detail-off') { Set-Content -LiteralPath (Join-Path $appDir 'BlinkView.plugins.ini') -Value 'detail-view' -Encoding ASCII }
            $code=[ReaderDesktop]::Run($probe,('"{0}" "{1}" "{2}" {3}' -f $probe,$app,$fixtures,$test))
            Get-Content -Encoding UTF8 -LiteralPath "$fixtures/$test.log"
            if ($code){throw "Detail view ($test) failed ($code)"}
        }
        return
    }
    Run-Check $probe ('"{0}" "{1}" detail-view' -f $app,$fixtures) 'Detail image inspection and export' 90
    Set-Content -LiteralPath (Join-Path $appDir 'BlinkView.plugins.ini') -Value 'detail-view' -Encoding ASCII
    Run-Check $probe ('"{0}" "{1}" detail-disabled' -f $app,$fixtures) 'Disabled detail view' 30
    return
}
if ($UndoMemoryOnly) {
    Run-Check $probe ('"{0}" "{1}" journal-memory' -f $app,$fixtures) 'Journal history retention' 90
    return
}
if ($PdfCopySample) {
    $book=(Get-Item -LiteralPath $PdfCopySample).FullName
    Run-Check $probe ('"{0}" "{1}" copy-lifetime "{2}"' -f $app,$fixtures,$book) 'PDF export and paste lifetime' 60
    return
}
if ($CornerCasesOnly) {
    try {
        Run-Check $probe ('"{0}" "{1}" corner-cases' -f $app,$fixtures) 'File identity, archive refresh and safe crop export' 80
    } finally {
        if(Test-Path -LiteralPath "$fixtures/interaction.log") {
            Get-Content -Encoding UTF8 "$fixtures/interaction.log" | Tee-Object -FilePath "$run/desktop-report.txt"
        }
    }
    return
}
if ($ExplorerShortcutOnly) {
    Run-Check $probe ('"{0}" "{1}" explorer-shortcut' -f $app,$fixtures) 'Explorer Ctrl+Q selection and recursion' 90
    return
}
if ($OtherFilesOnly) {
    Run-Check $probe ('"{0}" "{1}" source-others' -f $app,$fixtures) 'Source other files' 60
    return
}
if ($FolderFirstDrawOnly) {
    Run-Check $probe ('"{0}" "{1}" folder-first-draw' -f $app,$fixtures) 'Final catalog after first draw' 80
    return
}
if ($FolderBenchmarkRoot) {
    $shared = (New-Item -ItemType Directory -Path $FolderBenchmarkRoot -Force).FullName
    foreach ($i in 1..$FolderTrials) {
        foreach ($kind in 'loose','zip') {
            Run-Check $probe ('"{0}" "{1}" folder-benchmark "{2}" {3}' -f $app,$fixtures,$shared,$kind) "Folder benchmark $kind" 140
        }
    }
    if ($CheckFolderReplacement) {
        Run-Check $probe ('"{0}" "{1}" folder-replace "{2}"' -f $app,$fixtures,$shared) 'Switch during scan' 45
    }
    return
}
if ($PdfSelectionOnly) {
    $plugins = (New-Item -ItemType Directory -Path (Join-Path $appDir 'plugins') -Force).FullName
    Copy-Item -LiteralPath (Join-Path $root 'BlinkView/plugins/google-translate') -Destination $plugins -Recurse
    $pointer = if ($ExerciseMouse) { ' mouse' } else { '' }
    Run-Check $probe ('"{0}" "{1}" pdf-selection enabled{2}' -f $app,$fixtures,$pointer) 'Selectable PDF with Google Translate' 60
    Set-Content -LiteralPath (Join-Path $appDir 'BlinkView.plugins.ini') -Encoding ASCII -Value 'google-translate'
    Run-Check $probe ('"{0}" "{1}" pdf-selection disabled' -f $app,$fixtures) 'Selectable PDF without Google Translate' 60
    return
}
if ($InspectorOnly) {
    Run-Check $probe ('"{0}" "{1}" inspector' -f $app,$fixtures) 'Info panel and clipboard retry policy' 45
    $version=(Get-Item -LiteralPath $app).VersionInfo.ProductVersion
    Run-Check $probe ('"{0}" "{1}" photo-info missing' -f $app,$fixtures) 'Photo information absent' 40
    Expand-Archive -LiteralPath (Join-Path $root "output/plugins/BlinkView-v$version-photo-info.zip") -DestinationPath $appDir
    Run-Check $probe ('"{0}" "{1}" photo-info enabled' -f $app,$fixtures) 'Photo information and reference' 50
    Set-Content -LiteralPath (Join-Path $appDir 'BlinkView.plugins.ini') -Value 'photo-info' -Encoding ASCII
    Run-Check $probe ('"{0}" "{1}" photo-info disabled' -f $app,$fixtures) 'Photo information disabled' 40
    return
}
if ($PdfSearchOnly) {
    $arguments = '"{0}" "{1}" pdf-search' -f $app,$fixtures
    if ($PdfSearchSample) {
        $plugins = (New-Item -ItemType Directory -Path (Join-Path $appDir 'plugins') -Force).FullName
        Copy-Item -LiteralPath (Join-Path $root 'BlinkView/plugins/pdf-text') -Destination $plugins -Recurse
        Copy-Item -LiteralPath (Join-Path $root 'BlinkView/plugins/pdf-colors') -Destination $plugins -Recurse
        $sample = (Resolve-Path -LiteralPath $PdfSearchSample).Path
        $arguments += ' "{0}"' -f $sample
    }
    if ($PdfSearchHandbook) {
        if (!$PdfSearchSample) { $arguments += ' ""' }
        $handbook = (Resolve-Path -LiteralPath $PdfSearchHandbook).Path
        $arguments += ' "{0}"' -f $handbook
    }
    Run-Check $probe $arguments 'PDF original text search and navigation' 100
    return
}
if ($PluginHelpOnly) {
    $plugins = (New-Item -ItemType Directory -Path (Join-Path $appDir 'plugins') -Force).FullName
    foreach ($id in 'pdf-text','pdf-fonts','google-translate') {
        Copy-Item -LiteralPath (Join-Path $root "BlinkView/plugins/$id") -Destination $plugins -Recurse
    }
    $pluginSettings = Join-Path $appDir 'BlinkView.plugins.ini'
    Set-Content -LiteralPath $pluginSettings -Encoding ASCII -Value 'pdf-fonts'
    Run-Check $probe ('"{0}" "{1}" plugin-help missing' -f $app,$fixtures) 'Plug-in help without PDF colors' 45
    Copy-Item -LiteralPath (Join-Path $root 'BlinkView/plugins/pdf-colors') -Destination $plugins -Recurse
    Run-Check $probe ('"{0}" "{1}" plugin-help enabled' -f $app,$fixtures) 'Plug-in help with PDF colors' 45
    Add-Content -LiteralPath $pluginSettings -Encoding ASCII -Value 'pdf-colors'
    Run-Check $probe ('"{0}" "{1}" plugin-help disabled' -f $app,$fixtures) 'Plug-in help with PDF colors disabled' 45
    return
}
if ($RawGridFolder) {
    $folder = (Resolve-Path -LiteralPath $RawGridFolder).Path
    Run-Check $probe ('"{0}" "{1}" raw-grid "{2}"' -f $app,$fixtures,$folder) 'RAW 36-cell draw and Z round-trip' 90
    return
}
if ($RawSample) {
    $samples = @($RawSample | ForEach-Object { (Resolve-Path -LiteralPath $_).Path })
    $arguments = (@($app,$fixtures,'raw-preview') + $samples | ForEach-Object { '"' + $_ + '"' }) -join ' '
    Run-Check $probe $arguments 'RAW preview I/O and timing' 90
    Write-Host "RAW preview results: $run/desktop-report.txt"
    return
}
if ($JpegThumbnailOnly) {
    Run-Check $probe ('"{0}" "{1}" jpeg-thumbnail' -f $app,$fixtures) 'JPEG EXIF thumbnail probe' 45
    Write-Host "JPEG thumbnail validation passed. Results: $run/desktop-report.txt"
    return
}
if ($FileAndSettingsOnly) {
    Run-Check $probe ('"{0}" "{1}" batch-recycle-change' -f $app,$fixtures) 'Batch recycle capability change' 60
    Run-Check $probe ('"{0}" "{1}" preferences-close' -f $app,$fixtures) 'Cross-process settings and window close' 60
    return
}
if ($ReadingProgressOnly) {
    Run-Check $probe ('"{0}" "{1}" reading-progress' -f $app,$fixtures) 'Reading progress probe' 60
    return
}
if ($GridTargetsOnly) {
    Run-Check $probe ('"{0}" "{1}" grid-file-targets' -f $app,$fixtures) 'Grid file targets' 60
    return
}
if ($QuickStartOnly) {
    Run-Check $probe ('"{0}" "{1}" menu-context' -f $app,$fixtures) 'Context-sensitive browsing menus' 60
    Run-Check $probe ('"{0}" "{1}" fullscreen-idle' -f $app,$fixtures) 'Fullscreen idle controls' 60
    Run-Check $probe ('"{0}" "{1}" grid-file-targets' -f $app,$fixtures) 'Grid file targets' 60
    Run-Check $probe ('"{0}" "{1}" uniform-width-keys' -f $app,$fixtures) 'Uniform width zoom keys' 60
    Run-Check $probe ('"{0}" "{1}" image-scope' -f $app,$fixtures) 'Single-image scan scope' 60
    Run-Check $probe ('"{0}" "{1}" quick-start' -f $app,$fixtures) 'Desktop quick-start probe' 45
    Run-Check $probe ('"{0}" "{1}" source-titles' -f $app,$fixtures) 'Desktop source title probe' 60
    Run-Check $probe ('"{0}" "{1}" reading-progress' -f $app,$fixtures) 'Reading progress probe' 60
    Write-Host "Desktop quick-start validation passed. Results: $run/desktop-report.txt"
    return
}
try {
    Run-Check $app '--self-test' 'Windows self-test' 60
} finally {
    $report = Join-Path $appDir 'self-test-result.txt'
    if (Test-Path -LiteralPath $report) {
        Get-Content -LiteralPath $report | Tee-Object -FilePath "$run/desktop-report.txt" -Append
    }
}
if($IsolatedDesktop) {
    Add-Type -Path "$PSScriptRoot\ReaderDesktop.cs"
    $code=[ReaderDesktop]::Run($probe,('"{0}" "{1}" "{2}" isolated-desktop' -f $probe,$app,$fixtures))
    Get-Content "$fixtures/interaction.log" | Tee-Object -FilePath "$run/desktop-report.txt" -Append
    if($code){throw "Isolated interaction probe failed $code"}
} else {
    Run-Check $probe ('"{0}" "{1}"' -f $app,$fixtures) 'Desktop interaction probe' 90
}
Write-Host "Desktop validation passed. Results: $run/desktop-report.txt"
}
