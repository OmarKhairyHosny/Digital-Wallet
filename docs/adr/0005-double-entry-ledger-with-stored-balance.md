# Double-entry ledger, with the current balance kept on the Wallet

Money is stored as a double-entry ledger of append-only postings, and each Wallet also keeps its current Available and Reserved, updated in the same transaction as the postings. We chose this because it turns G1 and G2 into mechanical checks (sums of postings) that do not depend on the business code being right.

"Ledger" and "posting" are implementation words. History, in the glossary's sense, is what a Holder sees; the ledger is how it is stored.

## How it works

- Amounts are whole Halalas in 64-bit integers, never decimals or floating point.
- Each Wallet has two accounts, Available and Reserved. The Funding Source has one account.
- Every step of a Movement writes postings that sum to zero:

| Step | Postings |
|---|---|
| Top-up completes | Funding Source −X, Available +X |
| Transfer | sender Available −X, recipient Available +X |
| Withdrawal requested | Available −X, Reserved +X |
| Withdrawal completes | Reserved −X, Funding Source +X |
| Withdrawal fails | Reserved −X, Available +X |

- Postings are append-only. The database itself refuses to update or delete one. Each posting records the Wallet's resulting Available and Reserved (BRD section 11).
- A Movement has one row of its own: type, amount, state, requested time, finished time. Its state may change only from Pending to Completed or Failed, and the database refuses any other change (G6).
- A Pending Top-up has a Movement row but no postings, because no money has moved (BRD 5.1).
- Every Wallet account has a database constraint against going below zero (G3). The Funding Source account is the only account allowed to go below zero.

## Reconciliation

A reconciliation check runs on a schedule in the running system, not only in tests. It verifies G1 (all postings sum to zero) and G2 (each Wallet's stored balance equals the sum of its postings) against live data and logs an alert if they ever disagree. It never fixes anything by itself.

## Considered Options

- **Balances on the Wallet, one row per Movement.** Not chosen: recomputing a balance would mean re-applying the business rules per Movement type and state, so the check would share the bugs of the code it checks.
- **Event sourcing.** Not chosen: G2 would hold by construction, but enforcing G3 and G4 under same-instant actions still needs the current balance, a Transfer spans two Wallets' streams, and the machinery is far more than v1 needs.

## Consequences

- Every Movement step must post a balanced set; an unbalanced set is a bug the reconciliation check will catch.
- The stored balance is a second copy of what the postings say. Keeping the two equal is exactly what G2 tests.
