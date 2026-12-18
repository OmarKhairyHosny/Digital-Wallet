# Digital Wallet

A practice wallet, holding no real money, in which individuals keep a balance in Saudi riyals and send money to each other. It exists to practise getting money rules provably right.

## Language

### People

**Holder**:
A person who has signed up to hold money. Every Holder has exactly one **Wallet**.
_Avoid_: User, customer, account, member

**Username**:
The unique, case-insensitive name a **Holder** picks at sign-up and can never change; it is how one Holder names another when sending money.
_Avoid_: Handle, alias, wallet ID

**Display Name**:
The name a **Holder** shows to others, which they may change at any time. It is shown beside the **Username** when another Holder confirms a **Transfer**.
_Avoid_: Full name, nickname, profile name

**Verification Tier**:
How far a **Holder**'s identity has been confirmed: either Unverified or Verified. Only an **Operator** can move a Holder to Verified.
_Avoid_: KYC level, account level, status

**Verification Request**:
A **Holder**'s ask to become Verified, carrying a full name and a pretend ID number (never a real one), which an **Operator** approves or **Declines** with a reason.
_Avoid_: KYC application, identity check, upgrade request

**Declined**:
An **Operator**'s "no" to a **Verification Request**. It is a person's decision, unlike **Rejected**, which is the system applying a rule.
_Avoid_: Rejected, refused, denied, failed

**Decline Reason**:
The short explanation a **Holder** sees when their **Verification Request** is **Declined**, picked by the **Operator** from a fixed list. It is separate from the free-text reason on the **Operator Action**, which the Holder never sees.
_Avoid_: Rejection reason, feedback, decline note

**Operator**:
A staff member who can view **Wallets**, apply and lift a **Freeze**, and approve a **Verification Tier** change, but can never create, move or edit money. An Operator is not a **Holder** and has no Wallet.
_Avoid_: Admin, support agent, back-office user

**Operator Action**:
The permanent record of something an **Operator** did, stating who did it, when, and the reason they were required to give.
_Avoid_: Audit log entry, admin log

### Money

**Halala**:
The smallest unit of money in the system; 100 halalas make one riyal (SAR), the only currency.
_Avoid_: Cent, minor unit

**Wallet**:
The money belonging to one **Holder**, created with them at sign-up. Its money is always either **Available** or **Reserved**.
_Avoid_: Account, balance, purse

**Available**:
The part of a **Wallet**'s money its **Holder** can use right now. It is never below zero.
_Avoid_: Spendable, free balance, current balance

**Reserved**:
The part of a **Wallet**'s money set aside for a **Pending** **Withdrawal**, which the **Holder** cannot use.
_Avoid_: Held, locked, on hold, blocked

**Funding Source**:
The single simulated outside world (a pretend bank) that all money comes from and goes to. It can approve or refuse, and may answer slowly, late, never, or twice.
_Avoid_: Bank, card, payment provider, gateway

### Movements

**Movement**:
Any change of where money sits: a **Top-up**, a **Transfer**, or a **Withdrawal**. A Movement is always for exactly the amount stated, with no fee.
_Avoid_: Transaction, payment, operation

**Top-up**:
A **Movement** of money from the **Funding Source** into a **Wallet**.
_Avoid_: Deposit, load, cash-in

**Transfer**:
A **Movement** of money from one **Holder**'s **Wallet** to another's, named by **Username**. It is instant and final; nobody can cancel or reverse it.
_Avoid_: Payment, send, remittance, P2P

**Withdrawal**:
A **Movement** of money out of a **Wallet** to the **Funding Source**. Its amount is **Reserved** from the moment it is requested.
_Avoid_: Cash-out, payout

**Memo**:
An optional short note a **Holder** attaches to a **Transfer**, visible to both sender and recipient.
_Avoid_: Note, description, reference, message

**Pending**:
The state of a **Top-up** or **Withdrawal** that the **Funding Source** has not yet answered. It never expires and cannot be cancelled; it ends only with the Funding Source's one final answer.
_Avoid_: In progress, processing, waiting

**Long-pending**:
Said of a **Movement** that has been **Pending** for more than one hour. It only makes the Movement visible to **Operators**; nothing about the Movement changes.
_Avoid_: Stuck, stale, timed out

**Completed**:
The final state of a **Movement** whose money has moved. A **Transfer** is Completed the instant it exists.
_Avoid_: Successful, settled, done

**Failed**:
The final state of a **Top-up** or **Withdrawal** that the **Funding Source** **Refused**.
_Avoid_: Declined, cancelled, errored

**Refused**:
The **Funding Source**'s "no" to a **Pending** **Top-up** or **Withdrawal**.
_Avoid_: Declined, rejected, bounced

**Rejected**:
The system's "no" at the moment a **Holder** asks for something the rules forbid. No **Movement** is created and no money moves.
_Avoid_: Refused, failed, declined, denied

**History**:
The permanent, unchangeable list of every **Movement** a **Wallet** was part of, in every state. **Rejected** requests are not in it.
_Avoid_: Statement, activity, transaction log, ledger

### Limits and restrictions

**Movement Maximum**:
The largest amount allowed in a single **Movement**, set by the **Holder**'s **Verification Tier**.
_Avoid_: Transaction limit, per-transaction cap

**Movement Minimum**:
The smallest amount allowed in any **Movement**, the same for every **Holder**.
_Avoid_: Floor, minimum transaction

**Daily Total**:
The sum of a **Holder**'s **Transfers** sent and **Withdrawals** requested since midnight Riyadh time, including Withdrawals still **Pending** but not those the **Funding Source** refused. It is capped by **Verification Tier**.
_Avoid_: Daily limit, daily spend, velocity limit

**Maximum Balance**:
The most money a **Wallet** may hold, set by the **Holder**'s **Verification Tier**, counting **Available**, **Reserved**, and every **Pending** **Top-up**. A **Movement** into a Wallet that would exceed it is **Rejected**.
_Avoid_: Wallet cap, balance limit, ceiling

**Freeze**:
A restriction an **Operator** places on a **Wallet**, and can later lift. A frozen Wallet can start no **Movement** and receive no **Transfer**, though anything already **Pending** still finishes.
_Avoid_: Block, suspend, lock
