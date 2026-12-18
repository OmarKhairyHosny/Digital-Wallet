# Digital Wallet: Business Requirements (v1)

This document states what the Digital Wallet must do and must not do, in business terms. It says nothing about how it is built. Words in **bold** are defined in [`GLOSSARY.md`](../GLOSSARY.md); two decisions with their reasoning are recorded in [`docs/adr/`](./adr/).

## 1. Purpose

The Digital Wallet is a practice product. It holds no real money, connects to no real bank, and handles no real identity documents.

It has two goals:

1. **Get the money rules provably right.** Any balance can be explained at any time from its **History**, and no sequence of actions can create or destroy money. Features are few and deep.
2. **Practise the AI coding workflow end to end on a real project.**

## 2. People

There are two kinds of people. Nobody is both.

- A **Holder** signs up to hold money. Every Holder has exactly one **Wallet**, created with them at sign-up.
- An **Operator** is a staff member. An Operator has no Wallet and can never create, move or edit money ([ADR 0001](./adr/0001-operators-never-move-money.md)).

All Holders are individuals. All Operators have the same powers.

## 3. What a Holder can do

A Holder can do five things and nothing else:

1. Sign up.
2. **Top-up**: bring money into their Wallet from the **Funding Source**.
3. **Transfer**: send money to another Holder, named by **Username**.
4. **Withdrawal**: send money from their Wallet out to the Funding Source.
5. See their balance and their full **History**.

### 3.1 Sign-up

- Sign-up needs a **Username**, a **Display Name**, and a way to sign in.
- A Username is unique, case-insensitive, and can never be changed.
- A Display Name can be changed by its Holder at any time.
- A new Holder starts Unverified with an empty Wallet.
- Nothing stops one human from signing up as several Holders. There are no age checks, email confirmation, or phone numbers.

## 4. Money rules

- There is one currency: the Saudi riyal (SAR). The smallest amount is one **Halala**; 100 Halalas make one riyal.
- A Wallet's money is always either **Available** or **Reserved**.
- **Available** is never below zero. There is no overdraft, credit, or pay-later.
- A request that the rules forbid is **Rejected** whole. There are no partial sends.
- There are no fees. Every **Movement** is for exactly the amount stated.
- Money enters the system only through a **Completed** Top-up and leaves only through a **Completed** Withdrawal.

## 5. Movements

A **Movement** is a Top-up, a Transfer, or a Withdrawal. A Top-up or Withdrawal is **Pending**, then **Completed** or **Failed**; a Transfer is Completed at once. Once Completed or Failed, a Movement never changes again.

### 5.1 Top-up

- A Top-up is **Pending** until the Funding Source answers. While it is Pending, the Holder's Available money has not changed.
- If the Funding Source approves, the Top-up is Completed and the amount becomes Available.
- If the Funding Source **Refuses**, the Top-up is Failed and no money moved.

### 5.2 Transfer

- A Transfer is Completed the instant it exists. It is never Pending.
- A Transfer is final. Nobody, including an Operator, can cancel or reverse it. The only way back is the recipient choosing to send a new Transfer.
- Before sending, the Holder sees a confirmation step showing the recipient's Username and Display Name.
- A Holder cannot Transfer to themselves.
- A Transfer to a Username that does not exist is Rejected with "no such holder".
- A Transfer may carry an optional **Memo** of up to 140 characters of plain text, which both sides see.

### 5.3 Withdrawal

- The amount is **Reserved** the moment the Withdrawal is requested. The Holder cannot use Reserved money.
- If the Funding Source approves, the Withdrawal is Completed and the Reserved money leaves for good.
- If the Funding Source Refuses, the Withdrawal is Failed and the amount returns to Available.

### 5.4 Pending Movements

- A Pending Movement never expires and a Holder cannot cancel it ([ADR 0002](./adr/0002-pending-movements-never-expire.md)).
- The system does not just wait. It re-asks the Funding Source for the status on a schedule with growing gaps until it gets the final answer.
- A Holder may have several Pending Movements at once.

### 5.5 Repeated submissions

- One submission makes one Movement, however many times it is delivered. A repeated submission returns the same result as the first.
- A Holder who deliberately asks again makes a second Movement.

## 6. Limits

Limits depend on the Holder's **Verification Tier**.

| Limit | Unverified | Verified |
|---|---|---|
| **Movement Maximum** (any single Top-up, Transfer, or Withdrawal) | 1,000 SAR | 10,000 SAR |
| **Daily Total** (Transfers sent plus Withdrawals requested) | 2,000 SAR | 20,000 SAR |
| **Maximum Balance** | 5,000 SAR | 50,000 SAR |
| **Movement Minimum** (any Movement) | 1.00 SAR | 1.00 SAR |

- **Daily Total** resets at midnight Riyadh time.
- A Movement counts toward the Daily Total of the day the Holder requested it, whenever it finishes.
- A Pending Withdrawal counts toward the Daily Total. A Refused Withdrawal stops counting.
- Top-ups and Transfers received do not count toward the Daily Total.
- **Maximum Balance** is checked against Available, plus Reserved, plus every Pending Top-up, plus the new amount. This applies to a new Top-up and to an incoming Transfer, so a Transfer can be Rejected because of the recipient.
- When a Holder becomes Verified, the higher limits apply immediately, including for the rest of that day.

## 7. The Funding Source

- There is one abstract **Funding Source** for everyone. Holders link no bank accounts, bank details, or card numbers.
- It approves by default.
- A test setting, outside the product, can make it refuse, answer slowly, answer late, never answer, or send the same answer twice. Neither Holders nor Operators can choose an outcome.
- The system applies an answer once. A repeated answer changes nothing.

## 8. Verification

- A Holder becomes Verified by submitting a **Verification Request** with a full name and a pretend ID number.
- The ID number is pretend data only. The product must never ask for or store a real national ID.
- An Operator approves or rejects the request, giving a reason. Only an Operator can make a Holder Verified.
- A Holder whose request was rejected may submit another.
- Verification is one-way. A Verified Holder is never moved back to Unverified.

## 9. Operators

An Operator can do exactly these things:

- View any Holder's Wallet, History, and Verification Requests.
- Apply and lift a **Freeze** on a Wallet.
- Approve or reject a Verification Request.
- See two work lists: Verification Requests awaiting a decision, and **Long-pending** Movements (Pending for more than one hour).
- Read the full list of **Operator Actions**.

Rules:

- Every viewing of a Holder, every Freeze, every lifting of a Freeze, and every Verification decision creates an **Operator Action** recording who, when, and a required reason.
- The two work lists need no reason. They show only the Username, what the item is, and how long it has waited. Opening a Holder from a list is a viewing and needs a reason.
- Nobody can edit or delete an Operator Action. Holders never see Operator Actions.
- Operators are set up outside the product. There is no Operator sign-up.
- An Operator cannot resolve, cancel, or change any Movement, including a Long-pending one.

### 9.1 Freeze

- A frozen Wallet cannot send or receive a Transfer and cannot start a Top-up or Withdrawal.
- A Transfer to a frozen Wallet is Rejected and the sender's money stays where it was.
- Anything already Pending when the Freeze was applied finishes normally.
- The Holder can still sign in and see their balance and History. They are told plainly that the Wallet is frozen and what they cannot do. They are not told the reason or which Operator did it.
- A Freeze has no expiry. It lasts until an Operator lifts it.

## 10. What people can see

- A Holder sees their own Available money, Reserved money, Pending Top-ups, and History.
- A Holder never sees another Holder's balance, Verification Tier, or Freeze status.
- There is no searching or browsing of Holders. A Holder gets a result only for an exact Username, and sees only that Username and its Display Name.
- When the system Rejects a request because of the Holder's own situation (not enough money, their limits, their Freeze), it tells them the specific reason.
- When a Transfer is Rejected because the recipient is frozen or at their Maximum Balance, the sender sees one generic message, "This holder can't receive this transfer right now", with no reason.
- There are no notifications of any kind. A Holder learns what happened when they next look.

## 11. History

- A Wallet's **History** lists every Movement it was part of, in every state.
- Each entry shows the amount, the time, the resulting Available and Reserved, and, for a Transfer, the other Holder's Username and the Memo.
- History is permanent. Nobody can edit or delete an entry.
- Rejected requests are not Movements and do not appear in History.

## 12. Required, designed in the architecture step

These are required for v1. This document states the need only; the design belongs to the architecture step.

- **Sign-in security**: multi-factor authentication, sessions, tokens, and revocation.
- **Roles**: only a Holder can act on their own Wallet, and only an Operator can perform Operator Actions.

## 13. Out of scope for v1

- Real money, real banks or cards, real identity documents.
- Merchants, multiple currencies, currency exchange, fees, interest, rewards.
- Requesting money, scheduled or recurring payments, bill splitting.
- Cancelling, reversing, refunding, or disputing any Movement.
- Any Operator correction of money.
- Closing an account, changing a Username, moving a Holder back to Unverified.
- More than one Wallet per Holder.
- Notifications.
- Searching or browsing Holders.
- Detecting that two Holders are the same human.

## 14. Success

### 14.1 Money guarantees

These must hold at all times, including when many actions happen at the same instant.

| # | Guarantee |
|---|---|
| G1 | The total money in all Wallets (Available plus Reserved) equals Completed Top-ups minus Completed Withdrawals. |
| G2 | Any Wallet's Available and Reserved can be recomputed from its History alone, and match. |
| G3 | Available is never below zero. |
| G4 | No limit (Movement Maximum, Daily Total, Maximum Balance) is ever exceeded. |
| G5 | A repeated submission never creates a second Movement. |
| G6 | Every Pending Movement ends in exactly one final state and never changes after. |
| G7 | Every Operator Action has a record with who, when, and reason, and no Operator Action changes any Wallet's money. |

Every guarantee is proven by automated tests, including tests that fire many actions at the same instant.

### 14.2 Workflow

Every v1 feature travels the full path: GitHub issue, built by an agent, reviewed, merged. None is hand-coded around the process.

## 15. Open questions

None of these blocks the architecture step. Each has a working assumption that stands until someone decides otherwise.

1. **Does a Holder see why their Verification Request was rejected?** The Operator must give a reason, and Holders never see Operator Actions. *Assumption: the Holder is told the request was rejected, but not the reason.*
2. **Can a Holder have more than one Verification Request open at once?** *Assumption: no, one at a time.*
3. **What can a frozen Holder still do besides look?** A Freeze is defined as stopping Movements. *Assumption: a frozen Holder can still change their Display Name and submit a Verification Request.*
4. **Which reason wins when several apply to one Transfer?** For example, the sender is over their Daily Total and the recipient is frozen. *Assumption: the sender's own reasons are checked first, so they see the specific one.*
5. **How much viewing does one Operator reason cover?** *Assumption: one reason covers one continuous look at one Holder (Wallet, History, and Verification Requests together).*
6. **What are the rules for a Username and a Display Name?** Allowed characters and lengths are undecided. Display Names are not unique, so two Holders can show the same name at the confirmation step. *Assumption: accepted for v1, because the Username shown beside it is unique.*
7. **Who must use multi-factor authentication?** Holders, Operators, or both. *Left to the architecture step; noted here because it is a business choice as much as a technical one.*
