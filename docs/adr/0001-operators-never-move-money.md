# Operators never move money, so Transfers are final

An Operator can view Wallets, apply and lift a Freeze, and decide Verification Requests, but can never create, move or edit money. We chose this so that every halala in the system is explained by a Holder's own Movement and nothing else, which keeps the money guarantees provable. The price is that a mistaken Transfer has no remedy inside the system.

## Considered Options

- **Operator corrections recorded as Movements.** Rejected: it gives a second source of money changes that every guarantee would have to account for, and it makes an Operator a party to money.
- **Sender can cancel within a window, or recipient must accept.** Rejected: both add states to a Transfer without teaching anything new about money correctness.

## Consequences

- A Transfer is instant and irreversible. The only way back is the recipient choosing to send a new Transfer.
- The safeguard against mistakes is before the Transfer, not after: a confirmation step shows the recipient's Username and display name.
- Freeze is the only tool against a Holder who has gone bad; it stops money moving but never takes it away.
