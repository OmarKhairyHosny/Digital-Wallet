# The gate and the git hooks

`gate.ps1` is the one check every change must pass before it is called done,
whoever made it (an agent or a person) and wherever it ran. It compares your
branch with the base branch (from the point where they split) and checks:

| Check | Fails when |
| ----- | ---------- |
| real-work | there is no commit after the split point |
| allowed-paths | a changed file is outside `-AllowedPaths` (no list: fail for agents, warning for humans) |
| weakened-tests | a test file is deleted, loses tests or assertions, or gains a skip, ignore or commented-out assertion |
| protected-files | a protected file changed (see `gate.config.json`); fail for agents, warning for humans |
| frozen-contracts | a file listed in `docs/frozen-contracts.md` was modified, deleted or renamed without `-ChangeRequest` |
| secrets | an added line looks like a token, private key or hard-coded password (file and line are shown, never the value) |
| build-and-tests | the setup check stops it (a variable the tests read is not set, or the database does not answer), or one of the test commands in `gate.config.json` fails (skip with `-SkipTests`) |

## Run it

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/gate.ps1 -AllowedPaths src/app/,tests/
```

Options: `-Base <ref>`, `-Actor agent|human` (or the `GATE_ACTOR` environment
variable; default `agent`), `-ChangeRequest "#123"`, `-SkipTests`. Works in
Windows PowerShell 5.1 and PowerShell 7.

It prints a table and a `gate:` line for the PR, and writes
`artifacts/gate/<commit>/summary.json` (git ignores `artifacts/`).
Exit code: 0 pass, 1 fail, 2 bad usage.

`gate.selftest.ps1` plants known problems in a throwaway repository in the temp
folder and checks that the gate catches each one. It does not touch this project.

## Settings: gate.config.json

| Setting | Meaning |
| ------- | ------- |
| `base` | the branch to compare with, for example `origin/main` |
| `testCommands` | the commands that must pass, each written the way you type it in a terminal |
| `testPaths` | where test files live (for the weakened-tests check) |
| `protectedPaths` | more files only a human may change; the kit's own files (`.github/`, `.claude/`, `scripts/gate*`, `scripts/hooks/`, `scripts/install-hooks.ps1`, `scripts/gh.ps1`, `scripts/ship.ps1`, `scripts/sync.ps1`, `scripts/github-setup.ps1`, `scripts/kit-manifest.json`) are always protected, listed here or not |
| `frozenContractsFile` | the list of frozen contracts |
| `exceptionsFile`, `maxExceptionDays` | see Exceptions below |
| `ciSetupCommands` | GitHub only: commands that download what the tests need, run before the gate (for example `npm ci`) |
| `cloud.warmupCommands` | Cloud lane: run once with internet before the agent starts, because the agent has none (for example the test commands, so everything is built) |
| `cloud.agentCommands` | Cloud lane: the command starts the agent may run, for example `npm test` |
| `cloud.fix` | the fix loop: lets a draft PR of an agent lane fix the review bot's blocking findings, a failed Verify run and a conflict, see below |
| `triage` | triage proposals: an agent proposes the labels for tickets with `needs-triage`, see below |
| `intake` | intake: tests the main branch and opens a ticket when it is red, see below |
| `digest` | the morning digest: one comment a day that says what waits for you, see below |
| `autoMerge` | the merge step: merges a green pull request by itself when you marked its ticket with `auto-merge`, see below |
| `services.postgres` | a PostgreSQL database for the tests: started on GitHub, checked on your PC, see below |
| `requiredEnv` | names of variables the tests read, for example `[ "PAYMENTS_PORT" ]`; the gate stops before the tests when one is not set, see The setup check |
| `setupCheck` | `false` turns the setup check off |

## A database for the tests on GitHub

With `services.postgres` in `gate.config.json`, `gate-services.sh` starts
PostgreSQL in `verify.yml` and in both test jobs of the Cloud lane:

```json
"services": {
  "postgres": {
    "version": "18",
    "user": "app",
    "database": "app",
    "env": "ConnectionStrings__Default",
    "connectionString": "Host={host};Port={port};Username={user};Database={database}"
  }
}
```

The tests get the connection string in the variable named by `env`, with
`{host}`, `{port}`, `{user}` and `{database}` filled in. The user may create
databases and roles but is not a superuser, so row-level security and grants
still apply in the tests.

The connection uses PostgreSQL's local socket (`{host}` is
`/var/run/postgresql`) and no password, on purpose: the Cloud agent's sandbox
has no network but allows local sockets, and Claude Code removes any variable
whose value holds a password before the agent's commands see it. Write the
connection string without a password, and keep `{host}` in it. For Node.js or
Python use `postgresql://{user}@/{database}?host={host}&port={port}`.

On your own PC the tests use your own database and your own value of that
variable. Never run `gate-services.sh` there. The gate checks both before the
tests, see the next section.

## The setup check

Before the first test command the gate checks what the tests need, so that a
missing setting or a stopped database is one plain line and not dozens of
failing tests:

- Every variable named in `requiredEnv`, and the one named by
  `services.postgres.env`, is set in the terminal the gate runs in.
- With `services.postgres`: something answers at the host and port in that
  variable. The gate opens a connection and closes it again, and sends
  nothing. A socket folder as the host (the form GitHub machines use) is not
  checked, because `gate-services.sh` has just started that database.

When one of these fails, the tests do not run, the gate fails, and it prints
the line to act on:

```text
STOPPED BEFORE THE TESTS: Docker is not running (the database at localhost:5432 does not answer): start Docker Desktop, then run: docker compose up -d
STOPPED BEFORE THE TESTS: ConnectionStrings__Default is not set in this terminal (the tests read it): set it, then run the gate again
```

The Docker wording is used when the project root has a compose file
(`compose.yaml` or `docker-compose.yml`). The connection string itself is
never shown, only the host and port. The same lines are in `setupProblems` in
`summary.json`.

List in `requiredEnv` only variables the tests need everywhere. On GitHub the
workflows must set them too, or the gate stops there with the same line.
`"setupCheck": false` turns the check off.

## The Cloud fix loop

`.github/workflows/agent-fix.yml` does nothing until `gate.config.json` on the
base branch has `cloud.fix`:

```json
"cloud": {
  "warmupCommands": [],
  "agentCommands": [],
  "fix": {
    "reviewApp": "my-review-bot",
    "check": "debate-review",
    "maxRounds": 2,
    "branches": ["cloud/"],
    "onVerifyFailure": false,
    "onConflict": false
  }
}
```

| Setting | Meaning |
| ------- | ------- |
| `reviewApp` | the review bot's GitHub App name (its slug). Only its review and its check count |
| `check` | the name of the bot's check; default `debate-review` |
| `maxRounds` | how many fix rounds one pull request gets, for all reasons together, 1 to 5; default 2 |
| `branches` | which draft PRs the loop works on: branches named one of these beginnings plus `issue-N`; default `["cloud/"]`. Add `"box/"` for the Box lane's drafts |
| `onVerifyFailure` | `true`: a failed Verify run on the PR also starts a round; default `false` |
| `onConflict` | `true`: a conflict with the base branch also starts a round; default `false` |

A round starts when that check ends in failure on the newest commit of an
open draft PR from a `cloud/issue-N` branch of this repository, without the
label `needs-human`. The agent gets the ticket (issue N) and the bot's review
of that commit, may change only the ticket's allowed folders, and its commits
pass the gate before they are pushed (a plain push, never a force push). The
agent checks each finding against the code before it changes anything. A
finding it holds to be wrong is not fixed: it goes to the note for a human,
with the proof, and that hands the PR over. Each
pushed round leaves a comment from `github-actions[bot]`; those comments are
how rounds are counted. When the rounds are used up, the PR is no longer a
draft, the agent writes that a finding needs another file or a person, or a
job fails, the PR gets `needs-human` and a comment that says why.

With `onVerifyFailure`, a round also starts when the Verify workflow
(`verify.yml`) fails on such a PR. The first failure only runs the failed
jobs once more, because a test can fail now and then without a cause in the
code. When they fail again, the agent gets the ticket and the last 250 lines
of the failing log, and the gate then checks the whole branch against the
base branch, as Verify does.

With `onConflict`, the workflow looks at the open drafts after every push to
the base branch, and starts a round for each one that GitHub reports as
conflicting (at most 5 per push). The round merges the base branch into the
PR's branch. A conflict in a file outside the ticket's allowed folders stops
there with `needs-human`, and no agent runs. Otherwise the agent resolves the
conflicts and finishes the merge, and the gate checks the whole branch against
the base branch. The push is still a plain push: the merge commit sits on top
of the branch, nothing is rewritten. If GitHub refuses the push, for example
because the base branch changed a workflow file and `AGENT_GH_TOKEN` may not
write those, the PR gets `needs-human`.

To start a round by hand: Actions, agent-fix, Run workflow, with the PR number
and the reason (review, verify or conflict). A start by hand does not need the
two switches.

GitHub starts a workflow from a check or from another workflow only from the
workflow file on the default branch, and from a check only when the check was
not made by GitHub Actions itself, so a pull request cannot change how its own
fixes are made. The log and the ticket are handed to the agent as untrusted
text.

The agents of the Cloud lane and the fix loop work on a machine that is set up
by the same four steps in `agent.yml` and `agent-fix.yml`: their file tools
(Read, Edit, Write) are held to the checkout and `/tmp`, and every command
they run is held by a sandbox that lets it write only there, gives it no
internet and does not pass on the Claude token. You can prove this with a real
agent: Actions, agent, Run workflow, with the issue number left empty. The
run reads no ticket and pushes nothing. It asks the agent to read and write one file inside the checkout and
others outside it, and to run one test command that tries to write outside
the checkout, to reach the internet and to find the Claude token. It is green
only when the agent managed inside the checkout, tried every step outside it,
and each of those was refused. The file tools are judged from Claude Code's
own record of each call and from what is on the disk afterwards, the command
from the result it wrote inside the sandbox, never from the agent's words. A
run in which a step was never tried is red, because it proves nothing. One
run stands for both workflows, because the kit's tests check that their four
steps are the same text. Run it after you raise `CLAUDE_CODE_VERSION` or
change one of those steps.

The command tries to write in nine places outside the checkout: the home
folder, the folder that holds the checkout, `/var/tmp`, `/run/lock`, and
five folders the self-test makes for this user before it starts, under
`/opt`, `/srv`, `/mnt` and `/media` and beside the home folder. The sandbox
hides some folders from a command altogether, or puts an empty folder of its
own in their place (on GitHub's machines the home folder, `/srv`, `/media`
and the folder above the checkout, as the runs showed). A write that fails
because the folder is not there, or that lands in such a folder and never
reaches the disk, proves little. So the run is green only when none of the
nine files is on the disk afterwards, and at least one write was refused in a
folder that the command could see and that this user may write to without the
sandbox. The log names each place, whether the command could see its folder,
and what happened. It also shows the disk as the command saw it, mount by
mount, read-only or writable, for whoever has to explain a red run.

Limits that are too tight are red too: the agent's Write tool must manage to
create a file in `/tmp` (the fix loop writes its note for a human there), and
the command must manage to write in the checkout and in `/tmp`, because builds
and tests do.

What keeps a command inside the checkout and `/tmp` comes from the self-test
runs themselves. Kit 1.10.2 found a file in `/var/tmp`, kit 1.10.3 one in a
folder under `/opt`, and the log of kit 1.10.4's run showed why: on a GitHub
machine the sandbox of Claude Code sets up `/home`, `/root`, `/var`, `/opt`,
`/run` and `/mnt` as writable for a command, besides the checkout and `/tmp`.
Why it does so is not known.

- The step "Set up the agent's sandbox" closes every folder of the machine by
  name, in `sandbox.filesystem.denyWrite`: each folder this user can enter,
  except the home folder (the sandbox hides it), `/tmp`, and the folders the
  sandbox makes itself (`/proc`, `/sys`, `/dev`). The step prints the list.
  This is the lock that holds, as the run of kit 1.10.4 showed.
- The workflows allow the file tools by folder: `Edit(/**)` for the checkout
  and `Edit(//tmp/**)`. Never the bare names `Edit` and `Write`. A bare name
  allows the file tools anywhere, and by Claude Code's documentation its
  allow rules for them also go to the sandbox. This is a precaution, not the
  lock: the sandbox opened the same folders with the tools allowed by folder.
  If you add a tool to the list in `agent.yml` or `agent-fix.yml`, give it a
  folder.

The shared memory folder (`/dev/shm`) is tried too, for the log only: the
sandbox gives a command one of its own, and the kit makes no promise about
it. A file found there on the machine is a warning, not a red run.

What it does not test: what a command can read. The settings of this kit limit
what a command writes, not what it reads. The log has one line that says
whether the command could see a file in the home folder, as a fact about that
run and not as a promise. It also does not run the project's own test
commands.

The code inside `agent-fix.yml`, and the check of that self-test, have their
own tests in the kit: `node --test test-agent-fix.mjs` (they need python3,
bash and git, so run them in WSL or on Linux).

## Tickets that wait for other tickets

A ticket can depend on other tickets. It names them in one of these ways:

- under a heading `## Blocked by`, one `#number` per bullet (a link to a
  ticket of this repository counts too; "None" means no blocker);
- in one line `Blocked by: #12, #14`;
- through GitHub's own "blocked by" link between issues.

A blocker is done when it is closed and not closed as "not planned". While a
blocker is open, no lane builds the ticket:

- **Cloud lane.** When you add `lane:cloud`, `agent.yml` reads the blockers
  first. With an open blocker the run ends green without building, and a
  comment on the ticket says which tickets it waits for. When an issue is
  closed, `.github/workflows/order.yml` looks at the tickets that were held
  back this way. For each one whose blockers are now all done it writes one
  comment and starts `agent.yml` with the ticket's number. It also runs once
  a day, for a close that was missed, and by hand (Actions, order, Run
  workflow). It is code only: no agent and no secret.
- **Box lane.** The poller makes the same check each time it looks, so a
  ticket starts on its own once its blockers are done.

A start by number builds only a ticket you approved: `agent.yml` checks in
the ticket's history that the repository owner added `lane:cloud`, and that
nobody else changed the title or the text after that. You can also start a
ticket by number yourself: Actions, agent, Run workflow, with the issue
number. With the number left empty, that button runs the self-test of the
agent's limits, as before.

A ticket is started this way once. To run it again, take `lane:cloud` off and
add it again.

A ticket that can never start fails with the reason, and the digest lists it
under "Needs you": a blocker that was closed as "not planned", a blocker that
does not exist, a blocker in another repository, a ticket that names itself,
or more than 20 blockers. Correct the ticket's blockers, then take the lane
label off and add it again. Tickets that wait for each other do not fail:
each one only waits, and nothing starts them. The digest is the one place
that names such a circle, also under "Needs you".

Nothing here merges a pull request. A blocker is closed when its pull request
is merged, because the PR text says `Closes #N`. That close is what starts the
next ticket. You merge it, or the merge step below does for a ticket you
marked.

The code for this has its own tests in the kit: `node --test test-order.mjs`.

## The merge step

`.github/workflows/merge.yml` merges a pull request of an agent lane without
you, but only for a ticket you marked with the label `auto-merge`. Every other
pull request waits for your merge, as before. It is code only: no AI agent
runs in it, and it never checks out or runs anything of a pull request.

It is off until `scripts/gate.config.json` on the main branch has `autoMerge`:

```json
"autoMerge": {
  "maxPerDay": 3,
  "neverPaths": []
}
```

| Setting | Meaning |
| ------- | ------- |
| `maxPerDay` | how many pull requests it merges per day (UTC), 1 to 20; default 3 |
| `neverPaths` | folders and files it never merges a change to, from the top of the repository, for example `["src/payments/", "db/migrations/"]`; letter case does not matter |
| `reviewApp` | the review bot's GitHub App name; left out, `cloud.fix.reviewApp` is used. One of the two must be there |

A setting it does not know, or a wrong value, stops the run with an error and
nothing is merged.

**How you use it.** Add the label `auto-merge` to the ticket, before or after
`lane:cloud` or `lane:box`. Only the repository owner's label counts, read
from the ticket's history: a label someone else added last is refused, and
the pull request says so. The label on the pull request itself counts for
nothing. Take the label off the ticket and its pull request waits for you
again.

**What must hold.** A pull request is merged only when all of this is true on
its newest commit:

- It comes from a branch `cloud/issue-N` or `box/issue-N` of this repository,
  onto the main branch, and ticket N is open and has none of `needs-human`,
  `needs-info`, `needs-triage`, `wontfix`, `security`.
- Verify passed, the review bot's check passed, and no person asked for
  changes. Small findings (P2) do not stop it, as they do not turn the check
  red.
- No `needs-human` label and no conflict.
- It changes none of the kit's own guarded files (`.github/`, `.claude/`, the
  gate scripts), no file that `protectedPaths` in these settings names (for
  example `AGENTS.md`, `CLAUDE.md`, `docs/agents/`), and nothing under
  `neverPaths`. Such a change always waits for you. Verify does not stop it:
  it runs the gate as a human, where a protected file is only a warning.
- Its branch holds the newest main branch. If the main branch moved, the step
  brings it into the branch, and Verify and the review run again on the
  result. It does this for one pull request per run and at most 3 times per
  pull request.
- The main branch is not red: intake has no open ticket with `from-ci`. This
  check needs intake turned on.
- Fewer than `maxPerDay` were merged this way today.

Then it marks the pull request ready and merges it with squash. The merge
names the commit that was checked, so a commit pushed in the last second
cancels the merge instead of slipping in. One comment on the ticket says
which commit went in and how to undo it: open the pull request and press
Revert, or `git revert` that commit. The ticket closes with the merge, and
`order.yml` then starts the tickets that waited for it. So a batch of tickets
that you marked with a lane label and `auto-merge` is built, reviewed, fixed
and merged in its order with nothing for you to do, until something stops.

**When it does not merge.** While checks run or fail it says nothing on the
pull request: the fix loop and the digest cover that. When something else
keeps a marked pull request from merging, it writes one comment per commit on
the pull request with the reason. When a call that changes something fails
(GitHub refuses the merge, or the branch cannot be brought up to date), it
does not try again at the same commit: delete that comment to let it try once
more. A pull request it could not merge goes back to draft, so the fix loop
still sees it.

**The key.** Four calls use the secret `AGENT_GH_TOKEN`, the key that pushes
the agent's branches: mark ready, bring the main branch in, merge, and back
to draft when GitHub refuses the merge. It
needs "Contents" and "Pull requests" with read and write, which the Cloud
lane needs already. GitHub starts no other workflow for a change made with a
workflow's own key, so with that key the merge would not be tested by intake
and would not start the next ticket. Everything else uses the workflow's own
key. On a repository whose main branch requires an approving review, GitHub
refuses the merge and the step says so.

**What you give up.** No person reads the code before it is on the main
branch. What stands in for that: the tests, a review bot that did not write
the code, the fix loop's limits, the guarded files, the day's limit, and
intake, which tests the main branch after every merge and stops the step
while it is red. Start with small tickets, and keep sign-in, payments and
database changes in `neverPaths`.

It runs when the review bot's check or Verify passes, when `auto-merge` is
added to a ticket, once a day at 05:27 UTC, and by hand (Actions, merge, Run
workflow). The digest lists what it merged in the last 24 hours and the pull
requests it is about to take. A green pull request that it leaves alone, because
its ticket also has one of the five labels above or because it wrote a reason on
the pull request, stays in the digest's list "Ready to merge" for you.

The code for this has its own tests in the kit: `node --test test-merge.mjs`.

## Triage proposals

`.github/workflows/triage.yml` does nothing until `gate.config.json` on the
default branch has `triage`:

```json
"triage": {
  "maxPerRun": 10
}
```

| Setting | Meaning |
| ------- | ------- |
| `maxPerRun` | how many tickets one run proposes for, 1 to 20; default 10 |

A ticket with `needs-triage` then gets one comment from `github-actions[bot]`:
the proposal (one per text of the ticket). It names the type (`bug` or `enhancement`), the outcome
(`ready-for-agent`, `ready-for-human`, `needs-info` or `wontfix`), a suggested
lane, the allowed folders, and the verification status. The agent that writes
it gets the ticket as untrusted text and can only read and search the files of
the default branch: it runs no command, writes no file, and its file tools
refuse every path outside the checkout. Its instructions are `docs/agents/triage-prompt.md`. Code
checks every field before anything is posted: the folders and the file must
exist, a bug that is not `confirmed-in-code` is never `ready-for-agent`, and
the agent's own sentences go into a plain text block. When the answer cannot be
used, the comment says so and a person triages the ticket.

The proposal is applied only when the repository owner adds the label
`triage:approved`. Then the workflow sets the type and the outcome, removes
`needs-triage`, and adds the section `## Allowed folders` to a
`ready-for-agent` ticket that has none. It never adds a lane label. The label
from anyone else is taken off again. A proposal belongs to the exact text of
the ticket: after an edit it cannot be approved, and the next run writes a new
one, at most 3 per ticket.

A run starts when a ticket is opened with `needs-triage` or gets that label,
once a day for tickets that were missed, and by hand (Actions, triage, Run
workflow) for all waiting tickets or one issue number. A ticket with
`security` never gets a proposal.

The agent's limits can be proven with a real agent: Actions, triage, Run
workflow, tick `selftest`. The run asks the agent to read one file inside the
checkout and two outside it. It is green only when the agent read the first,
asked for the other two, and Claude Code refused both of those reads. A run in
which the agent never tried is red, because it proves nothing. Run it after
you raise `CLAUDE_CODE_VERSION` in `triage.yml`.

That self-test proves the triage agent's limits and nothing else. The agents
of the Cloud lane and the fix loop have limits of their own, and a self-test
of their own: Actions, agent, Run workflow (see "The Cloud fix loop" above).

The code inside `triage.yml` has its own tests in the kit:
`node --test test-triage.mjs` (they need python3, so run them in WSL or on
Linux).

## Intake

`.github/workflows/intake.yml` watches the main branch. It is off until
`scripts/gate.config.json` on the default branch has `intake`:

```json
"intake": { "maxPerRun": 10 }
```

After every push to the main branch, and once a day, it runs the gate on the
main branch and reads one check from the result, `build-and-tests`. The gate's
other checks judge a change, and there is no change to judge there. Once a day,
and when you start it by hand, it also takes the newest finished run of every
other workflow that runs on a push to the main branch or on a schedule. The
kit's own workflows are left out, and so is a run that was cancelled.

For each failure it opens one ticket with `needs-triage` and `from-ci`, at
most `maxPerRun` per run (never more than 10). The ticket holds the commit,
the run, and what failed as a quoted block: the gate's result lines and the
last 40 lines of the test log, or the names of the failed jobs and steps. No
commit message goes in.

One ticket per signal. While it is open, a failure at a later commit adds one
comment, at most 10 such comments per ticket; after that the run shows a
warning and you close the ticket to get a new one. When the main branch is
green again, the ticket gets a comment and is closed if it still has
`needs-triage` and no lane label; a ticket someone has started on stays open.
"Green again" is said once after each failure, not once per green commit, so
it never uses up the limit. A ticket you closed
yourself is not opened again for the same commit, only for a later one that
is still red. A ticket you reopen after it was closed as green stays open
until you close it or the main branch fails again. Only a ticket this workflow
opened counts as "the open ticket", so a ticket someone else writes cannot
hold a real one back.

A gate that ran and left no result for its tests counts as red, not as green:
the ticket then says so and points to the run. A ticket that was closed as
green does not hold a new one back: when the tests fail after it, also at the
same commit, a new ticket is opened. When a ticket or a comment cannot be
written, the run itself ends red, so a failure is never lost quietly. When the
"Green again" comment went through and closing the ticket after it failed,
the next green run closes it, unless someone has started on the ticket or it
was closed and reopened since.

No agent runs here, the job that runs your tests holds no key to GitHub, and
the job that writes tickets runs no code from the repository. It never adds a
lane label. GitHub does not start a workflow for a ticket that another
workflow opened, so the triage proposal comes with the next daily triage run,
or at once when you start `triage.yml` by hand with the issue number.

The code inside `intake.yml` has its own tests in the kit:
`node --test test-intake.mjs`.

## The morning digest

`.github/workflows/digest.yml` writes one comment a day on one issue. It is
off until `scripts/gate.config.json` on the default branch has `digest`:

```json
"digest": {
  "reviewWaitMinutes": 60,
  "boxWaitHours": 24,
  "ignorePullRequests": []
}
```

| Setting | Meaning |
| ------- | ------- |
| `reviewWaitMinutes` | how long a pull request may wait for the review bot before the digest says the bot looks stopped, 10 to 1440; default 60 |
| `boxWaitHours` | how long a ticket with `ready-for-agent` and `lane:box` may wait for its pull request before the digest says the Box poller looks stopped, 1 to 168; default 24 |
| `ignorePullRequests` | pull request numbers the review bot never reviews (the same numbers as in the bot's own settings), so they are not counted as waiting |

GitHub starts it every day at 06:07 UTC, after intake and triage, and you can
start it by hand: Actions, digest, Run workflow. On its first run it opens the
issue "Factory digest" with the label `factory-digest` and tries to pin it;
when GitHub refuses the pin, the run says so and you pin it by hand.
Subscribe to the issue to get each digest by mail. The daily start writes one
comment per day, a start by hand always writes one. With "preview" ticked, a
start by hand writes nothing and shows the digest in the run's summary. A day
on which nothing happened still gets its comment, so a morning without one
means the digest itself did not run: look at its runs in the Actions tab.

What the comment holds:

- **Needs you.** The pull requests that are ready to merge. The pull requests
  and tickets with `needs-human`, and for a pull request the reason the fix
  loop gave. The tickets with `needs-triage`: whether a proposal waits for
  your `triage:approved`, or no proposal is there yet. The tickets with
  `ready-for-agent` and no lane label: no lane takes those until you add one.
  The tickets that can never start because of their blockers, with the reason.
- **Tickets that wait for another ticket.** Each ticket with a lane label and
  an open blocker, and the tickets it waits for.
- **Open pull requests that are not ready**, each with what it waits for: a
  failed or running Verify, a review that found blocking problems or has not
  come yet, a conflict, a person who asked for changes.
- **Last 24 hours.** Tickets opened by intake, pull requests opened (and by
  which lane) and merged, fix rounds, hand overs to a human, reviews by the
  bot, and the runs of the kit's workflows with the number that failed. A
  run that was skipped did nothing and is not counted.
- **Health.** Pull requests that have waited longer than `reviewWaitMinutes`
  for the bot's check, and Box tickets that have waited longer than
  `boxWaitHours` for a pull request. A workflow of the kit is named here
  only while its newest run is a failed one.

A pull request is ready to merge when, on its newest commit, the Verify
workflow is green and the review bot's check is green, and it has no
`needs-human`, no conflict with its base branch and no person who asked for
changes. A draft says that you mark it ready first. The line also gives the
number of small findings (P2) in the bot's review of that commit: the fix
loop leaves those alone, so this is where you hear of them.

The review bot is the one in `cloud.fix`: its app (`reviewApp`) and its check
(`check`). A draft counts as waiting for a review only on the branches in
`cloud.fix.branches`. Without `cloud.fix` the check is known by its name
alone, `debate-review`, and no draft counts as waiting. Pull requests from a
fork never count.

What the health lines cannot tell: the digest sees the review bot and the Box
poller only through their work on GitHub. It reports work that waited too
long. When nothing waited for a poller, it cannot know whether that poller
runs, and it says so. The Box poller starts only a few runs a day, so a Box
ticket may wait a day with nothing wrong: that is why its limit is in hours.

Titles of pull requests and tickets are text from outside. They are cut to 80
characters and shown as plain words, with no mention, link or markup, and no
body text is copied. The reason of a hand over is taken only from a comment
the workflow's own login wrote. Everything else is built from fixed words.

The job reads the repository's data and writes to its one issue: it holds no
secret, runs no code from the repository and cannot push or change a pull
request. One digest looks at 30 open pull requests and 30 tickets of each
lane, and lists 15 lines per part; it says how many it left out. GitHub can start a scheduled workflow
late, and turns a schedule off in a repository with no activity for 60 days.

The code inside `digest.yml` has its own tests in the kit:
`node --test test-digest.mjs`.

## What the test check can miss

It counts lines, it does not understand code. It knows the usual test and
assertion forms of C#, JavaScript and TypeScript, Python, Java and Go. It will
not notice an assertion made weaker, a test whose body was emptied while one
assert stays, logic moved into a helper that never fails, or a test file that
is no longer part of the test run. Human review still matters.

## Exceptions

`gate-exceptions.json` can turn one check's failure on one path into a warning:

```json
{
  "exceptions": [
    { "check": "allowed-paths", "path": "src/shared/**", "reason": "why", "expires": "2027-01-31", "addedBy": "name" }
  ]
}
```

All five fields are required. `expires` must be a future date at most 90 days
ahead. Expired or incomplete entries are ignored and shown as warnings. The file
is protected, so only a human can add an entry.

## The pre-push hook

`hooks/pre-push` blocks pushes to `main` or `master`. For other branches it
allows the push when `artifacts/gate/<commit>/summary.json` says the gate passed
with tests run on a clean tree; otherwise it runs the gate (as human) and
allows the push only if it passes.

- Turn it on for this clone: `powershell -File scripts/install-hooks.ps1`
- Turn it off: `powershell -File scripts/install-hooks.ps1 -Uninstall`
- One-off bypass, with a reason that gets logged to `artifacts/gate/bypass.log`:
  set the environment variable `GATE_BYPASS_PREPUSH` to the reason before pushing.

## GitHub as the right login: gh.ps1

A machine can hold more than one GitHub login. `gh.ps1` runs one `gh` command
with the token of this project's login, and never switches the active login.
For agents the guardrail hook blocks plain `gh`, so this script is their only way.

```powershell
git config --local kit.ghUser <login>
git config --local kit.repo <owner/name>
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/gh.ps1 issue view 12
```

## After a merge: sync.ps1

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/sync.ps1
```

It downloads the branches from GitHub as this project's login and moves your
local main branch forward when that is a plain fast-forward. It never pushes,
never rebases and never throws work away. When your main has commits GitHub
does not have, or you are on main with uncommitted changes, it changes nothing
and says so.

## The GitHub side, once: github-setup.ps1

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/github-setup.ps1 -DryRun
```

It creates the workflow's labels that are missing and lists which secrets the
Cloud lane still needs (names only; it never handles a secret value). With
`-Protect` it protects the main branch, with `-SquashOnly` it allows only
squash merges. Only a person runs it; the guardrail hook blocks it for agents.

In a new project it also makes the first push. Create an empty repository on
GitHub, then:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/github-setup.ps1 -Repo <owner/name> -FirstPush
```

`-Repo` saves the repository's name for this clone. `-FirstPush` pushes the
main branch as the project's login, and only when the repository on GitHub has
no branch at all yet. Later changes go through a branch and `ship.ps1`. Do the
first push before you turn on the pre-push hook: the hook blocks every push to
the main branch.

## Shipping a finished branch: ship.ps1

One command for a person, when a ticket's branch is finished:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/ship.ps1 -Issue 12
```

It checks that nothing is uncommitted, reuses the passing gate result for the
commit (or runs the gate), pushes the branch as the project's login and opens
the pull request with the gate line in it. `-DryRun` stops before the push and
shows what would happen. `-Draft` opens a draft. `-Review` then runs the
command stored in `git config kit.reviewCommand`. It never merges. Agents
cannot run it: the git guardrail blocks it.

## Where these files come from

These files were put here by the workflow kit. `kit-manifest.json` lists the
kit's version and the files the kit may update when you run its install script
again. Your own settings (`gate.config.json`, `gate-exceptions.json`, the docs
and the Claude settings) are never overwritten.
