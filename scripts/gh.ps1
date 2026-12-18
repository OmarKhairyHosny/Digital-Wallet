<#
.SYNOPSIS
  Runs the GitHub CLI (gh) as this project's GitHub login, whatever login is active on
  the machine.

.DESCRIPTION
  A machine can hold more than one gh login (for example a work one and a personal one).
  Plain "gh" uses whichever is active, which may be the wrong one for this project.
  This script asks gh for the token of the login named in this clone's git settings and
  hands it to that one gh command only. It never switches the active login and never
  prints a token.

  Settings, per clone (the kit's install script sets them; you can also set them by hand):
    git config --local kit.ghUser <login>      required: the GitHub login for this project
    git config --local kit.repo <owner/name>   optional: gh then always acts on this repository
                                               (in a fork, plain gh may act on the original)

  Everything after the script name goes to gh unchanged. The exit code is gh's.
  For long or quoted text use gh's file options (--body-file), not --body.

.EXAMPLE
  powershell -NoProfile -ExecutionPolicy Bypass -File scripts/gh.ps1 issue view 12

.EXAMPLE
  powershell -NoProfile -ExecutionPolicy Bypass -File scripts/gh.ps1 api user --jq .login
#>
$ErrorActionPreference = 'Stop'

function Stop-Here([string]$Message) {
    [Console]::Error.WriteLine("gh.ps1: $Message")
    exit 2
}

# Run a native command quietly. Returns its first output line (or $null); the exit code
# is left in $script:LastExit.
function Get-FirstLine([string]$File, [string[]]$Arguments) {
    $old = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try { $out = & $File @Arguments 2>$null; $script:LastExit = $LASTEXITCODE } finally { $ErrorActionPreference = $old }
    $lines = @($out | ForEach-Object { [string]$_ } | Where-Object { $_ })
    if ($lines.Count -gt 0) { return $lines[0].Trim() }
    return $null
}

$user = Get-FirstLine 'git' @('config', '--get', 'kit.ghUser')
if (-not $user) { Stop-Here 'no GitHub login is set for this project. Set it once: git config --local kit.ghUser <login>' }
if ($user -notmatch '^[A-Za-z0-9-]+$') { Stop-Here "kit.ghUser '$user' is not a GitHub login name" }
if (-not (Get-Command gh -ErrorAction SilentlyContinue)) { Stop-Here 'the GitHub CLI (gh) is not installed or not on PATH' }

$token = Get-FirstLine 'gh' @('auth', 'token', '--user', $user)
if ($script:LastExit -ne 0 -or -not $token) { Stop-Here "gh has no login for '$user' on this machine. Sign in once: gh auth login" }

$repo = Get-FirstLine 'git' @('config', '--get', 'kit.repo')
if ($repo -and $repo -notmatch '^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$') { Stop-Here "kit.repo '$repo' does not look like owner/name" }

$oldToken = $env:GH_TOKEN
$oldRepo = $env:GH_REPO
$code = 1
try {
    $env:GH_TOKEN = $token
    if ($repo) { $env:GH_REPO = $repo }
    $ErrorActionPreference = 'Continue'
    & gh @args
    $code = $LASTEXITCODE
} finally {
    $env:GH_TOKEN = $oldToken
    $env:GH_REPO = $oldRepo
}
exit $code
