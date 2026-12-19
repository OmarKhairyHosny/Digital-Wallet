<#
.SYNOPSIS
  Ships a finished branch: checks the gate, pushes the branch as this project's GitHub
  login and opens the pull request. One command, run by a person.

.DESCRIPTION
  Steps, in order. It stops at the first one that fails.
    1 checks: you are on a work branch (not the main branch) and nothing is uncommitted
    2 gate:   reuses a passing gate result for this exact commit, or runs the gate now
    3 push:   pushes the branch to https://github.com/<kit.repo> with the token of the
              login in kit.ghUser (never the login that happens to be active)
    4 PR:     opens the pull request with the gate line in it, or says which one is open
    5 review: with -Review, runs the command in "git config kit.reviewCommand" (for
              example one pass of a review bot)
  It never merges.

  Agents must not run this script: pushing is for a person (rule R1). The git guardrail
  blocks it in Claude sessions.

  Settings, per clone: git config --local kit.ghUser <login> and kit.repo <owner/name>.

.PARAMETER Issue
  The ticket number. The PR then says "Closes #N" and takes the ticket's title.
.PARAMETER Title
  The PR title. Left out: the ticket's title, or the last commit's first line.
.PARAMETER AllowedPaths
  Passed to the gate when it has to run now: the folders the ticket allows.
.PARAMETER Actor
  Passed to the gate when it has to run now: human (default) or agent.
.PARAMETER BodyFile
  A file with your own PR text. Left out: a text is written from the PR template's headings.
.PARAMETER Draft
  Open the PR as a draft.
.PARAMETER Review
  After the PR is open, run the review command from kit.reviewCommand.
.PARAMETER DryRun
  Do steps 1 and 2, then only show what would be pushed and opened.

.EXAMPLE
  powershell -NoProfile -ExecutionPolicy Bypass -File scripts/ship.ps1 -Issue 15

.EXAMPLE
  powershell -NoProfile -ExecutionPolicy Bypass -File scripts/ship.ps1 -Issue 15 -AllowedPaths "src/app/,tests/" -DryRun
#>
[CmdletBinding()]
param(
    [int]$Issue,
    [string]$Title,
    [string[]]$AllowedPaths,
    [string]$Actor = 'human',
    [string]$BodyFile,
    [switch]$Draft,
    [switch]$Review,
    [switch]$DryRun
)

$ErrorActionPreference = 'Stop'
$Utf8NoBom = New-Object System.Text.UTF8Encoding $false
try { [Console]::OutputEncoding = $Utf8NoBom } catch { }

function Stop-Here([string]$Message, [int]$Code = 1) {
    [Console]::Error.WriteLine("ship: STOPPED: $Message")
    exit $Code
}

# Run a native command. Writes its stdout lines to the pipeline (wrap the call in @( ) to
# get a list); the exit code is left in $script:LastExit. Error output is shown to the
# user unless -Quiet.
function Invoke-Native([string]$File, [string[]]$Arguments, [switch]$Quiet, [switch]$All) {
    $old = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        if ($Quiet) { $out = & $File @Arguments 2>$null }
        elseif ($All) { $out = & $File @Arguments 2>&1 }
        else { $out = & $File @Arguments }
        $script:LastExit = $LASTEXITCODE
    } finally { $ErrorActionPreference = $old }
    $out | ForEach-Object { [string]$_ }
}
function Get-First([string]$File, [string[]]$Arguments) {
    $lines = @(Invoke-Native $File $Arguments -Quiet | Where-Object { $_ })
    if ($lines.Count -gt 0) { return $lines[0].Trim() }
    return $null
}
# Windows PowerShell 5.1 and PowerShell before 7.3 drop double quotes inside an argument
# for a native program unless they are written as \".
function Format-Arg([string]$Text) {
    $v = $PSVersionTable.PSVersion
    if ($v.Major -lt 7 -or ($v.Major -eq 7 -and $v.Minor -lt 3)) { return $Text.Replace('"', '\"') }
    return $Text
}

# ---------------------------------------------------------------- 1 checks
$top = Get-First 'git' @('rev-parse', '--show-toplevel')
if (-not $top) { Stop-Here 'not inside a git repository' 2 }
Set-Location -LiteralPath $top
if (-not (Test-Path -LiteralPath 'scripts/gate.ps1')) { Stop-Here 'scripts/gate.ps1 is missing: this project does not have the workflow kit' 2 }
$Actor = $Actor.ToLowerInvariant()
if ($Actor -ne 'human' -and $Actor -ne 'agent') { Stop-Here "-Actor must be 'human' or 'agent'" 2 }

$baseBranch = 'main'
try {
    $config = Get-Content -LiteralPath 'scripts/gate.config.json' -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($config.base) { $baseBranch = ([string]$config.base) -replace '^origin/', '' }
} catch { Stop-Here 'scripts/gate.config.json cannot be read' 2 }

$branch = Get-First 'git' @('symbolic-ref', '--short', '-q', 'HEAD')
if (-not $branch) { Stop-Here 'no branch is checked out (detached HEAD). Check out your work branch first.' }
if ($branch -eq $baseBranch -or $branch -eq 'main' -or $branch -eq 'master') {
    Stop-Here "you are on '$branch'. Ship a work branch, never the main branch."
}
$dirty = @(Invoke-Native 'git' @('status', '--porcelain', '--untracked-files=no') -Quiet | Where-Object { $_ })
if ($dirty.Count -gt 0) { Stop-Here 'there are uncommitted changes. Commit them (or set them aside) first, so that what is checked is what is pushed.' }
$head = Get-First 'git' @('rev-parse', 'HEAD')
$short = $head.Substring(0, 7)

$user = Get-First 'git' @('config', '--get', 'kit.ghUser')
if (-not $user) { Stop-Here 'no GitHub login is set for this project. Set it once: git config --local kit.ghUser <login>' 2 }
if ($user -notmatch '^[A-Za-z0-9-]+$') { Stop-Here "kit.ghUser '$user' is not a GitHub login name" 2 }
$repo = Get-First 'git' @('config', '--get', 'kit.repo')
if (-not $repo) {
    $origin = Get-First 'git' @('remote', 'get-url', 'origin')
    if ($origin -and $origin -match 'github\.com[:/]([A-Za-z0-9_.-]+)/([A-Za-z0-9_.-]+?)(?:\.git)?/?$') { $repo = "$($Matches[1])/$($Matches[2])" }
}
if (-not $repo) { Stop-Here 'the GitHub repository is not known. Set it once: git config --local kit.repo <owner/name>' 2 }
if ($repo -notmatch '^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$') { Stop-Here "kit.repo '$repo' does not look like owner/name" 2 }
if (-not (Get-Command gh -ErrorAction SilentlyContinue)) { Stop-Here 'the GitHub CLI (gh) is not installed or not on PATH' 2 }
$token = Get-First 'gh' @('auth', 'token', '--user', $user)
if (-not $token) { Stop-Here "gh has no login for '$user' on this machine. Sign in once: gh auth login" 2 }

Write-Host "ship: branch $branch ($short) -> $repo as $user"

# ---------------------------------------------------------------- 2 gate
function Read-GateSummary {
    $p = "artifacts/gate/$head/summary.json"
    if (-not (Test-Path -LiteralPath $p)) { return $null }
    try { return (Get-Content -LiteralPath $p -Raw -Encoding UTF8 | ConvertFrom-Json) } catch { return $null }
}
function Test-CleanPass($Summary) {
    return ($Summary -and $Summary.verdict -eq 'pass' -and $Summary.testsRun -eq $true -and $Summary.treeClean -eq $true -and $Summary.commit -eq $head)
}
$summary = Read-GateSummary
if (Test-CleanPass $summary) {
    Write-Host "ship: the gate already passed for this commit ($($summary.gateLine))"
} else {
    Write-Host 'ship: no passing gate result for this commit yet. Running the gate now.'
    $psExe = [Diagnostics.Process]::GetCurrentProcess().Path
    $gateArgs = @('-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $top 'scripts/gate.ps1'), '-Actor', $Actor)
    $paths = @(@($AllowedPaths) | Where-Object { $_ })
    if ($paths.Count -gt 0) { $gateArgs += @('-AllowedPaths', ($paths -join ',')) }
    $old = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try { & $psExe @gateArgs; $script:LastExit = $LASTEXITCODE } finally { $ErrorActionPreference = $old }
    if ($script:LastExit -ne 0) { Stop-Here "the gate did not pass (exit $($script:LastExit)). Fix what it reports, commit, and ship again." }
    $summary = Read-GateSummary
    if (-not (Test-CleanPass $summary)) { Stop-Here 'the gate ran but left no clean passing result with tests for this commit.' }
}
$gateLine = [string]$summary.gateLine

# ---------------------------------------------------------------- what the PR will say
$oldToken = $env:GH_TOKEN
$oldRepo = $env:GH_REPO
$exitCode = 0
try {
    $env:GH_TOKEN = $token
    $env:GH_REPO = $repo

    if (-not $Title -and $Issue -gt 0) {
        $Title = Get-First 'gh' @('issue', 'view', "$Issue", '--repo', $repo, '--json', 'title', '--jq', '.title')
        if (-not $Title) { Stop-Here "cannot read issue $Issue of $repo as $user." }
    }
    if (-not $Title) { $Title = Get-First 'git' @('log', '-1', '--format=%s') }

    # The jq text must stay free of double quotes: Windows PowerShell 5.1 drops them.
    $existing = Get-First 'gh' @('pr', 'list', '--repo', $repo, '--head', $branch, '--state', 'open', '--json', 'url', '--jq', '.[].url')

    $bodyPath = $null
    if ($BodyFile) {
        if (-not (Test-Path -LiteralPath $BodyFile)) { Stop-Here "-BodyFile not found: $BodyFile" 2 }
        $bodyPath = (Resolve-Path -LiteralPath $BodyFile).Path
    } else {
        $mergeBase = [string]$summary.mergeBase
        $subjects = @(Invoke-Native 'git' @('log', '--reverse', '--format=- %s', "$mergeBase..$head") -Quiet | Where-Object { $_ })
        $ticket = 'No ticket.'
        if ($Issue -gt 0) { $ticket = "Closes #$Issue" }
        $frozen = @($summary.checks | Where-Object { $_.name -eq 'frozen-contracts' })
        $frozenLines = @('- [x] None touched (the gate checked)', '- [ ] Touched, change request: #')
        if ($frozen.Count -gt 0 -and $frozen[0].result -ne 'pass') {
            $frozenLines = @('- [ ] None touched', "- [x] Touched, change request: $([string]$summary.changeRequest)")
        }
        $lines = @(
            '## Summary', '', 'Commits on this branch:', '') + $subjects + @(
            '', '## Ticket', '', $ticket,
            '', '## Evidence', '', "The gate passed on commit $short. Its line is below; the full report stays on the machine that ran it.",
            '', '## Gate line', '', '```text', $gateLine, '```',
            '', '## NOT IN THE SPEC', '', 'Nothing stated. Reviewer: compare the diff with the ticket.',
            '', '## Frozen contracts', '') + $frozenLines + @(
            '', '## Merge danger', '', 'Reviewer fills this in before the merge: one-way or two-way door, blast radius, rollback.')
        New-Item -ItemType Directory -Force -Path "artifacts/gate/$head" | Out-Null
        $bodyPath = Join-Path $top "artifacts/gate/$head/pr-body.md"
        [IO.File]::WriteAllText($bodyPath, (($lines -join "`n") + "`n"), $Utf8NoBom)
    }

    $pushUrl = "https://github.com/$repo.git"
    if ($DryRun) {
        Write-Host ''
        Write-Host 'DRY RUN: nothing was pushed and no PR was opened. This is what would happen.'
        Write-Host "  push   $branch ($short) to $pushUrl as $user"
        if ($existing) { Write-Host "  PR     already open, it would get the new commits: $existing" }
        else {
            $kind = 'pull request'
            if ($Draft) { $kind = 'draft pull request' }
            Write-Host "  PR     open a $kind into $baseBranch titled: $Title"
            Write-Host "  text   $bodyPath"
        }
        exit 0
    }

    # ------------------------------------------------------------ 3 push
    Write-Host "ship: pushing $branch to $pushUrl ..."
    $old = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        & git -c credential.helper= -c 'credential.helper=!gh auth git-credential' push $pushUrl "HEAD:refs/heads/$branch"
        $script:LastExit = $LASTEXITCODE
    } finally { $ErrorActionPreference = $old }
    if ($script:LastExit -ne 0) { Stop-Here "the push failed (exit $($script:LastExit)). Nothing was opened." }

    # ------------------------------------------------------------ 4 pull request
    if ($existing) {
        Write-Host "ship: the pull request was already open and now has the new commits: $existing"
        $prUrl = $existing
    } else {
        $prArgs = @('pr', 'create', '--repo', $repo, '--base', $baseBranch, '--head', $branch, '--title', (Format-Arg $Title), '--body-file', $bodyPath)
        if ($Draft) { $prArgs += '--draft' }
        $created = @(Invoke-Native 'gh' $prArgs -All | Where-Object { $_ })
        $prUrl = ''
        foreach ($l in $created) { if ($l -match '(https://\S+/pull/[0-9]+)') { $prUrl = $Matches[1] } }
        if ($script:LastExit -ne 0) {
            # gh refuses a second pull request for the same branch and names the open one.
            if ($prUrl -and (($created -join ' ') -match 'already exists')) {
                Write-Host "ship: the pull request was already open and now has the new commits: $prUrl"
            } else {
                Write-Host ($created -join "`n")
                Stop-Here "the branch is pushed, but opening the pull request failed (exit $($script:LastExit)). Run ship again to retry only that."
            }
        } else {
            Write-Host "ship: pull request opened: $prUrl"
        }
    }

    # ------------------------------------------------------------ 5 review
    if ($Review) {
        $reviewCommand = Get-First 'git' @('config', '--get', 'kit.reviewCommand')
        if (-not $reviewCommand) {
            Write-Host 'ship: -Review was given but no review command is set (git config --local kit.reviewCommand "<command>"). Skipped.'
        } else {
            Write-Host "ship: running the review command: $reviewCommand"
            # The review command gets its own sign-in; it does not inherit this login's token.
            $env:GH_TOKEN = $oldToken
            $env:GH_REPO = $oldRepo
            $old = $ErrorActionPreference
            $ErrorActionPreference = 'Continue'
            try {
                if ($env:OS -eq 'Windows_NT') { & cmd.exe /d /s /c $reviewCommand } else { & /bin/sh -c $reviewCommand }
                $reviewExit = $LASTEXITCODE
            } finally { $ErrorActionPreference = $old }
            if ($reviewExit -ne 0) { Write-Host "ship: the review command ended with exit $reviewExit. The pull request is open; run the review again by hand."; $exitCode = 1 }
        }
    }
    Write-Host 'ship: done. Nothing was merged: review the pull request and merge it yourself.'
} finally {
    $env:GH_TOKEN = $oldToken
    $env:GH_REPO = $oldRepo
}
exit $exitCode
