# PostgreSQL, run in Docker

All data lives in PostgreSQL 18, run in Docker. We chose it because it gives real contention with the simplest locking model, so a passing same-instant test (BRD 14.1) proves our own locking works, and because the identical database runs on a developer machine and in any automated run.

## Version

The pin is PostgreSQL 18 (official image tag `18`), and the same major version is used in Compose and in CI.

On 18 December 2026 the newest stable major version is PostgreSQL 19, but it is a `.0` release one month old (19.0, released 19 November 2026). That is too new to rely on the .NET driver and the EF Core provider supporting it, so we pin the major version before it.

PostgreSQL 19 is the planned upgrade once the driver and provider support it. Moving to it is a deliberate change made in Compose and CI at once.

## Considered Options

- **SQL Server (LocalDB for development, container for automated runs).** Not chosen: just as capable and already installed here, but readers and writers block each other by default, deadlocks are more common, LocalDB is Windows-only, and the container is large and slow to start.
- **SQLite.** Not chosen: it allows one writer at a time for the whole database, so every same-instant test would pass without testing anything we built.

## Consequences

- Docker Desktop must be running to develop or test. Whether the app itself also runs in Docker is a separate decision.
- The database enforces guarantees directly where it can (constraints for G3 and G5), so the application is not the only line of defence.
