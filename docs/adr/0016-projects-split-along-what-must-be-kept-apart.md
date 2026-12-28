# One deployable app, split into projects along the lines that must be kept apart

The code is one deployable app divided into a few projects, with the divisions placed where two earlier decisions need separation that someone must enforce: Operator code must have no route to code that writes money (G7, ADR 0011), and money SQL must live in exactly one place (ADR 0013). We chose this so that "an Operator moves money" is a compile error rather than a review finding.

## Projects

| Project | Contains | May not |
|---|---|---|
| `Wallet.Money` | Ledger, Movements, limits, locking, idempotency, follow-ups, reconciliation. The only project with money SQL. Offers a small set of operations: open a Wallet, request a Top-up, make a Transfer, request a Withdrawal, apply an answer, read a Wallet and its History, apply or lift a Freeze. | Know anything about HTTP |
| `Wallet.Accounts` | Accounts, sign-in, multi-factor authentication, sessions, the fixed kind | Touch money tables |
| `Wallet.Operators` | The Operator gate and Operator Actions, verification decisions, work lists. Uses only the read and Freeze operations of `Wallet.Money`. | Reference any money-writing operation |
| `Wallet.FundingSource` | The interface to the Funding Source, the HTTP client for it, and the callback signature check | Apply an answer by itself; it must call `Wallet.Money` (ADR 0009) |
| `Wallet.Api` | The HTTP host: the two endpoint areas, rate limiting, background services, wiring | Contain business rules or SQL |
| `Wallet.Database` | EF Core migrations and the explicit SQL for constraints and permissions (ADR 0013) | Be referenced by running code paths |
| `Wallet.Admin` | Console commands run with the owner role: migrate, create an Operator, remove an Operator, list alerts (ADR 0017). Removing an Operator ends their sessions and stops them signing in; their Operator Actions stay on record. | Be reachable over HTTP |
| `FundingSource.Simulator` | The simulator's logic and its own host (ADR 0009) | Reference any `Wallet.*` project |
| `Wallet.UnitTests`, `Wallet.DatabaseTests` | The two kinds of tests (ADR 0014) | |

## Rules

- **Boundaries are enforced twice.** Project references make a forbidden dependency a compile error, and architecture tests fail the build on what references cannot express, such as "no money SQL outside `Wallet.Money`" and "no change-tracked type maps to a money table".
- **`Wallet.Money` keeps a small front.** Everything else uses its handful of operations and never its internals, so the lock-check-write logic of ADR 0006 has one home.
- **A Wallet is opened inside the sign-up transaction.** Sign-up calls the open-a-Wallet operation of `Wallet.Money` in the same transaction that creates the Holder's account, so a Holder without a Wallet cannot exist (BRD section 2). `Wallet.Accounts` still never touches a money table itself.
- **The BRD limit numbers live in code, in one place.** The Movement Maximum, Daily Total, Maximum Balance, and Movement Minimum are named constants in `Wallet.Money` that quote BRD section 6. They are not configuration: changing one is a business decision and goes through a ticket, not a config file.
- **Code names use glossary terms,** including the _Avoid_ lists: no `Transaction` class for a Movement, no `Account` for a Wallet.
- **Strict compiler settings for the whole solution.** Nullable checks are on, warnings are errors, and a formatting check runs on every pull request. Package versions are pinned in one file.
- **Line endings are fixed in the repository,** so a Windows PC and the Linux environments agree.

## Sensitive areas

`Wallet.Money`, `Wallet.Accounts`, and `Wallet.Database` (migrations) are sensitive areas: a mistake in them can break a money guarantee, sign-in security, or the database's own protections. The Box lane may build a ticket that changes any of them on its own, and a person must review and merge each such pull request. The Pair lane may take one too. The Cloud lane never takes one on its own. `AGENTS.md` carries the same rule so every agent sees it.

Changed on 2026-12-28. Before that, such a ticket had to be built in the Pair lane with the developer watching. The control is now at the merge instead of the build: the three projects are listed under `autoMerge.neverPaths` in `scripts/gate.config.json`, so the merge step never merges a change to them by itself, and no sensitive code reaches `main` without a person. They must stay on that list for this rule to hold.

## Considered Options

- **One web project, organised by folders.** Not chosen: the fastest build, but G7 and ADR 0013 would rest on convention and review alone.
- **Classic layers as separate projects (domain, application, infrastructure, API).** Not chosen: layers cut across features, so Operator code and money code would sit together in every layer, and logic that is a database transaction fits poorly into a pure domain layer.

## Consequences

- There are more projects to build than a single web project, and the boundaries need architecture tests to stay honest.
- A ticket that touches a sensitive area can be built unattended in the Box lane, but it waits for a person to review and merge it, which slows it down on purpose.
