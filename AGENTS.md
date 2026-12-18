## Agent skills

### Issue tracker

Issues live in GitHub Issues for `OmarKhairyHosny/Digital-Wallet` (via the `gh` CLI). See `docs/agents/issue-tracker.md`.

### Domain docs

Single-context: one `GLOSSARY.md` and `docs/adr/` at the repo root. See `docs/agents/domain.md`.

## Sensitive areas

`Wallet.Money`, `Wallet.Accounts`, and `Wallet.Database` (migrations) are sensitive. A ticket that changes any of them runs in the Pair lane, built with the developer watching. The Box and Cloud lanes take such a ticket only alongside the Pair lane, never on their own. Why: `docs/adr/0016-projects-split-along-what-must-be-kept-apart.md`.
