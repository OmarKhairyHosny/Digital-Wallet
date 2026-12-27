# Run only PostgreSQL in Docker; run the wallet and the simulator directly

Locally, PostgreSQL runs in Docker and the wallet and the Funding Source simulator run directly with the .NET tools. We chose this because it keeps the build-and-test loop fast (the weak point noted in ADR 0003), and because one rule makes it work on a developer PC, in GitHub Actions, and inside an agent's Docker box: the app reads its database from the same environment setting the tests use (ADR 0014).

v1 is not deployed anywhere. It runs only in those three places, so there is no production image and no hosting decision.

## Rules

- **One Compose file, PostgreSQL only,** pinned to PostgreSQL 18, the same major version GitHub Actions uses (ADR 0004, ADR 0018). PostgreSQL 19 is the planned upgrade once the .NET driver and EF Core provider support it.
- **Configuration comes only from the environment.** A git-ignored `.env` holds local values. A committed `.env.example` lists every setting with harmless placeholder values, so nothing secret enters the public repository (ADR 0009).
- **Commands are plain .NET tool commands, not shell scripts.** A developer PC runs PowerShell while the box and GitHub Actions run Linux, so shell scripts would need two copies. The set is: start the database, run migrations as the owner role (ADR 0013), run the wallet, run the simulator, create an Operator (ADR 0010), run unit tests, run database tests.
- **The commands are documented once, in `AGENTS.md`,** so an agent in any of the three places finds the same instructions. The walking-skeleton ticket writes them, since the commands do not exist until the projects do.
- **Fixed, documented ports.** The wallet and the simulator each get their own. The Funding Source simulator uses port 5099, set by `FUNDING_SOURCE_SIMULATOR_PORT` in `.env.example`. The simulator's control interface is reachable only on the simulator's port (ADR 0009).
- **Local encryption keys.** The Data Protection keys from ADR 0010 are kept in a git-ignored folder locally.

## Considered Options

- **Everything in Docker Compose.** Not chosen: every code change means rebuilding an image, and inside an agent's box it needs containers started from within a container.
- **.NET Aspire as the orchestrator.** Not chosen: the best day-to-day experience on a PC, but one more framework to learn and keep working, and inside the box it would try to start the database container itself.

## The Box lane and the database

Decided on 27 December 2026, when the Box lane was set up for this repository: the box runs the format check, the build and the unit tests, which need no database (ADR 0014). The gate that runs outside the box at the end of every Box run, on the developer's PC, runs the database tests against the Compose PostgreSQL.

We chose this because it needs no new code in the Box lane and no database inside the agent's box. The cost: a change that breaks only a database test is not fixed inside the box. The run stops and the ticket gets `needs-human`.

Giving the box a PostgreSQL next to it stays possible later, if that cost shows up often.

## Deferred to a later version

These are deferred, not dropped:

- Deployment.
- Backup and restore.
- Running two copies of the app behind a load balancer. The design already allows for it (ADR 0008's claiming, ADR 0010's shared encryption keys), but v1 neither runs nor tests it that way.
- Data distribution: splitting data across several databases, or read replicas. v1 uses one PostgreSQL.

## Consequences

- Three processes are started separately instead of with one command.
- A developer needs Docker Desktop running for anything that touches the database.
