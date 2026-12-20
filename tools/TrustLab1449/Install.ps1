#requires -Version 5.1
. "$PSScriptRoot/Guard.ps1"
$name = 'BlinkView.LocalPreflight'
if (Get-AppxPackage -Name $name) { throw 'Existing package' }
function Report-LabState([string]$phase) {
    $context = [Microsoft.Win32.Registry]::GetValue('HKEY_CURRENT_USER\Software\Classes\Directory\shell\BlinkView\command','','')
    $reg = [Microsoft.Win32.Registry]::GetValue('HKEY_CURRENT_USER\Software\RegisteredApplications','BlinkView','')
    $pref = Test-Path "$env:LOCALAPPDATA\BlinkView\BlinkView.ini"
    $disabled = Test-Path "$env:LOCALAPPDATA\BlinkView\BlinkView.plugins.ini"
    $active = @(Get-Process -Name ExplorerShortcut -ErrorAction SilentlyContinue).Count
    Write-Host "P3 outside package $phase context=$([bool]$context) registration=$([bool]$reg) ini=$pref pluginIni=$disabled helperCount=$active"
    $run = [Microsoft.Win32.Registry]::GetValue('HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run','BlinkViewExplorerShortcut','')
    if ($context -or $reg -or $run -or $disabled -or $active) { throw "Unexpected external state at $phase" }
}
Report-LabState 'initial'
$aliasPath = "$env:LOCALAPPDATA\Microsoft\WindowsApps\BlinkViewStore.exe"
if (Test-Path $aliasPath) { throw 'Alias conflict' }
function Get-LabHandlerCount([string]$family,[string]$extension='.png') {
    Add-Type -AssemblyName System.Runtime.WindowsRuntime
    $type = [Windows.ApplicationModel.AppInfo,Windows.ApplicationModel,ContentType=WindowsRuntime]
    $list = [System.Collections.Generic.IReadOnlyList[int]].GetGenericTypeDefinition().MakeGenericType($type)
    $async = [Windows.System.Launcher,Windows.System,ContentType=WindowsRuntime]::FindFileHandlersAsync($extension)
    $convert = [System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object {
        $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1'
    } | Select-Object -First 1
    $task = $convert.MakeGenericMethod($list).Invoke($null,@($async))
    if (!$task.Wait(7000)) { throw 'Handler query timeout' }
    return @($task.Result | Where-Object { $_.PackageFamilyName -eq $family }).Count
}
if ($fresh -and (Test-Path "$env:LOCALAPPDATA\BlinkView")) { throw 'Expected a clean profile' }
$sign = Get-ChildItem (Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Windows Kits\10\bin\10.*\x64\signtool.exe') | Sort-Object FullName -Descending | Select-Object -First 1
$auth = Get-AuthenticodeSignature $sign.FullName
if ($auth.Status -ne 'Valid' -or $auth.SignerCertificate.Subject -notmatch 'O=Microsoft Corporation') { throw 'Invalid SDK signer' }
function Test-Installed([string]$build) {
    $msix = "$work\$build.msix"
    & $sign.FullName sign /fd SHA256 /s My /sha1 $cert.Thumbprint $msix
    if ($LASTEXITCODE) { throw 'MSIX test signature failed' }
    & $sign.FullName verify /pa $msix
    if ($LASTEXITCODE) { throw 'MSIX test verification failed' }
    Write-Host "PASS VM test signature $build"
    $clock=[Diagnostics.Stopwatch]::StartNew()
    for ($attempt=1; ; $attempt++) {
        try { Add-AppxPackage -Path $msix -ErrorAction Stop; break }
        catch {
            if (!$upgrade -or $build -ne '1449' -or $_.Exception.Message -notmatch '80073D02' -or
                $clock.Elapsed.TotalSeconds -ge 125) { throw }
            # Inspect the previous lab identity and its COM host. Never force
            # close user applications, the shell or shared COM servers.
            $hosts = foreach ($process in (Get-Process -Name 'dllhost','ExplorerShortcut','BlinkView','Probe' -ErrorAction SilentlyContinue)) {
                try {
                    if ($process.Modules.FileName -like "*\$($old.PackageFullName)\*") { "$($process.ProcessName) $($process.Id)" }
                } catch {}
            }
            Write-Host "P5b package busy after shell use, attempt=$attempt holders=$($hosts -join ',')"
            Start-Sleep -Seconds 4
        }
    }
    Write-Host "PASS non-forced deployment $build attempt=$attempt elapsedMs=$($clock.ElapsedMilliseconds)"
    $pkg = Get-AppxPackage -Name $name
    if ($pkg.Version -ne "1.0.$build.0" -or $pkg.Status -ne 'Ok' -or $pkg.Publisher -ne $cert.Subject) { throw "Wrong package $build" }
    $bin = "$($pkg.InstallLocation)\BlinkView\BlinkView.exe"
    $source = 'candidate'
    if ((Get-FileHash $bin).Hash -ne (Get-FileHash "$work\$source\BlinkView\BlinkView.exe").Hash) { throw 'Installed EXE differs' }
    Write-Host "PASS installed $build, exact EXE"
    $formats = if (!$upgrade) { 'jpg','png','cbz','pdf' } elseif ($build -eq '1448') { 'jpg' } else { 'png','cbz','pdf','jpg' }
    foreach ($kind in $formats) {
        & "$work\Probe.exe" $kind $bin "$($pkg.PackageFamilyName)!BlinkView" $pkg.PackageFullName
        if ($LASTEXITCODE) { throw "App activation $build $kind" }
    }
    # Loading plug-in assemblies for inspection must not leave the installer holding them open.
    & "$PSHOME\powershell.exe" -NoProfile -NonInteractive -File "$PSScriptRoot\Compatibility.ps1" -Install $pkg.InstallLocation -Family $pkg.PackageFamilyName
    if ($LASTEXITCODE) { throw 'Compatibility inspection' }
    if ($build -eq '1449') {
        & "$PSScriptRoot\Consent.ps1" -PackageFamilyName $pkg.PackageFamilyName -Bin $bin
        $sources = Join-Path $pkg.InstallLocation 'Sources\BlinkView-source.zip'
        if ((Get-FileHash -LiteralPath $sources).Hash -cne [IO.File]::ReadAllText("$work\source.sha256")) { throw 'Installed source mismatch' }
        Write-Host "PASS P5b installed matching source archive bytes=$((Get-Item -LiteralPath $sources).Length)"
        if ($fresh) {
            & "$env:ProgramFiles\PowerShell\7\pwsh.exe" -NoProfile -NonInteractive -File "$PSScriptRoot\Inspect.ps1" -App (Split-Path $bin -Parent)
            if ($LASTEXITCODE) {throw 'Installed source and manifest inspection'}
        }
    }
    [IO.File]::WriteAllText("$work\vm-scope.txt", "$env:COMPUTERNAME|$($pkg.PackageFullName)|$bin")
    if ($upgrade) {
        if (!(Test-Path $aliasPath)) { throw "Missing installed alias $build" }
        & "$work\Probe.exe" png $bin "$($pkg.PackageFamilyName)!BlinkView" $pkg.PackageFullName $aliasPath
        if ($LASTEXITCODE) { throw "Alias launch $build" }
        $handlers = Get-LabHandlerCount $pkg.PackageFamilyName
        Write-Host "P3 alias launched $build, system PNG handlers for package=$handlers"
        if ($handlers -ne 1) { throw 'PNG not discoverable' }
        $xml=Get-AppxPackageManifest -Package $pkg.PackageFullName
        $formats=$xml.SelectNodes("//*[local-name()='SupportedFileTypes']/*[local-name()='FileType']")
        if ($formats.Count -ne 32 -or (Get-LabHandlerCount $pkg.PackageFamilyName '.zip') -ne 0) { throw 'Association count or ZIP' }
        foreach ($type in $formats) {
            if ((Get-LabHandlerCount $pkg.PackageFamilyName $type.InnerText) -ne 1) { throw "File activation $($type.InnerText)" }
        }
        if (!$xml.SelectSingleNode("//*[local-name()='StartupTask' and @Enabled='false']")) { throw 'Missing opt-in task' }
        Write-Host 'PASS 32 registered types without ZIP, startup task off'
        & "$PSScriptRoot\..\StoreEverything1449\Test.ps1" -AliasPath $aliasPath -Exe $bin -Family $pkg.PackageFamilyName -Version $build
    }
    $phases = if (!$upgrade) { 'set','read' } elseif ($build -eq '1448') { 'set' } else { 'read' }
    foreach ($phase in $phases) {
        $result = "$work\$phase.result"
        Invoke-CommandInDesktopPackage -PackageFamilyName $pkg.PackageFamilyName -AppId BlinkView -Command "$work\Probe.exe" -Args ('scope ' + $phase + ' "' + $bin + '" ' + $pkg.PackageFullName)
        for ($i=0; $i -lt 220 -and !(Test-Path $result); $i++) { Start-Sleep -Milliseconds 150 }
        if (!(Test-Path $result)) { throw "No package diagnostic $phase" }
        $line = Get-Content -LiteralPath $result -Raw
        Write-Host $line
        if ($line -notlike "PASS context $phase *") { throw "Package diagnostic $phase" }
        if ($line -notmatch 'sourceExport=matched477\b') { throw 'Incomplete source export' }
        if ($line -notmatch 'contextMenu=True registration=True stale=False helper=True helperAfterStop=False') { throw 'Missing stable integration' }
        if ($line -notmatch 'raw=[0-9A-F]{64}$') { throw 'RAW result missing' }
        if ($phase -eq 'read' -and $line -notmatch 'extras=isolated-approved-altered-revoked') { throw 'Missing extra checks' }
        if ($phase -eq 'read' -and $env:BV_LAB_MODE -eq 'coexist' -and $line -notmatch 'modules=4 webp=640x480 blue=307200') { throw 'Missing real codec check' }
        if (!$fresh -and ($line -split 'raw=')[-1] -cne ((Get-Content "$work\portable.result" -Raw) -split 'raw=')[-1]) { throw 'RAW bytes differ' }
    }
    if ($env:BV_LAB_MODE -eq 'coexist') {
        $suite = "$PSScriptRoot\..\StoreRebuild1449"
        $sampleDir = "$env:RUNNER_TEMP\RawInput49"
        & "$suite\GetSamples.ps1" -Work $sampleDir
        Expand-Archive -LiteralPath "$work\read-source.zip" -DestinationPath "$work\extracted"
        & "$suite\Rebuild.ps1" -Source "$work\extracted" -Portable "$($pkg.InstallLocation)\BlinkView" -Work "$env:RUNNER_TEMP\Rebuild49" -Samples $sampleDir -Candidate
        if (Get-Process ExplorerShortcut -ErrorAction SilentlyContinue) { throw 'Existing helper before peer test' }
        $helper = Start-Process -FilePath "$work\candidate\BlinkView\ExplorerShortcut.exe" -ArgumentList '--resume-paused' -WorkingDirectory "$work\candidate\BlinkView" -WindowStyle Hidden -PassThru
        $prefix = "Local\BlinkView.Shortcut.$($helper.Id)."
        $stop = $null
        $paused = $null
        try {
            for ($i=0; $i -lt 80 -and !$stop -and !$helper.HasExited; $i++) {
                Start-Sleep -Milliseconds 100
                $null=[Threading.EventWaitHandle]::TryOpenExisting($prefix+'Stop',[ref]$stop)
            }
            $paused = [Threading.EventWaitHandle]::OpenExisting($prefix+'Paused')
            if (!$paused.WaitOne(3000) -or !$stop -or $helper.Path -ne "$work\candidate\BlinkView\ExplorerShortcut.exe") { throw 'Wrong Portable shortcut' }
            Invoke-CommandInDesktopPackage -PackageFamilyName $pkg.PackageFamilyName -AppId BlinkView -Command "$work\Probe.exe" -Args ('scope peer "' + $bin + '" ' + $pkg.PackageFullName)
            for ($i=0; $i -lt 100 -and !(Test-Path "$work\peer.result"); $i++) { Start-Sleep -Milliseconds 100 }
            $line=Get-Content "$work\peer.result" -Raw
            if ($line -ne 'PASS foreign helper detected') { throw $line }
            if ($helper.HasExited -or !$paused.WaitOne(0) -or @(Get-Process ExplorerShortcut).Count -ne 1) { throw 'Wrong shortcut state' }
            Write-Host 'PASS MSIX ignored the paused Portable shortcut, no duplicate or stop'
        } finally {
            if ($stop) { $null=$stop.Set(); $stop.Dispose() }
            if ($paused) { $paused.Dispose() }
            if (!$helper.WaitForExit(6500) -or $helper.ExitCode -ne 0) { throw 'Paused helper did not exit' }
        }
    }
    if ($env:BV_LAB_MODE -eq 'fresh' -or $upgrade) {
        & "$PSScriptRoot\..\StoreShell1449\Test.ps1" -OutputDir "$work\shell-build" -PackageName $name
    }
    if ($fresh) {
        & "$PSScriptRoot\Limited.ps1"
        & "$PSScriptRoot\Artwork.ps1" -Exe $bin -PackageFullName $pkg.PackageFullName -Aumid "$($pkg.PackageFamilyName)!BlinkView" -Output "$work\artwork"
    }
}
$cert = New-SelfSignedCertificate -Type Custom -Subject 'CN=BlinkView Local Preflight' -KeyUsage DigitalSignature -TextExtension @('2.5.29.37={text}1.3.6.1.5.5.7.3.3','2.5.29.19={text}') -KeyExportPolicy NonExportable -CertStoreLocation Cert:\CurrentUser\My -NotAfter (Get-Date).AddHours(3)
try {
    Export-Certificate -Cert $cert -FilePath "$work\lab.cer" | Out-Null
    Import-Certificate -FilePath "$work\lab.cer" -CertStoreLocation Cert:\LocalMachine\TrustedPeople | Out-Null
    if ($upgrade) {
        Test-Installed 1448
        Report-LabState '1448'
        $old = Get-AppxPackage -Name $name
    }
    Test-Installed 1449
    Report-LabState '1449'
    $new = Get-AppxPackage -Name $name
    if ($fresh) {
        $kit = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Windows Kits\10\App Certification Kit\appcert.exe'
        $session = [Diagnostics.Process]::GetCurrentProcess().SessionId
        $available = Test-Path -LiteralPath $kit -PathType Leaf
        Write-Host "WACK prerequisites installed=$available session=$session interactive=$([Environment]::UserInteractive)"
        if ($available -and $session -gt 0 -and [Environment]::UserInteractive) {
            $auth = Get-AuthenticodeSignature -LiteralPath $kit
            if ($auth.Status -ne 'Valid' -or $auth.SignerCertificate.Subject -notmatch 'O=Microsoft Corporation') { throw 'Unexpected kit signer' }
            # The job is on a clean, disposable server, never run this on the host.
            function Invoke-Kit([string]$arguments) {
                $p = Start-Process -FilePath $kit -WorkingDirectory (Split-Path -Parent $kit) -ArgumentList $arguments -WindowStyle Hidden -PassThru
                if (!$p.WaitForExit(240000)) { throw 'Kit exceeded isolated job time' }
                return $p.ExitCode
            }
            $report = "$work\cert.xml"
            if ((Invoke-Kit 'reset') -ne 0) { throw 'Cannot initialize kit' }
            $outcome=Invoke-Kit ('test -packagefullname '+$new.PackageFullName+' -reportoutputpath "'+$report+'"')
            if (!(Test-Path -LiteralPath $report)) {throw "No WACK report (code $outcome)"}
            [xml]$wack=Get-Content -Raw -LiteralPath $report
            Write-Host "WACK lab report $outcome SHA256=$((Get-FileHash -LiteralPath $report).Hash)"
            $summary=$wack.DocumentElement.GetAttribute('OVERALL_RESULT')
            $results=$wack.SelectNodes("//*[local-name()='RESULT']")
            if (!$summary -or !$results.Count) {throw 'Missing WACK result'}
            Write-Host "WACK overall=$summary results=$($results.Count)"
            $failRequired=0
            foreach ($result in $results) {
                $node=$result.ParentNode
                if ($result.InnerText -in 'FAIL','FAILED' -and $node.GetAttribute('OPTIONAL') -ne 'TRUE') { $failRequired++ }
                $label=($node.SelectNodes("./*[local-name()='NAME' or local-name()='TITLE' or local-name()='TEST_NAME']")|ForEach-Object {$_.InnerText}) -join ' '
                Write-Host ("WACK "+$result.InnerText+" "+$label+" "+($node.OuterXml -split '>')[0].Substring(0,[Math]::Min(300,($node.OuterXml -split '>')[0].Length)))
                if ($result.InnerText -notin 'PASS','PASSED') {
                    $copy=$node.CloneNode($true)
                    foreach ($heavy in @($copy.SelectNodes(".//*[local-name()='AitFeature' or local-name()='AIT']"))) {$null=$heavy.ParentNode.RemoveChild($heavy)}
                    $body=$copy.OuterXml
                    Write-Host ("WACK finding "+$body.Substring(0,[Math]::Min(4500,$body.Length)))
                    foreach ($msg in @($node.SelectNodes(".//*[local-name()='MESSAGE']") | Select-Object -First 20)) {
                        Write-Host ("WACK detail "+$msg.OuterXml.Substring(0,[Math]::Min(420,$msg.OuterXml.Length)))
                    }
                }
            }
            if ($failRequired -or $summary -in 'FAIL','FAILED') {throw "WACK required failures=$failRequired overall=$summary"}
            if ($summary -notin 'PASS','PASSED' -or $outcome -ne 0 -or @($results|Where-Object {$_.InnerText -in 'FAIL','WARNING','FAILED'}).Count) {
                Write-Host '::warning::Certification remains blocked. Review individual WACK results even when the tool exits zero.'
            }
        } else {
            Write-Host 'WACK not run. The kit and an active non-service user session are required.'
        }
    }
    if ($upgrade) {
        if ($new.PackageFamilyName -ne $old.PackageFamilyName -or $new.InstallLocation -eq $old.InstallLocation) { throw 'Identity or path transition' }
        Write-Host "PASS P3 family stable, changed executable path, old exe present=$(Test-Path -LiteralPath ($old.InstallLocation+'\BlinkView\BlinkView.exe'))"
    }
} finally {
    $owned = Get-AppxPackage -Name $name | Where-Object { $_.Publisher -eq $cert.Subject }
    if ($owned) { Remove-AppxPackage -Package $owned.PackageFullName }
    foreach ($store in 'LocalMachine\TrustedPeople','CurrentUser\My') {
        $path = "Cert:\$store\$($cert.Thumbprint)"
        if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path }
        if (Test-Path -LiteralPath $path) { throw 'Certificate remains' }
    }
    if (Get-AppxPackage -Name $name) { throw 'Package remains' }
    Write-Host 'PASS lab package and certificate entries absent'
}
Report-LabState 'removed'
if ((Test-Path "$env:LOCALAPPDATA\Packages\$($new.PackageFamilyName)\LocalCache\BlinkView") -or
    (Test-Path "$env:LOCALAPPDATA\BlinkView\BlinkView.plugins.ini")) { throw 'Store data survived removal or escaped into Portable' }
if ($upgrade) {
    if ((Test-Path $aliasPath) -or (Get-LabHandlerCount $new.PackageFamilyName)) { throw 'Alias or association remains' }
    Write-Host 'PASS P3 lab alias and PNG handler removed'
}
if ($fresh) {
    & "$work\Probe.exe" jpg "$work\base\BlinkView\BlinkView.exe"
    if ($LASTEXITCODE) { throw 'Post-uninstall first Portable' }
}
& "$work\Probe.exe" png "$work\base\BlinkView\BlinkView.exe"
if ($LASTEXITCODE) { throw 'Portable did not survive removal' }
& "$work\Probe.exe" scope after "$work\base\BlinkView\BlinkView.exe"
Get-Content "$work\after.result"
if ($LASTEXITCODE) { throw 'Portable recheck failed' }
& "$work\Probe.exe" jpg "$work\candidate\BlinkView\BlinkView.exe"
if ($LASTEXITCODE) { throw 'Candidate used outside the package' }
& "$work\Probe.exe" scope after "$work\candidate\BlinkView\BlinkView.exe"
Get-Content "$work\after.result"
if ($LASTEXITCODE) { throw 'Candidate Portable settings' }
