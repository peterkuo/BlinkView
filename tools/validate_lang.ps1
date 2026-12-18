param([string]$LanguageDirectory, [string]$SourceDirectory)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Web.Extensions
$ser = New-Object System.Web.Script.Serialization.JavaScriptSerializer
$ser.MaxJsonLength = 67108864

$root = Split-Path -Parent $PSScriptRoot
$src = if ($SourceDirectory) { $SourceDirectory } else { Join-Path $root 'BlinkView' }
$langDir = if ($LanguageDirectory) { $LanguageDirectory } else { Join-Path $root 'BlinkView\lang' }
$enDict = $ser.Deserialize((Get-Content -LiteralPath (Join-Path $langDir 'en.json') -Raw -Encoding UTF8), [System.Collections.Generic.Dictionary[string,object]])
$sourceDict = $ser.Deserialize((Get-Content -LiteralPath (Join-Path $langDir 'zh-TW.json') -Raw -Encoding UTF8), [System.Collections.Generic.Dictionary[string,object]])

$files = @(Get-ChildItem -LiteralPath $langDir -File -Filter '*.json' | Sort-Object Name)
$locales = 'ar','bn','de','en','es','fr','hi','id','it','ja','ko','pt','ru','th','tr','vi','zh-CN','zh-TW'
if (Compare-Object ($files.BaseName) $locales) { throw "Expected exactly the $($locales.Count) supported language packs." }
$rxPh = [regex]'\{\d+(?:\s*,\s*-?\d+)?(?::[^}]*)?\}'
$rxKey = [regex]'(?i)(?<![a-z0-9])F(?:1[0-2]|[1-9])(?![a-z0-9])'
function Get-Signature([regex]$Pattern, [string]$Value) {
    # Keep duplicates. Reordering fields in translated text is fine.
    $parts = [string[]]@($Pattern.Matches($Value) | ForEach-Object { $_.Value })
    [Array]::Sort($parts,[StringComparer]::Ordinal)
    return $parts -join ','
}
$formats = @{}
$shortcuts = @{}
foreach ($k in $sourceDict.Keys) {
  $formats[$k] = Get-Signature $rxPh $k
  $shortcuts[$k] = Get-Signature $rxKey $k
}
$failed = $false

foreach ($f in $files) {
  $json = Get-Content -LiteralPath $f.FullName -Raw -Encoding UTF8
  $d = $ser.Deserialize($json, [System.Collections.Generic.Dictionary[string,object]])
  # The language packs are flat JSON objects of strings. The serializer alone
  # silently keeps only the last occurrence of a duplicate property.
  if ([regex]::Matches($json,'(?:^|[,{])\s*"(?:\\.|[^"\\])*"\s*:').Count -ne $d.Count) {
    throw "Duplicate language key or non-flat JSON in $($f.Name)"
  }
  foreach ($k in $d.Keys) {
    if (!$sourceDict.ContainsKey($k)) { throw "Unknown key in $($f.Name): $k" }
  }
  $missing = 0
  $phMismatch = 0
  $sameAsEn = 0
  foreach ($k in $sourceDict.Keys) {
    if (-not $d.ContainsKey($k)) { $missing++; continue }
    $enVal = [string]$enDict[$k]
    $val = [string]$d[$k]
    if ($d[$k] -isnot [string] -or $val.Contains([char]0xFFFD) -or
        ($f.BaseName -notin 'ja','zh-TW','zh-CN' -and $val -match '[\u3400-\u9fff]')) {
      throw "Invalid text or untranslated Han characters in $($f.Name): $k"
    }
    if ((Get-Signature $rxKey $val) -ine $shortcuts[$k]) {
      throw "Function key mismatch in $($f.Name): $k"
    }
    if ([string]::IsNullOrWhiteSpace($val)) { $missing++; continue }
    # FileDialog.Filter alternates translated labels and literal wildcard masks.
    if ($enVal.Contains('|*.')) {
      $expected = $enVal.Split('|')
      $actual = $val.Split('|')
      $valid = $actual.Length -eq $expected.Length
      for ($i=1; $valid -and $i -lt $expected.Length; $i+=2) {
        $valid = ($actual[$i] -ceq $expected[$i]) -and ![string]::IsNullOrWhiteSpace($actual[$i-1])
      }
      if (!$valid) {
        Write-Output ("FILTER MISMATCH in " + $f.Name + " key [" + $k + "]")
        $failed = $true
      }
    }
    if ($f.Name -ne 'en.json' -and $k -ne '_name' -and $val -eq $enVal -and $enVal.Length -gt 8) { $sameAsEn++ }
    $enPh = $formats[$k]
    $myPh = Get-Signature $rxPh $val
    if ($enPh -cne $myPh -or $rxPh.Replace($val,'') -match '[{}]') {
      $phMismatch++
      if ($phMismatch -le 3) { Write-Output ("  PH MISMATCH in " + $f.Name + " key [" + $k + "]: expected '" + $enPh + "' got '" + $myPh + "'") }
    }
  }
  Write-Output ("{0,-12} : keys={1} missing={2} phErr={3} sameEn={4}" -f $f.Name, $d.Count, $missing, $phMismatch, $sameAsEn)
  if ($missing -gt 0 -or $phMismatch -gt 0) { $failed = $true }
}

# Check plain string literals passed directly to the translation API.
# Indirect tables, composed expressions and verbatim literals need a separate review.
$sourceKey = [regex]'\bI18n\.(?:T|F)\s*\(\s*("(?:\\.|[^"\\\r\n])*")\s*[,)]'
$checked = 0
$sources = @(Get-ChildItem -LiteralPath $src -File -Filter '*.cs')
if (Test-Path -LiteralPath (Join-Path $src 'PluginSources')) {
  $sources += Get-ChildItem -LiteralPath (Join-Path $src 'PluginSources') -File -Filter '*.cs'
}
foreach ($file in $sources) {
  $code = Get-Content -LiteralPath $file.FullName -Raw -Encoding UTF8
  foreach ($match in $sourceKey.Matches($code)) {
    $key = $ser.DeserializeObject($match.Groups[1].Value)
    $checked++
    if (!$enDict.ContainsKey($key)) {
      $line = 1 + [regex]::Matches($code.Substring(0,$match.Index),"\n").Count
      Write-Output ("SOURCE MISSING {0}:{1}: {2}" -f $file.Name,$line,$key)
      $failed = $true
    }
  }
}
Write-Output "Checked $checked direct source translation calls."
if ($failed) { exit 1 }
