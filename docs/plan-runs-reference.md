# How a plan run works (reference)

> **At a glance**
>
> - **What this page is for:** the exact rules a plan run follows. It covers where a step runs, the time limits, the repair ladder and the guards inside a round. It also covers when a step is parked, what survives a restart, the run log events and what Fleet never does.
> - **Who needs it:** anyone who wants to know why a run did what it did, or who tunes the run limits.
> - **Time:** read only the section you need. The whole page is long.
> - **You need first:** read [Plan mode](planning.md). Terms such as [step](glossary.md), [round](glossary.md), [rung](glossary.md), [repair ladder](glossary.md), [park](glossary.md) and [check](glossary.md) are in the [glossary](glossary.md).

## Contents

| Section | What it answers |
|---|---|
| [The second opinion](#the-second-opinion) | An extra read of a finished step by another model |
| [The run](#the-run) | Where a step runs, what it sees, time limits, broken checks, the environment doctor, protected files |
| [The repair ladder](#the-repair-ladder) | Rungs, rounds, rollbacks and the guards inside a round |
| [The final validation](#the-final-validation) | How the whole-project check runs |
| [A stuck step is parked](#a-stuck-step-is-parked-not-the-end-of-the-plan) | Dependencies, automatic retries, notifications |
| [Run deadline and restarts](#run-deadline-and-restarts) | What survives a restart |
| [Leaving it overnight](#leaving-it-overnight) | Restarts, machines that go down, sleep |
| [When something goes wrong](#when-something-goes-wrong) | The four kinds of error, acceptance rules, what Fleet never does |
| [Run log events](#run-log-events) | The event names you can search for |
| [Why the checks matter](#why-the-checks-matter) | Required files, finishing checks, scratch files, starting state |
| [How much a model sees](#how-much-a-model-sees) | Context size and long steps |
| [What to expect from small local models](#what-to-expect-from-small-local-models) | Realistic expectations |
| [Diagrams on a plan card](#diagrams-on-a-plan-card) | Mermaid diagrams in a plan |
| [What plan mode does not do](#what-plan-mode-does-not-do) | Limits of plan mode |

Tests-first plans are on their own page: [Tests-first plans](tests-first.md). Plan files and plans from GitHub Copilot are on [Plan files](plan-files.md).

## The second opinion

The second opinion is an extra read of a finished step by a model that did not write the code.

1. The reviewer is the hub model when hub rescue is allowed and the hub did not do the work. Otherwise it is another machine: one of the standard tier first, then the one with the larger context window. The hub also reads the tests of a tests step in Conservative mode when [`plan.heavyStepsOnHub`](configuration.md#plan) is on.
2. The reviewer can only read. It costs one extra model call per step.
3. The reviewer sees the files the step changed, and the unchanged files that the step names, as far as they fit in its context window. A file that does not fit whole is shown by the lines the step changed. A file that does not fit at all is named, in the prompt and in the run log, and the reviewer can read it. It goes through the step's text and marks each requirement as met, with the line of code that does it, as missing, or as unknown. A name that the step changed while another file still uses the old one counts as missing. Test files are not shown, except in a tests step: see [When a tests step is accepted](tests-first.md#when-a-tests-step-is-accepted).
4. If nothing is missing, the step is accepted.
5. If something is missing, only the missing requirements are sent back, like a failing check. The step climbs the [repair ladder](#the-repair-ladder).

A reviewer that answers without a verdict, or says that something is missing and does not say what, is asked once more for the list. If the list still does not come, the step is accepted on its check: the step's model could do nothing with such an answer.

The review is skipped in four cases:

- the step names no files;
- nothing the step changed could be read;
- the files do not fit in the reviewer's context window, not even by their changed lines;
- no independent machine is available.

If the reviewer times out or cannot answer, the step is accepted on its check.


## The run

After approval the runner works through the steps in the background. This section describes how one step is run, what happens when its check fails, and what happens when a step cannot be finished.

Two diagrams show the same path. [diagrams/plan-run-overview.html](diagrams/plan-run-overview.html) shows the whole run. [diagrams/step-repair-flow.html](diagrams/step-repair-flow.html) shows one step. See also [When something goes wrong](#when-something-goes-wrong).

![Overview of a plan run: steps, machines, checks, frozen tests, the repair ladder and why a step is parked](images/plan-run-overview.png)

*A plan run from approval to done or parked. Open [diagrams/plan-run-overview.html](diagrams/plan-run-overview.html) for the interactive version.*

### Where a step runs and what it sees

Each step has two routes. One is the model that answers. The other is the worker workspace where file tools and checks run.

- A hub model rescue changes only the model route. The workspace machine and the requested task tier stay fixed.
- For unpinned steps in Aggressive mode, the hub may be the model from the first attempt. All project tools still use a worker.
- If a step's tier has no worker with a workspace, its project tools run on the nearest tier that has a ready worker with a workspace. The hub never has a workspace. The next tier up is tried first, then the next tier down.
- When this happens, the run log's `machine-selected` entry says so. The requested task tier stays as written. Its files and checks run on the borrowed worker, and so does its model. A hub that is the only `heavy` machine writes such a step in Aggressive mode, or in Conservative mode when [`plan.heavyStepsOnHub`](configuration.md#plan) is on.
- A tier whose workers exist but are not ready is not moved. The step waits for its own tier. After ten minutes (`modelWaitMinutes`) it may borrow another machine's model, and its files still go to its own worker.

What the model sees:

- The model starts in a fresh session.
- It sees the goal, the assumptions, the step itself, a summary of earlier steps, and bounded context from the files the step names.
- Before each attempt the runner reads up to eight project-local text files. The limit is 32 KiB per file and 48,000 characters in total.
- Missing, binary, linked, unreadable and out-of-project files are skipped.
- The contents are labeled as untrusted data, never as instructions.

What the tools may do:

- File tools, shell commands and checks run on the selected worker.
- Git inspection goes through the dedicated read-only tool. Git and GitHub CLI commands through the shell are blocked.
- External web, HTTP, MCP and custom tools, GitHub CLI, publishing, deployment and known remote-shell commands are blocked at the tool boundary too.

How changes move between machines:

1. The runner syncs changed files back to the hub checkout before and after checks.
2. Content hashes detect conflicting worker or hub edits. A conflict blocks the plan. Nothing is overwritten.
3. Existing worker files that differ from the hub are preserved, and staging stops.

How to prepare workers:

- Install the required runtimes on each coding worker before you approve a plan.
- On Windows, use `Setup-Worker.ps1 -AllowFrom <hub-private-ip> -InstallToolchains`. On other platforms, use your trusted package manager.
- Plan proposal checks the syntax and the declared paths. It does not assume a worker has the hub's toolchain.
- If a check reports a missing runtime or an incompatible .NET SDK, Fleet may start a fresh conversation on another ready worker at the same tier while attempts remain.
- If no candidate can run the check, the step stops and names the worker, so you can install its toolchain.
- If a worker cannot be reached during staging, before model tools or edits run, Fleet can move to another ready worker at the same tier. It waits for the original worker when no alternative is ready.
- Workspace conflicts, security or configuration failures and sync failures stop the plan for review.

### Time limits

| Limit | Default | Setting | Environment variable | What happens |
|---|---|---|---|---|
| Model turn: tool rounds | 25 | `toolCallsPerRound` | `FLEET_PLAN_STEP_TOOL_ROUNDS` | The turn ends and the step's check decides. In the last five rounds the model is told how many are left, so it can leave the project in a working state. |
| Model turn: silence | 30 minutes | none | none | A model call that stays silent, with no tool call, for this long counts as a failed round. A model that hangs cannot hold a machine. Each tool call starts the wait again. |
| Model work in one round | 30 minutes | `attemptMinutes`, or the machine's own `attemptMinutes` | `FLEET_PLAN_ATTEMPT_MINUTES` | The call is cut short. The timer starts again for each round. |
| A check | 120 seconds | none | `SHELL_EXECUTION_TIMEOUT_SECONDS` (1 to 600) | The check is stopped. Two identical timeouts in a row start a check audit (see [A broken check is not a failing check](#a-broken-check-is-not-a-failing-check)). |
| Rounds on each rung of the repair ladder | 3 | `roundsPerStage` | `FLEET_PLAN_ROUNDS_PER_RUNG` | The step climbs to the next rung. |
| Attempts per step | 3 | `attemptsPerStep` | none | The step stops. The plan's automatic retries come on top, and so do the extra ones a step that keeps getting closer earns. |
| Wait for a model that is gone | 10 minutes | `modelWaitMinutes` | none | The step borrows another machine's model. See [A machine goes down or slows down](#a-machine-goes-down-or-slows-down). |
| A step's working time | 4 hours | `stepMinutes` | `FLEET_PLAN_STEP_MINUTES` | A backstop on its model calls and checks. Time spent waiting for a machine does not count. The step stops with the log's `step-time-limit` line and everything it tried. Retrying the step gives it a fresh clock. |
| The whole plan | 8 hours | `runHours` | none | The run deadline. A model call is cut short when it would run past the step's backstop or the deadline. |

How the limits are read:

- The settings are the [`limits`](configuration.md#limits) block. Ranges and meaning are listed there.
- A limit that is not set there comes from its `FLEET_PLAN_*` environment variable when it has one. Otherwise the default applies.
- A run keeps the fleet-wide limits it started with.
- A machine's own time is read when each attempt starts.
- The run log's `harness-options` line names the limits in effect and where each came from. Each `attempt-started` line names that attempt's time limit.

A check is a command the worker runs. Its time limit is the backend setting `SHELL_EXECUTION_TIMEOUT_SECONDS` (default 120 seconds, 1 to 600; a bad value stops start-up). The same limit applies to one `run_command` call. See [Configuration](configuration.md).

The working-time backstop does not decide that a step is stuck. A step that is getting closer is not stopped for how long it has been at it. A step that stands still is moved up the ladder and then parked.

A model turn also ends early when the model makes the same call and gets the same error back:

- The third time, the result carries a short note ("this is not working, try a different approach").
- The fifth time ends the turn.
- Only failing calls count. Timings in the error text do not make two failures different.

It also ends early when the model reads the same files in circles. A model with a small window forgets the first file while it reads the last one:

- Reads that return a text the model has read before in this turn, with no edit in between, are counted together. A new file or new lines do not count, and an edit that works starts the count again.
- After every fourth one, the result carries a note: go on with what you have, and read only the lines you need.
- The twelfth ends the turn.

### A broken check is not a failing check

Fleet tells these two apart.

- **A failing check** is a verdict. A failing test, an assertion or a compiler error means the code is wrong. Only the model changes the code. The check is never edited.
- **A broken check** cannot run or cannot finish. That is a defect of the plan. Spending a round on it only wastes the night.

A failing assertion that quotes an error is a failing test, not a build error. An example is an assertion that prints a parse error from a corrupt file. Only errors outside the failing tests' own detail lines, and files that did not load, are read as build or syntax errors.

Signs of a broken check:

- a command that never exits (a dev server, a watcher);
- a command the machine's shell cannot parse (Windows PowerShell 5.1 has no `&&`);
- a program or file the check names that is not there;
- a check stopped at its time limit twice with the same output;
- a `report_blocker` call from the model (`check_cannot_pass`) whose evidence is really in the check's output.

What happens after a sign:

1. The sign starts an **audit**.
2. The hub's model reads the project with read-only tools. When the plan does not allow hub rescue, the model of the worker that did the work does this instead.
3. The model proposes one replacement with `propose_check`. It may also answer that the check is fine.
4. A fixed set of rules, not the model, decides whether the proposal is used.

The rules say the replacement must:

- be one line that finishes;
- name only programs and files that exist, or that a step creates;
- not pass whatever happens (`echo`, `true`, `exit 0`, version probes, `|| true`);
- be either the same programs and arguments written so that the shell accepts them, or still run the project's tests, typecheck or build and keep everything the original ran.

The last step's check must still be the whole-project build and tests.

Limits on healing:

- A refused proposal gets one more try with the reason. After that the step stops with what was refused and why.
- A step's check changes at most twice.
- A sign that two audits found nothing behind is ignored for the rest of the step.

What you can see:

- The original check is kept on the step as `originalVerify` and shown on its card.
- The run log has a `check-healed` line with the check before and after.
- The report lists **Checks changed by Fleet**.
- A healed check runs again at once in the same workspace and costs no round.
- With **Ask me first**, the step stops with the proposal. Approve again with **Fix automatically** to apply it.

A hung node test run is handled in three ways:

- When a plain node test run is killed, the next message names the tests that failed or took five seconds or more. It says plainly that the run hung.
- Later rounds of that step run it with a ten-second limit per test.
- A plain node test command that a worker runs itself gets a thirty-second limit per test and exits when the tests are done.

### Environment doctor

The environment doctor fixes a missing dependency that the project itself declares. An example is a fresh worker copy with no `node_modules`.

How it works:

1. A check fails because the machine lacks what the project declares.
2. The runner runs one repair command from a fixed list. It does this once per cause and step.
3. The runner runs the check again. This costs no round.

The commands run in the project folder as the limited worker account. They never install globally, never use elevation, and never add a package the project does not declare.

| Problem | Repair |
|---|---|
| A package declared in `package.json` is missing | `npm ci` (`npm install` when there is no lock file) |
| The tool asks for a restore | `dotnet restore` |
| Python requirements | `pip install -r requirements.txt`, only into the project's own virtual environment |

These cases are not repaired:

- a yarn or pnpm project;
- a Python project without a virtual environment;
- a missing `.env`.

For these, the check's output that the model sees ends with a note saying exactly what is missing. Fleet does not create a `.env` from `.env.example`. Worker copies exclude `.env` files, and a created one would sync back into your project.

Each repair is an `environment-repaired` line in the run log and a section of the report.

### Files the runner protects

In a Git project the runner protects tracked files in two ways.

- It restores a tracked file that a step deletes when no plan step names it, and it reports the path. A test can delete the project's own config file on every run.
- It notes the changed and new files before each attempt. When the attempt has deleted one or put it back to the committed version, the runner writes it back and logs `work-restored`. It does not do this when a step that has not finished yet names that file.

The runner does not commit between steps. Outside Git this protection does not exist. Put a project under Git before you leave a plan to run.


## The repair ladder

A failed check does not restart the model. The runner sends the check's real output back into the **same conversation**. It adds what changed since the round before: failing names fixed or new, and files changed. The model still has the task and everything it already did.

One **round** is: the model works, then the runner runs the approved check.

The step climbs a ladder. It gets three rounds on each rung by default (`roundsPerStage` in the [run limits](configuration.md#limits)).

| Rung | Who works | Conversation |
|---|---|---|
| 1 | The machine the step was given, at its own tier | The same one |
| 2 | The hub model, while file tools and checks stay on the selected worker. Only when the plan allows hub rescue, the Hub mode is Aggressive, and the hub answers a small test request | The same one |
| 3 | The hub when the plan allows it, otherwise a worker | A fresh one. It starts from a brief of what the earlier rounds tried and is told to find the root cause first |

A round that leaves fewer failing names than any round before it is progress. It does not count against the rung. A worker that goes from fourteen failing to nine to four is not moved up for having used three rounds. A worker that stands still is.

A round that breaks tests that passed before the step is never progress, even when fewer tests fail. The next message names those tests first.

When a worker's call times out and hub rescue is allowed, the step is handed to the hub at once. A worker-only plan keeps its worker.

### When the step climbs, rolls back or parks

| Rule | When it applies | What happens | Event |
|---|---|---|---|
| Climb at once | A round changed nothing (no edit, no file changed), or left the same failures with no file changed | The step climbs without waiting for its three rounds | `rung-changed` |
| Last rung exception | The same round happens on the last rung, which has nowhere to climb | The round is spent like any other. The step is parked when the rung's rounds are used up | `step-parked` |
| Roll back | A round leaves the step worse than its best round so far: more broken tests that used to pass, more failing names, or code that stopped building | The runner puts the project's changed and new files back as they were after the best round. It tells the model what it broke. Work whose check passed and that only a reviewer sent back counts as the best round there can be | `round-rolled-back` |
| Park | The last rung has had its rounds, or the working time is used | The step is parked. The project is left at the best state it reached | `step-parked` |

More about these rules:

- Every climb is a `rung-changed` line in the run log with its reason.
- A failed run in which no test ran, such as a test suite that threw while it was being set up, counts as code that does not build. It has no failing names to count.
- The runner learns which tests passed before the step from the first check after the step starts: the one the edit check runs before the first edit, or else the check of the first round. It makes no extra test run for this. In the second case, tests that the first round itself broke are not recognized.
- For a test runner that only counts its passed tests (`dotnet test`, `pytest -q`), an old test counts as broken only when the same number of tests ran both times.
- Lock files and build caches that a round only rewrote as a side effect do not count as progress.

![Diagram of how one plan step is run, checked and repaired: worker round, the edit-loop guard, step check, skeleton check, final check, then the repair ladder, a fresh conversation, the automatic retry and parking for a human when checks fail](images/step-repair-flow.png)

*Read it from the top: the step's prompt goes to a worker round, then the step check and the whole-project final check. A failed check drops into the repair ladder: rounds on the requested tier, then the hub when the plan allows it, then a fresh conversation. The interactive version is [diagrams/step-repair-flow.html](diagrams/step-repair-flow.html).*

### Guards inside a round

These guards act while the model works, before the round's check.

| Guard | What it does | Setting | Event |
|---|---|---|---|
| Known-failure hints | Adds a plain-words hint to the repair message when the output matches a well-known failure | none | none |
| Check after each edit | Runs the step's check after each file edit and tells the model the result in one line | `FLEET_PLAN_EDIT_CHECK` (on by default) | the attempt's event |
| Edit-loop guard | Ends the round when the same tests keep failing after edits | `FLEET_HARNESS_EDIT_LOOP_AFTER_RUNS` (default 3, 0 = off) | `edit-loop-ended` |
| Fail-first comparison | Checks whether a passing check also passes on the old code | `FLEET_PLAN_FAIL_FIRST` (off by default) | none |
| Best state | Remembers the best round so far | none | none |

#### Known-failure hints

When the check's output matches a well-known failure, a short hint in plain words is added to the repair message. The hints cover:

- a test that connects to `0.0.0.0` (address not available);
- a port that is already in use;
- a request sent before the server listens;
- a wrong import path or module not found;
- mixed ES module and CommonJS styles;
- a test that never finishes;
- a test written in a style the project's runner does not have: `expect`, `jest` or `vi` in a `node:test` project, or `describe` and `it` used without an import.

The last hint says to use `node:test` and `node:assert/strict`, and not to install another framework.

A message carries at most two hints. Each hint is given at most twice per step.

#### Check after each edit

Inside a round, the step's check also runs after each file edit that a worker model makes. The model is told the result in one line after each edit.

- An edit that makes a project that loaded stop loading is undone at once. The file is exactly as it was, and the reply says what the problem was.
- After three edits in a row that do not improve the result (`FLEET_PLAN_EDIT_CHECK_PATIENCE`), the files go back to the best state so far. The model must read them again before it edits them.
- When the check passes and every file the step lists is changed, the model is asked to compare the step's text with its code once more. It goes on, or ends the round with a short summary, and the final check runs. A check can pass before the work is done, for example when no test looks at the page. After nine more passing edits in a row the round ends by itself.
- When the check passes but a listed file is still unchanged, the round goes on. The reply names the files that are left. The model edits them, or calls `report_blocker` with the name of a file that needs no change. Frozen tests, patterns and folders that exist are not waited for.
- After a passing check, more than three edits in a row (the same patience setting) that reach no other listed file end the round.
- When the check names no failing test before the first edit, as when the step writes the test file its check runs, there is nothing to measure an edit against. The model then only hears the result and the problem lines after each edit. Nothing is undone or put back, and a pass does not end the round.
- The check that runs here is the step's own check, on the same worker.
- It is not used for tests steps, because their tests may fail while they are written. It is not used for steps with no check. It is not used on the hub.
- A check that cannot finish within `FLEET_PLAN_EDIT_CHECK_SECONDS`, or that does not run at all, switches this guard off for the rest of the round. The edits made stay as they are, and the attempt's event says so.
- At the end of each round, the best state is put back before the files are synced to the hub, if the last state is worse.

#### Edit-loop guard

The guard watches the model's own test runs inside a round. It works on the hub and on a worker alike. It catches a model that edits files again and again but gets the same failing tests each time.

How it counts:

- A run counts when it fails on exactly the same named tests as the run before it, and the model edited files in between.
- Runs are matched by the failing test names, not by how the command is written.

What happens, with the default of three:

1. The first failing run starts the count.
2. The second run with the same failing tests gets a note in its result. The note says the edits are not changing the result and tells the model to change its approach.
3. The third run ends the round. The run log says `edit-loop-ended` with the names of the tests.
4. The round's check runs as usual. The round counts like any failed round.
5. The next round of the same attempt starts a new conversation. It holds the step, a brief of what was tried, and the last failure. No attempt is used.

If a climb of the ladder happens in the same round, the climb decides first.

The setting:

| Setting | Values | Default |
|---|---|---|
| `FLEET_HARNESS_EDIT_LOOP_AFTER_RUNS` | `0` turns the guard off. `2` to `20` is the number of runs that ends the round. Any other value keeps the default | `3` |

Things that do not add to the count:

- a rerun with no edit in between;
- a different set of failing tests, which starts the count again;
- a pass, which clears the count;
- a time limit or a crash;
- output that names no failing test, for example only compiler error codes.

The tests step of test-first mode is left out. Its tests are meant to fail while it writes them.

#### Fail-first comparison

`FLEET_PLAN_FAIL_FIRST` is off by default. It has two other values, `warn` and `enforce`.

In `warn` or `enforce`, a passing step check also runs in a disposable copy of the worker's project. In that copy:

1. Each changed non-test file is put back to its content at the step's first attempt.
2. The test files are left as they are.

This shows whether the command failed before the implementation.

- `warn` records the result.
- `enforce` sends tests that pass on the old code back for repair.
- Missing snapshots and environment failures are recorded as unavailable. They do not block acceptance.

#### Best state

The best state is kept in memory. A backend restart forgets it. The step then goes on from the files as they are.


## The final validation

The last step's approved whole-project check is run by the runner on the worker after edits are synced.

- It records the source snapshot ID and bounded command output.
- Failures get the same repair rounds as any step.
- The requested task tier stays fixed.
- A permitted hub-model rescue does not move files or checks to the hub.


## A stuck step is parked, not the end of the plan

A plan is a graph, not a queue. Each step may say which earlier steps it needs (`dependsOn`).

- By default each step needs the one before it.
- A parallel group's steps need what came before the group.
- The last step, the final validation, always needs every other step.

When a step cannot be finished it is **parked** with its reason. Only the steps that depend on it wait.

A step is parked in these cases:

- its repair ladder is spent;
- its check is broken beyond repair;
- the machine cannot run it;
- its working time is used;
- it keeps failing in a way nobody understands;
- an attempt ended before any model was called (`no-model-call`);
- the workers used up their tries and the hub could not take its last try (`hub-unavailable`).

For `no-model-call`, the run log has the attempt's reason and no round is charged. The step stops at once, because more rounds would meet the same reason. Fix the cause, then retry the step. A worker workspace that cannot be reached is not this case: the step moves to another machine or waits.

What to do about a parked step is in [A step is parked: what to do](planning.md#a-step-is-parked-what-to-do).

Dependencies are checked when a plan is proposed. These are sent back to the planning model:

- a dependency on an unknown step;
- a dependency on itself;
- a dependency on a later step (this includes every cycle);
- a dependency between two steps of one parallel group.

In a plan file, a step can say `- Depends: 1, 3`.

### The hub's last try

In Conservative [Hub mode](adding-machines.md#hub-mode) the hub's model is a fallback that helps once per step. When a step would be parked because the workers have used up all their tries, the hub gets one try first. (With [`plan.heavyStepsOnHub`](configuration.md#plan) on, the hub writes heavy steps from the start, and such a step gets no last try after it.)

- The workers' tries are used up when the repair ladder is spent and no [automatic retry](#automatic-retries) is left, or another one would only repeat the last pass.
- The try is one attempt in a fresh conversation, with the rounds of one rung (three by default). It starts from the project as the best round left it. File tools and checks stay on the worker. If that worker cannot run the check, the try goes on at another one.
- A round that leaves more failing than the workers did is undone. When the hub's model call fails, what it wrote before that is undone too, because no check has judged it.
- The run log shows it as a `step-retried` line that starts with "The hub (name) takes one last try" and says why.
- A restart of the backend goes on with the same try. It never gives a second one. A retry you press yourself gives the workers and then the hub fresh tries.
- When the hub is not ready, its graphics card is in use, or its model call fails, the step is parked at once with cause `hub-unavailable` and the reason. It does not wait for the hub.
- There is no last try for a worker-only step, for a tests step, for a step the hub already worked on, after the run deadline, or for a cause that another try cannot mend (such as `environment`, `check` or `no-tests-ran`).

A step whose own model has been gone for too long can use the try earlier. The hub then takes over in the round the step is in, and the workers go on after that rung. See [A machine goes down or slows down](#a-machine-goes-down-or-slows-down).

The hub still does not review steps, write tests or repair broken checks in Conservative mode.

### Automatic retries

Before a step is parked, the runner retries it automatically. A retry is a fresh repair ladder. It starts from the project as the best round left it, with a note to the model about what went wrong.

- Each plan has a budget of 2 automatic retries per step. You can set 0 to 5 when approving.
- The run log shows each retry as a `step-retried` line with the count.
- Nobody is notified while retries remain.

**No repeats.** A retry is skipped, and the step is parked at once, when another pass would only repeat the last one:

- the pass ended with the same failures as the pass before it; or
- its last two rounds, or more, changed nothing.

Even then the step is retried when something is new:

- a ready worker the step has not used yet;
- the hub may help and has not yet;
- another step finished during the pass;
- the step had to wait for a machine, or a machine failed.

**Progress-aware retries.** A step that is still getting better earns up to 2 extra retries beyond the budget.

- A pass earns one when its best round left fewer failing tests than the best round of the pass before. The run log's round lines show the signature size, for example 5 then 3.
- The `step-retried` line says so: "Trying it again: the failing checks went down from 5 to 3".
- The normal retries do not need progress, but no retry, normal or extra, repeats a pass (see above).
- Extra retries are for a check that keeps failing and for a step parked as `test-suspect`.
- These get no extra retries: a flat or rising count, a pass in which a check hung or was killed, a plan whose budget is 0, and every other cause.

When the step is parked, you are notified once. For a check that kept failing, the message in the run log says:

- how many rounds and passes there were, when there was more than one pass;
- a few of the tests that still fail, and whether they failed at the end of every pass. If they did, look at the tests first: they may contradict the project;
- how many of the last rounds changed nothing;
- whether the hub had its last try, or was kept out by Hub mode or by the step's recovery setting.

A retry you press yourself starts the budget again, and the hub's last try too.

Some steps are never retried automatically:

- steps with environment problems (a missing runtime);
- steps with broken checks;
- steps with unknown failures;
- steps whose check ran no test;
- steps whose attempt ended before any model was called.

Nothing is retried after the run deadline. Approving a blocked plan again tries every parked step again.

### Notifications

You are told once when each of these happens:

- a step is parked;
- the run ends with steps that need you;
- the plan is done;
- the run deadline passes.

You are told in up to three ways:

- a line in the run log (`step-parked`, `plan-needs-attention`, `plan-done`, `run-deadline-exceeded`);
- one message in VS Code per new parked step. It is never repeated for the same count, not even after a reload;
- one small JSON message to the address in `notifyUrl`, if it is set in the fleet config ([configuration.md](configuration.md#notifyurl)).

The JSON message holds:

- the event;
- the plan's and the step's titles;
- the counts of done and parked steps;
- a cause word: `check-kept-failing`, `check`, `environment`, `working-time`, `no-change`, `review`, `test-suspect`, `no-tests-ran`, `unknown-failure`, `no-model-call` or `hub-unavailable`.

It never holds a file's contents or a check's output.


## Run deadline and restarts

A plan has an eight-hour default run deadline (`runHours` in the [run limits](configuration.md#limits)).

- A cross-process lease prevents two backend instances from running it at once.
- Infrastructure waits, attempt counts and a step's place on the repair ladder survive backend restarts.
- The open conversation does not survive. A step resumes in a new conversation that starts from a brief of the rounds before.

What happens to the step that was running is described under [Leaving it overnight](#leaving-it-overnight).


## Leaving it overnight

This section covers what keeps a plan going when something happens in the night: a restart, a machine going down, or the hub going to sleep.

### The backend restarts

A restart can be a crash, a Windows update or a reboot.

- The plan, every step's status and the whole record of the conversation are on disk.
- Finished steps are not redone.
- Plan files are flushed to disk before they replace the old one, so a power cut cannot leave a half-written plan.

What happens to the step that was running depends on its worker's copy. The fleet first compares that copy with the files it staged there.

| What the worker holds | What happens |
|---|---|
| Changes that conflict with the hub's copy, or that touch files the step does not name | The plan stops for review. Nothing is overwritten. |
| Changes that do not conflict | The fleet keeps them, runs the step's check on them as one round, and goes on from the result. |
| No changes | The step runs again if it is marked restart-safe or had not yet made a changing tool call. Otherwise the plan stops for review. |
| Any other case with a step not marked restart-safe | The plan stops for review. You approve the plan to go on. |

If you run the backend as a Windows service (`Install-Autostart.ps1 -Mode Service`):

- It is started again within seconds if it stops unexpectedly, and at boot.
- The scheduled tasks start it again within five minutes if it is not running. In one test this took four minutes after the process was killed.
- The web UI service starts a little after boot and is started again if it stops.
- The web UI runs from the source folder. That folder may be on a disk that comes up late. On a USB drive the service can fail at boot and stay down.

### A machine goes down or slows down

1. Each call goes to a ready machine of the step's tier.
2. A machine that is off, or fails a call, is replaced by the fallback machine.
3. A machine that times out rests for ten minutes, so the rest of the step does not wait for it again.
4. If no machine can answer at all (the network is down, the fallback is rebooting), the step waits and tries again.

How the waiting works:

- The pause doubles from 30 seconds to 15 minutes, plus a little jitter.
- A small real test request goes to the machine each time the step wakes.
- While a pause is longer than a minute and the machine is down, the fleet also asks the machine every minute. This is a cheap request. It ends the pause as soon as the machine answers.
- When the step's own model has been gone for ten minutes (`modelWaitMinutes`), the step borrows another one. In Conservative mode that is first the hub's, as its [one last try](#the-hubs-last-try), when the plan allows it and the hub has not worked on the step yet. Otherwise it is a ready worker of the nearest tier. The files stay on the worker they are on. The run log's `recovery-routed` line says whose model it is and why.
- A worker-only step never borrows the hub's model. A step pinned to a machine borrows none, and neither does a tests step whose writer `plan.testWriterNode` names.
- A step that can borrow no model keeps waiting until the machine answers or the plan's run deadline passes.
- These waits do not count as attempts or rounds. The run log shows each one.

### The hub goes to sleep

While a plan or a model lab job runs, the backend asks the operating system to stay awake. This works on Windows, macOS and Linux with systemd.

- It cannot stop someone closing a laptop's lid or choosing Sleep.
- It does nothing for the other machines. Set those to stay awake. The worker setup has a `-KeepAwake` option for this.


## When something goes wrong

A plan that runs while you sleep meets errors. Fleet sorts them into four kinds and deals with each in its own way.

- All of it stays inside the plan's run deadline (eight hours by default).
- Everything it does shows in the run log and the report.

The diagram under [The repair ladder](#the-repair-ladder) follows one step through a worker round, the checks and the repair ladder. [diagrams/plan-run-overview.html](diagrams/plan-run-overview.html) gives a wider overview of a plan run.

| What went wrong | What Fleet does by itself | What stops it |
|---|---|---|
| **A machine cannot answer** (off, rebooting, overloaded, the network is down) | Waits with growing pauses. Asks the machine for a small real answer each time. Carries on when it can. Moves to another ready machine of the same tier, or to the hub when the plan allows it. Never moves to a machine that just failed without waiting first. No attempt is spent. | The run deadline. The plan stops as blocked and says so once. |
| **The model's work is wrong** (the check ran and failed) | Sends the real output back into the same conversation. Climbs the repair ladder. Undoes a round that made things worse. Stops a model that repeats one failing call or keeps editing without changing the failing tests. | The ladder is spent, or the step's working-time backstop (4 hours by default) is used. The step is **parked**. |
| **The check itself is broken** (it never exits, the shell cannot run it, a program or file it names is not there, it timed out twice the same way) | Asks a model to audit it. Applies a replacement only if fixed rules allow it. Keeps the original and logs both. Costs no round. | Two changes to one step, a refused replacement, or **Ask me first**. The step is parked with the reason. |
| **The machine lacks what the project declares** (no `node_modules`, no restored packages) | Installs it once with the project's own command, as the limited worker account. Runs the check again. | Anything the project does not declare, another package manager, no virtual environment. The step's model is told exactly what is missing. |

When nothing more can run, the plan is blocked. The report says what is done, what is parked, what waited for it, and what to do next. You retry or skip one step, or approve the plan again to retry them all.

### A passing check is not always accepted

A step is accepted only when its check passes and the work is really there. Five rules apply.

| Rule | When it applies | What happens | Event or cause |
|---|---|---|---|
| Something changed | The step names files to change, its approved check passes, and nothing was changed | The round counts as failed and the step climbs the ladder. If it still changes nothing, it is parked | cause `no-change` |
| A test changed | The step names test files, and none of them changed. A step that names no files is not held to this. Neither is the last step of a plan with more than one step | The model is told to add or extend a test that fails without its change. The round counts as failed | none |
| The whole-project check passes | The step's own check passes. The plan's whole-project check (the last step's check) then runs | See the next table | none |
| Skeleton bodies throw | A skeleton step in a tests-first plan builds, but no body throws "not implemented" | The worker gets one more round. The step is never parked for this | `skeleton-bodies`, `skeleton-bodies-accepted` |
| Added parts are used | The step added a function, class or variable to a JavaScript or TypeScript file, or an `id` to a page, and no code outside the tests names it. Not checked while a later step still lists code files | The worker gets one more round to connect the part, remove it or say why it is right. The step is then accepted, and its note names what is still unused | `unused-additions` |

More about the first rule:

- An edit by the model's file tools counts as a change. So does any project file that git sees as changed, except lock files and build caches. A change in an earlier round counts too.
- Where git cannot say what changed, the model is given the benefit of the doubt.
- A check that already passes cannot show that the work is done.
- Retry gives the model another go. Skip is for work that is already in place.
- If this happens often, the plan's check is too weak. Use one that fails until the work is done, such as a test the step adds.

More about the second rule:

- Test files are recognised by name: `test/` or `tests/` folders, `__tests__`, `foo.test.ts`, `foo.spec.ts`, `foo_test.go`, `FooTests.cs`, `test_foo.py`.
- A check that only runs existing tests says nothing about the new work.

What the whole-project check does when it fails:

| Situation | Extra rounds | Result |
|---|---|---|
| The step broke a check that was green after the step before it | Up to two, in the same conversation | If it still fails, the step is not accepted. The round counts as failed on the ladder. The message names the test or file that broke |
| The failure was already there when the step started (red after an earlier step, or no earlier step ran it) | One | The step is then accepted |

The skeleton rule is described in [The shape of a tests-first plan](tests-first.md#the-shape-of-a-tests-first-plan).

### What Fleet never does

However stuck a step is, Fleet never does any of these:

- Edit, weaken or skip a check that ran and failed on its merits. A failing test is the model's to fix.
- Change a check to one that passes whatever the code does (`echo ok`, `exit 0`, `|| true`), or to one that runs less than the original did.
- Change a security setting or the configuration of a machine. This covers the execution policy, the firewall, Defender, the registry, services, scheduled tasks, accounts, permissions, environment variables and global packages. A command that tries is refused before it runs. So is a check that contains one.
- Install anything outside the project, or use elevated rights.
- Go outside the approved machines, reach a remote service, change repository history, or touch a path above the project.
- Hide what it did. Every wait, climb, undone round, changed check and repair is a line in the run log and a section of the report.

Some stops are never healed, because a person has to look first:

- the run deadline;
- a backend restart in the middle of a step that is not safe to repeat;
- a worker whose files conflict with the hub's;
- a permission or security failure.


## Run log events

These are the event names written to the run log. Search the log for them.

| Event | When it is written |
|---|---|
| `harness-options` | At the start of a run. Names the limits and options in effect and where each came from |
| `attempt-started` | At the start of each attempt. Names the attempt's time limit |
| `machine-selected` | When a machine is chosen for a step, including a borrowed worker |
| `rung-changed` | The step climbed to the next rung |
| `round-rolled-back` | A round made the step worse and was undone |
| `edit-loop-ended` | The model kept editing and rerunning the same failing tests. The round ended |
| `check-audit` | A broken check was audited |
| `check-healed` | A broken check was replaced. Holds the check before and after |
| `environment-repaired` | The environment doctor repaired a missing dependency |
| `work-restored` | The runner wrote back a file a step deleted or reverted |
| `step-time-limit` | A step used its working time |
| `step-retried` | A parked step was retried automatically |
| `step-parked` | A step was parked, with its reason |
| `plan-needs-attention` | The run ended with steps that need you |
| `plan-done` | The plan finished |
| `run-deadline-exceeded` | The run deadline passed |
| `unused-additions` | The check passed, but the step added parts that no code outside the tests uses. The worker gets one extra round |
| `skeleton-bodies` | A skeleton step built but no body throws "not implemented". The worker gets one extra round |
| `skeleton-bodies-accepted` | The skeleton step was accepted although its bodies still do the work |
| `test-first` | A tests step was accepted or sent back, with the outcome and counts |
| `frozen-tests` | Accepted tests were frozen or restored in a round |
| `test-disputed` | The model disputed a frozen test |
| `fixed-tests-review` | A second model read frozen tests that stay red, and said whether they or the code is wrong |
| `step-baseline-taken`, `step-baseline-retaken`, `step-baseline-unsaved` | The step's starting state was recorded, taken again, or could not be saved |


## Why the checks matter

A step's check is the only thing that turns "the model says it is done" into "it is done". A weak check hides problems until a later step fails.

The planning model is told to write checks that exercise behavior and finish by themselves. They must never start a server or a watcher. If you see a plan with `echo done` as a check, reject it and ask for real ones.

### Files a step must create

One rule is enforced by code. If a step names a file that did not exist when it started, that file must exist when it finishes, even if the check passes.

The reason: `node --test` exits successfully when there are no tests at all. A model that never wrote the test file would otherwise be accepted.

A step may name a pattern, such as `test/*.test.ts`. A `*` stays inside one folder. A `**` crosses folders. The rule counts as met once any file matches the pattern.

### Checks must finish by themselves

A plan whose check starts a server or a watcher is not saved. This covers `npm run dev`, `npm start`, `vite`, `nodemon` and anything with `--watch`. An npm script is looked up in `package.json`.

The planning model is told to check the step with its tests or the build instead.

A plan saved before this rule stops at such a step before spending any attempt on it. It says why. Skip the step from the live view and start the server yourself.

### Scratch files

The runner notices **scratch files**. These are files a step created that no step of the plan names. An example is a model that writes `test-x.js` next to the real test, which `node --test` then runs.

- A failing step is told about them so it can clean up.
- The run log notes them when a step is done.

After a step's check, and after a worker's own test run, the fleet removes the new untracked files that run left in the project folder, of any type. The run log lists them.

It never removes:

- a file git tracks, or a file that was already untracked before the run;
- a file a step of the plan lists (as a file, a folder or a pattern);
- anything in a folder git ignores, or in a dependency or version-control folder;
- the fleet's own files.

It removes nothing, and only reports the files, in these cases:

- git cannot list the files;
- a file would be outside the project folder;
- the run left more than 500 new files.

When a step passes, files that are certainly scratch are removed in the same way. These are:

- files under a `tmp` or `temp` folder;
- files named like `debug.*` or `test3.json`;
- data files such as `.json` or `.csv` with a generated id in the name, like `alerts-<guid>.json`.

### The step's starting state

The files a step created are counted from the step's starting state. The starting state is what the project held, and which files the step had to create.

- The state is taken once, before the step's first model call.
- It is kept until the step is done. A retry, a re-approval or a restart counts from the same state.
- When the project changed while the step was stopped (parked, blocked, or the backend was shut down), the state is taken again. Files you added or edited in that time are not charged to the step. The files the step had to create stay required.
- A change made while the step was not marked as stopped, after a crash for example, still counts as the step's.

The run log shows:

- `step-baseline-taken` when the state is first recorded;
- `step-baseline-retaken` when it is taken again, with the reason;
- `step-baseline-unsaved` when it could not be saved and is kept only until the backend restarts.


## How much a model sees

This section explains how big a window each request asks Ollama for, and what the fleet does when a long step outgrows it.

Each request tells Ollama how much of the conversation the model should see. This is its context size.

- A chat request asks for enough for that request, in a few fixed sizes from 8K tokens up.
- Every call of a plan step asks for the machine's full size from the first call. The size never changes inside a step, because a change makes Ollama reload the model and read the whole prompt again.
- The size is at most 32K, unless a machine sets its own `contextLength` ([configuration.md](configuration.md#nodes)). It is never more than the model supports.
- For the same reason, the tools a step's model is offered stay the same for the whole step. The web tools are never among them.

Why the fleet sets the size:

- Ollama's own default is 4K. That is less than the fleet's instructions and tools on their own.
- Before the fleet set the size, Ollama quietly dropped the start of every request. A step's model could lose its task.

A larger context takes more graphics memory. A model that no longer fits runs partly on the processor and becomes much slower. On a machine with a small card, lower its `contextLength` or give it a smaller model.

### Long steps

A long step keeps growing. Every tool call and its output stays in the conversation.

When it would outgrow the most a machine may use, the fleet shortens the conversation in this order:

1. It shortens the oldest tool outputs and the file contents of old calls.
2. It keeps the instructions, the task and the latest turns whole.
3. When the latest turns alone are too big (a whole file written and read back), it shortens those too. The last call and its result stay whole.

Left to Ollama, the start of the conversation (the task) would go first.

How the size is known:

- The fleet estimates it at 2.5 characters per token. This is the worst case measured on fleet traffic, which has many paths and JSON.
- Ollama reports the real size of each prompt.
- When one turns out to have filled its window, the log says so. The request is asked again with a bigger window. That machine's later requests are sized larger.


## What to expect from small local models

Small local models make more mistakes than large ones. The plan machinery is built around that.

What to expect:

- A step may need a repair round or two.
- An occasional climb to the hub.
- Occasionally a plan that needs a second proposal.
- Now and then a step that blocks.

That is what the repair rounds and the checks are for. A block is a good outcome compared with a confident wrong answer.

How machines are used:

- The strongest machine plans.
- Ordinary steps start on the machine assigned to their tier. Retries keep that task tier.
- From **Live**, you can choose another ready machine for a ready, failed or parked step. Running steps and steps waiting for an earlier step cannot be moved.
- Planning on a large model can take a few minutes, especially if the model does not fit in graphics memory.

A worker model that describes what it would do ("I'll read the file...") instead of calling its tools is too small for tool use. Give that machine a model that handles tool calls well. See [Choosing models](adding-machines.md#choosing-models).


## Diagrams on a plan card

A plan can include a diagram for changes that affect how several parts fit together. It can be a Mermaid flowchart, sequence diagram or class diagram. Small tasks do not need one.

How it is made:

1. The strongest model writes the diagram.
2. The backend checks it with the real Mermaid parser before saving.
3. If the diagram is broken, the model is told to fix it.
4. After one more failure, the plan is saved without the diagram and says so.

In normal chat, fenced Mermaid diagrams can be rendered inline from the answer.

The `validate_diagram` tool checks Mermaid source on its own. It returns the safely corrected source. It also says whether the source parsed, failed validation, or could not be checked because the web app was unavailable.


## What plan mode does not do

- One plan runs at a time. Approving another queues it.
- Steps run one at a time, including the steps of a parallel group, because each step's changes sync back before the next one starts.
- Plan mode covers work the assistant does through its tools. It does not review changes made by other means.
- There is no approval per step once a plan is approved. Approval is the gate, so read the plan.

Next: [Plan mode](planning.md) for the steps you do, [Tests-first plans](tests-first.md), or [Configuration](configuration.md) for the run limits and environment variables.
