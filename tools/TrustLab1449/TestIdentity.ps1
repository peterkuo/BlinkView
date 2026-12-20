#requires -Version 7.2
param([string]$Template,[string]$SdkPackage,[string]$ArchiveDigest,[string]$SourceDigest,[string]$ShellDigest)
. "$PSScriptRoot/Guard.ps1"
if (!$fresh) {throw 'Fresh VM only'}
$identity=@{
    Name='BlinkView.Rehearsal'
    Publisher='CN=BlinkView Local Preflight'
    PublisherDisplayName='Offline Test'
    Family='BlinkView.Rehearsal_z37z5j661cxbj'
}
. "$PSScriptRoot/../MsixPreflight/StoreIdentity.ps1"
$doc=[xml]([IO.File]::ReadAllText($Template).Replace('1.0.BUILD.0','1.0.1449.0'))
Set-BlinkStoreIdentity $doc $identity
if ($doc.Package.Identity.Name -cne $identity.Name) {throw 'Identity substitution failed'}
$bad=$identity.Clone()
$bad.Family='BlinkView.Rehearsal_0000000000000'
if ([BlinkStoreIdentity]::GetFamily($identity.Name,$identity.Publisher) -ceq $bad.Family) {throw 'Windows accepted mismatched PFN'}
$rejected=$false
try { Set-BlinkStoreIdentity $doc $bad } catch { if ($_.Exception.Message -notlike 'Only the synthetic*') {throw}; $rejected=$true }
if (!$rejected) {throw 'Public lab must reject other identities'}
$hash=(Get-FileHash -LiteralPath $Template).Hash
Write-Host "PASS rehearsal rejected other identity. Bilingual template SHA256=$hash"
& "$PSScriptRoot/../MsixPreflight/Check.ps1" -SdkPackage $SdkPackage -PortableZip "$work\candidate.zip" -PortableSha256 $ArchiveDigest -Build 1449 -KeepRun -AccompanySource "$work/candidate-source.zip" -SourceSha256 $SourceDigest -ShellSha256 $ShellDigest -ReservedProduct $identity -BilingualTemplate $Template -BilingualTemplateSha256 $hash
$reports = @(Get-ChildItem "$env:GITHUB_WORKSPACE/tmp/results/msix-1449-*/summary.json" | ForEach-Object {
    Get-Content -LiteralPath $_.FullName -Raw | ConvertFrom-Json
})
if ($reports.Count -ne 2) {throw 'Missing comparison build'}
$lab=@($reports|Where-Object PackageIdentity -CEQ 'BlinkView.LocalPreflight')
$check=@($reports|Where-Object PackageIdentity -CEQ $identity.Name)
if ($lab.Count -ne 1 -or $check.Count -ne 1 -or $check[0].Installed -or $check[0].PortableFilesMatched -ne 181) {throw 'Wrong rehearsal package'}
$verified=0
$first=Join-Path $lab[0].Work 'unpacked'
$next=Join-Path $check[0].Work 'unpacked'
foreach ($entry in Get-ChildItem -LiteralPath $first -File -Recurse) {
    $name=[IO.Path]::GetRelativePath($first,$entry.FullName)
    if ($name -in 'AppxManifest.xml','AppxBlockMap.xml','[Content_Types].xml') {continue}
    if ((Get-FileHash -LiteralPath $entry.FullName).Hash -cne (Get-FileHash -LiteralPath "$next/$name").Hash) {throw "Package payload mismatch $name"}
    $verified++
}
if ($verified -ne 185) {throw "Wrong file count $verified"}
Write-Host "PASS alternate synthetic publisher path, name/PFN and $verified identical files. Unsigned, not installed."
