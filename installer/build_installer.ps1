<#
.SYNOPSIS
  Build the Pepite installer (plan 12 step 5): one command, from a clean checkout with the pinned data in
  src\Data.Build\out\.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File installer\build_installer.ps1 -Version 0.12.0 [-Private] [-VerifyReproducible]

.DESCRIPTION
  -WorkDir <work> (or $env:PEPITE_WORK): the bulk-data folder outside the repository. Outputs:
    <work>\build\stage-<ver>[-test]\         the publish folder the installer packs (PDBs removed)
    <work>\release-<ver>\                    Pepite-<ver>[-test]-installation.exe, SHA256SUMS[-test].txt,
                                             files[-test].sha256, authenticode[-test].txt, size-report[-test].md,
                                             symbols-<ver>[-test].zip,
                                             LISEZ-MOI[-test].txt, DEPLOIEMENT.txt, exemple-etablissement.json,
                                             BUILD-INFO[-test].txt, signatures[-test].txt,
                                             espeak-ng-<commit>.tar.gz (the GPL-3 source offer)
    Every file is at the top of the folder (plan 13: the release assets are flat), and SHA256SUMS names them without
    a sub-path, so "sha256sum -c SHA256SUMS.txt" works in a folder of downloaded assets.
  Steps, one heavy job at a time (the lab disk deadlocks under parallel writes; the test VM must be off):
    preconditions -> dotnet publish (+ ProductName / ProductVersion check) -> voice packs (D28) -> LISEZ-MOI ->
    release lint -> PDBs to symbols zip -> files.sha256 -> ISCC -> SHA256SUMS -> size report ->
    espeak-ng source archive -> [-VerifyReproducible]
  -Private: a private test build (suffix -test): keeps the "public": false voice packs.
  -AllowDirty: build from a working tree with uncommitted changes (recorded in BUILD-INFO.txt; never for a release).
  -EspeakSrc: the espeak-ng git clone of build_espeak.ps1 (default <PREDICT_BUILD_DIR or work\build>\espeak\src).
  -OldRelease: the publish folder the size report compares with (default <work>\publish-0.9.0); -OldRelease '' (or
   'none') = no comparison (plan 13: the CI build).
  -Forbidden: the release-lint word list, kept OUTSIDE the repository (default <work>\release-config\release-lint-forbidden.txt).
  -NoForbiddenList (plan 13: the CI build, where the list is not available): skips only the forbidden-word pass of the
   release lint (release_lint.py --no-forbidden; the other checks run) and records it in BUILD-INFO.txt. Such a build is
   published only after the owner's local rebuild from the same tag passes the full lint.
  -EspeakSourceArchive: the espeak-ng-<commit>.tar.gz of the data release (fetch_data_release.py) instead of a git archive
   of the -EspeakSrc clone.
  BUILD-INFO.txt records the commit, SDK, Python, Inno Setup, the VC++ runtime versions, the forbidden-term pass and, on
  GitHub Actions, the runner image and the run URL; signatures.txt lists the Authenticode status of every PE file of the
  stage and of the installer; authenticode.txt (plan certum-signing) the Authenticode digest of every PE file of the
  stage (authenticode_digest.py --list), which signing does not change.
  -SignedRelease (plan certum-signing; the CI build of a release that will be signed): LISEZ-MOI gets the signed wording
   ({SIGNATURE}, {SIGNATURE_INSTALLER} = installer\notes\signature-signee*.txt instead of signature-non-signee*.txt;
   {SIGNATURE_AVANT} = notes\signature-signee-avant.txt, the signature check before the double-click, else empty;
   {ATTESTATION} = notes\attestation-signee.txt: the attestation covers files.sha256 / authenticode.txt, not the installer).
   LISEZ-MOI is installed, so this is decided when the stage is built, identically in CI and locally.

  Signed package on the maintainer's PC (plan certum-signing, development\BUILD.md section 2d): no build, the CI's
  unsigned stage is signed and packed:
    build_installer.ps1 -Version <v> -WorkDir <work> -Sign -FromStage <CI stage-<v>> -ReferenceDir <CI release assets>
                        [-CiRunUrl <url>] [-SignConfig <json> -TestCertificate] [-Ledger <csv>] [-NoAttestationCheck]
  -ReferenceDir holds the CI's files.sha256, authenticode.txt, BUILD-INFO.txt (a GitHub Actions build), SHA256SUMS.txt,
  symbols-<v>.zip, the espeak-ng source archive (and size-report.md when present). The checkout must be at the CI's
  commit. A finished package in release-<v>-signed is not overwritten without -Force. Steps:
    gh attestation verify of the CI's files.sha256 and authenticode.txt (repository pepite-labs/pepite, workflow app.yml,
    ref refs/tags/v<v>, GitHub-hosted runner; needs the gh CLI, logged in) ->
    the CI stage = files.sha256 (path set, no empty folder) and authenticode.txt -> LISEZ-MOI has the signed wording ->
    FULL release lint (forbidden list) on the unsigned CI stage -> copy to <work>\build\stage-<v>-signed (or resume the
    copy of an interrupted run when it is still the CI stage) -> sign_local.ps1 -Dir
    -> authenticode_digest.py --check (digests unchanged) -> files-signed.sha256 (only the signing.json files differ) ->
    ISCC /DSIGN /Spepite=<sign_local.ps1 -One $f> (Setup, uninstaller, Setup's temporary self-copies) -> signatures.txt
    + release_lint --signatures (every signing.json file and the installer ours, timestamped) -> CI assets carried
    over (checked against the CI's SHA256SUMS.txt when present) -> BUILD-INFO.txt (the CI's, installer and
    forbidden-term pass lines replaced) -> SHA256SUMS.txt. Outputs in <work>\release-<v>-signed\, logs in <work>\build\sign-<v>-logs\.
  -SignConfig / -TestCertificate / -Ledger are passed to sign_local.ps1 (-Config / -TestCertificate / -Ledger; the
   ledger defaults to PEPITE_SIGN_LEDGER): a test run uses a throwaway certificate and a separate ledger. Only with
   -TestCertificate: a local (non GitHub Actions) reference build and a missing SHA256SUMS.txt are accepted, and the
   attestation check is skipped. -NoAttestationCheck skips it for a rehearsal from a manual CI run (no tag, no release
   job, so no attestation; refused when the CI BUILD-INFO.txt has no "ref" line or a refs/tags/ one): BUILD-INFO.txt
   then says "NOT checked (rehearsal: not a release)", which release_notes.py --signed refuses.
  ASCII only (Windows PowerShell 5.1).
#>
param(
  [Parameter(Mandatory)][string]$Version,
  [switch]$Private,
  [switch]$VerifyReproducible,
  [switch]$AllowDirty,
  [string]$WorkDir = $env:PEPITE_WORK,
  [string]$EspeakSrc = '',
  [string]$OldRelease = '',
  [string]$Forbidden = '',
  [switch]$NoForbiddenList,
  [string]$EspeakSourceArchive = '',
  [switch]$SignedRelease,
  [switch]$Sign,
  [string]$FromStage = '',
  [string]$ReferenceDir = '',
  [string]$CiRunUrl = '',
  [string]$SignConfig = '',
  [string]$Ledger = '',
  [switch]$TestCertificate,
  [switch]$NoAttestationCheck,
  [switch]$Force
)
$ErrorActionPreference = 'Stop'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
if (-not $WorkDir) { throw 'give -WorkDir <work> (or set PEPITE_WORK): the bulk-data folder outside the repository' }
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "version ${Version}: expected x.y.z" }
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path      # the repository root
$src = Join-Path $repo 'src'
$out = Join-Path $src 'Data.Build\out'
$suffix = if ($Private) { '-test' } else { '' }
$stage = Join-Path $WorkDir "build\stage-$Version$suffix"
$rel = Join-Path $WorkDir "release-$Version"
# -OldRelease '' (or 'none'; "''" when an empty argument reaches -File literally) = no size comparison
$compareOld = -not ($PSBoundParameters.ContainsKey('OldRelease') -and ($OldRelease -in @('', 'none', "''", '""')))
if ($compareOld -and -not $OldRelease) { $OldRelease = Join-Path $WorkDir 'publish-0.9.0' }
if (-not $Forbidden) { $Forbidden = Join-Path $WorkDir 'release-config\release-lint-forbidden.txt' }
if (-not $EspeakSrc) {
  $b = if ($env:PREDICT_BUILD_DIR) { $env:PREDICT_BUILD_DIR } else { Join-Path $WorkDir 'build' }
  $EspeakSrc = Join-Path $b 'espeak\src'
}
# -Sign (the signed package on the maintainer's PC) is a mode of its own: no build, the CI's stage is signed and packed
$signParams = @('FromStage', 'ReferenceDir', 'CiRunUrl', 'SignConfig', 'Ledger', 'TestCertificate', 'NoAttestationCheck', 'Force') | Where-Object { $PSBoundParameters.ContainsKey($_) }
if ($Sign) {
  if (-not $FromStage -or -not $ReferenceDir) { throw '-Sign needs -FromStage <CI stage folder> and -ReferenceDir <folder of the CI release assets>' }
  $bad = @('Private', 'VerifyReproducible', 'NoForbiddenList', 'SignedRelease', 'EspeakSrc', 'EspeakSourceArchive', 'OldRelease') |
    Where-Object { $PSBoundParameters.ContainsKey($_) }
  if ($bad) { throw "-Sign packs the CI's stage as it is: -$($bad -join ', -') do not apply (the forbidden-term lint is mandatory here)" }
} elseif ($signParams) {
  throw "-$($signParams -join ', -') belong to the signed package (-Sign)"
}
$utf8 = New-Object Text.UTF8Encoding $false
function Step([string]$m) { Write-Host ("== {0} {1}" -f (Get-Date -Format 'HH:mm:ss'), $m) }
function Sha([string]$p) { (Get-FileHash $p -Algorithm SHA256).Hash.ToLowerInvariant() }
# BEGIN ConvertTo-SignedBuildInfo (extracted and run by installer/tests/test_build_installer_info.py)
# -Sign: the CI's BUILD-INFO lines for the signed package. The CI's "forbidden-term pass ... SKIPPED" line is replaced
# by the local result (the full lint ran on the unsigned CI stage before signing): next to it, the old line read as a
# contradiction (rehearsal 2026-12-06). The CI's unsigned "installer <sha>" line is dropped (the signed one follows).
function ConvertTo-SignedBuildInfo([string[]]$ciLines) {
  $done = 'forbidden-term pass of the release lint: done on the maintainer''s PC, on the unsigned CI stage before signing (list kept outside the repository); skipped by the CI build (-NoForbiddenList)'
  $out = New-Object Collections.Generic.List[string]
  $seen = $false
  foreach ($l in $ciLines) {
    if ($l -match '^installer [0-9a-f]{64}$') { continue }
    if ($l -like 'forbidden-term pass of the release lint:*') { if (-not $seen) { $out.Add($done); $seen = $true }; continue }
    $out.Add($l)
  }
  if (-not $seen) { $out.Add($done) }       # a CI record without the line (older format): the result is still recorded
  $out.ToArray()                            # enumerated: callers collect it with @()
}
# END ConvertTo-SignedBuildInfo

# ---------------------------------------------------------------- 1. preconditions
Step 'preconditions'
# MSBuild reads every environment variable as a property (names are case-insensitive): a VERSION variable becomes the
# Version of each project without its own (Predict.Core got 0.10.1 in the 0.10.1 CI build, 1.0.0 locally), so the
# binaries would differ from a clean rebuild. Refuse rather than build different bytes.
$leak = @(@('Version', 'VersionPrefix', 'VersionSuffix', 'AssemblyVersion', 'FileVersion', 'InformationalVersion',
          'PackageVersion') | Where-Object { Test-Path "Env:$_" })
if ($leak) { throw "environment variable(s) $($leak -join ', ') set: MSBuild would take them as project properties (the binaries would differ from a clean build); remove them for this session (Remove-Item Env:$($leak[0])), the version comes from -Version" }
# A native command with its stderr merged: under 'Stop', Windows PowerShell 5.1 turns the first stderr line into a
# terminating NativeCommandError, so run it with 'Continue' and read $LASTEXITCODE instead (lines as plain strings).
function Native([scriptblock]$cmd) {
  $old = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
  try { & $cmd 2>&1 | ForEach-Object { "$_" } } finally { $ErrorActionPreference = $old }
}
# git must work: a failing "git status" (not a repository, git missing, "dubious ownership") must not read as clean
if (-not (Get-Command git -ErrorAction SilentlyContinue)) { throw 'git not found on PATH' }
# stdout only for the status (a warning on stderr must never read as a changed file); stderr only for the error message
$gitOut = @(); $gitErr = @()
$old = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
try {
  & git -C $repo status --porcelain -- . 2>&1 | ForEach-Object {
    if ($_ -is [System.Management.Automation.ErrorRecord]) { $gitErr += "$_" } else { $gitOut += "$_" }
  }
} finally { $ErrorActionPreference = $old }
if ($LASTEXITCODE) { throw "git status failed ($LASTEXITCODE) in ${repo}:`n$($gitErr -join "`n")" }
$status = $gitOut -join "`n"
$dirty = [bool]$status
if ($dirty -and -not $AllowDirty) { throw "the working tree has uncommitted changes (git status): commit first, or pass -AllowDirty for a test build`n$status" }
$commit = (& git -C $repo rev-parse HEAD)
if ($LASTEXITCODE -or -not $commit) { throw "git rev-parse HEAD failed ($LASTEXITCODE)" }
$commit = $commit.Trim()
$commitDate = [DateTimeOffset]::Parse((& git -C $repo log -1 --format=%cI HEAD).Trim()).UtcDateTime
$touchDate = $commitDate.ToString('yyyy-MM-dd'); $touchTime = $commitDate.ToString('HH:mm:ss')
# a build needs the SDK and the pinned data; the signed package (-Sign) builds nothing
if (-not $Sign) {
  # the SDK must start and be exactly the global.json one (rollForward: disable): say how to fix it, not a null error
  $wantSdk = (Get-Content (Join-Path $repo 'global.json') -Raw | ConvertFrom-Json).sdk.version
  if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw "dotnet not found on PATH: install the .NET SDK $wantSdk (global.json), or put a portable SDK folder first in PATH for this session (`$env:PATH = '<sdk folder>;' + `$env:PATH)"
  }
  $sdkOut = (Native { dotnet --version }) -join ' '
  $sdkRc = $LASTEXITCODE
  if ($sdkRc -or $sdkOut.Trim() -ne $wantSdk) {
    $found = (Native { dotnet --list-sdks }) -join '; '
    throw "the .NET SDK does not start as global.json asks (SDK $wantSdk, rollForward disable): dotnet --version gave exit code ${sdkRc}: $($sdkOut.Trim())`nSDKs of the dotnet on PATH ($((Get-Command dotnet).Source)): $found`nput the folder of SDK $wantSdk first in PATH for this session"
  }
  $sdk = $sdkOut.Trim()
  foreach ($f in @('prediction.sqlite', 'prediction-SOURCES.txt', 'spelling.sqlite', 'spelling\SOURCE.txt', 'spelling\MPL-2.0.txt',
                   'grammar.sqlite', 'grammar\SOURCE.txt', 'grammar\MPL-2.0.txt', 'pictos.sqlite', 'ARASAAC-LICENCE.txt',
                   'noms-pack\noms\noms.json', 'noms-pack\noms\LICENCE.txt', 'fonts', 'espeak\libespeak-ng.dll', 'espeak\COPYING',
                   'espeak\SOURCE.txt', 'vcruntime\vcruntime140.dll', 'vcruntime\SOURCE.txt', 'voices\siwis\voice.json')) {
    if (-not (Test-Path (Join-Path $out $f))) { throw "missing pinned data: src\Data.Build\out\$f (fetch_data_release.py: development\BUILD.md section 0)" }
  }
  # 0.11.0 (plan offensive-words): the « mots exclus » are built from the committed list, not fetched; without them the app
  # would offer every word (release_lint.py also fails the stage)
  foreach ($f in @('exclusions\fr.txt', 'exclusions\SOURCE.txt')) {
    if (-not (Test-Path (Join-Path $out $f))) { throw "missing src\Data.Build\out\$f (build_exclusions.py ship: development\BUILD.md section 1b4)" }
  }
}
if ($Private -and -not (Test-Path (Join-Path $out 'voices\pierre\voice.json'))) { Write-Warning 'private build without voices\pierre' }
if (-not $NoForbiddenList -and -not (Test-Path $Forbidden)) { throw "release-lint word list not found: $Forbidden (kept outside the repository; -NoForbiddenList for a CI build)" }
if ($EspeakSourceArchive -and -not (Test-Path $EspeakSourceArchive)) { throw "espeak-ng source archive not found: $EspeakSourceArchive" }
# the lab's test VM, when there is one, must be off (no-op elsewhere)
$vm = $null
try { $vm = Get-VM -Name 'predict-test-win11' -ErrorAction SilentlyContinue } catch { }
if ($vm -and $vm.State -eq 'Running') { throw 'the test VM is running: stop it first (one heavy job at a time on the lab disk)' }
$iscc = (& powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'fetch_innosetup.ps1') -WorkDir $WorkDir | Select-Object -Last 1)
if (-not (Test-Path $iscc)) { throw "ISCC.exe not available ($iscc)" }
if (-not $Sign) {
  $dbHash = Sha (Join-Path $out 'prediction.sqlite')
  Write-Host "commit $commit ($touchDate $touchTime UTC)$(if ($dirty) { ' + uncommitted changes' }), SDK $sdk, prediction.sqlite $dbHash"
} else {
  Write-Host "commit $commit ($touchDate $touchTime UTC)$(if ($dirty) { ' + uncommitted changes' }), signed package of the CI stage $FromStage"
}

function Build-Stage([string]$stageDir) {
  # ---------------------------------------------------------------- 2. publish
  Step "dotnet publish -> $stageDir"
  if (Test-Path $stageDir) { Remove-Item $stageDir -Recurse -Force }
  # PathMap: no local build path inside the binaries (the PDB path of the debug directory, CallerFilePath)
  # a full rebuild (Predict.Core included): an up-to-date check ignores a changed PathMap
  $pm = "-p:PathMap=$src\=/_/src/"
  & dotnet build (Join-Path $src 'Predict.Keyboard') -c Release -r win-x64 --self-contained true --no-incremental $pm -p:Deterministic=true -nologo -v:minimal | Out-Host
  if ($LASTEXITCODE) { throw "dotnet build failed ($LASTEXITCODE)" }
  & dotnet publish (Join-Path $src 'Predict.Keyboard') -c Release -r win-x64 --self-contained true --no-build -o $stageDir $pm -nologo -v:minimal | Out-Host
  if ($LASTEXITCODE) { throw "dotnet publish failed ($LASTEXITCODE)" }
  # plan certum-signing: our own binaries must say Product "Pepite" (e acute) and ProductVersion = -Version, both from
  # src\Directory.Build.props; a signed file with another name or version would contradict the release it ships in
  $product = "P$([char]0xE9)pite"
  foreach ($f in @('Pepite.exe', 'Pepite.dll', 'Predict.Core.dll')) {
    $p = Join-Path $stageDir $f
    if (-not (Test-Path $p)) { throw "$f missing from the stage $stageDir" }
    $vi = [Diagnostics.FileVersionInfo]::GetVersionInfo($p)
    if ($vi.ProductName -ne $product -or $vi.ProductVersion -ne $Version) {
      throw "${f}: ProductName '$($vi.ProductName)' / ProductVersion '$($vi.ProductVersion)', expected '$product' / '$Version': -Version must equal the Version of src\Directory.Build.props (and that file must set Product)"
    }
  }
  Write-Host "  Pepite.exe, Pepite.dll, Predict.Core.dll: ProductVersion $Version"
  # ---------------------------------------------------------------- 3. voice packs (D28)
  Step 'voice packs'
  foreach ($card in Get-ChildItem (Join-Path $stageDir 'voices') -Filter voice.json -Recurse -EA 0) {
    $j = Get-Content $card.FullName -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($j.public -eq $false -and -not $Private) { Remove-Item $card.Directory.FullName -Recurse -Force; Write-Host "  removed $($card.Directory.Name) (`"public`": false)" }
  }
  if (-not $Private) {
    foreach ($card in Get-ChildItem (Join-Path $stageDir 'voices') -Filter voice.json -Recurse -EA 0) {
      if ((Get-Content $card.FullName -Raw -Encoding UTF8 | ConvertFrom-Json).public -eq $false) { throw "non-public voice pack left: $($card.Directory.Name)" }
    }
  }
  # ---------------------------------------------------------------- 4. LISEZ-MOI from the template
  Step 'LISEZ-MOI'
  $t = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'LISEZ-MOI.txt.in'), [Text.Encoding]::UTF8)
  $notes = [IO.File]::ReadAllText((Join-Path $PSScriptRoot "notes\$Version.txt"), [Text.Encoding]::UTF8).TrimEnd()
  $pierre = ''
  if (Test-Path (Join-Path $stageDir 'voices\pierre')) {   # D28 changed 2026-11-16: public and private builds
    $pierre = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'notes\credit-pierre.txt'), [Text.Encoding]::UTF8).TrimEnd() + "`n"
  }
  $prive = if ($Private) { ' - VERSION DE TEST PRIVEE' } else { ' - VERSION DE TEST' }
  $prive = $prive.Replace('PRIVEE', 'PRIV' + [char]0xC9 + 'E')
  # the gh attestation check (installer\notes\attestation.txt): public builds only, a -Private build has no attestation;
  # a signed release attests the CI's lists, not the installer signed on the maintainer's PC (attestation-signee.txt)
  $att = ''
  $attFile = if ($SignedRelease) { 'notes\attestation-signee.txt' } else { 'notes\attestation.txt' }
  if (-not $Private) { $att = [IO.File]::ReadAllText((Join-Path $PSScriptRoot $attFile), [Text.Encoding]::UTF8).TrimEnd() + "`n" }
  $t = $t.Replace('{ATTESTATION}', $att)
  # plan certum-signing: the signed wording of a release that will be signed (-SignedRelease), else the unsigned one
  $sigKind = if ($SignedRelease) { 'signature-signee' } else { 'signature-non-signee' }
  $t = $t.Replace('{SIGNATURE}', [IO.File]::ReadAllText((Join-Path $PSScriptRoot "notes\$sigKind.txt"), [Text.Encoding]::UTF8).TrimEnd())
  $t = $t.Replace('{SIGNATURE_INSTALLER}', [IO.File]::ReadAllText((Join-Path $PSScriptRoot "notes\$sigKind-installer.txt"), [Text.Encoding]::UTF8).TrimEnd())
  # the signature check (Propriétés -> Signatures numériques) comes before the double-click: signed releases only
  $avant = ''
  if ($SignedRelease) { $avant = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'notes\signature-signee-avant.txt'), [Text.Encoding]::UTF8).TrimEnd() + "`n" }
  $t = $t.Replace('{SIGNATURE_AVANT}', $avant)
  $t = $t.Replace('{VERSION}', $Version).Replace('{SUFFIXE}', $suffix).Replace('{PRIVE}', $prive).Replace('{NOTES}', $notes)
  $t = $t.Replace('{CREDIT_PIERRE}', $pierre)
  # the data release the build fetched (its tag in data-release.lock.json): the link of the LISEZ-MOI credits
  $dataTag = (Get-Content (Join-Path $src 'Data.Build\data-release.lock.json') -Raw | ConvertFrom-Json).tag
  if ($dataTag -notmatch '^data-\d{4}\.\d{2}(\.\d+)?$') { throw "data-release.lock.json: tag '$dataTag' is not data-YYYY.MM[.n]" }
  $t = $t.Replace('{DONNEES}', $dataTag)
  $t = ($t -replace "`r`n", "`n") -replace "`n", "`r`n"
  [IO.File]::WriteAllText((Join-Path $stageDir 'LISEZ-MOI.txt'), $t, $utf8)
  # ---------------------------------------------------------------- 5. release lint
  Step 'release lint'
  Invoke-ReleaseLint $stageDir
}

# the release lint of a stage (also run by -Sign on the CI's unsigned stage, with the forbidden list: never on signed
# files, whose signature names the signer)
function Invoke-ReleaseLint([string]$stageDir) {
  $words = if ($NoForbiddenList) { @('--no-forbidden') } else { @('--forbidden', $Forbidden) }
  $lintArgs = @('-I', (Join-Path $PSScriptRoot 'release_lint.py'), '--stage', $stageDir) + $words + @(
                '--text', (Join-Path $PSScriptRoot 'avant-installation.txt'), '--text', (Join-Path $PSScriptRoot 'DEPLOIEMENT.txt'),
                '--text', (Join-Path $PSScriptRoot "notes\$Version.txt"), '--text', (Join-Path $PSScriptRoot 'pepite.iss'),
                '--text', (Join-Path $PSScriptRoot 'exemple-etablissement.json'))
  if (-not $Private) { $lintArgs += '--public' }
  & python @lintArgs | Out-Host
  if ($LASTEXITCODE) { throw 'release lint failed' }
}

function Write-FileList([string]$stageDir, [string]$listPath) {
  $root = (Resolve-Path $stageDir).Path.TrimEnd('\') + '\'
  $lines = Get-ChildItem $stageDir -Recurse -File | ForEach-Object { $_.FullName.Substring($root.Length) } |
    Sort-Object { $_ } -CaseSensitive | ForEach-Object { "$(Sha (Join-Path $root $_))  $_" }
  [IO.File]::WriteAllText($listPath, (($lines -join "`n") + "`n"), $utf8)
}

function Invoke-Iscc([string]$stageDir, [string]$outDir, [string[]]$signDefs = @(), [string]$logPath = '') {
  Step "ISCC -> $outDir"
  New-Item -ItemType Directory -Force $outDir | Out-Null
  $a = @('/Q', "/DVersion=$Version", "/DStageDir=$stageDir", "/DOutDir=$outDir", "/DTouchDate=$touchDate", "/DTouchTime=$touchTime")
  # -Sign: /DSIGN and the Sign Tool, without /Q so that the log shows every Sign Tool call of the compiler
  if ($signDefs) { $a = @($a | Select-Object -Skip 1) + $signDefs }
  if ($Private) { $a += '/DPrivate' }
  if (Test-Path (Join-Path $stageDir 'voices\pierre\voice.json')) { $a += '/DHasPierre' }   # D28: the pierre component only when staged
  $a += (Join-Path $PSScriptRoot 'pepite.iss')
  if ($logPath) { Native { & $iscc @a } | Tee-Object -FilePath $logPath | Out-Host } else { & $iscc @a | Out-Host }
  if ($LASTEXITCODE) { throw "ISCC failed ($LASTEXITCODE)" }
  Join-Path $outDir "Pepite-$Version$suffix-installation.exe"
}

# ================================================================ -Sign: the signed package (maintainer's PC)
# Plan certum-signing: the CI's unsigned stage, checked against the CI's lists, linted in full, signed in a copy, packed
# with a signed Setup and uninstaller. Nothing is built here; the CI's attested lists stay the reference.
if ($Sign) {
  function Get-Full([string]$p) { [IO.Path]::GetFullPath($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($p)) }
  function Test-InRepo([string]$p) { (Get-Full $p).StartsWith($repo.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase) }
  function Sorted([string[]]$a) { $c = [string[]]@($a); [Array]::Sort($c, [StringComparer]::Ordinal); $c }
  $FromStage = (Resolve-Path -LiteralPath $FromStage).Path.TrimEnd('\')
  $ReferenceDir = (Resolve-Path -LiteralPath $ReferenceDir).Path.TrimEnd('\')
  $refList = Join-Path $ReferenceDir 'files.sha256'
  $refAuth = Join-Path $ReferenceDir 'authenticode.txt'
  $refInfo = Join-Path $ReferenceDir 'BUILD-INFO.txt'
  $refSums = Join-Path $ReferenceDir 'SHA256SUMS.txt'
  $ec = (Get-Content (Join-Path $src 'Data.Build\espeak-ng.lock.json') -Raw | ConvertFrom-Json).espeak.commit
  $carry = @("symbols-$Version.zip", "espeak-ng-$ec.tar.gz")       # CI assets carried over unchanged
  # SHA256SUMS.txt: the CI's checksums of the assets carried over (optional only for a -TestCertificate rehearsal)
  $need = @('files.sha256', 'authenticode.txt', 'BUILD-INFO.txt') + $carry + @(if (-not $TestCertificate) { 'SHA256SUMS.txt' })
  foreach ($f in $need) {
    if (-not (Test-Path -LiteralPath (Join-Path $ReferenceDir $f) -PathType Leaf)) {
      throw "-ReferenceDir ${ReferenceDir}: $f missing (the CI release assets: $($need -join ', '))"
    }
  }
  $signedStage = Join-Path $WorkDir "build\stage-$Version-signed"
  $srel = Join-Path $WorkDir "release-$Version-signed"
  $logs = Join-Path $WorkDir "build\sign-$Version-logs"
  foreach ($d in @($signedStage, $srel, $logs)) { if (Test-InRepo $d) { throw "$d is inside the repository: -WorkDir must be outside it" } }
  if ((Test-InRepo $FromStage) -or (Test-InRepo $ReferenceDir)) { throw '-FromStage and -ReferenceDir must be outside the repository (the downloaded CI artifacts)' }
  foreach ($d in @($signedStage, $srel)) {
    if ($FromStage -ieq (Get-Full $d) -or $ReferenceDir -ieq (Get-Full $d)) { throw "-FromStage / -ReferenceDir must not be ${d}: this run rewrites it" }
  }
  $cfgPath = if ($SignConfig) { Get-Full $SignConfig } else { Join-Path $PSScriptRoot 'signing.json' }
  $cfg = Get-Content $cfgPath -Raw -Encoding UTF8 | ConvertFrom-Json
  $thumb = ([string]$cfg.thumbprint).ToLowerInvariant()
  $signList = @($cfg.sign | ForEach-Object { ([string]$_).Replace('/', '\') })
  $ledgerPath = if ($Ledger) { Get-Full $Ledger } else { $env:PEPITE_SIGN_LEDGER }
  if (-not $ledgerPath) { throw 'no signature ledger: set PEPITE_SIGN_LEDGER or pass -Ledger (development\BUILD.md section 2d)' }
  $cfgArgs = @('-Config', $cfgPath) + @(if ($TestCertificate) { '-TestCertificate' })
  $signLocal = Join-Path $PSScriptRoot 'sign_local.ps1'

  # ---------------------------------------------------------------- S1. the CI build record: same version and commit
  Step 'CI build record'
  $ri = @([IO.File]::ReadAllLines($refInfo, [Text.Encoding]::UTF8))
  if ($ri[0] -ne "Pepite $Version") { throw "${refInfo}: '$($ri[0])', expected 'Pepite $Version' (a public build of -Version)" }
  $cl = @($ri | Where-Object { $_ -match '^commit [0-9a-f]{40}' })
  if ($cl.Count -ne 1 -or $cl[0] -notmatch '^commit ([0-9a-f]{40})(.*)$') { throw "${refInfo}: no single 'commit <sha>' line" }
  $ciCommit = $Matches[1]; $ciDirty = [bool]$Matches[2]
  if ($ciCommit -ne $commit) { throw "the CI built commit $ciCommit, this checkout is at ${commit}: check out the CI's commit (the installer script, its texts and the file dates come from it)" }
  if ($ciDirty -and -not $AllowDirty) { throw 'the CI stage was built from a tree with uncommitted changes: not a release (-AllowDirty for a test only)' }
  if ($ri -notcontains "commit date (TouchDate/TouchTime, UTC) $touchDate $touchTime") { throw "${refInfo}: the commit date is not $touchDate $touchTime" }
  # a release signs what GitHub Actions built and attested (S1b); a local stage is accepted only for a -TestCertificate
  # rehearsal
  $gha = (@($ri | Where-Object { $_ -match '^runner image \S' }).Count -eq 1) -and
         (@($ri | Where-Object { $_ -match '^run https://github\.com/[^/\s]+/[^/\s]+/actions/runs/\d+ ' }).Count -eq 1)
  if (-not $gha -and -not $TestCertificate) { throw "${refInfo}: not a GitHub Actions build (no 'runner image' / 'run https://github.com/.../actions/runs/<id>' lines): only the CI's stage is signed" }
  Write-Host "  CI build of $Version at $ciCommit$(if ($ciDirty) { ' (+ uncommitted changes: test only)' })$(if (-not $gha) { ' (local build: test certificate rehearsal only)' })"
  # a finished signed package is never overwritten silently (-Force to rebuild it)
  $doneExe = Join-Path $srel "Pepite-$Version-installation.exe"
  if ((Test-Path -LiteralPath $doneExe) -and -not $Force) { throw "$doneExe exists: a signed package is already there (move it away, or -Force to rebuild it)" }

  # ---------------------------------------------------------------- S1b. the CI's lists are the attested ones
  # The release job of the tag attests files.sha256 and authenticode.txt (app.yml): the reference of what gets signed
  # must be those very files. Skipped with -TestCertificate (a local reference) or -NoAttestationCheck (a rehearsal from
  # a manual run, which has no release job; recorded in BUILD-INFO.txt as not a release).
  $ghRepo = 'pepite-labs/pepite'
  $attested = -not ($TestCertificate -or $NoAttestationCheck)
  # -NoAttestationCheck: only a CI build that is not from a tag (its "ref" line), i.e. a rehearsal; a tag's build has a
  # release job, so its lists must be checked
  if ($NoAttestationCheck -and -not $TestCertificate) {
    $refLine = @($ri | Where-Object { $_ -match '^ref (\S+)' } | ForEach-Object { $Matches[1] })
    if ($refLine.Count -ne 1) { throw "-NoAttestationCheck: ${refInfo} has no single 'ref <git ref>' line (a CI build of iteration 5 or later): the attestation must be checked" }
    if ($refLine[0] -like 'refs/tags/*') { throw "-NoAttestationCheck: the CI built the tag $($refLine[0]): a release, the attestation must be checked (gh auth login, then run without -NoAttestationCheck)" }
  }
  if ($attested) {
    Step "gh attestation verify: files.sha256 and authenticode.txt ($ghRepo, app.yml, refs/tags/v$Version)"
    if (-not (Get-Command gh -ErrorAction SilentlyContinue)) {
      throw 'the gh CLI (GitHub) is needed to verify the attestation of files.sha256 / authenticode.txt: install it (https://cli.github.com), run gh auth login, then run this command again (-NoAttestationCheck: a rehearsal only)'
    }
    foreach ($f in @($refList, $refAuth)) {
      $o = @(Native { & gh attestation verify $f --repo $ghRepo --signer-workflow "$ghRepo/.github/workflows/app.yml" --source-ref "refs/tags/v$Version" --deny-self-hosted-runners })
      $rc = $LASTEXITCODE
      $o | Where-Object { $_ -and $_ -ne 'System.Management.Automation.RemoteException' } | ForEach-Object { Write-Host "  $_" }   # (an empty stderr line)
      if ($rc) { throw "gh attestation verify $(Split-Path $f -Leaf) failed ($rc): not the attested CI list of v$Version (gh auth login? has the release job of the tag run?); nothing signed" }
    }
  } else {
    Write-Warning "attestation of files.sha256 / authenticode.txt NOT checked ($(if ($TestCertificate) { '-TestCertificate' } else { '-NoAttestationCheck' })): not a release"
  }

  # ---------------------------------------------------------------- S2. the CI stage = the CI lists
  $fs = Join-Path $PSScriptRoot 'files_sha256.py'
  $ad = Join-Path $PSScriptRoot 'authenticode_digest.py'
  Step 'the CI stage = files.sha256 (every file, no other, no empty folder) and authenticode.txt of the CI'
  & python -I $fs --check $refList $FromStage | Out-Host
  if ($LASTEXITCODE) { throw "the CI stage differs from the CI's files.sha256: nothing signed" }
  & python -I $ad --check $refAuth $FromStage | Out-Host
  if ($LASTEXITCODE) { throw "the CI stage differs from the CI's authenticode.txt: nothing signed" }
  # LISEZ-MOI is installed: a signed package needs the signed wording, chosen when the CI built the stage
  $lm = [IO.File]::ReadAllText((Join-Path $FromStage 'LISEZ-MOI.txt'), [Text.Encoding]::UTF8).Replace("`r`n", "`n")
  $sw = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'notes\signature-signee.txt'), [Text.Encoding]::UTF8).TrimEnd().Replace("`r`n", "`n")
  if (-not $lm.Contains($sw)) { throw 'LISEZ-MOI.txt of the CI stage has the unsigned wording: the CI build must run with -SignedRelease' }

  # ---------------------------------------------------------------- S3. full release lint, on the UNSIGNED CI stage
  # (a signature names the signer: the forbidden-term pass never runs on signed files, so it reads -FromStage, never
  # the copy, which may already hold signed files when a run is resumed)
  Step 'release lint (forbidden-term pass included) on the unsigned CI stage'
  Invoke-ReleaseLint $FromStage

  # ---------------------------------------------------------------- S3b. the copy to sign: fresh, or resumed
  # Resumed when a copy from an interrupted run is still the CI's stage: every file not in signing.json identical to
  # files.sha256, the signing.json files present with the CI's Authenticode digests (signed or not); sign_local.ps1
  # then signs only what is left. Anything else: a fresh copy, checked in full.
  $resume = $false
  if (Test-Path -LiteralPath $signedStage) {
    Step "existing copy $signedStage : can it be resumed?"
    $exc = @($signList | ForEach-Object { '--except'; $_ })
    & python -I $fs --check $refList $signedStage @exc | Out-Host
    $okList = -not $LASTEXITCODE
    & python -I $ad --check $refAuth $signedStage | Out-Host
    $resume = $okList -and -not $LASTEXITCODE
    Write-Host "  $(if ($resume) { 'resumed: the copy is still the CI stage (files already signed are kept)' } else { 'not resumable: a fresh copy is made' })"
  }
  foreach ($d in @($(if (-not $resume) { $signedStage }), $srel)) { if ($d -and (Test-Path $d)) { Remove-Item $d -Recurse -Force } }
  New-Item -ItemType Directory -Force $srel, $logs, (Split-Path $signedStage) | Out-Null
  if (-not $resume) {
    Step "copy the CI stage -> $signedStage"
    Copy-Item -LiteralPath $FromStage -Destination $signedStage -Recurse
    & python -I $fs --check $refList $signedStage | Out-Host
    if ($LASTEXITCODE) { throw "the copy differs from the CI's files.sha256: nothing signed" }
  }

  # ---------------------------------------------------------------- S4. sign the copy, digests unchanged
  Step 'sign the stage copy (sign_local.ps1 -Dir)'
  & powershell -NoProfile -ExecutionPolicy Bypass -File $signLocal -Dir $signedStage @cfgArgs -Ledger $ledgerPath -Log (Join-Path $logs 'sign-dir.log') | Out-Host
  if ($LASTEXITCODE) { throw "sign_local.ps1 -Dir failed ($LASTEXITCODE): see $logs\sign-dir.log; run the same command again: the copy is kept and only the files left are signed" }
  Step "Authenticode digests of the signed copy = the CI's authenticode.txt"
  & python -I (Join-Path $PSScriptRoot 'authenticode_digest.py') --check $refAuth $signedStage | Out-Host
  if ($LASTEXITCODE) { throw "the signed copy does not match the CI's authenticode.txt" }

  # ---------------------------------------------------------------- S5. files-signed.sha256: only the listed files changed
  Step 'files-signed.sha256'
  $signedList = Join-Path $srel 'files-signed.sha256'
  Write-FileList $signedStage $signedList
  $changed = @(Native { & python -I (Join-Path $PSScriptRoot 'files_sha256.py') --changed $refList $signedList })
  if ($LASTEXITCODE) { throw "files-signed.sha256 vs files.sha256: $($changed -join '; ')" }
  if (((Sorted $changed) -join '|') -ne ((Sorted $signList) -join '|')) {
    throw "signing changed $($changed -join ', '); expected exactly the signing.json files ($($signList -join ', '))"
  }
  Write-Host "  $($changed.Count) file(s) changed by signing, exactly the signing.json list"

  # ---------------------------------------------------------------- S6. ISCC with the Sign Tool (Setup, uninstaller)
  # Inno Setup runs the Sign Tool for Setup, the uninstaller and Setup's temporary self-copies (SignedUninstaller=yes);
  # $q = a quote, $f = the quoted file to sign, $$ = a dollar sign
  $oneLog = Join-Path $logs 'sign-one.log'
  if (Test-Path $oneLog) { Remove-Item $oneLog -Force }
  function Inno([string]$p) { '$q' + $p.Replace('$', '$$') + '$q' }
  $signCmd = 'powershell.exe -NoProfile -ExecutionPolicy Bypass -File ' + (Inno $signLocal) + ' -One $f -Config ' + (Inno $cfgPath) +
             ' -Ledger ' + (Inno $ledgerPath) + ' -Log ' + (Inno $oneLog) + $(if ($TestCertificate) { ' -TestCertificate' } else { '' })
  $exe = Invoke-Iscc $signedStage $srel @('/DSIGN', "/Spepite=$signCmd") (Join-Path $logs 'iscc.log')
  $byInno = @(Get-Content $oneLog -EA 0 | Where-Object { $_ -match '\d\d:\d\d:\d\d   signed (.+?): tsa ' } | ForEach-Object { $Matches[1] })
  Write-Host "  Sign Tool calls of the compiler that signed a file: $($byInno.Count) ($($byInno -join ', '))"
  if ($byInno.Count -lt 2) { throw "the compiler signed $($byInno.Count) file(s): expected Setup and the uninstaller at least (see $oneLog)" }

  # ---------------------------------------------------------------- S7. signatures.txt + signed-mode lint
  Step 'signatures'
  $sigs = Join-Path $srel 'signatures.txt'
  & powershell -NoProfile -ExecutionPolicy Bypass -File $signLocal -Signatures $sigs -Dir $signedStage -Also $exe @cfgArgs | Out-Host
  if ($LASTEXITCODE) { throw 'signatures.txt failed (sign_local.ps1 -Signatures)' }
  $req = @($signList + @(Split-Path $exe -Leaf) | ForEach-Object { '--require'; $_ })
  & python -I (Join-Path $PSScriptRoot 'release_lint.py') --signatures $sigs --expect-thumbprint $thumb @req | Out-Host
  if ($LASTEXITCODE) { throw 'release lint (signatures) failed' }

  # ---------------------------------------------------------------- S8. the other assets: the CI's, unchanged
  Step 'assets'
  foreach ($f in $carry + @('files.sha256', 'authenticode.txt', 'size-report.md')) {
    $p = Join-Path $ReferenceDir $f
    if (Test-Path -LiteralPath $p) { Copy-Item -LiteralPath $p $srel -Force }
  }
  Copy-Item (Join-Path $signedStage 'LISEZ-MOI.txt') (Join-Path $srel 'LISEZ-MOI.txt') -Force
  Copy-Item (Join-Path $PSScriptRoot 'DEPLOIEMENT.txt'), (Join-Path $PSScriptRoot 'exemple-etablissement.json') $srel -Force
  $same = @($carry + @('files.sha256', 'authenticode.txt', 'LISEZ-MOI.txt', 'DEPLOIEMENT.txt', 'exemple-etablissement.json'))
  if (Test-Path -LiteralPath $refSums) {
    $ci = @{}
    foreach ($l in [IO.File]::ReadAllLines($refSums)) { if ($l -match '^([0-9a-f]{64}) \*(.+)$') { $ci[$Matches[2]] = $Matches[1] } }
    $hit = @($same | Where-Object { $ci.ContainsKey($_) })
    $diff = @($hit | Where-Object { $ci[$_] -ne (Sha (Join-Path $srel $_)) })
    if ($diff) { throw "differ from the CI's SHA256SUMS.txt: $($diff -join ', ')" }
    Write-Host "  $($hit.Count) asset(s) identical to the CI's SHA256SUMS.txt: $($hit -join ', ')"
  } else { Write-Warning "no SHA256SUMS.txt in ${ReferenceDir}: the assets carried over are not cross-checked (test certificate rehearsal only)" }

  # ---------------------------------------------------------------- S9. build record, SHA256SUMS
  Step 'build record'
  $runUrl = $CiRunUrl
  if (-not $runUrl) { $runUrl = @($ri | Where-Object { $_ -match '^run (https://\S+)' } | ForEach-Object { $Matches[1] }) | Select-Object -First 1 }
  if (-not $runUrl) { $runUrl = 'not given' }
  $info = @(ConvertTo-SignedBuildInfo $ri) + @(
    $(if ($attested) { "attestation of files.sha256 and authenticode.txt: verified (gh attestation verify, $ghRepo, app.yml, refs/tags/v$Version)" }
      else { 'attestation of files.sha256 and authenticode.txt: NOT checked (rehearsal: not a release)' }),
    "signed: the $($signList.Count) files of signing.json, Setup and the uninstaller; signer thumbprint $thumb$(if ($TestCertificate) { ' (TEST CERTIFICATE: not a release)' })",
    ("installer {0} {1} signed and packaged on the maintainer's PC {2}{3}; CI run {4}" -f (Sha $exe), [char]0x2014, (Get-Date -Format 'yyyy-MM-dd'),
     $(if ($dirty) { ' (+ uncommitted changes: test only)' } else { '' }), $runUrl))
  $infoPath = Join-Path $srel 'BUILD-INFO.txt'
  [IO.File]::WriteAllText($infoPath, (($info -join "`n") + "`n"), $utf8)
  Step 'SHA256SUMS'
  $assets = @($exe, (Join-Path $srel "symbols-$Version.zip"), (Join-Path $srel 'files.sha256'), $signedList,
              (Join-Path $srel 'authenticode.txt'), (Join-Path $srel 'LISEZ-MOI.txt'), (Join-Path $srel 'DEPLOIEMENT.txt'),
              (Join-Path $srel 'exemple-etablissement.json'), (Join-Path $srel "espeak-ng-$ec.tar.gz"), $infoPath, $sigs)
  $sums = $assets | ForEach-Object { "$(Sha $_) *$(Split-Path $_ -Leaf)" }
  [IO.File]::WriteAllText((Join-Path $srel 'SHA256SUMS.txt'), (($sums -join "`n") + "`n"), $utf8)
  $sums | ForEach-Object { Write-Host "  $_" }
  Step "done: $exe (signed package in $srel; logs in $logs)"
  exit 0
}

Build-Stage $stage
New-Item -ItemType Directory -Force $rel | Out-Null

# ---------------------------------------------------------------- 6. PDBs -> symbols zip (never installed)
Step 'symbols'
$sym = Join-Path $rel "symbols-$Version$suffix.zip"
$pdbs = @(Get-ChildItem $stage -Recurse -File -Filter *.pdb)
if (Test-Path $sym) { Remove-Item $sym -Force }
if ($pdbs.Count) { Compress-Archive -Path ($pdbs | ForEach-Object FullName) -DestinationPath $sym -CompressionLevel Optimal; $pdbs | Remove-Item -Force }
Write-Host "  $($pdbs.Count) PDB(s) -> $(Split-Path $sym -Leaf)"

# ---------------------------------------------------------------- 7. files.sha256 (one line per installed file)
Step 'files.sha256'
$list = Join-Path $rel "files$suffix.sha256"
Write-FileList $stage $list
$installedDb = (Get-Content $list | Where-Object { $_ -match '  prediction\.sqlite$' }) -replace '  .*$', ''
if ($installedDb -ne $dbHash) { throw "prediction.sqlite in the stage ($installedDb) differs from src\Data.Build\out ($dbHash)" }
# plan certum-signing: the Authenticode digest of every PE file of the stage; signing on the maintainer's PC must leave
# each one unchanged (build_installer.ps1 -Sign checks the signed copy against this list)
Step 'authenticode.txt'
& python -I (Join-Path $PSScriptRoot 'authenticode_digest.py') --list $stage --out (Join-Path $rel "authenticode$suffix.txt") | Out-Host
if ($LASTEXITCODE) { throw 'authenticode.txt failed (authenticode_digest.py --list)' }

# ---------------------------------------------------------------- 8. ISCC
$exe = Invoke-Iscc $stage $rel

# ---------------------------------------------------------------- 9. texts next to the installer
Copy-Item (Join-Path $stage 'LISEZ-MOI.txt') (Join-Path $rel "LISEZ-MOI$suffix.txt") -Force
Copy-Item (Join-Path $PSScriptRoot 'DEPLOIEMENT.txt'), (Join-Path $PSScriptRoot 'exemple-etablissement.json') $rel -Force

# ---------------------------------------------------------------- 10. size report
Step 'size report'
$old = if ($compareOld) { @('--old', $OldRelease) } else { @() }
& python -I (Join-Path $src 'Data.Build\size_report.py') --new $stage @old --out (Join-Path $rel "size-report$suffix.md") --installer $exe | Out-Host
if ($LASTEXITCODE) { throw 'size report failed' }

# ---------------------------------------------------------------- 11. espeak-ng source archive (GPL-3 source offer)
Step 'espeak-ng source archive'
$lock = Get-Content (Join-Path $src 'Data.Build\espeak-ng.lock.json') -Raw | ConvertFrom-Json
$ec = $lock.espeak.commit
$tgz = Join-Path $rel "espeak-ng-$ec.tar.gz"
if ($EspeakSourceArchive) {
  if ((Split-Path $EspeakSourceArchive -Leaf) -ne "espeak-ng-$ec.tar.gz") { throw "-EspeakSourceArchive must be espeak-ng-$ec.tar.gz (espeak-ng.lock.json)" }
  Copy-Item $EspeakSourceArchive $tgz -Force
} elseif (-not (Test-Path $tgz)) {
  if (-not (Test-Path (Join-Path $EspeakSrc '.git'))) { throw "espeak-ng clone not found: $EspeakSrc (build_espeak.ps1, or pass -EspeakSrc / -EspeakSourceArchive)" }
  & git -c safe.directory=* -C $EspeakSrc archive --format=tar.gz --prefix="espeak-ng-$ec/" -o $tgz $ec
  if ($LASTEXITCODE) { throw 'git archive failed' }
}

# ---------------------------------------------------------------- 12. signatures, build record, SHA256SUMS
Step 'signatures'
# EMBEDDED Authenticode status of every PE file we ship and of the installer (plan certum-signing, sign_local.ps1
# -Signatures): "<status>  <signer thumbprint | Microsoft | ->  <timestamp CN | ->  <ProductVersion | ->  <path>".
# Never the signer's subject (ours names a person); catalog signatures of the build PC are ignored (Get-AuthenticodeSignature
# reported a host-only driver catalog for e_sqlite3.dll as "Valid").
$sigs = Join-Path $rel "signatures$suffix.txt"
& powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'sign_local.ps1') -Signatures $sigs -Dir $stage -Also $exe | Out-Host
if ($LASTEXITCODE) { throw 'signatures.txt failed (sign_local.ps1 -Signatures)' }
$sigLines = @([IO.File]::ReadAllLines($sigs) | Where-Object { $_ })
$own = @($sigLines | Where-Object { $_ -match '  (Pepite\.(exe|dll)|Predict\.[^\\]*\.dll|Pepite-.*-installation\.exe)$' })
Write-Host "  $($sigLines.Count) PE file(s); ours ($($own.Count)): $(($own | ForEach-Object { $_.Split(' ')[0] } | Group-Object | ForEach-Object { "$($_.Count) $($_.Name)" }) -join ', ')"
Step 'build record'
$vc = @(Get-ChildItem (Join-Path $out 'vcruntime') -Filter *.dll | Sort-Object Name | ForEach-Object { "  $($_.Name) $($_.VersionInfo.FileVersionRaw) $(Sha $_.FullName)" })
$py = (& python --version 2>&1 | Out-String).Trim()
$runner = if ($env:GITHUB_ACTIONS -eq 'true') {
  @("runner image $env:ImageOS $env:ImageVersion ($env:RUNNER_OS $env:RUNNER_ARCH)",
    "run $env:GITHUB_SERVER_URL/$env:GITHUB_REPOSITORY/actions/runs/$env:GITHUB_RUN_ID (attempt $env:GITHUB_RUN_ATTEMPT)",
    "ref $env:GITHUB_REF ($env:GITHUB_EVENT_NAME)")   # -Sign -NoAttestationCheck: only for a build that is not a tag
} else { @('local build (not GitHub Actions)') }
$info = @(
  "Pepite $Version$suffix", "commit $commit$(if ($dirty) { ' (+ uncommitted changes: test build only)' })",
  "commit date (TouchDate/TouchTime, UTC) $touchDate $touchTime", "dotnet SDK $sdk", $py,
  "Inno Setup $((Get-Content (Join-Path $PSScriptRoot 'innosetup.lock.json') -Raw | ConvertFrom-Json).version)") + $runner + @(
  "forbidden-term pass of the release lint: $(if ($NoForbiddenList) { 'SKIPPED (-NoForbiddenList: CI build; the full lint runs on the local rebuild before publishing)' } else { 'done (list kept outside the repository)' })",
  "size report compared with: $(if ($compareOld) { Split-Path $OldRelease -Leaf } else { 'none' })",
  "espeak-ng source archive: $(if ($EspeakSourceArchive) { 'from the data release' } else { 'git archive of the local clone' })") +
  @(if ($SignedRelease) { 'LISEZ-MOI: signed-release wording (-SignedRelease: the installer is signed on the maintainer''s PC)' }) + @(
  'Visual C++ runtime (app-local, stage_vcruntime.ps1):') + $vc + @(
  "prediction.sqlite $dbHash", "installer $(Sha $exe)")
$infoPath = Join-Path $rel "BUILD-INFO$suffix.txt"
[IO.File]::WriteAllText($infoPath, (($info -join "`n") + "`n"), $utf8)
Step 'SHA256SUMS'
$sums = @($exe, $sym, $list, (Join-Path $rel "authenticode$suffix.txt"), (Join-Path $rel "LISEZ-MOI$suffix.txt"), (Join-Path $rel 'DEPLOIEMENT.txt'),
          (Join-Path $rel 'exemple-etablissement.json'), $tgz, $infoPath, $sigs) | Where-Object { Test-Path $_ } |
  ForEach-Object { "$(Sha $_) *$(Split-Path $_ -Leaf)" }
[IO.File]::WriteAllText((Join-Path $rel "SHA256SUMS$suffix.txt"), (($sums -join "`n") + "`n"), $utf8)
$sums | ForEach-Object { Write-Host "  $_" }

# ---------------------------------------------------------------- 13. -VerifyReproducible: a second build, compared
if ($VerifyReproducible) {
  Step 'reproducibility: second build'
  $stage2 = "$stage-repro"; $rel2 = Join-Path $WorkDir "build\release-$Version$suffix-repro"
  Build-Stage $stage2
  Get-ChildItem $stage2 -Recurse -File -Filter *.pdb | Remove-Item -Force
  $list2 = Join-Path $rel2 "files$suffix.sha256"
  New-Item -ItemType Directory -Force $rel2 | Out-Null
  Write-FileList $stage2 $list2
  $exe2 = Invoke-Iscc $stage2 $rel2
  $d = @(Compare-Object (Get-Content $list) (Get-Content $list2))
  $same = (Sha $exe) -eq (Sha $exe2)
  $r = @("files.sha256: $(if ($d.Count) { "DIFFERENT ($($d.Count) lines)" } else { 'identical' })",
         "installer: $(if ($same) { 'byte-identical' } else { "DIFFERENT: $(Sha $exe) vs $(Sha $exe2)" })")
  $r += $d | Select-Object -First 20 | ForEach-Object { "  $($_.SideIndicator) $($_.InputObject)" }
  [IO.File]::WriteAllText((Join-Path $rel "reproducibility$suffix.txt"), (($r -join "`n") + "`n"), $utf8)
  $r | ForEach-Object { Write-Host "  $_" }
  if ($d.Count) { throw 'files.sha256 differs between two builds of the same commit' }
}
Step "done: $exe"
