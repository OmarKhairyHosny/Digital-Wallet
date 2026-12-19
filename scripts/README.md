# The gate and the git hooks

`gate.ps1` is the one check every change must pass before it is called done,
whoever made it (an agent or a person) and wherever it ran. It compares your
branch with the base branch (from the point where they split) and checks:

| Check | Fails when |
| ----- | ---------- |
| real-work | there is no commit after the split point |
| allowed-paths | a changed file is outside `-AllowedPaths` (no list: fail for agents, warning for humans) |
| weakened-tests | a test file is deleted, loses tests or assertions, or gains a skip, ignore or commented-out assertion |
| protected-files | a protected file changed (see `gate.config.json`); fail for agents, warning for humans |
| frozen-contracts | a file listed in `docs/frozen-contracts.md` was modified, deleted or renamed without `-ChangeRequest` |
| secrets | an added line looks like a token, private key or hard-coded password (file and line are shown, never the value) |
| build-and-tests | one of the test commands in `gate.config.json` fails (skip with `-SkipTests`) |

## Run it

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/gate.ps1 -AllowedPaths src/app/,tests/
```

Options: `-Base <ref>`, `-Actor agent|human` (or the `GATE_ACTOR` environment
variable; default `agent`), `-ChangeRequest "#123"`, `-SkipTests`. Works in
Windows PowerShell 5.1 and PowerShell 7.

It prints a table and a `gate:` line for the PR, and writes
`artifacts/gate/<commit>/summary.json` (git ignores `artifacts/`).
Exit code: 0 pass, 1 fail, 2 bad usage.

`gate.selftest.ps1` plants known problems in a throwaway repository in the temp
folder and checks that the gate catches each one. It does not touch this project.

## Settings: gate.config.json

| Setting | Meaning |
| ------- | ------- |
| `base` | the branch to compare with, for example `origin/main` |
| `testCommands` | the commands that must pass, each written the way you type it in a terminal |
| `testPaths` | where test files live (for the weakened-tests check) |
| `protectedPaths` | more files only a human may change; the kit's own files (`.github/`, `.claude/`, `scripts/gate*`, `scripts/hooks/`, `scripts/install-hooks.ps1`, `scripts/gh.ps1`, `scripts/ship.ps1`, `scripts/sync.ps1`, `scripts/github-setup.ps1`, `scripts/kit-manifest.json`) are always protected, listed here or not |
| `frozenContractsFile` | the list of frozen contracts |
| `exceptionsFile`, `maxExceptionDays` | see Exceptions below |
| `ciSetupCommands` | GitHub only: commands that download what the tests need, run before the gate (for example `npm ci`) |
| `cloud.warmupCommands` | Cloud lane: run once with internet before the agent starts, because the agent has none (for example the test commands, so everything is built) |
| `cloud.agentCommands` | Cloud lane: the command starts the agent may run, for example `npm test` |
| `cloud.fix` | Cloud lane: lets a draft PR fix the review bot's blocking findings, see below |
| `services.postgres` | GitHub only: a PostgreSQL database for the tests, see below |

## A database for the tests on GitHub

With `services.postgres` in `gate.config.json`, `gate-services.sh` starts
PostgreSQL in `verify.yml` and in both test jobs of the Cloud lane:

```json
"services": {
  "postgres": {
    "version": "18",
    "user": "app",
    "database": "app",
    "env": "ConnectionStrings__Default",
    "connectionString": "Host={host};Port={port};Username={user};Database={database}"
  }
}
```

The tests get the connection string in the variable named by `env`, with
`{host}`, `{port}`, `{user}` and `{database}` filled in. The user may create
databases and roles but is not a superuser, so row-level security and grants
still apply in the tests.

The connection uses PostgreSQL's local socket (`{host}` is
`/var/run/postgresql`) and no password, on purpose: the Cloud agent's sandbox
has no network but allows local sockets, and Claude Code removes any variable
whose value holds a password before the agent's commands see it. Write the
connection string without a password, and keep `{host}` in it. For Node.js or
Python use `postgresql://{user}@/{database}?host={host}&port={port}`.

On your own PC the tests use your own database and your own value of that
variable. Never run `gate-services.sh` there.

## The Cloud fix loop

`.github/workflows/agent-fix.yml` does nothing until `gate.config.json` on the
base branch has `cloud.fix`:

```json
"cloud": {
  "warmupCommands": [],
  "agentCommands": [],
  "fix": {
    "reviewApp": "my-review-bot",
    "check": "debate-review",
    "maxRounds": 2
  }
}
```

| Setting | Meaning |
| ------- | ------- |
| `reviewApp` | the review bot's GitHub App name (its slug). Only its review and its check count |
| `check` | the name of the bot's check; default `debate-review` |
| `maxRounds` | how many fix rounds one pull request gets, 1 to 5; default 2 |

A round starts when that check ends in failure on the newest commit of an
open draft PR from a `cloud/issue-N` branch of this repository, without the
label `needs-human`. The agent gets the ticket (issue N) and the bot's review
of that commit, may change only the ticket's allowed folders, and its commits
pass the gate before they are pushed (a plain push, never a force push). Each
pushed round leaves a comment from `github-actions[bot]`; those comments are
how rounds are counted. When the rounds are used up, the PR is no longer a
draft, the agent writes that a finding needs another file or a person, or a
job fails, the PR gets `needs-human` and a comment that says why.

GitHub starts a workflow from a check only when the check was not made by
GitHub Actions itself, and only from the workflow file on the default branch,
so a pull request cannot change how its own fixes are made.

## What the test check can miss

It counts lines, it does not understand code. It knows the usual test and
assertion forms of C#, JavaScript and TypeScript, Python, Java and Go. It will
not notice an assertion made weaker, a test whose body was emptied while one
assert stays, logic moved into a helper that never fails, or a test file that
is no longer part of the test run. Human review still matters.

## Exceptions

`gate-exceptions.json` can turn one check's failure on one path into a warning:

```json
{
  "exceptions": [
    { "check": "allowed-paths", "path": "src/shared/**", "reason": "why", "expires": "2027-01-31", "addedBy": "name" }
  ]
}
```

All five fields are required. `expires` must be a future date at most 90 days
ahead. Expired or incomplete entries are ignored and shown as warnings. The file
is protected, so only a human can add an entry.

## The pre-push hook

`hooks/pre-push` blocks pushes to `main` or `master`. For other branches it
allows the push when `artifacts/gate/<commit>/summary.json` says the gate passed
with tests run on a clean tree; otherwise it runs the gate (as human) and
allows the push only if it passes.

- Turn it on for this clone: `powershell -File scripts/install-hooks.ps1`
- Turn it off: `powershell -File scripts/install-hooks.ps1 -Uninstall`
- One-off bypass, with a reason that gets logged to `artifacts/gate/bypass.log`:
  set the environment variable `GATE_BYPASS_PREPUSH` to the reason before pushing.

## GitHub as the right login: gh.ps1

A machine can hold more than one GitHub login. `gh.ps1` runs one `gh` command
with the token of this project's login, and never switches the active login.
For agents the guardrail hook blocks plain `gh`, so this script is their only way.

```powershell
git config --local kit.ghUser <login>
git config --local kit.repo <owner/name>
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/gh.ps1 issue view 12
```

## After a merge: sync.ps1

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/sync.ps1
```

It downloads the branches from GitHub as this project's login and moves your
local main branch forward when that is a plain fast-forward. It never pushes,
never rebases and never throws work away. When your main has commits GitHub
does not have, or you are on main with uncommitted changes, it changes nothing
and says so.

## The GitHub side, once: github-setup.ps1

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/github-setup.ps1 -DryRun
```

It creates the workflow's labels that are missing and lists which secrets the
Cloud lane still needs (names only; it never handles a secret value). With
`-Protect` it protects the main branch, with `-SquashOnly` it allows only
squash merges. Only a person runs it; the guardrail hook blocks it for agents.

In a new project it also makes the first push. Create an empty repository on
GitHub, then:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/github-setup.ps1 -Repo <owner/name> -FirstPush
```

`-Repo` saves the repository's name for this clone. `-FirstPush` pushes the
main branch as the project's login, and only when the repository on GitHub has
no branch at all yet. Later changes go through a branch and `ship.ps1`. Do the
first push before you turn on the pre-push hook: the hook blocks every push to
the main branch.

## Shipping a finished branch: ship.ps1

One command for a person, when a ticket's branch is finished:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/ship.ps1 -Issue 12
```

It checks that nothing is uncommitted, reuses the passing gate result for the
commit (or runs the gate), pushes the branch as the project's login and opens
the pull request with the gate line in it. `-DryRun` stops before the push and
shows what would happen. `-Draft` opens a draft. `-Review` then runs the
command stored in `git config kit.reviewCommand`. It never merges. Agents
cannot run it: the git guardrail blocks it.

## Where these files come from

These files were put here by the workflow kit. `kit-manifest.json` lists the
kit's version and the files the kit may update when you run its install script
again. Your own settings (`gate.config.json`, `gate-exceptions.json`, the docs
and the Claude settings) are never overwritten.
