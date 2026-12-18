# The database is the work queue; a hosted background service works it

Work that happens outside a Holder's request is scheduled in PostgreSQL and carried out by a hosted background service inside the app. We chose this because the scheduled work then commits in the same transaction as the Pending Movement it belongs to, so a Pending Movement without scheduled work cannot exist, and because it adds nothing new to run.

## Rules

- The transaction that creates a Pending Movement also writes a follow-up row holding "next attempt at" and an attempt count.
- The background service is the only thing that ever contacts the Funding Source. The request handler never does. It checks for due work every second, so the crash-recovery path is the everyday path.
- Each attempt either gets the final answer, which is applied as in ADR 0007, or pushes "next attempt at" further out.
- The gap doubles after each attempt without a final answer: 5 seconds, 10, 20, and so on, capped at 1 hour, then hourly for as long as it takes. It never gives up (ADR 0002). The values are configurable so tests can shrink them.
- A small random jitter is added to each gap, so many Movements that failed together do not all retry in the same second.
- Due rows are claimed with `SELECT ... FOR UPDATE SKIP LOCKED`, so two workers never wait on or take the same row.
- A claim is a lease of 30 seconds, configurable, written in its own quick transaction. The call to the Funding Source is then made holding no lock (ADR 0006). If the worker dies, the lease lapses and another worker picks the row up. If a lapse causes a double call, ADR 0007 makes it harmless.
- The reconciliation check (ADR 0005) runs the same way every 5 minutes, configurable, and only one copy of the app runs it at a time.
- The background service runs in the same process as the API in v1, written so it can move to a separate worker process without change.

## Considered Options

- **A job library (Hangfire or Quartz.NET) storing jobs in PostgreSQL.** Not chosen: enqueueing a job is a separate write from our transaction, so a crash between the two loses the job, and closing that gap needs a sweeper that amounts to this design built beside the library. "Never give up" also fits poorly with retry settings made for jobs that eventually fail.
- **A message broker with delayed messages and a separate worker.** Not chosen: the same crash gap, plus one more service to run in every environment and test run.

## Consequences

- We own the claiming and scheduling logic, and must test it: lapsed leases, two workers, and restarts.
- A Top-up or Withdrawal reaches the Funding Source up to about a second after the Holder's request returns, so the Holder always sees it as Pending first.
