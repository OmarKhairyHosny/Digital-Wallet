# One account store with a fixed kind, enforced structurally

Holders and Operators live in one account store, and every account has a kind, Holder or Operator, set at creation and never changed. We chose this so there is one sign-in, multi-factor, session, and lockout implementation to get right (BRD section 12, ADR 0010), and we make the single stored kind safe with rules that hold by structure rather than by remembering a check on each endpoint.

## Rules

- **The kind is fixed in the database.** It is set at creation and cannot be updated. Only a Holder account can own a Wallet, enforced by a database constraint.
- **Two separate API areas.** Every endpoint belongs to the Holder area or the Operator area, and each area has one access rule applied to the whole area. Anything in neither area is denied by default. The only exceptions are sign-up, sign-in, the signed Funding Source callback (ADR 0009), and the health endpoint. The health endpoint returns only "ok" with no data, and is rate-limited like other unauthenticated calls (ADR 0012).
- **A Holder never names a Wallet.** Holder endpoints take no Wallet ID or Holder ID. "My Wallet" always comes from the session, so there is no ID to tamper with. The only other Holder a request can mention is a Transfer's recipient, by Username.
- **Operators reach Holder data through one gate.** The gate requires a reason and writes the Operator Action in the same transaction as the read or change, so a viewing without a record cannot happen (G7).
- **"One continuous look" is a viewing window.** Opening a Holder with a reason starts a window for that Operator and that Holder (BRD section 9). It stays open while the Operator keeps reading that Holder and closes after 15 minutes without a read, or when the session ends. After that a new reason is needed.
- **Operator sign-in names share uniqueness with Usernames but are never found as Holders.** A Transfer to an Operator's name gets "no such holder".

## Tests that guard the structure

- One automated test fails the build if any endpoint lacks exactly one of the two area rules.
- One automated test runs over every endpoint and checks that a Holder session is refused by every Operator endpoint, an Operator session is refused by every Holder endpoint, and a request with no session is refused by both. It fails the build if any endpoint answers the wrong kind of person.

## Considered Options

- **Two completely separate account stores and sign-in doors.** Not chosen: "nobody is both" would hold by construction, but everything in ADR 0010 would be built and tested twice, and the two copies could drift apart.
- **Fine-grained permissions.** Not chosen: the BRD gives all Operators the same powers, so this adds things to get wrong for no requirement.

## Consequences

- An Operator's sign-in name cannot be taken as a Username by a Holder.
- A new endpoint cannot be added outside the two areas without the build failing, which is the intent.
