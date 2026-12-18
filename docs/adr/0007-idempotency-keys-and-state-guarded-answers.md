# Client-chosen idempotency keys, and Funding Source answers guarded by Movement state

Repeats are made harmless in two places: a Holder's submission carries a key the client chose, and a Funding Source answer is applied only if the Movement is still Pending. We chose a client key because only the client knows whether a second request is a retry or a new intent (BRD 5.5), and a state check because it makes G6 hold by construction with no extra bookkeeping.

## Holder submissions (G5)

- Every Top-up, Transfer, and Withdrawal request must carry an idempotency key. The client creates one key per deliberate submission and reuses it on every retry of that submission.
- Keys are unique per Holder, enforced by the database. If two deliveries arrive at the same instant, the second waits for the first and then returns its result.
- The stored outcome is kept separately from Movements, because a Rejected request creates no Movement (BRD section 11) yet its repeat must return the same Rejection. A retry after the Holder's situation has changed still gets the original answer.
- The key and its stored outcome are written in the same database transaction as the Movement and postings, or as the Rejection. They commit together or not at all.
- The same key sent with different content is refused as a client error.
- Keys are kept permanently in v1. If keys expired, a late repeat could create a second Movement.

## Funding Source answers (G6)

- Applying an answer changes the Movement from Pending to Completed or Failed, under the Wallet's lock, only if it is still Pending. Otherwise the answer is a repeat and changes nothing.
- Every received answer is logged, applied or not.
- A second answer that contradicts the first is ignored and raises an alert. The first answer is final (ADR 0002).
- Our requests to the Funding Source carry the Movement's ID as their reference, so sending the same request twice is harmless on the Funding Source's side too.

## Considered Options

- **Server guesses duplicates from content.** Not chosen: a Holder deliberately sending the same amount to the same person twice is indistinguishable from a double tap, which breaks BRD 5.5.
- **One-time token issued at the confirmation step.** Not chosen: it works, but costs an extra round trip before every Top-up and Withdrawal and adds tokens to store, expire, and clean up.
- **Track Funding Source answer IDs.** Not chosen: it catches exact re-deliveries only, so the state check is needed either way.

## Consequences

- Every client must generate and reuse keys correctly. A client that makes a new key for each retry defeats G5.
- A request that fails before committing (for example on a lock timeout) stores no key, so sending it again is processed as if for the first time.
