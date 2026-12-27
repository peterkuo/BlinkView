# Use only the explicitly listed, non-interactive desktop probes. Never fall
# back to the input desktop. Keep the extracted run and evidence on failure.
param([Parameter(Mandatory=$true)][string]$CandidateZip,
      [ValidateRange(1,5)][int]$Trials=1,
      [switch]$IncludeCapture,[switch]$CaptureOnly)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$zip=(Resolve-Path -LiteralPath $CandidateZip).Path
$run=Join-Path $root ('tmp\results\trust-'+[guid]::NewGuid().ToString('N').Substring(0,10))
New-Item -Path $run -ItemType Directory | Out-Null
Write-Host "Evidence $run"
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::ExtractToDirectory($zip,$run)
$appDir=Join-Path $run 'BlinkView'
$app=Join-Path $appDir 'BlinkView.exe'
$exe=Join-Path $appDir 'TrustProbe.exe'
$source=Join-Path $PSScriptRoot 'DesktopReleaseProbe.cs'
$wrapper=Join-Path $run 'TrustEntry.cs'
if(!(Test-Path -LiteralPath $app -PathType Leaf)){throw 'Missing portable application'}
$version=(Get-Item -LiteralPath $app).VersionInfo.ProductVersion
Get-FileHash -LiteralPath $zip,$app,$source,$PSCommandPath | Select-Object Hash,@{Name='File';Expression={Split-Path $_.Path -Leaf}} |
    Export-Csv (Join-Path $run 'identity.csv') -NoTypeInformation
# Reuse the release probe verbatim. Capture output without a shell between
# ReaderDesktop and the sampled process. No keyboard or mouse injection.
@'
using System;
using System.IO;
using System.Reflection;
class TrustEntry {
    [STAThread] static int Main(string[] args) {
        using(var log=new StreamWriter(Path.Combine(args[1],"result.log"),false,System.Text.Encoding.UTF8)) {
            log.AutoFlush=true;
            Environment.SetEnvironmentVariable("BV_TRUST_PROBE_CAPTURE","1");
            Console.SetOut(log); Console.SetError(log);
            try {
                return (int)typeof(DesktopReleaseProbe).GetMethod("Main",BindingFlags.NonPublic|BindingFlags.Static)
                    .Invoke(null,new object[]{args});
            } catch(Exception ex) {log.WriteLine(ex);return 2;}
        }
    }
}
'@ | Set-Content -LiteralPath $wrapper -Encoding ASCII
$fx=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$refs='WindowsBase','PresentationCore','PresentationFramework' | ForEach-Object {"/reference:$fx\WPF\$_.dll"}
& "$fx\csc.exe" /nologo /langversion:5 /codepage:65001 /platform:x64 /main:TrustEntry "/out:$exe" @refs "/reference:$fx\System.Windows.Forms.dll" "/reference:$fx\System.Drawing.dll" "/reference:$fx\System.Xaml.dll" "/reference:$fx\System.IO.Compression.dll" $source $wrapper
if($LASTEXITCODE){throw 'Release probe compile failed'}
Copy-Item -LiteralPath "$app.config" -Destination "$exe.config"
if(!('ReaderDesktop' -as [type])){Add-Type -Path "$PSScriptRoot\ReaderDesktop.cs"}
$cases=@('menu-context','grid-file-targets','uniform-width-keys','image-scope','quick-start','source-titles','folder-first-draw','pdf-search')
if($CaptureOnly){$cases=@()}
if($IncludeCapture -or $CaptureOnly){$cases+=@('reading-progress','fullscreen-idle')}
$blocked=0
$failed=0
for($i=1;$i -le $Trials;$i++) {
    foreach($case in $cases) {
        $fixture=Join-Path $run "$i-$case"
        New-Item -ItemType Directory -Path $fixture | Out-Null
        $samples=Join-Path $fixture 'private.csv'
        $code=[ReaderDesktop]::Run($exe,('"{0}" "{1}" "{2}" {3}' -f $exe,$app,$fixture,$case),$samples,120000)
        $rows=Import-Csv -LiteralPath $samples
        $peak=($rows | Measure-Object private -Maximum).Maximum
        $log=Join-Path $fixture 'result.log'
        $status='PASS'
        if($code -ne 0 -or !(Test-Path -LiteralPath $log)){$failed++;$status='FAIL'}
        elseif(Select-String -LiteralPath $log -SimpleMatch 'BLOCKED_PHYSICAL_CAPTURE' -Quiet){$blocked++;$status='BLOCKED'}
        [pscustomobject]@{Version=$version;Trial=$i;Case=$case;Status=$status;Exit=$code;PeakPrivateBytes=$peak} |
            Export-Csv (Join-Path $run 'matrix.csv') -NoTypeInformation -Append
        Write-Host "$version $i $case $status exit=$code"
        if($code -ne 0 -and (Test-Path $log)){Get-Content $log -First 3}
    }
}
if($blocked){Write-Warning "$blocked physical capture checks blocked. This run cannot certify release readiness."}
if($failed){throw "$failed probe(s) failed, see $run"}
