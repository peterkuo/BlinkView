#requires -Version 7.4
. "$PSScriptRoot/Guard.ps1"
if (!$fresh -or $env:BV_SEAL -ne 'true') { throw 'Not a return run' }
$recipient=[Convert]::FromBase64String([IO.File]::ReadAllText("$PSScriptRoot/Recipient.txt").Trim())
$rsa=[Security.Cryptography.RSA]::Create()
$read=0
$rsa.ImportSubjectPublicKeyInfo($recipient,[ref]$read)
if($read -ne $recipient.Length -or $rsa.KeySize -ne 3072){throw 'Wrong recipient format'}
if ((Get-FileHash "$work/candidate.zip").Hash -cne $digest -or
    (Get-FileHash "$work/candidate-source.zip").Hash -cne $srcDigest) {throw 'Payload changed after test'}
$stage=(New-Item -ItemType Directory -Path "$work/evidence").FullName
foreach($name in 'candidate.zip','candidate-source.zip','cert.xml','layout.xml','en-US/01-grid.png','en-US/02-single.png','zh-TW/01-grid.png','zh-TW/02-single.png'){
    $base=if($name.EndsWith('.png')){"$work/artwork"}else{$work}
    $f=Get-Item -LiteralPath "$base/$name"
    if($f.LinkType -or !$f.Length -or $f.Length -gt 175MB){throw "Unexpected evidence $name"}
    [IO.Directory]::CreateDirectory((Split-Path "$stage/$name" -Parent)) | Out-Null
    Copy-Item -LiteralPath $f.FullName -Destination "$stage/$name"
    Write-Host "Evidence $name $((Get-FileHash -LiteralPath "$stage/$name").Hash)"
}
[IO.Compression.ZipFile]::CreateFromDirectory($stage,"$work/evidence.zip",[IO.Compression.CompressionLevel]::NoCompression,$false)
$key=[Security.Cryptography.RandomNumberGenerator]::GetBytes(32)
$nonce=[Security.Cryptography.RandomNumberGenerator]::GetBytes(12)
$tag=[byte[]]::new(16)
$aes=[Security.Cryptography.AesGcm]::new($key,16)
try {
    $wrapped=$rsa.Encrypt($key,[Security.Cryptography.RSAEncryptionPadding]::OaepSHA256)
    $bytes=[IO.File]::ReadAllBytes("$work/evidence.zip")
    $cipher=[byte[]]::new($bytes.Length)
    $aes.Encrypt($nonce,$bytes,$cipher,$tag,$wrapped)
    $path="$work/evidence.sealed"
    $stream=[IO.File]::Open($path,[IO.FileMode]::CreateNew)
    try{foreach ($block in $wrapped,$nonce,$tag,$cipher){$stream.Write($block,0,$block.Length)}}finally{$stream.Dispose()}
    Write-Host "Sealed SHA256 $((Get-FileHash -LiteralPath $path).Hash)"
} finally {
    $aes.Dispose()
    $rsa.Dispose()
    [array]::Clear($key,0,$key.Length)
}
