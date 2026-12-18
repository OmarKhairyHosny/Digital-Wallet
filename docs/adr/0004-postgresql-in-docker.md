# PostgreSQL, run in Docker

All data lives in PostgreSQL 19, run in Docker. We chose it because it gives real contention with the simplest locking model, so a passing same-instant test (BRD 14.1) proves our own locking works, and because the identical database runs on a developer machine and in any automated run.

## Version

The rule is: pin the newest stable major version that has an official Docker image, and use the same one in Compose and in CI. On 18 December 2026 that is PostgreSQL 19 (19.0, released 19 November 2026; official image tag `19`). Moving to a later major version is a deliberate change made in both places at once.

## Considered Options

- **SQL Server (LocalDB for development, container for automated runs).** Not chosen: just as capable and already installed here, but readers and writers block each other by default, deadlocks are more common, LocalDB is Windows-only, and the container is large and slow to start.
- **SQLite.** Not chosen: it allows one writer at a time for the whole database, so every same-instant test would pass without testing anything we built.

## Consequences

- Docker Desktop must be running to develop or test. Whether the app itself also runs in Docker is a separate decision.
- The database enforces guarantees directly where it can (constraints for G3 and G5), so the application is not the only line of defence.
