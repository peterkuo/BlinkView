function Assert-ReleaseTestPath([string]$Path) {
    for($p=$Path;$p;$p=[IO.Path]::GetDirectoryName($p)) {
        if([IO.File]::GetAttributes($p) -band [IO.FileAttributes]::ReparsePoint) {
            throw "Refusing a linked path: $p"
        }
    }
}

function Complete-ReleaseTestFiles([string]$Run,[string]$SourceZip) {
    # Verify against the ZIP after timing. Keep local tools, settings, probe
    # output, fixtures, scripts and files added or changed by the checks.
    $appDir=Join-Path $run 'BlinkView'
    $zip=$null
    $sha=$null
    try {
        if(-not ('VerifiedTestCopy' -as [type])){Add-Type -Path "$PSScriptRoot\VerifiedTestCopy.cs"}
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        Assert-ReleaseTestPath $sourceZip
        $zip=[IO.Compression.ZipFile]::OpenRead($sourceZip)
        $sha=[Security.Cryptography.SHA256]::Create()
        foreach($name in Get-Content -LiteralPath "$PSScriptRoot\release_files.txt" -Encoding UTF8) {
            if($name -notin @('BlinkView.exe','ExplorerShortcut.exe','native/ffmpeg/ffmpeg.exe','native/ffmpeg/ffprobe.exe') -and
               $name -notmatch '^(?:native/(?:ffmpeg/|pdfium/)?)?[a-z0-9_.-]+\.dll$' -and
               $name -notmatch '^lang/[a-z-]+\.json$' -and
               $name -notmatch '^(?:native/ffmpeg/ffmpeg-source-|licenses/libraw/LibRaw-)[a-z0-9.-]+\.tar\.gz$') {continue}
            $entry=$zip.GetEntry("BlinkView/$name")
            if(!$entry){continue}
            $path=Join-Path $appDir $name
            try {
                Assert-ReleaseTestPath $path
                $stream=$entry.Open()
                try {$expected=[BitConverter]::ToString($sha.ComputeHash($stream))}
                finally {$stream.Dispose()}
                [VerifiedTestCopy]::Remove($run,$path,$expected.Replace('-',''))
            } catch {Write-Warning "Keeping test copy $path ($_)"}
        }
    } catch {
        Write-Warning "Leaving remaining release test files in $run ($_)"
    } finally {
        if($sha){$sha.Dispose()}
        if($zip){$zip.Dispose()}
    }
}
