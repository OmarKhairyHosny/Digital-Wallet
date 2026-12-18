# C# on .NET 11 with ASP.NET Core

v1 is written in C# on .NET 11 using ASP.NET Core. We chose it because it ships three things the BRD needs ready-made: native 64-bit integers for Halala amounts (G1, G2), ASP.NET Core Identity for the sign-in security the BRD requires (section 12), and hosted background services for re-asking the Funding Source (section 5.4).

## Considered Options

- **TypeScript on Node 22 with Fastify.** Not chosen: the fastest test loop and the best fit for the agent workflow skills already installed, but sign-in security and background work would both be assembled from libraries, and large integers come back from the database as text.
- **Python 3.12 with FastAPI.** Not chosen: the same assembly work as TypeScript, with weaker compile-time checking.

## Consequences

- The build-and-test loop is slower than TypeScript's, which matters because every feature is built by an agent (BRD 14.2). Tests must be organised so an agent can run a small slice quickly.
- The installed workflow skills that assume TypeScript tooling (Prettier, Husky, type-check hooks) need .NET equivalents.
