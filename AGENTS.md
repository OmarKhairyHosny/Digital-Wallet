## Project notes

- **Domain words live in `GLOSSARY.md`.** This repository has no `CONTEXT.md`, so wherever the kit block below says `CONTEXT.md`, read `GLOSSARY.md`.
- **`gh` is run only through `scripts/gh.ps1`.**

## Sensitive areas

`Wallet.Money`, `Wallet.Accounts`, and `Wallet.Database` (migrations) are sensitive. A ticket that changes any of them runs in the Pair lane, built with the developer watching. The Box and Cloud lanes take such a ticket only alongside the Pair lane, never on their own. Why: `docs/adr/0016-projects-split-along-what-must-be-kept-apart.md`.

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

## Domain language

If `CONTEXT.md` exists, read it before naming things and use its terms.

## Agent skills

### Issue tracker

Tickets are GitHub issues on this repository. Run `gh` through `scripts/gh.ps1`, never plain `gh`: the script uses this project's GitHub login, and the guardrail hook blocks plain `gh`. See `docs/agents/issue-tracker.md`.

### Triage labels

The five default triage labels plus lane, type and security labels. See `docs/agents/triage-labels.md`.

### Domain docs

Single context: `CONTEXT.md` and `docs/adr/` at the repository root. See `docs/agents/domain.md`.
<!-- kit:end -->
