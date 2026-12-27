---
name: Agent task
about: A ticket small and clear enough for an AI agent to finish on its own
labels: needs-triage
---
<!-- markdownlint-disable-file MD041 -->

## Summary

One or two sentences: what should change and why.

## Current behaviour

What happens today. Include the exact error or output if there is one.

## Wanted behaviour

What should happen when this is done.

## Key interfaces

Types, endpoints, events or files the change will touch or must respect.

## Allowed folders

The only folders the change may touch (passed to the gate as `-AllowedPaths`).
Folders only, each ending in `/`, at most 10. A file in the repository root
(for example `.env.example`) cannot be listed: a person changes it in a small
ticket of its own, before this one. A ticket that changes only protected files
(rule R4 in `AGENTS.md`) is for a person too, not for an agent.

- `src/...`
- `tests/...`

## Blocked by

The tickets that must be closed before this one can start, one `#number` per
bullet. The Cloud lane and the Box poller do not start this ticket while one
of them is open, and start it by themselves afterwards.

- None (can start immediately)

## Acceptance criteria

- [ ] ...
- [ ] ...
- [ ] `scripts/gate.ps1` passes and its `gate:` line is in the PR

## Out of scope

What must not change in this ticket.

## Verify command

A command that fails today and passes when the work is done:

```sh
dotnet test --project tests/Wallet.DatabaseTests/Wallet.DatabaseTests.csproj
```

## Verification

- Status: `reproduced` / `confirmed-in-code` (file and line) / `needs-verification`
- Found on commit:

## Spec

Parent issue: #
