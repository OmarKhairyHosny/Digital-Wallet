# Structured logs to the console, and alerts also kept in the database

Application logs are structured JSON written to the console through .NET's built-in logging, every request carries a correlation ID, and an alert is both a log entry and a row in the database. We chose the built-in logging because v1 is not deployed anywhere (ADR 0015), so a log store would be one more thing to run for nobody to watch, and we keep alerts in the database because a console log can be lost and an alert about a money guarantee must not be.

## Application logs

- Logs are structured: each entry is one JSON object with named fields, written to the console in every environment.
- Code logs through .NET's standard logging interface only, so a different destination can be added later without changing the code that logs.
- Every log entry about a Movement carries the Movement's ID. Background work happens long after the request that started it (ADR 0008), and the Movement ID is what ties the two together.
- People are identified in logs by internal ID. Display Names, full names, and Memos are not logged.

## Correlation ID

- Every request gets one correlation ID. It is the trace ID that ASP.NET Core already creates for the request.
- It is attached to every log entry written while handling that request.
- It is returned to the client in a response header and inside every Rejection and Failure response (ADR 0012), so a person reporting a problem can quote it.
- It is passed to the Funding Source simulator on outgoing calls, and the simulator logs it too (ADR 0009).

## What is never logged

- Passwords.
- Session tokens, and the authorization header that carries them.
- Authenticator codes and authenticator secrets.
- Recovery codes.
- Pretend ID numbers from Verification Requests.
- The callback shared secret, and callback signatures.

Three rules enforce the list:

- **Request and response bodies are never logged whole.** Request logging records the method, the route, the status, and the duration.
- **Sensitive values travel in a wrapper type that prints as "[redacted]",** so logging one by accident is harmless.
- **An automated test proves it.** It runs sign-up, sign-in, the authenticator and recovery code steps, a Verification Request, and a signed callback using known marker values, captures everything logged, and fails the build if any marker appears.

## Alerts

There are two alerts in v1: a reconciliation mismatch (ADR 0005) and a Funding Source answer that contradicts an earlier one (ADR 0007).

- Raising an alert does two things: it writes a log entry at the highest severity with a fixed event name, and it writes a row to an append-only alerts table.
- The contradicting-answer alert row is written in the same transaction that ignored the answer. The reconciliation alert row is written by the reconciliation check.
- An alert never changes money and never repairs anything (ADR 0005).
- Alerts are for the developer, not for Operators. They are not in the API, because the BRD limits what an Operator can do and see (BRD section 9). They are listed with a `Wallet.Admin` command (ADR 0016).
- A database test fails if it ends with an alert it did not expect (ADR 0014).

## How this differs from the audit trail

Postings and Operator Actions are business records. Logs are diagnostics. They are kept apart on purpose.

| | Postings and Operator Actions | Logs |
|---|---|---|
| Where | The database | The console |
| Written | In the same transaction as what they record | Separately, best effort |
| Can be lost | No. Append-only and permanent (ADR 0005, ADR 0013) | Yes |
| Guarantees resting on them | G1, G2, G7 | None |
| Read by the product | Yes: History, reconciliation, the Operator Action list | Never |

- Nothing the BRD requires is satisfied by a log entry. An Operator's viewing is an Operator Action row, not a log line.
- Product code never reads logs to make a decision.
- The alerts table is a third thing: durable like the audit trail, but an operational record for the developer, not a business record.

## Considered Options

- **Serilog with a searchable log store (such as Seq) run locally.** Not chosen: richer searching, but another dependency and another container for a system nobody operates yet.
- **OpenTelemetry logs, traces, and metrics sent to a local collector and dashboard.** Not chosen for v1: the fullest picture, including traces across the wallet and the simulator, but the most to run and keep working. The standard logging interface and the standard trace ID keep this path open.
- **Alerts as log entries only.** Not chosen: a lost or unread console log would silently drop the most important signal in the system, and tests would have to scrape logs to prove an alert was raised.

## Consequences

- Nobody is notified when an alert is raised. Someone has to look at the console or run the command. Notification is deferred with deployment (ADR 0015).
- Metrics and tracing are not part of v1.
- Logs are not retained anywhere beyond the console output of the process or the CI run that produced them.
