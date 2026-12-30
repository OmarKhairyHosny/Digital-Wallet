## Project notes

- **At the end of every ticket, list each file you created or changed, with one line on what it is for.**

### Writing tickets (from the M1 retro)

- Every ticket has an `## Allowed folders` section, filled in when the ticket is written.
- A ticket whose changes are all in protected files (rule R4, such as `AGENTS.md`, `.github/` or `scripts/gate*`) gets the lane **Human**, never an agent lane.
- A change to a root file (such as `.env.example` or `Directory.Packages.props`) can't be listed under Allowed folders. Make it its own small **Human** ticket, done before the ticket that needs it.
- Every port, setting name and value is decided in the spec or an ADR before tickets are written. An agent never has to choose one.
- When a decision changes during a ticket, update that ticket's text too, so it says what was actually built.

## Run and test

These commands are written here and nowhere else: other documents point to this section. Run them from the repository root. Each one is a plain `docker` or `dotnet` command, not a script, so it runs the same in PowerShell, in bash, in GitHub Actions and in the Cloud lane.

The apps and the tests read their settings from environment variables. `.env.example` lists every setting with its value. `docker compose` reads `.env` by itself; for the `dotnet` commands, set the variables in your shell first.

| What | Command | Needs the database |
| ---- | ------- | ------------------ |
| Start the database (PostgreSQL 18) | `docker compose up -d` | It starts it |
| Run the migrations | `dotnet run --project src/Wallet.Admin -- migrate` | Yes |
| Create an Operator | `dotnet run --project src/Wallet.Admin -- create-operator <name>` | Yes |
| Remove an Operator | `dotnet run --project src/Wallet.Admin -- remove-operator <name>` | Yes |
| Run the wallet | `dotnet run --project src/Wallet.Api` | Yes |
| Run the Funding Source simulator | `dotnet run --project src/FundingSource.Simulator` | No |
| Run the unit tests | `dotnet test --project tests/Wallet.UnitTests/Wallet.UnitTests.csproj` | No |
| Run the database tests | `dotnet test --project tests/Wallet.DatabaseTests/Wallet.DatabaseTests.csproj` | Yes |

"Needs the database" means Docker must be running on a PC, with `docker compose up -d` done. In GitHub Actions and the Cloud lane there is no Docker: `scripts/gate-services.sh` starts PostgreSQL instead (ADR 0015).

Ports: the wallet listens on **5098** (`WALLET_PORT`) and the Funding Source simulator on **5099** (`FUNDING_SOURCE_SIMULATOR_PORT`).

## Sensitive areas

`Wallet.Money`, `Wallet.Accounts`, and `Wallet.Database` (migrations) are sensitive. The Box lane may build a ticket that changes any of them on its own, and a person must review and merge each such pull request. The Pair lane may take one too. The Cloud lane never takes one on its own. Why: `docs/adr/0016-projects-split-along-what-must-be-kept-apart.md`.

<!-- kit:begin (managed by the workflow kit; edit outside this block) -->
## Rules

AI agents and humans both work here. Agents work from a ticket (a GitHub issue)
and hand back a branch and a pull request; a human reviews and merges.

| ID | Rule | Checked by |
| -- | ---- | ---------- |
| R1 | Never push, never commit to `main`, never merge. | Claude settings deny rules, `.claude/hooks/git-guardrails.mjs`, pre-push hook |
| R2 | Never weaken a test: no deleted tests or asserts, no skipped or ignored tests. | gate check `weakened-tests` |
| R3 | Change only the folders the ticket allows. | gate check `allowed-paths` |
| R4 | Protected files are human-only: `.github/`, `.claude/`, `scripts/gate*`, `scripts/hooks/`, `scripts/install-hooks.ps1`, `scripts/gh.ps1`, `scripts/ship.ps1`, `scripts/sync.ps1`, `scripts/github-setup.ps1`, `scripts/kit-manifest.json`, `AGENTS.md`, `CLAUDE.md`, `docs/agents/`, `docs/frozen-contracts.md` and build settings (`Directory.Build.props`, `Directory.Build.targets`, `global.json`, `nuget.config`). | gate check `protected-files`, Claude settings ask rules |
| R5 | Frozen contracts (`docs/frozen-contracts.md`) change only with an accepted change request. | gate check `frozen-contracts` |
| R6 | No secrets: never read `.env` or key files, never put a token in code, logs or commits. | Claude settings deny rules, gate check `secrets` |
| R7 | Done means `scripts/gate.ps1` exits 0 and its output is shown. | the gate itself, the PR template |
| R8 | Do what the ticket says and nothing more. List extras under NOT IN THE SPEC in the PR. When blocked, stop and say why. | human review |

If a rule and a ticket disagree, the rule wins: stop and say so in the ticket.

## The gate

Run it before you say a task is done, and pass the folders the ticket allows:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/gate.ps1 -AllowedPaths src/app/,tests/
```

It runs the test commands listed in `scripts/gate.config.json`, prints a table
and a `gate:` line, and writes `artifacts/gate/<sha>/summary.json`. Paste the
`gate:` line into the PR. See `scripts/README.md`.

## Shipping

A person ships a finished branch with `scripts/ship.ps1` (gate, push, pull
request) and sets up GitHub with `scripts/github-setup.ps1`. Agents never run
these and never merge.

## GitHub and tickets

Tickets are GitHub issues on this repository. Run `gh` through `scripts/gh.ps1`,
never plain `gh`: the script uses this project's GitHub login, and the guardrail
hook blocks plain `gh`. See `docs/agents/issue-tracker.md` and
`docs/agents/triage-labels.md`.

## Domain language

If `GLOSSARY.md` (or `GLOSSARY-MAP.md`) exists, read it before naming things and
use its terms. Decisions are in `docs/adr/`. See `docs/agents/domain.md`.
<!-- kit:end -->
