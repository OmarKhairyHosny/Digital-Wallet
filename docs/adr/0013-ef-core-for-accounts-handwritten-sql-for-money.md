# EF Core for accounts, hand-written SQL for the money path

Database access is split by purpose: Entity Framework Core for accounts (ASP.NET Core Identity as shipped) and simple reads, and hand-written SQL for the money path. We chose this so the security code stays the library's rather than ours (ADR 0010), while every statement on the money path is explicit and its lock-check-write order can be verified by reading (ADRs 0005, 0006, 0008).

## Rules

- **The dividing rule.** Anything that writes postings, Wallet balances, Movement states, idempotency keys, or follow-up rows is hand-written SQL kept in one place. It never goes through change tracking.
- **Parameters always.** Hand-written SQL always uses parameters. SQL built by joining strings with input values is forbidden, and code review checks for it.
- **One migration tool.** EF Core migrations own the whole database structure. The constraints, the append-only protections, and the state-change guard from ADR 0005 are written as explicit SQL inside those migrations, so there is a single history of schema changes.
- **Migrations are a separate step.** They never run automatically when the app starts. They are run with the owner role: locally by a command, and in CI before the tests.
- **Two database roles.** Migrations run as an owner role. The running app connects as a restricted role with no permission to update or delete postings or Operator Actions. "The database itself refuses" (ADR 0005, BRD section 11, G7) is a permission, not a promise in our code.
- **Both styles share a transaction when needed.** For example, an Operator Action and the Freeze it records commit together (ADR 0011).

## Considered Options

- **EF Core for everything.** Not chosen: with change tracking, the statements and their order on the money path are decided by the library, not written in the code a reviewer reads, and row locks and queue claiming need hand-written SQL anyway.
- **Hand-written SQL for everything, with plain SQL migration scripts.** Not chosen: ASP.NET Core Identity's storage would have to be written by hand, which is a lot of security-sensitive code to own for no gain.

## Consequences

- There are two ways of talking to the database, and the dividing rule must be kept. A money write that goes through change tracking is a defect even if it works.
- Starting the app against a database that has not been migrated fails rather than fixing itself.
