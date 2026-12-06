<#
.SYNOPSIS
  Sign Pepite's PE files on the maintainer's PC with the Certum certificate (plan certum-signing, iteration 3).

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File installer\sign_local.ps1 -Dir <copy of the stage> -WhatIf
  powershell -ExecutionPolicy Bypass -File installer\sign_local.ps1 -Dir <copy of the stage>
  powershell -ExecutionPolicy Bypass -File installer\sign_local.ps1 -One <file>      (Inno Setup SignTool)
  powershell -ExecutionPolicy Bypass -File installer\sign_local.ps1 -Signatures <signatures.txt> -Dir <stage> [-Also <installer.exe>]

.DESCRIPTION
  -Dir <folder>: signs exactly the files listed in signing.json "sign" (paths relative to the folder). Never point it
   at the repository or at the CI stage itself: sign a copy (the unsigned stage stays the reference of files.sha256).
   Refused: a folder inside the repository, a folder that is (or sits under) a link / junction, a folder holding
   files.sha256 or authenticode.txt (a reference stage).
   Checks, in order:
     preflight  the certificate (signing.json "thumbprint") is in Cert:\CurrentUser\My with its private key and the
                code-signing usage; warning under 60 days to expiry, refusal under 14; signtool found;
     selection  the PE files (MZ + PE header, whatever their extension) without an embedded signature, plus those
                already signed by us, must be EXACTLY the "sign" list; every other PE file must carry a Valid embedded
                Microsoft signature (O=Microsoft Corporation). Otherwise nothing is signed and the differences are
                listed. Only EMBEDDED signatures count: Get-AuthenticodeSignature also reports catalog signatures,
                and a catalog installed on this PC (a driver package's .cat) can cover a file that is unsigned on
                every other PC (seen with e_sqlite3.dll);
     quota      the monthly ledger (-Ledger or PEPITE_SIGN_LEDGER, outside the repository; signing_usage.py):
                "Signatures ce mois : N / 5000", warning from 4000, refusal when N + planned > 4900 unless -Force
                (planned = 2 x (files + canary) is an estimate: each attempt is also stopped if it would take the
                running total over 4900). The ledger must exist and be writable (-NewLedger creates it, first use
                only); a "pending" row is written BEFORE each signtool sign call and the result row after it;
     canary     a throwaway copy of the smallest file to sign is signed and timestamped first, then deleted: a closed
                SimplySign session or a dead timestamp server stops the run before any stage file is touched;
     signing    signtool sign /sha1 <thumbprint> /fd sha256 /tr <tsa> /td sha256: 3 attempts on each timestamp server
                of signing.json in turn (Certum, then DigiCert), the server used is recorded per file; files already
                signed by us with a timestamp are skipped (a re-run after an interruption signs only the rest);
     verify     each signed file: embedded signer thumbprint = signing.json, an RFC 3161 timestamp, signtool verify /pa
                (embedded signature, chain and timestamp), and the Authenticode digest unchanged by signing
                (authenticode_digest.py: before = after = the digest inside the signature).
  -One <file>: one file (Inno Setup's SignTool for the installer and uninstaller): preflight, quota, sign, verify; no
   exact-set check and no canary (signing that one file is the test). A file signed by someone else is refused.
  -Signatures <out> -Dir <folder> [-Also <file>...]: writes signatures.txt, one line per PE file (sorted by path):
     <status>  <signer thumbprint | Microsoft | ->  <timestamp authority CN | ->  <ProductVersion | ->  <path>
   status = Valid / Invalid / NotSigned for the embedded signature. The signer's subject is never written (only the
   thumbprint), here, in the log or in the ledger. release_lint.py --signatures checks a signed release's file.
  -WhatIf: preflight and selection only; lists what would be signed; no ledger needed.
  -Config: default signing.json next to this script. -SignTool: else the newest Windows Kits\10\bin\*\x64\signtool.exe.
  -Log: default $env:TEMP\pepite-sign-<time>.log (never inside the repository).
  -TestCertificate: tests only, with a -Config naming a throwaway self-signed certificate (never the signing.json one):
   its untrusted root is accepted, the signature itself is checked with SignedCms instead of signtool verify.
  ASCII only (Windows PowerShell 5.1).
#>
param(
  [string]$Dir = '',
  [string]$One = '',
  [string]$Signatures = '',
  [string[]]$Also = @(),
  [string]$Config = '',
  [string]$SignTool = '',
  [string]$Log = '',
  [string]$Ledger = $env:PEPITE_SIGN_LEDGER,
  [switch]$WhatIf,
  [switch]$Force,
  [switch]$NewLedger,
  [switch]$TestCertificate
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Security
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$prodConfig = Join-Path $PSScriptRoot 'signing.json'
if (-not $Config) { $Config = $prodConfig }
$utf8 = New-Object Text.UTF8Encoding $false
$py = @('-I')
$usagePy = Join-Path $PSScriptRoot 'signing_usage.py'
$digestPy = Join-Path $PSScriptRoot 'authenticode_digest.py'
$OID_RFC3161 = '1.3.6.1.4.1.311.3.3.1'
$OID_CODESIGN = '1.3.6.1.5.5.7.3.3'

$modes = @(@(($Dir -and -not $Signatures), [bool]$One, [bool]$Signatures) | Where-Object { $_ })
if ($modes.Count -ne 1) { throw 'give exactly one of -Dir <folder> (sign), -One <file> (sign one file), -Signatures <out> -Dir <folder> (report)' }
if ($Signatures -and -not $Dir) { throw '-Signatures needs -Dir <folder>' }

function Get-Full([string]$p) { [IO.Path]::GetFullPath($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($p)) }
function Test-Inside([string]$path, [string]$root) {
  $r = (Get-Full $root).TrimEnd('\') + '\'
  (Get-Full $path).StartsWith($r, [StringComparison]::OrdinalIgnoreCase)
}

# ------------------------------------------------------------------ log (no certificate subject, ever)
if (-not $Log) { $Log = Join-Path $env:TEMP ("pepite-sign-{0}.log" -f (Get-Date -Format 'yyyyMMdd-HHmmss')) }
if (Test-Inside $Log $repo) { throw "-Log must be outside the repository: $Log" }
function Say([string]$m) {
  Write-Host $m
  [IO.File]::AppendAllText($Log, ("{0} {1}`r`n" -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $m), $utf8)
}
# a refusal or failure goes to the log too (then stops the script as before)
trap { [IO.File]::AppendAllText($Log, ("{0} FAILED: {1}`r`n" -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $_), $utf8); break }

# ------------------------------------------------------------------ config
$cfg = Get-Content $Config -Raw -Encoding UTF8 | ConvertFrom-Json
$thumb = ([string]$cfg.thumbprint).ToUpperInvariant()
if ($thumb -notmatch '^[0-9A-F]{40}$') { throw "${Config}: thumbprint must be 40 hex digits" }
$tsas = @($cfg.timestamp)
if (-not $tsas.Count) { throw "${Config}: no timestamp server" }
$signList = @($cfg.sign)
$limit = if ($cfg.monthlyLimit) { [int]$cfg.monthlyLimit } else { 5000 }
if ($TestCertificate) {
  $prodThumb = ([string](Get-Content $prodConfig -Raw -Encoding UTF8 | ConvertFrom-Json).thumbprint).ToUpperInvariant()
  if ($thumb -eq $prodThumb) { throw '-TestCertificate is for a throwaway test certificate, never the signing.json one' }
}

# ------------------------------------------------------------------ PE and embedded signature
function Test-Pe([string]$p) {
  $fs = [IO.File]::OpenRead($p)
  try {
    if ($fs.Length -lt 0x40) { return $false }
    $br = New-Object IO.BinaryReader $fs
    if ($br.ReadUInt16() -ne 0x5A4D) { return $false }
    $fs.Position = 0x3C; $pe = $br.ReadUInt32()
    if ($pe + 4 -gt $fs.Length) { return $false }
    $fs.Position = $pe
    return ($br.ReadUInt32() -eq 0x4550)
  } finally { $fs.Dispose() }
}

# The embedded signature only (the PE certificate table), decoded with SignedCms: Signed, Thumbprint, Microsoft,
# Tsa (the timestamp authority's CN or '-'), Cms. Never returns or prints the signer's subject.
function Get-Embedded([string]$p) {
  $r = [pscustomobject]@{ Signed = $false; Readable = $true; Thumbprint = ''; Microsoft = $false; Tsa = '-'; Cms = $null }
  $fs = [IO.File]::OpenRead($p)
  try {
    $br = New-Object IO.BinaryReader $fs
    $fs.Position = 0x3C; $pe = $br.ReadUInt32()
    $fs.Position = $pe + 24; $magic = $br.ReadUInt16()
    $dd = if ($magic -eq 0x20B) { 112 } else { 96 }
    $fs.Position = $pe + 24 + $dd + 4 * 8
    $off = $br.ReadUInt32(); $size = $br.ReadUInt32()
    if ($size -eq 0 -or $off -eq 0) { return $r }
    $r.Signed = $true
    if ($off + 8 -gt $fs.Length) { $r.Readable = $false; return $r }
    $fs.Position = $off
    $len = $br.ReadUInt32(); [void]$br.ReadUInt16(); $type = $br.ReadUInt16()
    if ($type -ne 2 -or $len -le 8 -or $off + $len -gt $fs.Length) { $r.Readable = $false; return $r }
    $blob = $br.ReadBytes([int]$len - 8)
  } finally { $fs.Dispose() }
  try {
    $cms = New-Object Security.Cryptography.Pkcs.SignedCms
    $cms.Decode($blob)
    $si = $cms.SignerInfos[0]
    $c = $si.Certificate
    $r.Cms = $cms
    $r.Thumbprint = $c.Thumbprint.ToUpperInvariant()
    $r.Microsoft = ($c.Subject -split ', ') -contains 'O=Microsoft Corporation'
    foreach ($a in $si.UnsignedAttributes) {
      if ($a.Oid.Value -eq $OID_RFC3161) {
        $t = New-Object Security.Cryptography.Pkcs.SignedCms
        $t.Decode($a.Values[0].RawData)
        $r.Tsa = $t.SignerInfos[0].Certificate.GetNameInfo([Security.Cryptography.X509Certificates.X509NameType]::SimpleName, $false)
      }
    }
    if ($r.Tsa -eq '-' -and $si.CounterSignerInfos.Count -and $si.CounterSignerInfos[0].Certificate) {   # legacy timestamp
      $r.Tsa = $si.CounterSignerInfos[0].Certificate.GetNameInfo([Security.Cryptography.X509Certificates.X509NameType]::SimpleName, $false)
    }
    $r.Tsa = ($r.Tsa -replace '\s+', ' ').Trim()
    if (-not $r.Tsa) { $r.Tsa = '-' }
  } catch { $r.Readable = $false }
  $r
}

function Find-SignTool {
  if ($SignTool) { if (-not (Test-Path $SignTool)) { throw "signtool not found: $SignTool" }; return (Get-Full $SignTool) }
  $kits = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin'
  $c = @(Get-ChildItem $kits -Directory -EA 0 | Where-Object { $_.Name -match '^\d+(\.\d+){3}$' -and (Test-Path (Join-Path $_.FullName 'x64\signtool.exe')) } |
         Sort-Object { [version]$_.Name } -Descending)
  if (-not $c.Count) { throw "signtool.exe not found under $kits\<version>\x64 (install the Windows SDK signing tools, or pass -SignTool)" }
  Join-Path $c[0].FullName 'x64\signtool.exe'
}

# Native command with stderr merged, as plain strings (Windows PowerShell 5.1 would turn stderr into errors under Stop)
function Native([scriptblock]$cmd) {
  $old = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
  try { & $cmd 2>&1 | ForEach-Object { "$_" } } finally { $ErrorActionPreference = $old }
}

# Paths (full) whose EMBEDDED signature verifies (signtool verify /pa = embedded only: no /a, no catalog), in one call.
# -TestCertificate: files signed by the test thumbprint are checked with SignedCms (signature + certificate, no chain).
function Get-Trusted([string[]]$paths, [hashtable]$emb) {
  $ok = @{}
  $plain = @($paths | Where-Object { -not ($TestCertificate -and $emb[$_].Thumbprint -eq $thumb) })
  # exit codes only (signtool's console output mangles non-ASCII paths): a batch of 64 that passes is all good, a
  # batch that fails is verified again file by file
  for ($i = 0; $i -lt $plain.Count; $i += 64) {
    $batch = @($plain[$i..([math]::Min($i + 63, $plain.Count - 1))])
    [void](Native { & $script:signtool verify /pa @batch })
    if ($LASTEXITCODE -eq 0) { foreach ($b in $batch) { $ok[$b] = $true }; continue }
    foreach ($b in $batch) {
      [void](Native { & $script:signtool verify /pa $b })
      if ($LASTEXITCODE -eq 0) { $ok[$b] = $true }
    }
  }
  if ($TestCertificate) {
    foreach ($p in $paths | Where-Object { $emb[$_].Thumbprint -eq $thumb }) {
      try { $emb[$p].Cms.CheckSignature($true); $ok[$p] = $true } catch { }
    }
  }
  $ok
}

function Get-Inventory([string]$root) {
  $rootFull = (Get-Full $root).TrimEnd('\')
  $links = @(Get-ChildItem $rootFull -Recurse -Force | Where-Object { $_.Attributes -band [IO.FileAttributes]::ReparsePoint })
  if ($links.Count) { throw "links / junctions inside ${rootFull}: $($links[0].FullName) (refused: a link could lead outside the folder)" }
  $pe = @(Get-ChildItem $rootFull -Recurse -File -Force | Where-Object { $_.Length -ge 0x40 -and (Test-Pe $_.FullName) } | ForEach-Object { $_.FullName })
  $emb = @{}
  foreach ($p in $pe) { $emb[$p] = Get-Embedded $p }
  $trusted = Get-Trusted @($pe | Where-Object { $emb[$_].Signed -and $emb[$_].Readable }) $emb
  foreach ($p in $pe) {
    [pscustomobject]@{
      Path = $p; Rel = $p.Substring($rootFull.Length + 1); E = $emb[$p]
      Status = if (-not $emb[$p].Signed) { 'NotSigned' } elseif ($trusted[$p]) { 'Valid' } else { 'Invalid' }
    }
  }
}

function Format-SignatureLine($item, [string]$name) {
  $signer = if (-not $item.E.Signed -or -not $item.E.Readable) { '-' } elseif ($item.E.Microsoft) { 'Microsoft' } else { $item.E.Thumbprint.ToLowerInvariant() }
  $ver = ([string][Diagnostics.FileVersionInfo]::GetVersionInfo($item.Path).ProductVersion -replace '\s+', ' ').Trim()
  if (-not $ver) { $ver = '-' }
  '{0}  {1}  {2}  {3}  {4}' -f $item.Status, $signer, $item.E.Tsa, $ver, $name
}

$script:signtool = Find-SignTool

# ================================================================== report mode: signatures.txt
if ($Signatures) {
  if (Test-Inside $Signatures $repo) { throw "-Signatures must be outside the repository: $Signatures" }
  $items = @(Get-Inventory $Dir | ForEach-Object { [pscustomobject]@{ Name = $_.Rel; Item = $_ } })
  foreach ($a in $Also) {
    $full = Get-Full $a
    if (-not (Test-Pe $full)) { throw "not a PE file: $a" }
    if (@($items | Where-Object { $_.Name -eq (Split-Path $full -Leaf) }).Count) { throw "-Also $(Split-Path $full -Leaf): a file of that name is already listed" }
    $e = @{ $full = (Get-Embedded $full) }
    $t = Get-Trusted @(@($full) | Where-Object { $e[$_].Signed -and $e[$_].Readable }) $e
    $st = if (-not $e[$full].Signed) { 'NotSigned' } elseif ($t[$full]) { 'Valid' } else { 'Invalid' }
    $items += [pscustomobject]@{ Name = (Split-Path $full -Leaf); Item = [pscustomobject]@{ Path = $full; Rel = (Split-Path $full -Leaf); E = $e[$full]; Status = $st } }
  }
  $names = [string[]]@($items | ForEach-Object { $_.Name })
  [Array]::Sort($names, [StringComparer]::Ordinal)
  $byName = @{}; foreach ($i in $items) { $byName[$i.Name] = $i.Item }
  $lines = @($names | ForEach-Object { Format-SignatureLine $byName[$_] $_ })
  [IO.File]::WriteAllText((Get-Full $Signatures), (($lines -join "`n") + "`n"), $utf8)
  $count = @($lines | ForEach-Object { $_.Split(' ')[0] } | Group-Object | ForEach-Object { "$($_.Count) $($_.Name)" }) -join ', '
  Write-Host "signatures: $($lines.Count) PE file(s) ($count) -> $Signatures"
  exit 0
}

# ================================================================== signing modes
Say ("sign_local: mode {0}, config {1}, thumbprint {2}, signtool {3} ({4}){5}" -f $(if ($One) { 'one' } else { 'dir' }), $Config, $thumb,
     $script:signtool, [Diagnostics.FileVersionInfo]::GetVersionInfo($script:signtool).FileVersion, $(if ($WhatIf) { ', WhatIf' } else { '' }))
if ($TestCertificate) { Say 'TEST CERTIFICATE MODE: the test root is not trusted; signatures are checked with SignedCms, not signtool verify' }

# ------------------------------------------------------------------ preflight: the certificate
$cert = Get-Item "Cert:\CurrentUser\My\$thumb" -EA 0
if (-not $cert) { throw "certificate $thumb not found in Cert:\CurrentUser\My: SimplySign session closed? Open SimplySign Desktop and connect, then re-run" }
if (-not $cert.HasPrivateKey) { throw "certificate $thumb has no private key here: SimplySign session closed? Open SimplySign Desktop and connect, then re-run" }
if (-not ($cert.EnhancedKeyUsageList | Where-Object { $_.ObjectId -eq $OID_CODESIGN })) { throw "certificate $thumb is not a code-signing certificate" }
if ($TestCertificate -and $cert.Subject -ne $cert.Issuer) { throw '-TestCertificate needs a self-signed test certificate' }
$days = [math]::Floor(($cert.NotAfter - (Get-Date)).TotalDays)
if ($days -lt 14) { throw "certificate $thumb expires in $days day(s) ($($cert.NotAfter.ToString('yyyy-MM-dd'))): refused under 14 days, renew it" }
if ($days -lt 60) { Write-Warning "certificate $thumb expires in $days day(s) ($($cert.NotAfter.ToString('yyyy-MM-dd'))): renew it soon" }
if ($cfg.validTo -and $cert.NotAfter.ToString('yyyy-MM-dd') -ne [string]$cfg.validTo) {
  Write-Warning "certificate valid to $($cert.NotAfter.ToString('yyyy-MM-dd')), signing.json says $($cfg.validTo)"
}
Say "certificate $thumb present with its private key, $days day(s) left"

# ------------------------------------------------------------------ selection
$work = @()        # [pscustomobject]@{ Path; Rel }
$root = ''
if ($One) {
  $full = Get-Full $One
  if (-not (Test-Path $full -PathType Leaf)) { throw "no file: $One" }
  if (Test-Inside $full $repo) { throw "refused: $full is inside the repository (sign a copy)" }
  if (-not (Test-Pe $full)) { throw "not a PE file: $full" }
  $e = Get-Embedded $full
  if ($e.Signed -and $e.Thumbprint -ne $thumb) { throw "refused: $(Split-Path $full -Leaf) already carries another signature (signer $($e.Thumbprint))" }
  $done = $false
  if ($e.Signed -and $e.Tsa -ne '-') { $t = Get-Trusted @($full) @{ $full = $e }; $done = [bool]$t[$full] }
  if ($done) { Say "$(Split-Path $full -Leaf): already signed by $thumb with a timestamp, skipped"; exit 0 }
  $work = @([pscustomobject]@{ Path = $full; Rel = (Split-Path $full -Leaf) })
} else {
  if (-not (Test-Path $Dir -PathType Container)) { throw "no folder: $Dir" }
  $root = (Get-Full $Dir).TrimEnd('\')
  if ((Test-Inside $root $repo) -or ($root -ieq $repo)) { throw "refused: $root is inside the repository (sign a copy of the stage)" }
  # the folder and each parent up to the drive: no link / junction (it could lead into the repository or elsewhere)
  $up = Get-Item -LiteralPath $root -Force
  while ($up) {
    if ($up.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "refused: $($up.FullName) is a link or junction (give the real folder of the stage copy)" }
    $up = $up.Parent
  }
  # the reference stage (the CI artifact, with files.sha256 / authenticode.txt) is never signed in place
  $ref = @(Get-ChildItem -LiteralPath $root -Recurse -File -Force -EA 0 | Where-Object { $_.Name -in 'files.sha256', 'authenticode.txt' })
  if ($ref.Count) { throw "refused: $root holds $($ref[0].Name) (a reference stage): sign a copy, never the reference" }
  $problems = @()
  $want = @{}
  foreach ($s in $signList) {
    $rel = ([string]$s).Replace('/', '\')
    if (-not $rel -or [IO.Path]::IsPathRooted($rel) -or $rel.Contains(':') -or ($rel.Split('\') -contains '..')) { $problems += "signing.json: '$s' is not a plain relative path"; continue }
    if (-not (Test-Inside (Join-Path $root $rel) $root)) { $problems += "signing.json: '$s' leads outside $root"; continue }
    $want[$rel.ToLowerInvariant()] = $rel
  }
  $inv = @(Get-Inventory $root)
  $seen = @{}
  $already = 0
  foreach ($i in $inv) {
    $key = $i.Rel.ToLowerInvariant()
    $listed = $want.ContainsKey($key)
    if ($listed) { $seen[$key] = $true }
    $ours = $i.E.Signed -and $i.E.Thumbprint -eq $thumb
    if (-not $i.E.Signed) {
      if ($listed) { $work += [pscustomobject]@{ Path = $i.Path; Rel = $i.Rel } } else { $problems += "$($i.Rel): no embedded signature and not in the signing.json list" }
    } elseif ($ours) {
      if (-not $listed) { $problems += "$($i.Rel): signed by $thumb but not in the signing.json list" }
      elseif ($i.Status -eq 'Valid' -and $i.E.Tsa -ne '-') { $already++ }
      else { $work += [pscustomobject]@{ Path = $i.Path; Rel = $i.Rel } }   # ours without timestamp, or broken: re-sign
    } elseif ($listed) {
      $problems += "$($i.Rel): in the signing.json list but already signed by $(if ($i.E.Microsoft) { 'Microsoft' } else { $i.E.Thumbprint })"
    } elseif (-not ($i.E.Microsoft -and $i.Status -eq 'Valid')) {
      $problems += "$($i.Rel): $($i.Status) signature by $(if ($i.E.Microsoft) { 'Microsoft' } elseif ($i.E.Thumbprint) { $i.E.Thumbprint } else { 'an unreadable signer' }) (every PE file outside the list must carry a Valid Microsoft signature)"
    }
  }
  foreach ($k in $want.Keys) { if (-not $seen[$k]) { $problems += "$($want[$k]): in the signing.json list but not a PE file of $root" } }
  $ms = @($inv | Where-Object { $_.E.Signed -and -not ($_.E.Thumbprint -eq $thumb) -and $_.E.Microsoft -and $_.Status -eq 'Valid' }).Count
  Say "selection: $($inv.Count) PE file(s): $ms Microsoft-signed, $already already signed by us, $($work.Count) to sign"
  if ($problems.Count) {
    foreach ($p in $problems) { Say "  PROBLEM: $p" }
    throw "the files to sign are not exactly the signing.json list ($($problems.Count) problem(s)): nothing was signed"
  }
  foreach ($w in $work) { Say "  to sign: $($w.Rel)" }
}
if ($WhatIf) { Say "WhatIf: $($work.Count) file(s) would be signed$(if ($work.Count -and -not $One) { ' (after a canary)' }); log $Log"; exit 0 }
if (-not $work.Count) { Say 'nothing to sign: every listed file is already signed by us with a timestamp'; exit 0 }

# ------------------------------------------------------------------ quota (ledger outside the repository)
if (-not $Ledger) { throw 'no signature ledger: set PEPITE_SIGN_LEDGER (or pass -Ledger) to the usage CSV kept outside the repository (development/BUILD.md, Signature)' }
if (Test-Inside $Ledger $repo) { throw "the signature ledger must be outside the repository: $Ledger" }
$canaryCount = if ($One) { 0 } else { 1 }
$planned = 2 * ($work.Count + $canaryCount)      # files + canary, and as much again for retries
$fa = @()
if ($Force) { $fa += '--force' }
if ($NewLedger) { $fa += '--create' }
$q = Native { & python @py $usagePy check --ledger $Ledger --planned $planned --limit $limit @fa }
$qrc = $LASTEXITCODE
foreach ($l in $q) { Say $l }
if ($qrc -eq 2) { throw "signature ledger unusable (folder missing, file missing without -NewLedger, read-only or locked): $Ledger" }
if ($qrc) { throw "monthly signature quota: refused (signing_usage.py exit $qrc)" }
$cap = $limit - 100
$script:used = [int]((Native { & python @py $usagePy count --ledger $Ledger }) | Select-Object -Last 1)

function Add-LedgerRow([string]$mode, [string]$rel, [string]$res, [string]$tsa, [int]$n) {
  $lo = Native { & python @py $usagePy append --ledger $Ledger --mode $mode --file $rel --result $res --tsa $tsa --attempt $n }
  if ($LASTEXITCODE) { throw "could not write the signature ledger ${Ledger}: $($lo -join ' ')" }
}

function Get-Digest([string]$p, [string]$what) {
  $o = Native { & python @py $digestPy $what $p }
  if ($LASTEXITCODE) { throw "authenticode_digest.py $what failed for ${p}: $($o -join ' ')" }
  ($o | Select-Object -Last 1).Trim()
}

# Verify one signed file: our thumbprint, a timestamp, the embedded signature verifies, the digest is unchanged.
function Test-Signed([string]$p, [string]$rel, [string]$digestBefore) {
  $e = Get-Embedded $p
  if (-not $e.Signed -or -not $e.Readable) { throw "${rel}: no readable embedded signature after signing" }
  if ($e.Thumbprint -ne $thumb) { throw "${rel}: signed by $($e.Thumbprint), expected $thumb" }
  if ($e.Tsa -eq '-') { throw "${rel}: no timestamp in the signature" }
  $t = Get-Trusted @($p) @{ $p = $e }
  if (-not $t[$p]) { throw "${rel}: the embedded signature does not verify (signtool verify /pa)" }
  $after = Get-Digest $p '--digest'
  $inside = Get-Digest $p '--embedded'
  if ($after -ne $digestBefore -or $inside -ne $digestBefore) { throw "${rel}: Authenticode digest changed by signing (before $digestBefore, after $after, signed $inside)" }
  $e.Tsa
}

$script:attempt = 0
# Sign one file: 3 attempts per timestamp server, in the signing.json order; every attempt goes to the ledger.
function Invoke-Sign([string]$p, [string]$rel, [string]$mode) {
  foreach ($tsa in $tsas) {
    for ($n = 1; $n -le 3; $n++) {
      # the running monthly total must stay under the cap (the check before the run only had an estimate)
      if ($script:used + 1 -gt $cap -and -not $Force) {
        throw "stopped before signing ${rel}: Signatures ce mois would reach $($script:used + 1) > $cap (margin under $limit); -Force to go on"
      }
      $script:attempt++
      Add-LedgerRow $mode $rel 'pending' $tsa $n      # recorded BEFORE the key is used: never an unrecorded signature
      $script:used++
      $out = Native { & $script:signtool sign /sha1 $thumb /fd sha256 /tr $tsa /td sha256 $p }
      $rc = $LASTEXITCODE
      Add-LedgerRow $mode $rel $(if ($rc -eq 0) { 'ok' } else { 'failed' }) $tsa $n
      if ($rc -eq 0) { return $tsa }
      # only signtool's own error lines, the file's path removed (a path may contain "timestamp")
      $errs = @($out | Where-Object { $_ -like 'SignTool Error:*' } | ForEach-Object { $_.Replace($p, '<file>') })
      $err = $errs -join ' '
      Say "  ${rel}: attempt $n with $tsa failed: $err"
      if ($err -notmatch '(?i)time ?stamp') {
        throw "signing $rel failed (not a timestamp error): $err`nSimplySign session closed? Open SimplySign Desktop and connect, then re-run (files already signed are skipped)"
      }
      if ($n -lt 3) { Start-Sleep -Seconds (5 * $n) }
    }
    Say "  timestamp server $tsa failed 3 times, next one"
  }
  throw "signing $rel failed: no timestamp server answered ($($tsas -join ', ')); re-run later (files already signed are skipped)"
}

# ------------------------------------------------------------------ canary
if (-not $One) {
  $small = $work | Sort-Object { (Get-Item $_.Path).Length } | Select-Object -First 1
  $cdir = Join-Path $env:TEMP ("pepite-sign-canary-" + [guid]::NewGuid().ToString('N'))
  New-Item -ItemType Directory $cdir | Out-Null
  try {
    $cname = 'canary-' + (Split-Path $small.Rel -Leaf)
    $cpath = Join-Path $cdir $cname
    Copy-Item $small.Path $cpath
    $d0 = Get-Digest $cpath '--digest'
    $tsa = Invoke-Sign $cpath $cname 'canary'
    $cn = Test-Signed $cpath $cname $d0
    Say "canary: $cname signed and timestamped ($tsa, $cn), deleted"
  } finally { Remove-Item $cdir -Recurse -Force -EA 0 }
}

# ------------------------------------------------------------------ sign + verify
$signedCount = 0
foreach ($w in $work) {
  $sha0 = (Get-FileHash $w.Path -Algorithm SHA256).Hash.ToLowerInvariant()
  $d0 = Get-Digest $w.Path '--digest'
  $tsa = Invoke-Sign $w.Path $w.Rel $(if ($One) { 'one' } else { 'dir' })
  $cn = Test-Signed $w.Path $w.Rel $d0
  $sha1 = (Get-FileHash $w.Path -Algorithm SHA256).Hash.ToLowerInvariant()
  $signedCount++
  Say ("  signed {0}: tsa {1} ({2}); sha256 {3} -> {4}; authenticode {5}" -f $w.Rel, $tsa, $cn, $sha0, $sha1, $d0)
}

# ------------------------------------------------------------------ final check (-Dir): the whole folder again
if (-not $One) {
  $bad = @()
  foreach ($i in Get-Inventory $root) {
    $ours = $i.E.Signed -and $i.E.Thumbprint -eq $thumb
    if ($want.ContainsKey($i.Rel.ToLowerInvariant())) {
      if (-not ($ours -and $i.Status -eq 'Valid' -and $i.E.Tsa -ne '-')) { $bad += $i.Rel }
    } elseif (-not ($i.E.Microsoft -and $i.Status -eq 'Valid')) { $bad += $i.Rel }
  }
  if ($bad.Count) { throw "final check failed for: $($bad -join ', ')" }
  Say "final check: every listed file Valid under $thumb with a timestamp, every other PE file Valid Microsoft"
}
$total = (Native { & python @py $usagePy count --ledger $Ledger }) | Select-Object -Last 1
Say "done: $signedCount file(s) signed, $script:attempt signing call(s) this run; Signatures ce mois : $total / $limit; log $Log"
