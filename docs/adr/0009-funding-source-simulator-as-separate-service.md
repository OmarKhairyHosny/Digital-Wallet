# The Funding Source simulator is a separate service of our own

The simulated Funding Source is a second project in this repository, run as its own process, which the wallet calls over HTTP through an interface. We chose this because BRD section 7 requires its behaviour to be controlled from outside the product, and because a real boundary lets us test timeouts, lost calls, late and duplicated answers, and restarts for real (ADRs 0006, 0007, 0008).

## Rules

- **One call shape.** Every attempt sends the full request with the Movement's ID as its reference. The simulator replies with the final answer or "no answer yet". An attempt for a reference it has never seen registers it, so a simulator restart is harmless and re-sending is safe.
- **Answers can also be pushed.** The simulator can call the wallet back with an answer, late, twice, or both. Re-asking (ADR 0008) remains the safety net when a push never comes.
- **One way to apply an answer.** A pushed answer and a re-ask answer go through the same single "apply answer" code path (ADR 0007). There is no second way to apply an answer.
- **Pushed answers are signed.** The callback is signed with a shared secret, and the signature covers a timestamp of when the callback was sent. The wallet rejects any callback that is unsigned, wrongly signed, or older than 5 minutes, so a captured callback cannot be replayed later. A Funding Source answering late is unaffected: the timestamp is when the callback was sent, not when the Movement was requested.
- **The shared secret is configuration.** It comes from a git-ignored `.env` file locally and from a secret in CI. It is never committed; the repository is public.
- **Control is separate.** The simulator has its own control interface, which nothing in the wallet's API can reach. The default behaviour is approve. The control interface can set, as a default or for one reference: refuse, delay by a time, never answer, answer twice, do not respond to the call at all, and send a contradictory second answer (to test the ADR 0007 alert).
- **One implementation, two ways to run it.** The simulator's logic is one library. It runs as its own process for local use and is hosted in memory inside automated tests.

## Considered Options

- **A fake class inside the app.** Not chosen: there is no real boundary, so network failures and duplicated deliveries are only imitated, and the control switch would live inside the product.
- **An off-the-shelf mock server (WireMock.Net or a Postman mock).** Not chosen: a real boundary for little work, but stateful behaviour such as "no answer for three asks, then approved" is awkward to express as scripted responses.

## Consequences

- There is a second project to build and a second thing to run locally.
- The wallet exposes an inbound endpoint for pushed answers. It is the only endpoint not called by a Holder or an Operator, and its only protection is the signature and timestamp check.
