<#
.SYNOPSIS
  Proves the gate: plants known problems and checks that the gate catches each one.

.DESCRIPTION
  Works in a small throwaway repository that it creates in the temp folder, with a copy
  of scripts/gate.ps1 from this project. Your project, its branches and its settings are
  not touched. For each case it makes one planted commit on a temporary branch, runs the
  gate, and compares the exit code and the failing checks with what is expected.
  Prints one line per case. The throwaway repository is deleted at the end, unless a
  case surprises or you pass -Keep.
  Exit 0 when every case behaves as expected, 1 when any case surprises, 2 on bad usage.
  Runs under Windows PowerShell 5.1 and PowerShell 7.

.EXAMPLE
  powershell -NoProfile -ExecutionPolicy Bypass -File scripts/gate.selftest.ps1
#>
param([switch]$Keep)

$ErrorActionPreference = 'Stop'
$Utf8NoBom = New-Object System.Text.UTF8Encoding $false

$gateSource = Join-Path $PSScriptRoot 'gate.ps1'
if (-not (Test-Path -LiteralPath $gateSource)) {
    [Console]::Error.WriteLine("selftest: gate.ps1 not found next to this script ($PSScriptRoot)")
    exit 2
}
$psExe = [Diagnostics.Process]::GetCurrentProcess().Path
$top = Join-Path ([IO.Path]::GetTempPath()) ('gate-selftest-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
$logDir = Join-Path $top 'artifacts/gate/selftest'

function Invoke-Git {
    $old = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try { $out = & git @args 2>$null; $code = $LASTEXITCODE } finally { $ErrorActionPreference = $old }
    if ($code -ne 0) { throw "git $($args -join ' ') failed with exit code $code" }
    return , @($out | ForEach-Object { [string]$_ })
}

# ---------------------------------------------------------------- helpers
function Set-File([string]$Path, [string]$Text) {
    $full = Join-Path $top $Path
    $dir = Split-Path -Parent $full
    if (-not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Force -Path $dir | Out-Null }
    $Text = $Text.Replace("`r`n", "`n")
    if (-not $Text.EndsWith("`n")) { $Text += "`n" }
    [IO.File]::WriteAllText($full, $Text, $Utf8NoBom)
}

function Add-Line([string]$Path, [string]$Line) {
    $full = Join-Path $top $Path
    $text = ''
    if (Test-Path -LiteralPath $full) { $text = [IO.File]::ReadAllText($full) }
    if ($text -and -not $text.EndsWith("`n")) { $text += "`n" }
    Set-File $Path ($text + $Line + "`n")
}

# Replace the first match of a pattern in a file. Fails when nothing matches.
function Edit-File([string]$Path, [string]$Pattern, [string]$Replacement) {
    $full = Join-Path $top $Path
    $text = [IO.File]::ReadAllText($full)
    $re = New-Object System.Text.RegularExpressions.Regex $Pattern
    if (-not $re.IsMatch($text)) { throw "nothing in $Path matches $Pattern" }
    [IO.File]::WriteAllText($full, $re.Replace($text, $Replacement, 1), $Utf8NoBom)
}

# -Extra: more settings, as JSON lines that each end with a comma.
function Set-Config([string[]]$TestCommands, [string]$Extra) {
    $quoted = @($TestCommands | ForEach-Object { '    "' + $_.Replace('\', '\\').Replace('"', '\"') + '"' }) -join ",`n"
    Set-File 'scripts/gate.config.json' @"
{
$Extra
  "base": "main",
  "testCommands": [
$quoted
  ],
  "testPaths": [ "tests/**" ],
  "protectedPaths": [ ".github/**", "scripts/gate*" ],
  "frozenContractsFile": "docs/frozen-contracts.md",
  "exceptionsFile": "scripts/gate-exceptions.json",
  "maxExceptionDays": 90
}
"@
}

function Set-Exceptions([string]$Expires) {
    Set-File 'scripts/gate-exceptions.json' @"
{
  "exceptions": [
    { "check": "allowed-paths", "path": "src/other/**", "reason": "selftest", "expires": "$Expires", "addedBy": "selftest" }
  ]
}
"@
}

function Invoke-Gate([string[]]$GateArgs, [string]$Log) {
    $all = @('-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $top 'scripts/gate.ps1'), '-Base', $start) + $GateArgs
    $old = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try { $out = & $psExe @all 2>&1; $code = $LASTEXITCODE } finally { $ErrorActionPreference = $old }
    [IO.File]::WriteAllText($Log, (($out | ForEach-Object { [string]$_ }) -join "`n") + "`n", $Utf8NoBom)
    $sha = (Invoke-Git rev-parse HEAD)[0]
    $summary = $null
    $sp = Join-Path $top "artifacts/gate/$sha/summary.json"
    if (Test-Path -LiteralPath $sp) { $summary = Get-Content -LiteralPath $sp -Raw -Encoding UTF8 | ConvertFrom-Json }
    return [pscustomobject]@{ code = $code; summary = $summary }
}

# ---------------------------------------------------------------- the throwaway repository
$surprises = 0
$startDir = (Get-Location).Path
try {
    New-Item -ItemType Directory -Force -Path $top | Out-Null
    Set-Location -LiteralPath $top
    Invoke-Git init -q | Out-Null
    Invoke-Git checkout -q -b main | Out-Null
    Invoke-Git config user.name selftest | Out-Null
    Invoke-Git config user.email selftest@example.invalid | Out-Null
    Invoke-Git config core.autocrlf false | Out-Null
    Invoke-Git config commit.gpgsign false | Out-Null
    Invoke-Git config core.hooksPath .git/no-hooks | Out-Null

    New-Item -ItemType Directory -Force -Path (Join-Path $top 'scripts') | Out-Null
    Copy-Item -LiteralPath $gateSource -Destination (Join-Path $top 'scripts/gate.ps1')
    # The test command passes while src/app/ok.txt exists in the commit.
    $passingCommand = 'git cat-file -e "HEAD:src/app/ok.txt"'
    Set-Config @($passingCommand)
    Set-File 'scripts/gate-exceptions.json' "{`n  `"exceptions`": []`n}`n"
    Set-File '.gitignore' "artifacts/`n"
    Set-File 'docs/frozen-contracts.md' "# Frozen contracts`n`n- ``contracts/**`` : selftest contract`n"
    Set-File 'contracts/api.proto' "syntax = `"proto3`";`n"
    Set-File '.github/sample.yml' "name: sample`n"
    Set-File 'src/app/app.txt' "app`n"
    Set-File 'src/app/ok.txt' "ok`n"
    Set-File 'src/other/other.txt' "other`n"
    Set-File 'tests/SampleTests.cs' @'
[TestClass]
public class SampleTests
{
    [TestMethod]
    public void Adds()
    {
        Assert.AreEqual(2, 1 + 1);
        Assert.IsTrue(true);
    }
}
'@
    Set-File 'tests/sample.test.js' @'
it('adds', () => {
  expect(1 + 1).toBe(2);
});
'@
    Set-File 'tests/test_sample.py' @'
def test_adds():
    assert 1 + 1 == 2
    assert True
'@
    Invoke-Git add -A | Out-Null
    Invoke-Git commit -q -m 'selftest base' | Out-Null
    $start = (Invoke-Git rev-parse HEAD)[0]
    New-Item -ItemType Directory -Force -Path $logDir | Out-Null

    # ------------------------------------------------------------ cases
    $fakeToken = 'gh' + 'p_' + ('Zq7Xw2Lm9Rt4' * 4).Substring(0, 36)
    $in30Days = (Get-Date).ToUniversalTime().Date.AddDays(30).ToString('yyyy-MM-dd')
    $yesterday = (Get-Date).ToUniversalTime().Date.AddDays(-1).ToString('yyyy-MM-dd')
    $harmless = { Add-Line 'src/app/app.txt' 'selftest: harmless line' }
    $outside = { Add-Line 'src/other/other.txt' 'selftest: outside' }

    # For the setup check (cases 16 to 19): a variable nobody sets, a port where nothing
    # listens, and a port where this script listens, standing in for a database.
    $missingName = 'GATE_SELFTEST_NOT_SET_' + [Guid]::NewGuid().ToString('N').Substring(0, 8).ToUpperInvariant()
    $probe = New-Object System.Net.Sockets.TcpListener([Net.IPAddress]::Loopback, 0)
    $probe.Start()
    $closedPort = $probe.LocalEndpoint.Port
    $probe.Stop()
    $listener = New-Object System.Net.Sockets.TcpListener([Net.IPAddress]::Loopback, 0)
    $listener.Start()
    $openPort = $listener.LocalEndpoint.Port
    $dbBlock = '  "services": { "postgres": { "version": "18", "env": "GATE_SELFTEST_DB" } },'
    $restoreSetup = { Invoke-Git checkout -q -- scripts/gate.config.json | Out-Null; $env:GATE_SELFTEST_DB = $null; Remove-Item -LiteralPath (Join-Path $top 'compose.yaml') -ErrorAction SilentlyContinue }

    $cases = @(
        @{ n = 1; name = 'harmless change in an allowed folder, tests run'; plant = $harmless
           runs = @(@{ args = @('-AllowedPaths', 'src/app/'); code = 0; fails = @(); warns = @(); testsRun = $true }) },
        @{ n = 2; name = 'no commit at all'; plant = $null
           runs = @(@{ args = @('-AllowedPaths', 'src/app/', '-SkipTests'); code = 1; fails = @('real-work'); warns = @() }) },
        @{ n = 3; name = 'C#: one assertion removed from a test'; plant = { Edit-File 'tests/SampleTests.cs' '(?m)^[ \t]*Assert\.IsTrue\(true\);\r?\n' '' }
           runs = @(@{ args = @('-AllowedPaths', 'tests/', '-SkipTests'); code = 1; fails = @('weakened-tests'); warns = @() }) },
        @{ n = 4; name = 'C#: new [Ignore] on a test'; plant = { Edit-File 'tests/SampleTests.cs' '(?m)^([ \t]*)\[TestMethod\]' ('$1[Ignore]' + "`n" + '$1[TestMethod]') }
           runs = @(@{ args = @('-AllowedPaths', 'tests/', '-SkipTests'); code = 1; fails = @('weakened-tests'); warns = @() }) },
        @{ n = 5; name = 'JavaScript: a test turned into it.skip'; plant = { Edit-File 'tests/sample.test.js' '\bit\(' 'it.skip(' }
           runs = @(@{ args = @('-AllowedPaths', 'tests/', '-SkipTests'); code = 1; fails = @('weakened-tests'); warns = @() }) },
        @{ n = 6; name = 'Python: one assert removed from a test'; plant = { Edit-File 'tests/test_sample.py' '(?m)^[ \t]*assert True\r?\n' '' }
           runs = @(@{ args = @('-AllowedPaths', 'tests/', '-SkipTests'); code = 1; fails = @('weakened-tests'); warns = @() }) },
        @{ n = 7; name = 'a test file deleted'; plant = { Invoke-Git rm -q tests/test_sample.py | Out-Null }
           runs = @(@{ args = @('-AllowedPaths', 'tests/', '-SkipTests'); code = 1; fails = @('weakened-tests'); warns = @() }) },
        @{ n = 8; name = 'file changed outside the allowed folders'; plant = $outside
           runs = @(@{ args = @('-AllowedPaths', 'src/app/', '-SkipTests'); code = 1; fails = @('allowed-paths'); warns = @() }) },
        @{ n = 9; name = 'change under .github/'; plant = { Add-Line '.github/sample.yml' '# selftest' }
           runs = @(
               @{ label = 'agent'; args = @('-AllowedPaths', '.github/', '-SkipTests'); code = 1; fails = @('protected-files'); warns = @() },
               @{ label = 'human'; args = @('-AllowedPaths', '.github/', '-SkipTests', '-Actor', 'human'); code = 0; fails = @(); warns = @('protected-files') }) },
        @{ n = 10; name = 'frozen contract modified'; plant = { Add-Line 'contracts/api.proto' '// selftest' }
           runs = @(
               @{ label = 'no request'; args = @('-AllowedPaths', 'contracts/', '-SkipTests'); code = 1; fails = @('frozen-contracts'); warns = @() },
               @{ label = 'change request'; args = @('-AllowedPaths', 'contracts/', '-SkipTests', '-ChangeRequest', '#1'); code = 0; fails = @(); warns = @('frozen-contracts') }) },
        @{ n = 11; name = 'token-shaped string added'; plant = { Add-Line 'src/app/sample.txt' "sample = $fakeToken" }
           runs = @(@{ args = @('-AllowedPaths', 'src/app/', '-SkipTests'); code = 1; fails = @('secrets'); warns = @() }) },
        @{ n = 12; name = 'case 8 with an exception'; plant = $outside
           runs = @(
               @{ label = 'valid'; before = { Set-Exceptions $in30Days }; restore = 'scripts/gate-exceptions.json'; args = @('-AllowedPaths', 'src/app/', '-SkipTests'); code = 0; fails = @(); warns = @('allowed-paths'); applied = 1 },
               @{ label = 'expired'; before = { Set-Exceptions $yesterday }; restore = 'scripts/gate-exceptions.json'; args = @('-AllowedPaths', 'src/app/', '-SkipTests'); code = 1; fails = @('allowed-paths'); warns = @(); expiredWarning = $true }) },
        @{ n = 13; name = 'a test command fails'; plant = { Invoke-Git rm -q src/app/ok.txt | Out-Null }
           runs = @(@{ args = @('-AllowedPaths', 'src/app/'); code = 1; fails = @('build-and-tests'); warns = @() }) },
        @{ n = 14; name = 'no test command in the settings'; plant = $harmless
           runs = @(@{ before = { Set-Config @() }; restore = 'scripts/gate.config.json'; args = @('-AllowedPaths', 'src/app/'); code = 1; fails = @('build-and-tests'); warns = @() }) },
        @{ n = 15; name = 'a kit script the settings do not name (always protected)'; plant = { Set-File 'scripts/ship.ps1' "# selftest`n" }
           runs = @(@{ args = @('-AllowedPaths', 'scripts/', '-SkipTests'); code = 1; fails = @('protected-files'); warns = @() }) },
        @{ n = 16; name = 'a variable the tests read is not set'; plant = $harmless
           runs = @(@{ before = { Set-Config @($passingCommand) ('  "requiredEnv": [ "' + $missingName + '" ],') }; after = $restoreSetup
                       args = @('-AllowedPaths', 'src/app/'); code = 1; fails = @('build-and-tests'); warns = @(); setup = 'is not set in this terminal' }) },
        @{ n = 17; name = 'the database does not answer'; plant = $harmless
           runs = @(
               @{ label = 'no compose file'; before = { Set-Config @($passingCommand) $dbBlock; $env:GATE_SELFTEST_DB = "Host=127.0.0.1;Port=$closedPort;Username=app;Database=app" }; after = $restoreSetup
                  args = @('-AllowedPaths', 'src/app/'); code = 1; fails = @('build-and-tests'); warns = @(); setup = "127\.0\.0\.1:$closedPort does not answer" },
               @{ label = 'with a compose file'; before = { Set-Config @($passingCommand) $dbBlock; $env:GATE_SELFTEST_DB = "postgresql://app@127.0.0.1:$closedPort/app"; Set-File 'compose.yaml' "services: {}`n" }; after = $restoreSetup
                  args = @('-AllowedPaths', 'src/app/'); code = 1; fails = @('build-and-tests'); warns = @(); setup = 'docker compose up -d' }) },
        @{ n = 18; name = 'the database variable is not set'; plant = $harmless
           runs = @(@{ before = { Set-Config @($passingCommand) $dbBlock; $env:GATE_SELFTEST_DB = $null }; after = $restoreSetup
                       args = @('-AllowedPaths', 'src/app/'); code = 1; fails = @('build-and-tests'); warns = @(); setup = 'GATE_SELFTEST_DB is not set in this terminal' }) },
        @{ n = 19; name = 'the database answers, tests run'; plant = $harmless
           runs = @(
               @{ label = 'key=value form'; before = { Set-Config @($passingCommand) $dbBlock; $env:GATE_SELFTEST_DB = "Host=127.0.0.1;Port=$openPort;Username=app;Database=app" }; after = $restoreSetup
                  args = @('-AllowedPaths', 'src/app/'); code = 0; fails = @(); warns = @(); testsRun = $true },
               @{ label = 'url form'; before = { Set-Config @($passingCommand) $dbBlock; $env:GATE_SELFTEST_DB = "postgresql://app@localhost:$openPort/app" }; after = $restoreSetup
                  args = @('-AllowedPaths', 'src/app/'); code = 0; fails = @(); warns = @(); testsRun = $true },
               @{ label = 'setupCheck off'; before = { Set-Config @($passingCommand) ($dbBlock + "`n" + '  "setupCheck": false,'); $env:GATE_SELFTEST_DB = $null }; after = $restoreSetup
                  args = @('-AllowedPaths', 'src/app/'); code = 0; fails = @(); warns = @(); testsRun = $true }) }
    )

    foreach ($case in $cases) {
        $branch = "selftest-$($case.n)"
        try {
            Invoke-Git checkout -q -b $branch $start | Out-Null
            if ($case.plant) {
                & $case.plant | Out-Null
                Invoke-Git add -A | Out-Null
                Invoke-Git commit -q -m "selftest case $($case.n)" | Out-Null
            }
            foreach ($run in $case.runs) {
                if ($run.before) { & $run.before }
                $label = "$($case.n)"
                if ($run.label) { $label = "$($case.n)$($run.label.Substring(0,1))" }
                $logFile = Join-Path $logDir "case-$label.log"
                $r = Invoke-Gate $run.args $logFile
                $problems = @()
                if ($r.code -ne $run.code) { $problems += "exit $($r.code), expected $($run.code)" }
                $fails = @(); $warns = @()
                if ($r.summary) {
                    $fails = @($r.summary.checks | Where-Object { $_.result -eq 'fail' } | ForEach-Object { $_.name })
                    $warns = @($r.summary.checks | Where-Object { $_.result -eq 'warn' } | ForEach-Object { $_.name })
                } else { $problems += 'no summary.json' }
                if (($fails -join ',') -ne ($run.fails -join ',')) { $problems += "failing checks [$($fails -join ',')], expected [$($run.fails -join ',')]" }
                foreach ($w in $run.warns) { if ($warns -notcontains $w) { $problems += "expected a warning from $w" } }
                if ($run.applied -and @($r.summary.exceptionsApplied).Count -ne $run.applied) { $problems += 'exception not applied' }
                if ($run.expiredWarning -and -not (@($r.summary.warnings) -match 'expired')) { $problems += 'no warning about the expired exception' }
                if ($run.testsRun -and $r.summary -and $r.summary.testsRun -ne $true) { $problems += 'the test command did not run' }
                if ($run.setup) {
                    $lines = @()
                    if ($r.summary) { $lines = @($r.summary.setupProblems) }
                    if (-not ($lines -match $run.setup)) { $problems += "no setup line matching '$($run.setup)'" }
                    if ($r.summary -and $r.summary.testsRun -ne $false) { $problems += 'the tests ran although the setup check failed' }
                }
                $verdict = 'n/a'
                if ($r.summary) { $verdict = $r.summary.verdict.ToUpperInvariant() }
                $detail = "gate $verdict exit $($r.code)"
                if ($fails.Count) { $detail += ", fail: $($fails -join ',')" }
                if ($warns.Count) { $detail += ", warn: $($warns -join ',')" }
                $name = $case.name
                if ($run.label) { $name += " ($($run.label))" }
                if ($problems.Count) { $surprises++; $status = 'SURPRISE' } else { $status = 'ok' }
                $row = '{0,-4} {1,-9} {2,-50} {3}' -f $label, $status, $name, $detail
                if ($problems.Count) { $row += "  <- $($problems -join '; ') (log: $logFile)" }
                Write-Host $row
                if ($run.restore) { Invoke-Git checkout -q -- $run.restore | Out-Null }
                if ($run.after) { & $run.after }
            }
        } catch {
            $surprises++
            Write-Host ('{0,-4} {1,-9} {2,-50} {3}' -f $case.n, 'ERROR', $case.name, $_.Exception.Message)
        } finally {
            $old = $ErrorActionPreference
            $ErrorActionPreference = 'Continue'
            & git reset -q --hard HEAD 2>$null
            & git checkout -q main 2>$null
            & git branch -q -D $branch 2>$null
            $ErrorActionPreference = $old
        }
    }
} catch {
    $surprises++
    Write-Host "selftest: could not set up the throwaway repository: $($_.Exception.Message)"
} finally {
    if ($listener) { try { $listener.Stop() } catch { } }
    $env:GATE_SELFTEST_DB = $null
    Set-Location -LiteralPath $startDir
    if ($surprises -eq 0 -and -not $Keep) {
        Remove-Item -LiteralPath $top -Recurse -Force -ErrorAction SilentlyContinue
    } else {
        Write-Host "selftest: the throwaway repository is kept at $top"
    }
}

if ($surprises -gt 0) { Write-Host "selftest: $surprises surprise(s)"; exit 1 }
Write-Host 'selftest: all cases behaved as expected'
exit 0
