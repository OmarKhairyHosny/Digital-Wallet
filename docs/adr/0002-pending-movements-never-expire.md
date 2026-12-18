# Pending Movements never expire; we keep asking until the final answer

A Pending Top-up or Withdrawal stays Pending until the Funding Source gives its one final answer, however long that takes, and a Holder cannot cancel it. The system does not simply wait: it re-asks the Funding Source for the status on a schedule with growing gaps until the answer arrives. We chose this because only the Funding Source knows whether the money really moved, so deciding on its behalf is how money gets created or lost.

## Considered Options

- **Expire after a time limit and treat as refused.** Rejected: if a late "approved" arrives after a Withdrawal has expired and its Reserved money has been returned, the same money now exists twice.
- **Let the Holder cancel a Pending Movement.** Rejected for the same reason: a cancel can cross with an approval already on its way.

## Consequences

- If the Funding Source never answers, a Withdrawal's amount stays Reserved indefinitely. Operators can see long-Pending Movements, but cannot resolve them.
- The Funding Source may answer late or send the same answer twice. An answer is applied once; a repeat changes nothing.
- Once a Movement is Completed or Failed it never changes again.
