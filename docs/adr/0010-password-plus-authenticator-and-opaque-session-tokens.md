# Password plus authenticator app, and opaque session tokens kept in the database

Holders and Operators sign in with a password plus a code from an authenticator app, built on ASP.NET Core Identity, and then hold an opaque session token that the server looks up on every request. We chose the authenticator app because sign-up collects no email or phone number (BRD 3.1), and database-held tokens because deleting one ends access on the very next request, which matters most for Operators, who can view any Holder (BRD section 9).

## Signing in

- Multi-factor authentication is required for Holders and Operators (BRD section 12).
- Enrolment is part of sign-up. A Holder cannot use their Wallet until the authenticator app is confirmed, and receives one-time recovery codes at that moment.
- Operators are created by a command outside the product (BRD section 9). At first sign-in an Operator must set a password and enrol an authenticator app before doing anything else.
- An authenticator code can be used only once. Reusing the same code within its 30-second window is not accepted.
- Five wrong passwords or codes lock sign-in for that username for 15 minutes. Sign-in attempts are also rate-limited per network address.
- Multi-factor authentication is asked at sign-in only, not per Movement.
- A Freeze is not revocation. A frozen Holder can still sign in (BRD 9.1).

## Sessions

- Sign-in returns a random token, sent afterwards in the request's authorization header. The server stores only the token's hash.
- A Holder session ends after 30 minutes idle or 12 hours in total. An Operator session ends after 15 minutes idle or 8 hours in total.
- A person can sign out of one session or all of them. Changing a password or the authenticator app ends all of that person's other sessions. Removing an Operator ends theirs at once.

## Protection at rest

- Authenticator secrets are encrypted with ASP.NET Core Data Protection.
- Recovery codes are stored hashed and each works once.
- Passwords are hashed by ASP.NET Core Identity.

## Considered Options

- **Passkeys.** Not chosen: strongest against phishing, but hard to drive from automated tests and API tools, and a lost device with no email on file has no way back.
- **Password plus a code by email or SMS.** Ruled out by BRD 3.1.
- **Short-lived signed tokens (JWT) plus refresh tokens.** Not chosen: a revoked person keeps access until the token expires unless a blocklist is added, which is the per-request lookup again, with more moving parts.
- **ASP.NET Core Identity's built-in cookie.** Not chosen: browser-only, needs cross-site request forgery protection, and revocation waits for the next re-check.

## Consequences

- **There is no account recovery in v1.** With no email on file, a Holder who forgets their password has no way back in, and neither does one who loses both their authenticator app and their recovery codes. An Operator cannot help, because the BRD limits Operators to viewing, freezing, and verification. Any money in that Wallet stays there. This is accepted for v1.
- Every request costs one database lookup, which is irrelevant at v1's scale.
- The Data Protection keys must persist across restarts and be shared by every copy of the app, or stored authenticator secrets become unreadable.
