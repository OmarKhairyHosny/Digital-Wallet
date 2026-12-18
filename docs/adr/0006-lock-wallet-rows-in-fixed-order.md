# Lock Wallet rows in a fixed order

Every action that reads or changes a Wallet's money runs in one database transaction that first locks the Wallet rows it touches, then checks every rule, writes the postings, updates the balances, and commits. We chose this because it is the only option where every same-instant action gets one of the answers the BRD defines (Completed, or Rejected with its specific reason), and because its correctness argument is short: nothing about a Wallet is read or written without that Wallet's lock.

## Rules

- A Transfer locks both Wallets, always lowest Wallet ID first, so two opposite Transfers cannot deadlock.
- Every rule check (Freeze, money, limits) is made while holding the lock (G3, G4).
- Applying or lifting a Freeze takes the Wallet's lock, so a Freeze and a Movement cannot cross (BRD 9.1).
- Applying a Funding Source answer takes the Wallet's lock.
- Limits are computed under the lock, not stored. The Daily Total and the Pending Top-ups counted by Maximum Balance are summed from the Movements while the Wallet is locked, so there is no counter to drift.
- The Funding Source account has no stored balance and is never locked. Its balance is the sum of its postings, read only by the reconciliation check. A stored row would make every Holder queue behind every other.
- Nothing outside the database is ever called while a Wallet lock is held. A request to the Funding Source is sent only after the transaction that created the Pending Movement has committed, and its answer is applied in a new, short transaction.
- Every transaction sets a short lock timeout (5 seconds unless configured otherwise), so a stuck transaction cannot hold a Wallet forever.
- The database constraints from ADR 0005 remain as a second line of defence.

## Considered Options

- **Version check and retry.** Not chosen: G3 and G4 hold only if every relevant action bumps the version, and under same-instant load most attempts lose and retry until a cap, producing a "busy, try again" answer the BRD does not define.
- **Strictest isolation level and retry.** Not chosen: the same retry storm, and it only works while every transaction in the system uses it.

## Consequences

- Actions on one Wallet run one at a time. This is irrelevant at v1's scale.
- A lock timeout is a failure, not a Rejection: nothing was created and no money moved, and the Holder may safely send the same submission again.
- Because the Funding Source is called only after commit, a crash between the commit and the call leaves a Pending Movement that was never sent. The background work that re-asks the Funding Source must also send these.
