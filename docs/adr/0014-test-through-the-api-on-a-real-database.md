# Prove the guarantees through the real API on a real PostgreSQL

The guarantees are proven mainly by tests that call the API as a client does, against a real PostgreSQL, with the Funding Source simulator hosted in memory, plus one randomised sequence test and small unit tests for pure calculations. We chose this because G1 to G6 live in SQL, locks, and constraints (ADRs 0005 to 0008), so only a real database can prove them (BRD 14.1).

## Same-instant tests

- A same-instant test prepares N real requests, holds them at a gate, releases them together, and asserts exact outcomes, for example five Completed and five Rejected for insufficient money.
- A race can pass by luck, so each scenario repeats 20 times per run. The count is configurable.
- The scenarios, as a minimum:
  1. Many Transfers draining one Wallet.
  2. Two opposite Transfers between the same pair.
  3. Transfers and a Withdrawal racing the Daily Total.
  4. Many senders filling one recipient to Maximum Balance.
  5. The same idempotency key delivered several times at once.
  6. A pushed answer and a re-ask answer for the same Movement.
  7. Two workers claiming the same follow-up.
  8. A Freeze racing a Transfer.

## Randomised sequence test

A generator produces random mixes of Top-ups, Transfers, Withdrawals, Funding Source answers, and Freezes across several Wallets, runs them partly in parallel, and then checks G1 to G4. Every run prints its seed so a failure can be replayed.

## Rules

- **Reconciliation after every test.** The G1 and G2 check from ADR 0005 runs at the end of every database test, whatever that test was about.
- **Time is controlled.** All timestamps come from one clock in the app, never from the database. Tests can step across midnight Riyadh time, through the growing gaps, past session and callback expiry, and past the one-hour Long-pending mark without waiting.
- **Each guarantee is traceable.** Tests are tagged with the guarantee they prove (G1 to G7), and a report lists the tests under each one.
- **A guarantee test must be seen to fail.** Before it counts, each one is shown failing with its protection removed. A same-instant test that has never failed proves nothing.
- **Unit tests are separate and fast.** They live in their own project and run in seconds without Docker.
- **Database tests run in parallel.** They share one PostgreSQL server, and each test class gets its own fresh database.
- **The whole suite runs on every pull request,** and a failing run blocks the merge (BRD 14.2).

## Where the test database comes from

Database tests take their PostgreSQL from a connection string in the environment when one is given: a CI service container, or the Compose PostgreSQL on a developer PC. They start their own container only when none is given. The tests therefore run the same way on a developer PC and in GitHub Actions.

The agent's Docker box gets no database (ADR 0015). The box runs the unit tests, and the gate that runs outside the box at the end of a Box run runs the database tests against the Compose PostgreSQL.

Tests still run the migrations as the owner role and connect as the restricted role (ADR 0013), wherever the database came from.

## Considered Options

- **Mostly unit tests with the database replaced by stand-ins.** Not chosen: a stand-in has no locks and no constraints, so a passing test says nothing about G3, G4, G5, or G6, and it contradicts the reason for ADR 0004.
- **API tests on a real database without the randomised test.** Not chosen: it proves only the combinations someone thought to write.

## Consequences

- Database tests are slower than unit tests and need a PostgreSQL to exist, either given or started.
- A database given from outside must allow the tests to create and drop databases and roles.
