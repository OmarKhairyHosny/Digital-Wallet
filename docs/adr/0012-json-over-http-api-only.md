# JSON over HTTP with distinct endpoints; v1 is API only

Clients talk to the wallet through JSON over HTTP with distinct endpoints, described by an OpenAPI document generated from the code, and v1 ships no user interface. We chose distinct endpoints because the idempotency key header (ADR 0007) and the per-endpoint access tests (ADR 0011) both depend on them, and API only because every guarantee in BRD section 14 is provable through the API, while a screen would add a second product that tests none of them.

## Rules

- Every path starts with `/v1`.
- **Amounts are whole Halalas as integers.** 1,500 SAR is `150000`. There are no decimals anywhere in the API (G1, G2).
- **Names come from the glossary:** top-ups, transfers, withdrawals, wallet, history, verification requests, operator actions.
- **A Rejection is its own kind of response.** It carries a stable reason code (insufficient money, Daily Total exceeded, no such holder, recipient cannot receive, and so on) in the standard problem-details format. It is never a generic error.
- **A Failure is a different response from a Rejection.** A Failure means the request was not processed: nothing was created and no money moved, so it is safe to send again. A lock timeout (ADR 0006) is a Failure. A Failure is about a request; it is unrelated to Failed, which is the final state of a Movement.
- **Top-ups and Withdrawals answer "accepted, Pending".** The client reads the Movement again later to see the outcome (ADR 0008; the BRD has no notifications). A Transfer answers Completed.
- **History is read in pages, newest first, using a cursor,** so a page cannot shift while new Movements arrive.
- **Times are in UTC.** Riyadh time is used only to compute the Daily Total.
- **Requests are rate-limited** per session, and per network address for unauthenticated calls, across the whole API, using ASP.NET Core's built-in rate limiter. The limits are 60 requests a minute per session, and 20 a minute per network address when not signed in. Both are configurable. Going over the limit returns status 429 as a Failure, never as a Rejection.

## The confirmation step

BRD 5.2 requires a confirmation step before a Transfer. With no user interface, it is a recipient lookup endpoint: an exact Username in, that Username and its Display Name out (BRD section 10). A client is expected to call it and show the result before sending.

## Considered Options

- **GraphQL.** Not chosen: with one endpoint, access rules move down to individual fields and the structural tests in ADR 0011 stop meaning anything, for more flexibility than five Holder actions need.
- **gRPC.** Not chosen: a strict contract, but a browser cannot call it directly, it is harder to inspect by hand, and the Funding Source callback would need its own convention.
- **API plus a thin web interface.** Not chosen for v1: it would roughly double the surface to build and review. A user interface can be a later version on the same API.

## Consequences

- The API cannot force a client to show the confirmation step. In v1 that duty rests on the client.
- The "Holder sees" rules in BRD sections 9.1 and 10 are met by what the API returns, not by screens.
