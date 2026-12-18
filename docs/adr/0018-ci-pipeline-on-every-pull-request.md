# The CI pipeline runs everything on every pull request and blocks the merge on any failure

On every pull request, GitHub Actions runs the format check, the build, the unit tests, then the migrations and the database tests against a PostgreSQL service container, in that order. Any failure blocks the merge. We chose to run the database tests on every pull request, not on a slower schedule, because the money guarantees are proven there (ADR 0014) and BRD 14.2 requires every feature to pass review before it merges.

## Steps, in order

1. **Format check** (ADR 0016).
2. **Build,** with warnings as errors (ADR 0016).
3. **Unit tests,** which need no database (ADR 0014).
4. **Migrations,** run with the owner role against the service container (ADR 0013).
5. **Database tests,** which take their PostgreSQL from the connection string the pipeline provides and connect as the restricted role (ADR 0013, ADR 0014).

The cheapest steps come first, so a formatting or compile mistake fails in seconds rather than after the database tests.

## Rules

- The service container is PostgreSQL 19, the same major version as the Compose file (ADR 0004, ADR 0015).
- The callback shared secret comes from a CI secret and is never written in the workflow file (ADR 0009).
- Any failed step blocks the merge. No step is allowed to fail without failing the run.
- The exact workflow file, and the repository setting that makes the run a required check, come with the kit install.

## Considered Options

- **Unit tests on every pull request, database tests nightly.** Not chosen: a change that breaks a money guarantee could merge and sit on the main branch until the next night.
- **Database tests start their own container in CI.** Not chosen: a service container given through the connection string is the same path the tests take when any other environment provides the database (ADR 0014).

## Consequences

- Every pull request waits for the database tests, including the same-instant scenarios repeated 20 times each (ADR 0014). If that becomes slow, the fix is faster tests, not skipping them.
- Until the kit is installed there is no workflow file, so nothing enforces this yet.
