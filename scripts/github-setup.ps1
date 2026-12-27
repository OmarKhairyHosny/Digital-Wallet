<#
.SYNOPSIS
  Sets up the GitHub side of this project for the workflow: the labels, and on request the
  first push of the main branch to a new empty repository, the protection of the main
  branch and squash-only merging. It also says which secrets the Cloud lane still needs.
  One command, run by a person, once per repository.

.DESCRIPTION
  It works on the repository in "git config kit.repo" as the login in "git config
  kit.ghUser" (never the login that happens to be active). Run it again at any time: it
  only adds what is missing.

    first push  with -FirstPush: pushes the main branch of a new project to its GitHub
                repository, as the project's login. Only when that repository has no
                branch at all yet. A repository that already has a branch is never
                pushed to: changes go through scripts/ship.ps1 and a pull request.
    labels      always: creates the workflow's labels that the repository does not have.
                A label that exists is never changed.
    secrets     always: only looks at the NAMES of the repository's secrets and lists the
                ones the Cloud lane needs and does not find. It never reads, asks for or
                sets a secret value: you set them yourself, with the command it prints.
    protection  with -Protect: protects the main branch: changes only through pull
                requests, the checks in -RequiredChecks must pass, no force-push, no
                delete, the same rules for the owner. A branch that already has a
                protection rule is left as it is, and the difference is reported.
    merging     with -SquashOnly: pull requests can only be squash-merged, and a merged
                branch is deleted on GitHub.
  Without -Protect and -SquashOnly it only reports how those two are set now.

  It never merges and never changes code. It pushes only with -FirstPush, and then only
  the main branch to a repository that is still empty.
  Agents must not run this script: it changes repository settings. The git guardrail
  blocks it in Claude sessions.

.PARAMETER Repo
  The repository on GitHub as owner/name, for a project that does not know it yet. It is
  saved in this clone's git settings (kit.repo), and the remote "origin" is added when
  there is none.
.PARAMETER FirstPush
  Push the main branch to the repository when it is still empty (see above).
.PARAMETER Protect
  Protect the main branch (see above).
.PARAMETER RequiredChecks
  The checks a pull request must pass, for -Protect. Default: verify.
  More than one: "verify,debate-review".
.PARAMETER SquashOnly
  Allow only squash merges and delete merged branches.
.PARAMETER DryRun
  Only read and report what would be done. Nothing on GitHub is changed.

.EXAMPLE
  powershell -NoProfile -ExecutionPolicy Bypass -File scripts/github-setup.ps1 -DryRun

.EXAMPLE
  powershell -NoProfile -ExecutionPolicy Bypass -File scripts/github-setup.ps1 -Protect -SquashOnly

.EXAMPLE
  powershell -NoProfile -ExecutionPolicy Bypass -File scripts/github-setup.ps1 -Repo my-login/my-new-app -FirstPush
#>
[CmdletBinding()]
param(
    [string]$Repo,
    [switch]$FirstPush,
    [switch]$Protect,
    [string[]]$RequiredChecks = @('verify'),
    [switch]$SquashOnly,
    [switch]$DryRun
)

$ErrorActionPreference = 'Stop'
$Utf8NoBom = New-Object System.Text.UTF8Encoding $false
try { [Console]::OutputEncoding = $Utf8NoBom } catch { }

function Stop-Here([string]$Message, [int]$Code = 1) {
    [Console]::Error.WriteLine("github-setup: STOPPED: $Message")
    exit $Code
}

# Run a native command and return @{ code; out } where out is the list of output lines.
# With -All the error output is in the list too (to read an error message from gh).
function Invoke-Native([string]$File, [string[]]$Arguments, [switch]$All) {
    $old = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        if ($All) { $out = & $File @Arguments 2>&1 } else { $out = & $File @Arguments 2>$null }
        $code = $LASTEXITCODE
    } finally { $ErrorActionPreference = $old }
    $lines = @($out | ForEach-Object { [string]$_ } | Where-Object { $_ -ne '' })
    return @{ code = $code; out = $lines }
}
function Get-First([string]$File, [string[]]$Arguments) {
    $r = Invoke-Native $File $Arguments
    if ($r.out.Count -gt 0) { return $r.out[0].Trim() }
    return $null
}

# ---------------------------------------------------------------- settings
$top = Get-First 'git' @('rev-parse', '--show-toplevel')
if (-not $top) { Stop-Here 'not inside a git repository' 2 }
Set-Location -LiteralPath $top

$baseBranch = ''
if (Test-Path -LiteralPath 'scripts/gate.config.json') {
    try {
        $config = Get-Content -LiteralPath 'scripts/gate.config.json' -Raw -Encoding UTF8 | ConvertFrom-Json
        if ($config.base) { $baseBranch = ([string]$config.base) -replace '^origin/', '' }
    } catch { Stop-Here 'scripts/gate.config.json cannot be read' 2 }
}

$checks = @()
foreach ($c in @($RequiredChecks)) { foreach ($part in ([string]$c -split ',')) { $t = $part.Trim(); if ($t -and $checks -notcontains $t) { $checks += $t } } }
if ($Protect -and $checks.Count -eq 0) { Stop-Here '-RequiredChecks is empty: name at least one check, for example verify' 2 }
foreach ($c in $checks) { if ($c -notmatch '^[A-Za-z0-9 _./()-]+$') { Stop-Here "the check name '$c' has characters this script does not accept" 2 } }

$user = Get-First 'git' @('config', '--get', 'kit.ghUser')
if (-not $user) { Stop-Here 'no GitHub login is set for this project. Set it once: git config --local kit.ghUser <login>' 2 }
if ($user -notmatch '^[A-Za-z0-9-]+$') { Stop-Here "kit.ghUser '$user' is not a GitHub login name" 2 }
# PowerShell does not tell $Repo and $repo apart, so the option's value gets its own name first.
$repoOption = $Repo
$savedRepo = Get-First 'git' @('config', '--get', 'kit.repo')
$repo = $savedRepo
if ($repoOption) {
    if ($repoOption -notmatch '^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$') { Stop-Here "-Repo '$repoOption' does not look like owner/name" 2 }
    if ($savedRepo -and $savedRepo -ne $repoOption) { Stop-Here "this project already belongs to the repository '$savedRepo' (git config kit.repo). If '$repoOption' is the right one, change it first: git config --local kit.repo $repoOption" 2 }
    $repo = $repoOption
}
if (-not $repo) {
    $origin = Get-First 'git' @('remote', 'get-url', 'origin')
    if ($origin -and $origin -match 'github\.com[:/]([A-Za-z0-9_.-]+)/([A-Za-z0-9_.-]+?)(?:\.git)?/?$') { $repo = "$($Matches[1])/$($Matches[2])" }
}
if (-not $repo) { Stop-Here 'the GitHub repository is not known. Name it once: add -Repo <owner/name> to this command' 2 }
if ($repo -notmatch '^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$') { Stop-Here "kit.repo '$repo' does not look like owner/name" 2 }
if (-not (Get-Command gh -ErrorAction SilentlyContinue)) { Stop-Here 'the GitHub CLI (gh) is not installed or not on PATH' 2 }
$token = Get-First 'gh' @('auth', 'token', '--user', $user)
if (-not $token) { Stop-Here "gh has no login for '$user' on this machine. Sign in once: gh auth login" 2 }

$labels = @(
    @{ name = 'needs-triage'; color = 'fbca04'; text = 'Maintainer needs to evaluate this issue' },
    @{ name = 'needs-info'; color = 'd876e3'; text = 'Waiting on reporter for more information' },
    @{ name = 'ready-for-agent'; color = '0e8a16'; text = 'Fully specified, ready for an AFK agent' },
    @{ name = 'ready-for-human'; color = '1d76db'; text = 'Requires human implementation' },
    @{ name = 'wontfix'; color = 'ffffff'; text = 'Will not be actioned' },
    @{ name = 'lane:pair'; color = 'c5def5'; text = 'Runs with a human at the keyboard' },
    @{ name = 'lane:box'; color = 'bfd4f2'; text = 'Runs unattended in a local Docker sandbox' },
    @{ name = 'lane:cloud'; color = '5319e7'; text = 'Runs unattended in the cloud. Only the owner adds it: it starts the Cloud lane' },
    @{ name = 'needs-human'; color = 'd93f0b'; text = 'The Cloud fix loop stopped: a human takes over' },
    @{ name = 'triage:approved'; color = '0e8a16'; text = 'The owner approves the triage proposal on this ticket' },
    @{ name = 'from-ci'; color = 'd93f0b'; text = 'Opened by the intake workflow: something failed on the main branch' },
    @{ name = 'security'; color = 'b60205'; text = 'A security issue. Pair lane only. No details in a public issue' },
    @{ name = 'bug'; color = 'd73a4a'; text = 'Something is broken' },
    @{ name = 'enhancement'; color = 'a2eeef'; text = 'New or better behaviour' }
)
$cloudSecrets = @(
    @{ name = 'CLAUDE_CODE_OAUTH_TOKEN'; text = 'lets the Cloud agent use Claude. Make one on your machine with: claude setup-token' },
    @{ name = 'AGENT_GH_TOKEN'; text = 'lets the last Cloud job push the branch and open the draft pull request. A fine-grained token for this repository only, with Contents and Pull requests set to Read and write' }
)

$problems = @()
$script:did = @()
function Add-Did([string]$Text) { $script:did += $Text }
$word = 'github-setup'
if ($DryRun) { Write-Host 'DRY RUN: nothing on GitHub is changed. This is what would happen.' }

$oldToken = $env:GH_TOKEN
$exitCode = 0
try {
    $env:GH_TOKEN = $token

    # ------------------------------------------------------------ who and where
    $login = Get-First 'gh' @('api', 'user', '--jq', '.login')
    if ($login -ne $user) { Stop-Here "the token of '$user' answers as '$login'. Nothing was changed." }
    $info = Invoke-Native 'gh' @('api', "repos/$repo", '--jq', '[.private, .default_branch, (.permissions.admin // false), (.allow_squash_merge // false), (.allow_merge_commit // false), (.allow_rebase_merge // false), (.delete_branch_on_merge // false)] | @tsv') -All
    if ($info.code -ne 0 -or $info.out.Count -eq 0) { Stop-Here "the repository $repo cannot be read as $user ($($info.out -join ' ')). Nothing was changed." }
    $f = $info.out[0].Trim() -split "`t"
    if ($f.Count -lt 7) { Stop-Here "unexpected answer from GitHub about $repo. Nothing was changed." }
    $isPrivate = ($f[0] -eq 'true'); $defaultBranch = $f[1]; $isAdmin = ($f[2] -eq 'true')
    $squash = ($f[3] -eq 'true'); $mergeCommit = ($f[4] -eq 'true'); $rebase = ($f[5] -eq 'true'); $deleteMerged = ($f[6] -eq 'true')
    if (-not $baseBranch) { $baseBranch = $defaultBranch }
    $kind = 'public'; if ($isPrivate) { $kind = 'private' }
    Write-Host "${word}: $repo ($kind) as $user, main branch: $baseBranch"
    if (-not $isAdmin) { Write-Host "${word}: note: '$user' is not an admin of this repository. Labels may work; protection, merge settings and secrets need an admin." }

    # ------------------------------------------------------------ remember the repository (-Repo)
    $url = "https://github.com/$repo.git"
    if ($repoOption -and -not $DryRun) {
        if (-not $savedRepo) {
            $r = Invoke-Native 'git' @('config', '--local', 'kit.repo', $repo)
            if ($r.code -eq 0) { Write-Host "${word}: saved for this project: repository $repo (git config kit.repo)" }
            else { $problems += 'the repository name could not be saved in the git settings' }
        }
        if (-not (Get-First 'git' @('remote', 'get-url', 'origin'))) {
            $r = Invoke-Native 'git' @('remote', 'add', 'origin', $url)
            if ($r.code -eq 0) { Write-Host "${word}: added the remote 'origin' = $url" }
        }
    }

    # ------------------------------------------------------------ first push of the main branch
    if ($FirstPush) {
        Write-Host ''
        Write-Host "First push of '$baseBranch'"
        $cred = @('-c', 'credential.helper=', '-c', 'credential.helper=!gh auth git-credential')
        $localSha = Get-First 'git' @('rev-parse', '--verify', '--quiet', "refs/heads/$baseBranch^{commit}")
        $ls = Invoke-Native 'git' ($cred + @('ls-remote', '--heads', $url))
        if (-not $localSha) {
            Write-Host "  NOT pushed: there is no local branch '$baseBranch' with a commit. Make the first commit, then run this again."
            $problems += "first push: no local branch $baseBranch"
        } elseif ($ls.code -ne 0) {
            Write-Host "  NOT pushed: the branches of $repo could not be read as $user (git exit $($ls.code))."
            $problems += 'first push: the branches on GitHub could not be read'
        } else {
            $short = $localSha.Substring(0, 7)
            $heads = @{}
            foreach ($line in $ls.out) { if ($line -match '^([0-9a-f]{40,64})\s+refs/heads/(.+)$') { $heads[$Matches[2]] = $Matches[1] } }
            $hooksPath = Get-First 'git' @('config', '--get', 'core.hooksPath')
            if ($heads.ContainsKey($baseBranch) -and $heads[$baseBranch] -eq $localSha) {
                Write-Host "  already there: '$baseBranch' on GitHub is this same commit ($short). Nothing to push."
            } elseif ($heads.Count -gt 0) {
                $names = @($heads.Keys | Sort-Object) -join ', '
                Write-Host "  NOT pushed: $repo already has $($heads.Count) branch(es): $names. A first push is only for a repository that is still empty."
                Write-Host '  For a change, work on a branch and use scripts/ship.ps1.'
                $problems += 'first push: the repository on GitHub is not empty'
            } elseif ($hooksPath -and (Test-Path -LiteralPath (Join-Path $hooksPath 'pre-push'))) {
                Write-Host "  NOT pushed: the pre-push hook is on, and it blocks every push to '$baseBranch'."
                Write-Host '  Turn it off for this one push, run this again, then turn it on again:'
                Write-Host '    powershell -File scripts/install-hooks.ps1 -Uninstall'
                Write-Host '    powershell -File scripts/install-hooks.ps1'
                $problems += 'first push: the pre-push hook is on'
            } elseif ($DryRun) {
                Write-Host "  would push '$baseBranch' ($short) to the empty repository $repo."
            } else {
                Write-Host "  pushing '$baseBranch' ($short) to the empty repository $repo ..."
                $old = $ErrorActionPreference
                $ErrorActionPreference = 'Continue'
                try {
                    & git @cred push $url "refs/heads/${baseBranch}:refs/heads/$baseBranch"
                    $pushExit = $LASTEXITCODE
                } finally { $ErrorActionPreference = $old }
                $after = Invoke-Native 'git' ($cred + @('ls-remote', '--heads', $url, $baseBranch))
                $arrived = @($after.out | Where-Object { $_ -match "^$localSha\s" }).Count -gt 0
                if ($pushExit -ne 0 -or -not $arrived) {
                    Write-Host "  FAILED: the push did not arrive (git exit $pushExit)."
                    $problems += 'first push failed'
                } else {
                    Invoke-Native 'git' @('update-ref', "refs/remotes/origin/$baseBranch", $localSha) | Out-Null
                    if (-not (Get-First 'git' @('remote', 'get-url', 'origin'))) { Invoke-Native 'git' @('remote', 'add', 'origin', $url) | Out-Null }
                    Invoke-Native 'git' @('branch', "--set-upstream-to=origin/$baseBranch", $baseBranch) | Out-Null
                    Write-Host "  pushed: '$baseBranch' on GitHub is now $short. From here on, changes go through a branch and scripts/ship.ps1."
                    Add-Did "first push of $baseBranch ($short)"
                }
            }
        }
    }

    # ------------------------------------------------------------ labels
    Write-Host ''
    Write-Host 'Labels'
    $have = Invoke-Native 'gh' @('label', 'list', '--repo', $repo, '--limit', '500', '--json', 'name', '--jq', '.[].name') -All
    if ($have.code -ne 0) {
        $problems += 'labels: the list could not be read'
        Write-Host "  could not read the labels: $($have.out -join ' ')"
    } else {
        $existing = @($have.out | ForEach-Object { $_.Trim().ToLowerInvariant() })
        $made = 0
        $createdLabels = 0
        foreach ($l in $labels) {
            if ($existing -contains $l.name.ToLowerInvariant()) { continue }
            if ($DryRun) { Write-Host "  would create  $($l.name)"; $made++; continue }
            $r = Invoke-Native 'gh' @('label', 'create', $l.name, '--repo', $repo, '--color', $l.color, '--description', $l.text) -All
            if ($r.code -eq 0) { Write-Host "  created       $($l.name)"; $made++; $createdLabels++ }
            else { Write-Host "  FAILED        $($l.name): $($r.out -join ' ')"; $problems += "label $($l.name) could not be created" }
        }
        if ($createdLabels -gt 0) { Add-Did "$createdLabels label(s) created" }
        if ($made -eq 0) { Write-Host "  all $($labels.Count) labels are already there. Nothing to do." }
        else { Write-Host "  ($($labels.Count - $made) of $($labels.Count) were already there and were not touched.)" }
    }

    # ------------------------------------------------------------ secrets (names only)
    Write-Host ''
    Write-Host 'Secrets for the Cloud lane'
    if (-not (Test-Path -LiteralPath '.github/workflows/agent.yml')) {
        Write-Host '  the Cloud lane workflow (.github/workflows/agent.yml) is not in this project: no secrets needed.'
    } else {
        $sec = Invoke-Native 'gh' @('secret', 'list', '--repo', $repo, '--json', 'name', '--jq', '.[].name') -All
        if ($sec.code -ne 0) {
            Write-Host "  could not read the names of the secrets: $($sec.out -join ' ')"
            $problems += 'secrets: the names could not be read'
        } else {
            $names = @($sec.out | ForEach-Object { $_.Trim() })
            $missing = @()
            foreach ($s in $cloudSecrets) {
                if ($names -contains $s.name) { Write-Host "  there    $($s.name)" }
                else { Write-Host "  MISSING  $($s.name): $($s.text)."; $missing += $s.name }
            }
            if ($missing.Count -gt 0) {
                Write-Host '  This script never handles a secret value. Set each one yourself; the command asks you to paste the value:'
                foreach ($m in $missing) { Write-Host "    powershell -NoProfile -ExecutionPolicy Bypass -File scripts/gh.ps1 secret set $m" }
                Write-Host '  Until both are there, the Cloud lane cannot run. The other lanes do not need them.'
            }
        }
    }

    # ------------------------------------------------------------ protection of the main branch
    Write-Host ''
    Write-Host "Protection of '$baseBranch'"
    $jq = '[(.required_status_checks.contexts // [] | @csv), (.enforce_admins.enabled // false), (.required_pull_request_reviews != null), (.allow_force_pushes.enabled // false), (.allow_deletions.enabled // false)] | @tsv'
    $prot = Invoke-Native 'gh' @('api', "repos/$repo/branches/$baseBranch/protection", '--jq', $jq) -All
    $protText = $prot.out -join ' '
    $state = 'unknown'
    if ($prot.code -eq 0 -and $prot.out.Count -gt 0) { $state = 'protected' }
    elseif ($protText -match 'Branch not protected') { $state = 'open' }
    elseif ($protText -match 'Upgrade to GitHub|HTTP 403') { $state = 'plan' }
    elseif ($protText -match 'Branch not found|HTTP 404') { $state = 'nobranch' }

    if ($state -eq 'protected') {
        $p = $prot.out[0] -split "`t"
        # The names come as a CSV line ("a","b"); the jq text itself must stay free of double quotes.
        $haveChecks = @(([string]$p[0]) -split ',' | ForEach-Object { $_.Trim().Trim([char]34) } | Where-Object { $_ })
        $checksText = '(none)'; if ($haveChecks.Count -gt 0) { $checksText = $haveChecks -join ', ' }
        $prs = 'no'; if ($p[2] -eq 'true') { $prs = 'yes' }
        $owner = 'no'; if ($p[1] -eq 'true') { $owner = 'yes' }
        Write-Host "  already protected. Required checks: $checksText. Pull requests only: $prs. Same rules for the owner: $owner."
        if ($Protect) {
            $lack = @($checks | Where-Object { $haveChecks -notcontains $_ })
            if ($lack.Count -gt 0) { Write-Host "  left as it is. It does not require: $($lack -join ', '). Add it in the repository settings (Branches) if you want it." }
            else { Write-Host '  left as it is: it already requires the checks you named.' }
        }
    } elseif ($state -eq 'plan') {
        Write-Host '  not available: GitHub offers branch protection for a private repository only on a paid plan (it is free for public repositories). Skipped.'
        Write-Host '  Without it nothing on GitHub forces the rules. The pre-push hook on your machine and the verify check on pull requests still run.'
    } elseif ($state -eq 'nobranch') {
        Write-Host "  the branch '$baseBranch' is not on GitHub yet. In a new project, run this again with -FirstPush."
        if ($Protect) { $problems += "protection: the branch $baseBranch is not on GitHub yet" }
    } elseif ($state -eq 'unknown') {
        Write-Host "  could not read the protection: $protText"
        if ($Protect) { $problems += 'protection: the current state could not be read' }
    } elseif (-not $Protect) {
        Write-Host "  not protected. To protect it (pull requests only, required check: $($checks -join ', ')), run this again with -Protect."
    } elseif ($DryRun) {
        Write-Host "  would protect it: pull requests only, required check(s): $($checks -join ', '), no force-push, no delete, same rules for the owner."
    } else {
        $quoted = @($checks | ForEach-Object { '"' + $_ + '"' }) -join ', '
        $body = '{ "required_status_checks": { "strict": false, "contexts": [' + $quoted + '] }, "enforce_admins": true, ' +
            '"required_pull_request_reviews": { "required_approving_review_count": 0 }, "restrictions": null, ' +
            '"allow_force_pushes": false, "allow_deletions": false }'
        $tmp = [IO.Path]::GetTempFileName()
        try {
            [IO.File]::WriteAllText($tmp, $body, $Utf8NoBom)
            $r = Invoke-Native 'gh' @('api', '-X', 'PUT', "repos/$repo/branches/$baseBranch/protection", '--input', $tmp, '--silent') -All
        } finally { Remove-Item -LiteralPath $tmp -Force -ErrorAction SilentlyContinue }
        $rText = $r.out -join ' '
        if ($r.code -eq 0) {
            Write-Host "  protected: pull requests only, required check(s): $($checks -join ', '), no force-push, no delete, same rules for the owner."
            Add-Did "branch $baseBranch protected"
        } elseif ($rText -match 'Upgrade to GitHub|HTTP 403') {
            Write-Host '  not available: GitHub offers branch protection for a private repository only on a paid plan (it is free for public repositories). Skipped.'
        } else {
            Write-Host "  FAILED: $rText"
            $problems += 'protection could not be set'
        }
    }

    # ------------------------------------------------------------ merging
    Write-Host ''
    Write-Host 'Merging pull requests'
    $ways = @(); if ($squash) { $ways += 'squash' }; if ($mergeCommit) { $ways += 'merge commit' }; if ($rebase) { $ways += 'rebase' }
    $waysText = '(unknown)'; if ($ways.Count -gt 0) { $waysText = $ways -join ', ' }
    $del = 'no'; if ($deleteMerged) { $del = 'yes' }
    $isSquashOnly = ($squash -and -not $mergeCommit -and -not $rebase -and $deleteMerged)
    Write-Host "  now allowed: $waysText. Merged branches are deleted on GitHub: $del."
    if ($isSquashOnly) {
        Write-Host '  already squash-only. Nothing to do.'
    } elseif (-not $SquashOnly) {
        Write-Host '  To allow only squash merges (one commit per pull request) and delete merged branches, run this again with -SquashOnly.'
    } elseif ($DryRun) {
        Write-Host '  would allow only squash merges and delete merged branches.'
    } else {
        $r = Invoke-Native 'gh' @('api', '-X', 'PATCH', "repos/$repo", '-F', 'allow_squash_merge=true', '-F', 'allow_merge_commit=false', '-F', 'allow_rebase_merge=false', '-F', 'delete_branch_on_merge=true', '--silent') -All
        if ($r.code -eq 0) { Write-Host '  set: only squash merges, merged branches are deleted on GitHub.'; Add-Did 'squash-only merging set' }
        else { Write-Host "  FAILED: $($r.out -join ' ')"; $problems += 'merge settings could not be set' }
    }
} finally {
    $env:GH_TOKEN = $oldToken
}

Write-Host ''
if ($problems.Count -gt 0) {
    Write-Host "${word}: finished with $($problems.Count) problem(s): $($problems -join '; ')"
    $exitCode = 1
} elseif ($DryRun) {
    Write-Host "${word}: dry run finished. Nothing on GitHub was changed."
} elseif ($script:did.Count -eq 0) {
    Write-Host "${word}: done. Nothing needed changing."
} else {
    Write-Host "${word}: done. Changed on GitHub: $($script:did -join '; ')."
}
exit $exitCode
