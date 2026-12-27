<#
.SYNOPSIS
  The gate: one set of checks that every change must pass, in every lane.

.DESCRIPTION
  Compares the merge base of -Base and HEAD with HEAD and runs these checks:
    1 real-work         at least one commit after the merge base
    2 allowed-paths     every changed file is inside -AllowedPaths
    3 weakened-tests    no deleted tests, fewer test attributes or asserts, or new Skip/Ignore
    4 protected-files   no change to protected paths (fail for agent, warn for human)
    5 frozen-contracts  no modified/deleted/renamed frozen contract without -ChangeRequest
    6 secrets           no token-shaped strings or hard-coded passwords in added lines
    7 build-and-tests   every command in testCommands (scripts/gate.config.json) exits 0.
                        Before the first command, a setup check: the variables the tests
                        read are set, and the database answers. If not, the tests do not
                        run and one plain line says what to fix.
  Writes artifacts/gate/<sha>/summary.json and prints a table.
  Exit codes: 0 pass, 1 fail, 2 bad usage.
  Runs under Windows PowerShell 5.1 and PowerShell 7. See scripts/README.md.

.EXAMPLE
  powershell -NoProfile -ExecutionPolicy Bypass -File scripts/gate.ps1 -AllowedPaths src/app/,tests/
#>
[CmdletBinding()]
param(
    [string]$Base,
    [string[]]$AllowedPaths,
    [string]$Actor,
    [string]$ChangeRequest,
    [switch]$SkipTests
)

$ErrorActionPreference = 'Stop'
$Utf8NoBom = New-Object System.Text.UTF8Encoding $false
try { [Console]::OutputEncoding = $Utf8NoBom } catch { }

function Exit-Usage([string]$Message) {
    [Console]::Error.WriteLine("gate: usage error: $Message")
    exit 2
}

# Run a native command. Returns its stdout lines; throws when the exit code is not 0
# (unless -AllowFail). The exit code is left in $script:LastNativeExit.
function Invoke-Native {
    param([string]$File, [string[]]$Arguments, [switch]$AllowFail)
    $old = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $out = & $File @Arguments 2>$null
        $code = $LASTEXITCODE
    } finally {
        $ErrorActionPreference = $old
    }
    $script:LastNativeExit = $code
    if ($code -ne 0 -and -not $AllowFail) {
        throw "'$File $($Arguments -join ' ')' failed with exit code $code"
    }
    return , @($out | ForEach-Object { [string]$_ })
}

# Run one command line through the system shell (cmd.exe on Windows, sh elsewhere), the
# way you would type it in a terminal. Returns stdout and stderr lines together. The exit
# code is left in $script:LastNativeExit.
function Invoke-Shell([string]$Command) {
    $old = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        if ($env:OS -eq 'Windows_NT') { $out = & cmd.exe /d /s /c $Command 2>&1 }
        else { $out = & /bin/sh -c $Command 2>&1 }
        $code = $LASTEXITCODE
    } finally {
        $ErrorActionPreference = $old
    }
    $script:LastNativeExit = $code
    return , @($out | ForEach-Object { [string]$_ })
}

function Invoke-Git([string[]]$Arguments, [switch]$AllowFail) {
    return Invoke-Native -File 'git' -Arguments (@('-c', 'core.quotepath=off') + $Arguments) -AllowFail:$AllowFail
}

# Split values given as "a,b" (powershell -File passes arrays as one string).
function Split-List([string[]]$Values) {
    $result = @()
    foreach ($v in @($Values)) {
        if ($null -eq $v) { continue }
        foreach ($p in ($v -split ',')) {
            $t = $p.Trim()
            if ($t) { $result += $t }
        }
    }
    return , $result
}

# Glob to regex. "dir/" = everything under dir. A plain name = that file or folder.
# "**/" = any number of folders, "**" = anything, "*" = anything in one folder, "?" = one character.
function Convert-GlobToRegex([string]$Glob) {
    $g = $Glob.Trim().Replace('\', '/')
    if ($g.StartsWith('./')) { $g = $g.Substring(2) }
    if ($g.EndsWith('/')) { $g = $g + '**' }
    $hasWildcard = $g.IndexOfAny([char[]]'*?') -ge 0
    $sb = New-Object System.Text.StringBuilder
    $i = 0
    while ($i -lt $g.Length) {
        $c = $g[$i]
        if ($c -eq '*') {
            if ($i + 1 -lt $g.Length -and $g[$i + 1] -eq '*') {
                if ($i + 2 -lt $g.Length -and $g[$i + 2] -eq '/') { [void]$sb.Append('(?:.*/)?'); $i += 3 }
                else { [void]$sb.Append('.*'); $i += 2 }
            } else { [void]$sb.Append('[^/]*'); $i += 1 }
        } elseif ($c -eq '?') { [void]$sb.Append('[^/]'); $i += 1 }
        else { [void]$sb.Append([regex]::Escape([string]$c)); $i += 1 }
    }
    if ($hasWildcard) { return '^' + $sb.ToString() + '$' }
    return '^' + $sb.ToString() + '(?:/.*)?$'
}

function Test-PathMatch([string]$Path, [string[]]$Globs) {
    foreach ($g in @($Globs)) {
        if (-not $g) { continue }
        if ($Path -match (Convert-GlobToRegex $g)) { return $true }
    }
    return $false
}

function New-Check([string]$Name) {
    return [ordered]@{ name = $Name; result = 'pass'; details = @(); findings = @() }
}

# A finding is a problem tied to a path. Exceptions can turn it into a warning.
function Add-Finding($Check, [string]$Path, [string]$Message) {
    $Check.findings += , ([ordered]@{ path = $Path; message = $Message })
}

# ---------------------------------------------------------------- setup
$startedAt = (Get-Date).ToUniversalTime()

$top = Invoke-Git @('rev-parse', '--show-toplevel') -AllowFail
if ($script:LastNativeExit -ne 0 -or -not $top) { Exit-Usage 'not inside a git repository' }
Set-Location -LiteralPath $top[0]

$configPath = 'scripts/gate.config.json'
if (-not (Test-Path -LiteralPath $configPath)) { Exit-Usage "missing $configPath" }
$config = Get-Content -LiteralPath $configPath -Raw -Encoding UTF8 | ConvertFrom-Json

if (-not $Actor) { $Actor = $env:GATE_ACTOR }
if (-not $Actor) { $Actor = 'agent' }
$Actor = $Actor.ToLowerInvariant()
if ($Actor -ne 'agent' -and $Actor -ne 'human') { Exit-Usage "-Actor must be 'agent' or 'human', not '$Actor'" }
if (-not $Base) { $Base = [string]$config.base }

$allowed = Split-List $AllowedPaths
# The test commands, each written the way you would type it in a terminal.
$testCommands = @()
if ($config.PSObject.Properties['testCommands']) {
    $testCommands = @($config.testCommands | ForEach-Object { ([string]$_).Trim() } | Where-Object { $_ })
}
$testPaths = @($config.testPaths)
# The setup check: what the tests need before they can run. See check 7.
$requiredEnv = @()
if ($config.PSObject.Properties['requiredEnv']) {
    $requiredEnv = @($config.requiredEnv | ForEach-Object { ([string]$_).Trim() } | Where-Object { $_ })
}
$postgres = $null
if ($config.PSObject.Properties['services'] -and $config.services -and $config.services.PSObject.Properties['postgres']) {
    $postgres = $config.services.postgres
}
$setupCheck = -not ($config.PSObject.Properties['setupCheck'] -and $config.setupCheck -eq $false)
# The kit's own machinery is always protected, whatever the config says: a config written
# by an older kit, or edited by hand, must not be able to open these to an agent.
$kitProtected = @('.github/**', '.claude/**', 'scripts/gate*', 'scripts/hooks/**', 'scripts/install-hooks.ps1',
    'scripts/gh.ps1', 'scripts/ship.ps1', 'scripts/sync.ps1', 'scripts/github-setup.ps1', 'scripts/kit-manifest.json')
$protectedPaths = @($kitProtected)
if ($config.PSObject.Properties['protectedPaths']) {
    foreach ($p in @($config.protectedPaths)) {
        $t = ([string]$p).Trim()
        if ($t -and $protectedPaths -notcontains $t) { $protectedPaths += $t }
    }
}

$baseNote = $null
$baseSha = Invoke-Git @('rev-parse', '--verify', '--quiet', "$Base^{commit}") -AllowFail
if (($script:LastNativeExit -ne 0 -or -not $baseSha) -and $Base -match '^origin/(.+)$') {
    # A project with no "origin" remote yet (not on GitHub): compare with the local branch.
    $localBase = $Matches[1]
    $remotes = Invoke-Git @('remote') -AllowFail
    if (@($remotes) -notcontains 'origin') {
        $baseSha = Invoke-Git @('rev-parse', '--verify', '--quiet', "refs/heads/$localBase^{commit}") -AllowFail
        if ($script:LastNativeExit -eq 0 -and $baseSha) {
            $baseNote = "there is no 'origin' remote, so '$Base' does not exist; compared with the local branch '$localBase'"
            $Base = $localBase
        }
    } else { $script:LastNativeExit = 1; $baseSha = $null }
}
if ($script:LastNativeExit -ne 0 -or -not $baseSha) { Exit-Usage "base ref '$Base' not found (try: git fetch origin)" }
$baseSha = $baseSha[0]
$head = (Invoke-Git @('rev-parse', 'HEAD'))[0]
$mergeBase = Invoke-Git @('merge-base', $baseSha, $head) -AllowFail
if ($script:LastNativeExit -ne 0 -or -not $mergeBase) { Exit-Usage "no merge base between '$Base' and HEAD" }
$mergeBase = $mergeBase[0]
$branch = (Invoke-Git @('rev-parse', '--abbrev-ref', 'HEAD'))[0]
$treeClean = @(@(Invoke-Git @('status', '--porcelain', '--untracked-files=no')) | Where-Object { $_ }).Count -eq 0

$outDir = Join-Path 'artifacts/gate' $head
New-Item -ItemType Directory -Force -Path $outDir | Out-Null

# Changed files: status, path, and old path for renames.
$changes = @()
foreach ($line in (Invoke-Git @('diff', '--name-status', '-M', '--no-color', $mergeBase, $head))) {
    if (-not $line) { continue }
    $parts = $line -split "`t"
    $status = $parts[0].Substring(0, 1)
    if ($status -eq 'R' -or $status -eq 'C') {
        $changes += , ([ordered]@{ status = $status; path = $parts[2]; oldPath = $parts[1] })
    } else {
        $changes += , ([ordered]@{ status = $status; path = $parts[1]; oldPath = $null })
    }
}
# Every path touched, including the old side of a rename.
$touched = @()
foreach ($c in $changes) {
    $touched += $c.path
    if ($c.oldPath -and $c.status -eq 'R') { $touched += $c.oldPath }
}
$touched = @($touched | Select-Object -Unique)

# Added lines with file and line number, from one unified diff.
function Get-AddedLines([string[]]$Paths) {
    $gitArgs = @('diff', '-U0', '-M', '--no-color', '--no-ext-diff', $mergeBase, $head)
    if ($Paths) { $gitArgs += '--'; $gitArgs += $Paths }
    $result = @()
    $file = $null
    $lineNo = 0
    foreach ($l in (Invoke-Git $gitArgs)) {
        if ($l.StartsWith('+++ ')) {
            if ($l -eq '+++ /dev/null') { $file = $null } else { $file = $l.Substring(6) }
            continue
        }
        if ($l.StartsWith('--- ')) { continue }
        if ($l -match '^@@ -\d+(?:,\d+)? \+(\d+)(?:,\d+)? @@') { $lineNo = [int]$Matches[1]; continue }
        if ($file -and $l.StartsWith('+')) {
            $result += , ([ordered]@{ file = $file; line = $lineNo; text = $l.Substring(1) })
            $lineNo++
        }
    }
    return , $result
}

# ---------------------------------------------------------------- exceptions
$exceptionsApplied = @()
$warnings = @()
if ($baseNote) { $warnings += $baseNote }
$validExceptions = @()
$today = $startedAt.Date
$maxDays = 90
if ($config.PSObject.Properties['maxExceptionDays']) { $maxDays = [int]$config.maxExceptionDays }
$exceptionsPath = [string]$config.exceptionsFile
if ($exceptionsPath -and (Test-Path -LiteralPath $exceptionsPath)) {
    $exData = Get-Content -LiteralPath $exceptionsPath -Raw -Encoding UTF8 | ConvertFrom-Json
    $list = @()
    if ($exData -and $exData.PSObject.Properties['exceptions']) { $list = @($exData.exceptions) }
    foreach ($e in $list) {
        $missing = @()
        foreach ($f in @('check', 'path', 'reason', 'expires', 'addedBy')) {
            if (-not $e.PSObject.Properties[$f] -or -not ([string]$e.$f).Trim()) { $missing += $f }
        }
        $label = "exception (check=$([string]$e.check), path=$([string]$e.path))"
        if ($missing.Count -gt 0) { $warnings += "$label ignored: missing $($missing -join ', ')"; continue }
        $exp = [datetime]::MinValue
        $ok = [datetime]::TryParseExact([string]$e.expires, 'yyyy-MM-dd', [Globalization.CultureInfo]::InvariantCulture, [Globalization.DateTimeStyles]::None, [ref]$exp)
        if (-not $ok) { $warnings += "$label ignored: expires '$($e.expires)' is not YYYY-MM-DD"; continue }
        if ($exp -le $today) { $warnings += "$label ignored: expired on $($e.expires)"; continue }
        if ($exp -gt $today.AddDays($maxDays)) { $warnings += "$label ignored: expires more than $maxDays days ahead"; continue }
        $validExceptions += $e
    }
}

# Turn findings into the check result. Findings covered by a valid exception become warnings.
function Complete-Check($Check, [string]$FailLevel) {
    $remaining = 0
    $excepted = 0
    foreach ($f in @($Check.findings)) {
        $hit = $null
        if ($FailLevel -eq 'fail' -and $f.path) {
            foreach ($e in $validExceptions) {
                if ($e.check -eq $Check.name -and (Test-PathMatch $f.path @([string]$e.path))) { $hit = $e; break }
            }
        }
        if ($hit) {
            $excepted++
            $script:exceptionsApplied += , ([ordered]@{ check = $Check.name; path = $f.path; reason = [string]$hit.reason; expires = [string]$hit.expires; addedBy = [string]$hit.addedBy })
            $Check.details += "excepted: $($f.path): $($f.message) (reason: $($hit.reason), expires $($hit.expires))"
        } else {
            $remaining++
            $Check.details += "$($f.path): $($f.message)"
        }
    }
    if ($remaining -gt 0) { $Check.result = $FailLevel }
    elseif ($excepted -gt 0 -and $Check.result -eq 'pass') { $Check.result = 'warn' }
}

$checks = @()

# ---------------------------------------------------------------- 1 real-work
$c = New-Check 'real-work'
$count = [int](Invoke-Git @('rev-list', '--count', "$mergeBase..$head"))[0]
if ($count -lt 1) { $c.result = 'fail'; $c.details += 'no commits after the merge base' }
else { $c.details += "$count commit(s), $($changes.Count) file(s) changed" }
$checks += $c

# ---------------------------------------------------------------- 2 allowed-paths
$c = New-Check 'allowed-paths'
if ($allowed.Count -eq 0) {
    if ($Actor -eq 'agent') { $c.result = 'fail' } else { $c.result = 'warn' }
    $c.details += 'no -AllowedPaths given'
} else {
    foreach ($p in $touched) {
        if (-not (Test-PathMatch $p $allowed)) { Add-Finding $c $p 'outside the allowed paths' }
    }
    Complete-Check $c 'fail'
    if ($c.result -eq 'pass') { $c.details += "all $($touched.Count) path(s) inside: $($allowed -join ', ')" }
}
$checks += $c

# ---------------------------------------------------------------- 3 weakened-tests
$c = New-Check 'weakened-tests'
# Line patterns for C# (xUnit, MSTest, NUnit), JavaScript/TypeScript, Python, Java and Go.
# "attr" counts test declarations, "assert" counts assertions, "skip" finds new skips.
$attrRegex = '\[\s*(?:[\w\.]+\s*,\s*)*(Fact|Theory|TestMethod|DataTestMethod|DataRow|InlineData|MemberData|ClassData|Test|TestCase|TestCaseSource)\b' +
    '|^\s*(?:async\s+)?def\s+test_\w+|\b(?:it|test)(?:\.each\([^)]*\))?\s*\(|^\s*func\s+Test\w+\s*\(|^\s*@(?:Test|ParameterizedTest)\b'
$assertRegex = '\bAssert\.\w+|\.Should\w*\(|\bVerify\w*\(|\bexpect\(' +
    '|\bself\.assert\w+\(|\bassert\.\w+\(|^\s*assert\b|\bassert(?:Equals|True|False|That|Throws|NotNull|Null)\(|\bt\.(?:Error|Errorf|Fatal|Fatalf)\('
$skipRegex = '\bSkip\s*=|\[\s*(?:[\w\.]+\s*,\s*)*Ignore\b|\bAssert\.(?:Ignore|Inconclusive|Skip\w*)\b|\b(?:test|it|describe)\.(?:skip|todo)\(|\bTest\.Skip' +
    '|\bx(?:it|test|describe)\s*\(|@pytest\.mark\.(?:skip|xfail)|@unittest\.skip|\bpytest\.skip\(|\bt\.Skip\w*\(|@Disabled\b'
$commentedAssertRegex = '^\s*(?://|/\*|\*|#)+.*(?:\bAssert\.\w+|\.Should\w*\(|\bexpect\(|\bself\.assert\w+\(|\bassert\.\w+\()'
$testChanges = @($changes | Where-Object { (Test-PathMatch $_.path $testPaths) -or ($_.oldPath -and (Test-PathMatch $_.oldPath $testPaths)) })
foreach ($tc in $testChanges) {
    if ($tc.status -eq 'D') { Add-Finding $c $tc.path 'test file deleted'; continue }
    $paths = @($tc.path)
    if ($tc.oldPath) { $paths += $tc.oldPath }
    $diff = Invoke-Git (@('diff', '-U0', '-M', '--no-color', '--no-ext-diff', $mergeBase, $head, '--') + $paths)
    $attrAdd = 0; $attrDel = 0; $asAdd = 0; $asDel = 0
    foreach ($l in $diff) {
        if ($l.StartsWith('+++') -or $l.StartsWith('---')) { continue }
        if ($l.StartsWith('+')) {
            $t = $l.Substring(1)
            if ($t -match $commentedAssertRegex) { Add-Finding $c $tc.path "commented-out assertion added: $($t.Trim())"; continue }
            if ($t -match $skipRegex) { Add-Finding $c $tc.path "skip or ignore added: $($t.Trim())" }
            $attrAdd += ([regex]::Matches($t, $attrRegex)).Count
            $asAdd += ([regex]::Matches($t, $assertRegex)).Count
        } elseif ($l.StartsWith('-')) {
            $t = $l.Substring(1)
            if ($t -match $commentedAssertRegex) { continue }
            $attrDel += ([regex]::Matches($t, $attrRegex)).Count
            $asDel += ([regex]::Matches($t, $assertRegex)).Count
        }
    }
    if ($attrDel -gt $attrAdd) { Add-Finding $c $tc.path "loses test attributes (-$attrDel +$attrAdd)" }
    if ($asDel -gt $asAdd) { Add-Finding $c $tc.path "loses assertions (-$asDel +$asAdd)" }
}
Complete-Check $c 'fail'
if ($c.result -eq 'pass') { $c.details += "$($testChanges.Count) test file(s) changed, none weakened" }
$checks += $c

# ---------------------------------------------------------------- 4 protected-files
$c = New-Check 'protected-files'
foreach ($p in $touched) {
    if (Test-PathMatch $p $protectedPaths) { Add-Finding $c $p 'protected path (human-only, rule R4)' }
}
if ($Actor -eq 'agent') { Complete-Check $c 'fail' } else { Complete-Check $c 'warn' }
if ($c.result -eq 'pass') { $c.details += 'no protected path changed' }
$checks += $c

# ---------------------------------------------------------------- 5 frozen-contracts
$c = New-Check 'frozen-contracts'
$frozenFile = [string]$config.frozenContractsFile
# Read the list as it was at the merge base, so a change cannot unfreeze itself.
$frozenText = Invoke-Git @('show', "${mergeBase}:$frozenFile") -AllowFail
if ($script:LastNativeExit -ne 0) {
    if (Test-Path -LiteralPath $frozenFile) { $frozenText = Get-Content -LiteralPath $frozenFile -Encoding UTF8 } else { $frozenText = @() }
}
$frozen = @()
foreach ($l in $frozenText) {
    if ($l -match '^\s*-\s+`([^`]+)`\s*:\s*(.+)$') { $frozen += , ([ordered]@{ glob = $Matches[1]; reason = $Matches[2].Trim() }) }
}
foreach ($ch in $changes) {
    if ($ch.status -eq 'A' -or $ch.status -eq 'C') { continue }
    $p = $ch.path
    if ($ch.status -eq 'R') { $p = $ch.oldPath }
    foreach ($fz in $frozen) {
        if (Test-PathMatch $p @($fz.glob)) {
            $verb = @{ M = 'modified'; D = 'deleted'; R = 'renamed'; T = 'type changed' }[$ch.status]
            if (-not $verb) { $verb = 'changed' }
            Add-Finding $c $p "frozen contract $verb ($($fz.reason))"
            break
        }
    }
}
if ($ChangeRequest -and $c.findings.Count -gt 0) {
    foreach ($f in $c.findings) { $c.details += "$($f.path): $($f.message), change request: $ChangeRequest" }
    $c.findings = @()
    $c.result = 'warn'
} else {
    Complete-Check $c 'fail'
}
if ($c.result -eq 'pass') { $c.details += "$($frozen.Count) frozen pattern(s), none touched" }
$checks += $c

# ---------------------------------------------------------------- 6 secrets
$c = New-Check 'secrets'
$secretRules = @(
    @{ name = 'GitHub token'; re = '\b(?:gh[pousr]_[A-Za-z0-9]{36,}|github_pat_[A-Za-z0-9_]{22,})' },
    @{ name = 'Anthropic key'; re = '\bsk-ant-[A-Za-z0-9_\-]{20,}' },
    @{ name = 'AWS access key'; re = '\b(?:AKIA|ASIA)[0-9A-Z]{16}\b' },
    @{ name = 'Slack token'; re = '\bxox[abposr]-[A-Za-z0-9\-]{10,}|hooks\.slack\.com/services/T[A-Za-z0-9_]+/B[A-Za-z0-9_]+/[A-Za-z0-9_]+' },
    @{ name = 'private key'; re = '-----BEGIN (?:[A-Z]+ )*PRIVATE KEY-----' },
    @{ name = 'hard-coded secret'; re = '(?i)\b(?:password|passwd|pwd|secret|client_?secret|api_?key|access_?token|auth_?token|token)\b["'']?\s*[:=]\s*["'']([^"''\s]{8,})["'']' }
)
$placeholder = '(?i)^\$|^\{|^<|^%|example|placeholder|changeme|dummy|xxxx|your[_-]|\*\*\*'
$scanned = 0
foreach ($a in (Get-AddedLines @())) {
    $scanned++
    foreach ($r in $secretRules) {
        $m = [regex]::Match($a.text, $r.re)
        if (-not $m.Success) { continue }
        if ($r.name -eq 'hard-coded secret' -and $m.Groups[1].Value -match $placeholder) { continue }
        Add-Finding $c "$($a.file):$($a.line)" "looks like a $($r.name) (value not shown)"
        break
    }
}
Complete-Check $c 'fail'
if ($c.result -eq 'pass') { $c.details += "$scanned added line(s) scanned" }
$checks += $c

# ---------------------------------------------------------------- 7 build-and-tests
# The setup check runs first. Without it a missing variable or a stopped database shows
# up as dozens of failing tests. It looks at two things, both from scripts/gate.config.json:
#   - "requiredEnv" and "services.postgres.env": each variable is set in this terminal;
#   - "services.postgres": something answers at the host and port in that variable.
# It only opens a connection and closes it again. "setupCheck": false turns it off.

# Host and port from a PostgreSQL connection string. The string itself is never shown.
# Returns $null when it cannot tell.
function Get-DbEndpoint([string]$Value) {
    $dbHost = $null
    $dbPort = $null
    if ($Value -match '^\s*postgres(?:ql)?://') {
        $m = [regex]::Match($Value, '^\s*postgres(?:ql)?://(?:[^@/?#]*@)?(?<hp>[^/?#]*)(?:/[^?#]*)?(?:\?(?<q>[^#]*))?')
        $first = ($m.Groups['hp'].Value -split ',')[0]
        $hp = [regex]::Match($first, '^(?:\[(?<h>[^\]]+)\]|(?<h>[^:]*))(?::(?<p>\d+))?$')
        if ($hp.Success) { $dbHost = $hp.Groups['h'].Value; $dbPort = $hp.Groups['p'].Value }
        foreach ($pair in ($m.Groups['q'].Value -split '&')) {
            $kv = $pair -split '=', 2
            if ($kv.Count -ne 2) { continue }
            $v = [Uri]::UnescapeDataString($kv[1])
            if ($kv[0] -eq 'host' -and $v) { $dbHost = ($v -split ',')[0] }
            if ($kv[0] -eq 'port' -and $v) { $dbPort = ($v -split ',')[0] }
        }
    } else {
        foreach ($pair in ($Value -split ';')) {
            $kv = $pair -split '=', 2
            if ($kv.Count -ne 2) { continue }
            $k = $kv[0].Trim().ToLowerInvariant()
            $v = $kv[1].Trim()
            if (-not $v) { continue }
            if (@('host', 'server') -contains $k) { $dbHost = ($v -split ',')[0].Trim() }
            if ($k -eq 'port') { $dbPort = $v }
        }
        if ($dbHost -and -not $dbHost.StartsWith('/') -and $dbHost -match '^([^:]+):(\d+)$') {
            $dbHost = $Matches[1]
            if (-not $dbPort) { $dbPort = $Matches[2] }
        }
    }
    if (-not $dbHost) { return $null }
    if (-not $dbPort) { $dbPort = '5432' }
    $n = 0
    if (-not [int]::TryParse([string]$dbPort, [ref]$n) -or $n -lt 1 -or $n -gt 65535) { return $null }
    return [pscustomobject]@{ host = $dbHost; port = $n }
}

# True when something accepts a connection at the address. Tries every address the name
# has (IPv4 and IPv6), two seconds each.
function Test-TcpOpen([string]$HostName, [int]$Port) {
    $addresses = @()
    $ip = $null
    if ([Net.IPAddress]::TryParse($HostName, [ref]$ip)) { $addresses = @($ip) }
    else { try { $addresses = @([Net.Dns]::GetHostAddresses($HostName)) } catch { $addresses = @() } }
    foreach ($a in $addresses) {
        $socket = $null
        try {
            $socket = New-Object System.Net.Sockets.Socket($a.AddressFamily, [Net.Sockets.SocketType]::Stream, [Net.Sockets.ProtocolType]::Tcp)
            $pending = $socket.BeginConnect($a, $Port, $null, $null)
            if ($pending.AsyncWaitHandle.WaitOne(2000) -and $socket.Connected) { return $true }
        } catch { } finally { if ($socket) { $socket.Close() } }
    }
    return $false
}

# Is the Docker engine up? Looks for its pipe (Windows) or socket file, and runs nothing.
function Test-DockerUp {
    if ($env:OS -eq 'Windows_NT') {
        try {
            if (@([IO.Directory]::GetFiles('\\.\pipe\') | Where-Object { $_ -match '(?i)\\(docker_engine|dockerDesktopLinuxEngine)$' }).Count -gt 0) { return $true }
            return $false
        } catch { }
        foreach ($pipe in @('docker_engine', 'dockerDesktopLinuxEngine')) {
            try { if ([IO.File]::Exists("\\.\pipe\$pipe")) { return $true } } catch { }
        }
        return $false
    }
    if ($env:DOCKER_HOST) { return $true }
    foreach ($sock in @('/var/run/docker.sock', (Join-Path $HOME '.docker/run/docker.sock'))) {
        if (Test-Path -LiteralPath $sock) { return $true }
    }
    return $false
}

# The plain lines that say what is missing. Empty when the tests can start.
function Get-SetupProblems {
    $problems = @()
    $names = @($requiredEnv)
    $dbEnv = $null
    if ($postgres -and $postgres.PSObject.Properties['env']) { $dbEnv = ([string]$postgres.env).Trim() }
    if ($dbEnv -and $names -notcontains $dbEnv) { $names += $dbEnv }
    $missing = @($names | Where-Object { -not [Environment]::GetEnvironmentVariable($_) })
    if ($missing.Count -eq 1) {
        $problems += "$($missing[0]) is not set in this terminal (the tests read it): set it, then run the gate again"
    } elseif ($missing.Count -gt 1) {
        $problems += "$($missing -join ', ') are not set in this terminal (the tests read them): set them, then run the gate again"
    }
    if (-not $dbEnv -or $missing -contains $dbEnv) { return , $problems }

    $endpoint = Get-DbEndpoint ([Environment]::GetEnvironmentVariable($dbEnv))
    # A socket folder (the form GitHub machines use) is not checked: scripts/gate-services.sh
    # started that database in the step before and stops the job itself when it cannot.
    if (-not $endpoint -or $endpoint.host.StartsWith('/')) { return , $problems }
    if (Test-TcpOpen $endpoint.host $endpoint.port) { return , $problems }

    $where = "$($endpoint.host):$($endpoint.port)"
    $compose = @('compose.yaml', 'compose.yml', 'docker-compose.yaml', 'docker-compose.yml') | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    if ($compose -and -not (Test-DockerUp)) {
        $problems += "Docker is not running (the database at $where does not answer): start Docker Desktop, then run: docker compose up -d"
    } elseif ($compose) {
        $problems += "The database at $where does not answer (Docker is running, the database is not): run: docker compose up -d"
    } else {
        $problems += "The database at $where does not answer (address from $dbEnv): start it, then run the gate again"
    }
    return , $problems
}

$c = New-Check 'build-and-tests'
$testsRun = $false
$setupProblems = @()
if (-not $SkipTests -and $testCommands.Count -gt 0 -and $setupCheck) { $setupProblems = Get-SetupProblems }
if ($SkipTests) {
    $c.result = 'skipped'
    $c.details += 'skipped with -SkipTests'
} elseif ($testCommands.Count -eq 0) {
    $c.result = 'fail'
    $c.details += 'no test commands configured: add them to "testCommands" in scripts/gate.config.json'
} elseif ($setupProblems.Count -gt 0) {
    $c.result = 'fail'
    foreach ($p in $setupProblems) { $c.details += "setup: $p" }
    $c.details += "tests not run ($($testCommands.Count) command(s)): fix the setup first"
} else {
    $allOk = $true
    $n = 0
    foreach ($cmd in $testCommands) {
        $n++
        $log = Join-Path $outDir "test-$n.log"
        Write-Host "gate: $cmd ..."
        $out = Invoke-Shell $cmd
        $code = $script:LastNativeExit
        [IO.File]::WriteAllText((Join-Path (Get-Location) $log), (($out -join "`n") + "`n"), $Utf8NoBom)
        # A short result line, when the test runner prints one we know.
        $summaryLine = @($out | Where-Object { $_ -match '^\s*(total|succeeded|failed|skipped):' }) -join ' '
        if (-not $summaryLine) { $summaryLine = [string](@($out | Where-Object { $_ -match '^=+ .*\b(passed|failed|error)\b.* =+$|^# (tests|pass|fail) \d+|^Tests:\s|^(ok|FAIL)\s+\S+\s+[\d\.]+s' }) | Select-Object -Last 3) }
        $summaryLine = ($summaryLine -replace '\s+', ' ').Trim()
        if ($code -eq 0) { $c.details += "${cmd}: passed $summaryLine (log: $log)" }
        else { $allOk = $false; $c.details += "${cmd}: FAILED exit $code $summaryLine (log: $log)" }
    }
    $testsRun = $allOk
    if (-not $allOk) { $c.result = 'fail' }
}
$checks += $c

# ---------------------------------------------------------------- report
$failed = @($checks | Where-Object { $_.result -eq 'fail' })
$verdict = 'pass'
if ($failed.Count -gt 0) { $verdict = 'fail' }
foreach ($ch in $checks) {
    if ($ch.result -eq 'warn') { foreach ($d in $ch.details) { $warnings += "$($ch.name): $d" } }
}
$endedAt = (Get-Date).ToUniversalTime()
$short = $head.Substring(0, 7)
if ($SkipTests) { $testsText = 'tests: skipped' }
elseif ($testsRun) { $testsText = "tests: $($testCommands.Count) command(s)" }
elseif ($setupProblems.Count -gt 0) { $testsText = 'tests: not run (setup)' }
else { $testsText = 'tests: failed' }
$summaryRel = "artifacts/gate/$head/summary.json"
$gateLine = "gate: $($verdict.ToUpperInvariant()) | $short | actor=$Actor | $testsText | $summaryRel"
if ($ChangeRequest) { $gateLine += " | change-request=$ChangeRequest" }

$summary = [ordered]@{
    verdict           = $verdict
    actor             = $Actor
    commit            = $head
    branch            = $branch
    base              = $Base
    baseSha           = $baseSha
    mergeBase         = $mergeBase
    treeClean         = $treeClean
    testsRun          = $testsRun
    testCommands      = @($testCommands)
    setupProblems     = @($setupProblems)
    allowedPaths      = @($allowed)
    changeRequest     = $ChangeRequest
    startedAt         = $startedAt.ToString('yyyy-MM-ddTHH:mm:ssZ')
    endedAt           = $endedAt.ToString('yyyy-MM-ddTHH:mm:ssZ')
    checks            = @($checks | ForEach-Object { [ordered]@{ name = $_.name; result = $_.result; details = @($_.details) } })
    exceptionsApplied = @($exceptionsApplied)
    warnings          = @($warnings)
    gateLine          = $gateLine
}
$json = $summary | ConvertTo-Json -Depth 8
[IO.File]::WriteAllText((Join-Path (Get-Location) $summaryRel), $json + "`n", $Utf8NoBom)

Write-Host ''
Write-Host ('{0,-18} {1,-8} {2}' -f 'CHECK', 'RESULT', 'DETAILS')
foreach ($ch in $checks) {
    $first = $true
    $details = @($ch.details)
    if ($details.Count -eq 0) { $details = @('') }
    foreach ($d in $details) {
        if ($first) { Write-Host ('{0,-18} {1,-8} {2}' -f $ch.name, $ch.result.ToUpperInvariant(), $d); $first = $false }
        else { Write-Host ('{0,-18} {1,-8} {2}' -f '', '', $d) }
    }
}
foreach ($w in $warnings) { Write-Host "warning: $w" }
foreach ($p in $setupProblems) { Write-Host ''; Write-Host "STOPPED BEFORE THE TESTS: $p" }
Write-Host ''
Write-Host $gateLine

if ($verdict -eq 'pass') { exit 0 }
exit 1
