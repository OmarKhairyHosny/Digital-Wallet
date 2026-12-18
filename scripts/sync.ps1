<#
.SYNOPSIS
  Brings this clone up to date with GitHub, as this project's GitHub login. It only
  downloads and fast-forwards: it never pushes, never rebases and never throws work away.

.DESCRIPTION
  Steps, in order.
    1 fetch:  downloads the branches of https://github.com/<kit.repo> with the token of the
              login in kit.ghUser (never the login that happens to be active), and removes
              remote branches that no longer exist there
    2 main:   moves your local main branch forward to GitHub's main, only when that is a
              plain fast-forward. On the main branch with uncommitted changes, or when your
              main has commits GitHub does not have, it changes nothing and says so.
  Your work branch and your files are left alone, unless you are on the main branch itself
  with a clean tree: then the files move forward with it.

  Use it after a pull request was merged on GitHub, and before you start a new branch.

  Settings, per clone: git config --local kit.ghUser <login> and kit.repo <owner/name>.

.EXAMPLE
  powershell -NoProfile -ExecutionPolicy Bypass -File scripts/sync.ps1
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'

function Stop-Here([string]$Message, [int]$Code = 1) {
    [Console]::Error.WriteLine("sync: STOPPED: $Message")
    exit $Code
}

# Run a native command. Writes its stdout lines to the pipeline; the exit code is left in
# $script:LastExit. Error output is hidden with -Quiet.
function Invoke-Native([string]$File, [string[]]$Arguments, [switch]$Quiet) {
    $old = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        if ($Quiet) { $out = & $File @Arguments 2>$null } else { $out = & $File @Arguments }
        $script:LastExit = $LASTEXITCODE
    } finally { $ErrorActionPreference = $old }
    $out | ForEach-Object { [string]$_ }
}
function Get-First([string]$File, [string[]]$Arguments) {
    $lines = @(Invoke-Native $File $Arguments -Quiet | Where-Object { $_ })
    if ($lines.Count -gt 0) { return $lines[0].Trim() }
    return $null
}

# ---------------------------------------------------------------- settings
$top = Get-First 'git' @('rev-parse', '--show-toplevel')
if (-not $top) { Stop-Here 'not inside a git repository' 2 }
Set-Location -LiteralPath $top

$baseBranch = 'main'
if (Test-Path -LiteralPath 'scripts/gate.config.json') {
    try {
        $config = Get-Content -LiteralPath 'scripts/gate.config.json' -Raw -Encoding UTF8 | ConvertFrom-Json
        if ($config.base) { $baseBranch = ([string]$config.base) -replace '^origin/', '' }
    } catch { Stop-Here 'scripts/gate.config.json cannot be read' 2 }
}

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

$url = "https://github.com/$repo.git"
Write-Host "sync: $repo as $user"

# ---------------------------------------------------------------- 1 fetch
$oldToken = $env:GH_TOKEN
$old = $ErrorActionPreference
try {
    $env:GH_TOKEN = $token
    $ErrorActionPreference = 'Continue'
    & git -c credential.helper= -c 'credential.helper=!gh auth git-credential' fetch --prune $url '+refs/heads/*:refs/remotes/origin/*'
    $script:LastExit = $LASTEXITCODE
} finally {
    $ErrorActionPreference = $old
    $env:GH_TOKEN = $oldToken
}
if ($script:LastExit -ne 0) { Stop-Here "the download failed (exit $($script:LastExit)). Nothing was changed." }

# ---------------------------------------------------------------- 2 the main branch
$remoteSha = Get-First 'git' @('rev-parse', '--verify', '--quiet', "refs/remotes/origin/$baseBranch^{commit}")
if (-not $remoteSha) {
    Write-Host "sync: downloaded. GitHub has no branch '$baseBranch' yet, so there is nothing to move forward."
    exit 0
}
$localSha = Get-First 'git' @('rev-parse', '--verify', '--quiet', "refs/heads/$baseBranch^{commit}")
$current = Get-First 'git' @('symbolic-ref', '--short', '-q', 'HEAD')

if (-not $localSha) {
    Write-Host "sync: downloaded. There is no local branch '$baseBranch'; GitHub's is at $($remoteSha.Substring(0, 7)) (origin/$baseBranch)."
    exit 0
}
if ($localSha -eq $remoteSha) {
    Write-Host "sync: done. '$baseBranch' was already up to date ($($localSha.Substring(0, 7)))."
    exit 0
}
Invoke-Native 'git' @('merge-base', '--is-ancestor', $localSha, $remoteSha) -Quiet | Out-Null
if ($script:LastExit -ne 0) {
    Write-Host "sync: downloaded, but '$baseBranch' was NOT moved: your local '$baseBranch' ($($localSha.Substring(0, 7))) has commits that GitHub's ($($remoteSha.Substring(0, 7))) does not have. Nothing was changed. Look at: git log --oneline origin/$baseBranch..$baseBranch"
    exit 1
}

if ($current -eq $baseBranch) {
    $dirty = @(Invoke-Native 'git' @('status', '--porcelain', '--untracked-files=no') -Quiet | Where-Object { $_ })
    if ($dirty.Count -gt 0) {
        Write-Host "sync: downloaded, but '$baseBranch' was NOT moved: you are on it with uncommitted changes. Commit them on a branch or set them aside, then run this again."
        exit 1
    }
    Invoke-Native 'git' @('merge', '--ff-only', '--quiet', "refs/remotes/origin/$baseBranch") | Out-Null
    if ($script:LastExit -ne 0) { Stop-Here "git could not fast-forward '$baseBranch' (exit $($script:LastExit))." }
} else {
    # Not on the main branch: move only its label. No file in the working folder changes.
    Invoke-Native 'git' @('update-ref', '-m', 'sync.ps1: fast-forward', "refs/heads/$baseBranch", $remoteSha, $localSha) | Out-Null
    if ($script:LastExit -ne 0) { Stop-Here "git could not move '$baseBranch' forward (exit $($script:LastExit))." }
}
Write-Host "sync: done. '$baseBranch' moved forward: $($localSha.Substring(0, 7)) -> $($remoteSha.Substring(0, 7))."
if ($current -and $current -ne $baseBranch) { Write-Host "sync: you are still on '$current'; its files were not touched." }
exit 0
