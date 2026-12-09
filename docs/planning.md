# Plan mode: plan first, then act

> **At a glance**
>
> - **What this page is for:** how to ask for a plan, approve it, follow the run, and fix a step that is stuck.
> - **Who needs it:** anyone who wants the fleet to do larger work in the background, for example overnight.
> - **How long it takes:** the first part takes about 10 minutes to read. The "Details" part at the bottom is reference material: read it only when you need it.
> - **What you need first:** a working fleet with at least one worker that has a [worker workspace](configuration.md#worker-workspace). See [Getting started](getting-started.md). Terms such as [hub](glossary.md), [worker](glossary.md), [step](glossary.md) and [park](glossary.md) are explained in the [glossary](glossary.md).

Most problems with an AI coding assistant start when it types before it understands the task. Plan mode makes the assistant
look first, write down what it intends to do, and wait for you. Then it does the work in small steps. It checks each step
with a real command instead of trusting itself.

## What happens when you run a plan

This is the whole path on one screen. Each point is explained in the sections below.

1. You turn plan mode on and ask for a change in plain words, with the project folder.
2. The strongest machine reads your code with read-only tools. It cannot write files or run commands.
3. It proposes a plan: a goal, numbered steps, and for each step a **check** (a command that must succeed).
4. You read the plan and press **Approve and run**, press **Reject**, or reply with what to change.
5. The plan runs in the background, one step at a time. A worker does each step in its own workspace.
6. After each step the fleet runs the check. If the check fails, the step is repaired in several rounds, climbing the [repair ladder](#the-repair-ladder).
7. If a step cannot be finished, it is **parked**. Only the steps that depend on it wait. You decide later: retry or skip.
8. When the plan ends, you read the run log and the report. Closing the browser does not stop the plan.

## Read this first

These five things matter most. Read them before your first run.

1. **Modes.** The fleet has a [Hub mode](adding-machines.md#hub-mode): *Conservative* (the default) or *Aggressive*. In Conservative mode the hub's own model is left alone, so only workers do the work. Hub rescue (the hub model taking over a failing step) works only in Aggressive mode.
2. **Run limits.** Every plan has limits: 8 hours for the whole run, 4 hours of working time per step, 3 rounds on each rung of the repair ladder, and more. They are set in the **Run limits** tab of the Config panel. See [Change the limits](#change-the-limits).
3. **What parked means.** A parked step is set aside with a reason. The rest of the plan goes on with every step that does not depend on it. Nothing is deleted and nothing is overwritten. See [A step is parked: what to do](#a-step-is-parked-what-to-do).
4. **Tests first.** This is off by default. When on, the plan writes tests before the code, and the fleet freezes them so the code cannot change them. See [Tests-first plans](#tests-first-plans).
5. **Where to look when it stops.** Open the plan in the **Plans** panel, expand **Run log**, and press **Open the full report**. See [Where to look when a plan stops](#where-to-look-when-a-plan-stops).

Also: put the project under Git before you leave a plan to run. Several protections work only in a Git project (see [Files the runner protects](#files-the-runner-protects)).

## Create a plan

1. **Turn plan mode on.** Use the switch at the top right of the web UI. The backend stores the setting, so the web UI and `@fleet` in VS Code both follow it. In VS Code you can instead start the request with **`@fleet /plan`**. Plan mode then applies to that chat only, and stays on for its follow-ups, whatever the switch says.
2. **Ask for the change** in plain words, with the project folder. Example: `In C:\src\shop, add rate limiting to the login endpoint.`
3. **Wait while the assistant explores.** The strongest machine reads your code with read-only tools: read, list, find, search, web search. It cannot write files or run commands at this stage. Code enforces this: write tools are not offered, a call to one is turned into an explanation, and the execution layer refuses it as well.
4. **Read the plan card.** The assistant calls `propose_plan`. You should see a card with the goal, assumptions, risks, an optional [diagram](#diagrams-on-a-plan-card) and numbered steps. Each step names the files it touches. Each step has a **check** (a command that must succeed, such as `dotnet build` or `npm test`) and a tier (which kind of machine should do it). The plan is saved as a file.

![A plan card: the goal, the assumptions and the numbered steps with their checks. This one is already running; a plan waiting for you also shows an Approve and run button](images/plan-new.png)

*A plan card. A plan waiting for approval also shows an Approve and run button. Read each step's check before you approve.*

Before saving, the fleet reviews the plan for mistakes that would only show at night. It sends the plan back to the planning model to fix when it finds one of these:

- a missing project folder;
- a check that is a sentence rather than a command;
- a check that relies on a file only a later step creates;
- an unbounded check;
- a final check that is not a whole-project build, typecheck or test suite.

That last command is the plan's **final check**, which the fleet itself runs. It is shown on the plan card before approval.

Other facts about plan creation:

- Worker toolchains are checked only when that worker runs the step. Fleet does not install runtimes from project files.
- A revised plan replaces the earlier proposal in the same chat. Only one proposal waits for approval at a time, and the turn ends once a plan is saved.
- Before approving, configure a [worker workspace](configuration.md#worker-workspace) for every pinned machine, or at least one worker at each step's tier, in **Config > Machines**. Without a ready configured worker, the plan blocks visibly and does not route code work to the hub.

### Write requests that plan well

- Give the project folder and the outcome, not the method: what should be true afterwards.
- Say what must not change ("do not touch the public API").
- Mention how to check it if you know ("tests run with `dotnet test`").
- For big work, ask for a plan first, read it, and split it in two if it has more than about eight steps.

### Other ways to make a plan

- **From a plan file.** See [A plan file](#a-plan-file).
- **With GitHub Copilot in VS Code.** See [A plan made with GitHub Copilot](#a-plan-made-with-github-copilot).

## Approve and run

1. **Decide.** Press **Approve and run**, press **Reject**, or reply in the chat with what to change. The assistant then proposes a revised plan. Typing `approve` also works. (`approve the idea but change step 3` counts as feedback, not approval.)
2. **Review the settings on the card** before you approve:

   | Setting | What it decides |
   |---|---|
   | **Recovery** | Whether the hub model may take over a step when its worker cannot get a failing check to pass (see [the repair ladder](#the-repair-ladder)). Hub rescue is allowed by default, but takes effect only while the [Hub mode](adding-machines.md#hub-mode) is *Aggressive*. In the default *Conservative* mode the hub's model is left alone. **Worker only** keeps every model call on the step's workers in either mode. Existing plans keep their saved recovery scope. |
   | **Broken checks** | What happens when a step's check is itself broken rather than failing (see [broken checks](#a-broken-check-is-not-a-failing-check)): **Fix automatically** (the default) or **Ask me first**. |
   | **Second opinion** | Whether a model that did not write the code reads each step's changed files against the step's text and answers pass or fail before the step is accepted: **Off** (the default) or **A second model reads each step**. See [The second opinion](#the-second-opinion). |
   | **Restart** (per step) | Whether the step may resume by itself after a backend restart. Steps not marked restart-safe stop for review if interrupted. |
   | **Retries** | How many automatic retries a parked step gets (0 to 5, default 2). See [Automatic retries](#automatic-retries). |
   | **Save a Markdown copy** | Web UI only, off by default: writes the plan into the project folder shown on the card. |

3. **Optional: override a setting for one step.** Any step can override the plan's Recovery, Parked steps or Second opinion setting for itself only. Use this to keep a sensitive step on its worker only (Rescue: worker-only), to wait for you rather than retry (Retries: 0), or to skip a trivial step's review (Review: off). The step's own setting is shown on its row in the plan card.
4. **Press Approve and run.** The plan starts in the background, one step at a time, in order. Each step needs a configured worker workspace. Its changes sync back to the hub before the next step starts. Parallel groups stay visible in the plan, but do not run together in worker mode. Only a passing check and a successful sync mark a step done.

You should see: the plan changes to running, and the **Live** view shows the first step.

You can close the browser and VS Code. The plan runs in the backend. **Stop** halts a running plan.

While a plan runs, chatting is safe. The assistant only reports progress and can read files. It does not change anything, so it never edits the same files as the run.

## Follow a run

### Open the live view

`http://localhost:3000/live` follows the fleet in a page of its own. It shows, in this order of preference: a plan that is running, else a plan being worked out, else one waiting for approval, else the newest plan. When that changes, the page changes with it.

- `/live?context=<conversation id>` follows one conversation.
- `/live/<plan id>` shows one plan.
- `/live?pick` lists the plans.
- `/live/demo` plays a made-up plan on a loop, to see the view without a real run.

In the web UI, these open it: the **Live** button next to **Plans**, the **Live** link on a plan, and the **live** badge on a session that carried a plan. In VS Code, **Watch it live** appears as soon as `@fleet /plan` starts, under a proposed plan, under `@fleet /status` and after approving. The command **Agent Fleet: Watch the running plan live** opens it too. It opens in VS Code's Simple Browser. The setting `agentFleet.webUrl` sets the web UI's address when it is not on the backend's machine at port 3000.

![The live plan view while a plan runs: the step pipeline with passed steps and the current one, the machines panel showing which machine is busy, the plan goal and the event journal](images/plan-running.png)

*A plan at step 7 of 8. The pipeline at the top shows the passed steps, some with the repair rung and round they needed (`rung 1 · round 2`). On the right, worker-1 is busy with step 7. The log at the bottom shows its latest model and tool calls.*

### What the live view shows

- **Planning.** While the strongest machine works out a plan, the page shows it at the centre of a map. Every file, folder and search it goes through lands around it, the latest one lit. Under the map you see what it last said and how long it has been thinking. Once it proposes the plan, the page shows the plan. When it answers in the chat without a plan (it had a question, or the request was not for one), the page says so and shows the answer.
- **Pipeline.** The steps run from left to right in stages, by how far they are from the start of the plan. Steps that do not depend on each other stand side by side (top to bottom in a narrow pane). A line joins a step to what it waits for. A running step glows. It labels the model machine separately from its worker workspace, alongside its latest tool call. Data flows along the edges into it. A step that needed repair shows where it is on the repair ladder (`↻ rung 2 · round 2`) and keeps its requested tier visible. The machine chip and run log show the selected and actual responder, including an automatic climb to the hub. Hover a step for its latest lines. Click it for its instructions, its check, its next-attempt machine selector and the output of its last check.
- **What needs you.** A plan waiting for approval has **approve and run** and **reject** at the top. A blocked plan says at which step, after how many rounds and on which machines, and why in plain words (the check's failing line, a check that never finishes, a file that was never created). It offers **retry** (a fresh repair ladder for that step), **skip the step and go on** (it counts as done without its check) and **details**. A stopped plan offers **resume**.
- **Machines.** Each machine, what it is working on, and its tool calls over the last two minutes.
- **Log.** Everything the machines do, as a terminal: model calls, tool calls and results, what the model said, and the runner's own events with the attempt, rung and round. Filter it by step, or to errors only.

The page asks the web server for news every two seconds while the plan runs (every fifteen once it has stopped), and not at all while the tab is hidden. Each answer carries only what is new, cut down to a line per event. Animations move only what the graphics card can move cheaply, pause in a hidden tab, and stop for anyone whose system asks for less motion.

### Move a step to another machine

In **Live**, select a waiting or failed step to pin a configured text machine for its next attempt. That choice takes precedence over automatic rerouting. A running step, or one waiting for an earlier dependency, cannot be moved. Clear the selection to restore automatic tier routing.

### Where to look when a plan stops

Every plan keeps a **run log**. It records:

- when the run started;
- each round with its rung, the tier and the machine that answered;
- what the model said it did;
- whether the check passed (and, when it failed, the real output);
- every climb up the repair ladder with its reason, timeouts, and how the run ended.

To read it:

1. Open the **Plans** panel and open the plan.
2. Expand **Run log**.
3. Press **Open the full report** for a readable page.

The report shows how the run ended, where it stopped and why, the files git says changed (when the project is a git repository), per-step attempts, repair rounds and timings, and the timeline in your local time. In VS Code, **Show status** opens the same report. The report is also saved next to the plan as `<id>.report.md` and served at `/api/plans/<id>/report`. The log keeps the first line and the most recent 400 lines, and cuts long outputs, so it stays small however long a plan retries.

In VS Code, **`@fleet /status`** shows the current plan's report in the chat, with **Stop it**, or **Approve and resume** for a blocked plan. The **Plans** button in the web UI lists every plan and how far it got.

![A finished plan in the web UI: all steps passed, with the final report link](images/plan-finished.png)

*A finished plan. Every step is done and the report is available.*

### Where plans are stored

Each plan is stored in the backend's `plans` folder as `<id>.json` (status, attempts and notes per step) and `<id>.md` (a readable copy). The backend also serves it at `/api/plans/<id>/markdown`. When approving in the web UI, you can check **Save a Markdown copy** to export an approved snapshot to `<project>/.agent-fleet/plans/<id>.md`. The folder is created if needed. This is optional and unchecked by default. If the file cannot be written, approval does not start. Approving by typing in chat or from VS Code does not export a copy.

## A step is parked: what to do

A step is **parked** when it cannot be finished. It is set aside with its reason. Only the steps that depend on it wait. The runner goes on with every step that does not.

![A plan with a parked step: the parked step is dashed and amber, the steps waiting for it say waiting on, and a banner offers retry and skip](images/plan-parked.png)

*A parked step in the live view. The banner lists each parked step with its reason and two buttons.*

1. **Find the reason.** In **Live**, a parked step is dashed and amber. The steps waiting for it say `waiting on #2`. A banner lists each parked step with its reason. The same reason is in the run log (**step parked**) and in the report.
2. **Fix the cause if you can.** Common causes are in the table below.
3. **Choose one action** per parked step:
   - **retry step**: a fresh repair ladder for that step alone. Nothing else restarts.
   - **skip step and go on**: the step counts as done without its check, so what waited for it can start. Use it when the work is already in place.
4. **Or approve the plan again.** Approving a blocked plan again tries every parked step again.

You should see: the retried step runs again, and the steps that waited for it start when it passes.

| Cause word | What it means | What you can do |
|---|---|---|
| `check-kept-failing` | The check kept failing, and the repair ladder is spent. | Read the check's output in the report. Retry. If it fails again, change the check or the plan. |
| `check` | The check is broken beyond repair (see [broken checks](#a-broken-check-is-not-a-failing-check)). | Fix the check command, then retry. |
| `environment` | The worker lacks a runtime or tool the project needs. | Install the toolchain on the worker, then retry. |
| `working-time` | The step used its working-time backstop (4 hours by default). | Retry (a fresh clock), or raise `stepMinutes`. |
| `no-change` | The check passed but nothing was changed. | Retry, or skip if the work is already in place. Use a check that fails until the work is done. |
| `review` | The second opinion kept finding problems. | Read the reviewer's problems in the report. |
| `test-suspect` | The model says a frozen test is wrong, and the frozen tests still fail. | Look at the test. See [Disputing a frozen test](#disputing-a-frozen-test). |
| `no-tests-ran` | The check ran no test. | Fix the check so it runs tests. |
| `unknown-failure` | The step keeps failing in a way nobody understands. | Read the report, then retry or skip. |
| `no-model-call` | An attempt ended before any model was called. | Fix the cause named in the run log, then retry. |

Waiting for a machine to come back is not parking. See [A machine goes down or slows down](#leaving-it-overnight). The harder stops still end the whole run: the run deadline, and a restart in the middle of a step that is not safe to repeat. When nothing more can run, the plan stops as **Blocked**. The report names the first parked step's reason, the steps that were not run, and what is done. The steps that did finish stay done, and your files stay as they are.

Fleet also tells you once when a step is parked. See [Notifications](#notifications).

## Tests-first plans

Tests-first planning has the planning model write tests before the code that must pass them. The fleet then freezes those tests, so the implementation cannot change them to pass. It is off by default. Ordinary steps keep their usual rules.

To turn it on:

1. Set the environment variable `FLEET_PLAN_TEST_FIRST=on` for the backend. The backend reads it once at startup.
2. Restart the backend.
3. Ask for a plan as usual.

You should see: the plan card labels the tests steps with a small **tests** tag.

For each new behaviour, the plan has these steps:

1. A **skeleton step**, if the code does not exist yet: names and signatures with bodies that throw "not implemented".
2. A **tests step**: only test files, and a check that runs just those tests. These tests must fail until the behaviour exists.
3. An **implementation step** whose check runs those tests.

The writer of the tests is set by `plan.testWriterNode` (Settings, Run limits tab). See [The shape of a tests-first plan](#the-shape-of-a-tests-first-plan) for the choices.

![The Settings page, test writer section: automatic, the step's own model, or a named machine](images/settings-test-writer.png)

*The test writer setting. Automatic is the default when it is unset.*

If a frozen test seems wrong, the model can say so with the `dispute_test` tool. Fleet never changes a frozen test on a model's word. See [Disputing a frozen test](#disputing-a-frozen-test). The rules for accepting, freezing and covering tests are in the Details part: [Tests first](#tests-first).

## Change the limits

Run limits decide how long and how often the fleet tries. The settings are the [`limits`](configuration.md#limits) block, edited in the **Run limits** tab of the Config panel.

1. Open the **Config** panel.
2. Open the **Run limits** tab.
3. Change a value. A value out of range is refused with the range in the message.
4. Save.

You should see: the new value is used by the next plan run. A run keeps the fleet-wide limits it started with.

![The Run limits tab of the Config panel: the six limits with their ranges and defaults](images/settings-run-limits.png)

*The Run limits tab. A slow machine can be given more time per round on its own card.*

A slow machine can be given more time per round on its own card. A machine's own `attemptMinutes` is read when each attempt starts. A limit that is not set in the Config panel comes from its `FLEET_PLAN_*` environment variable when it has one, else the default. The run log's `harness-options` line names the limits in effect and where each came from. Each `attempt-started` line names that attempt's time limit.

The limits and their defaults are in the table under [Time limits](#time-limits).

## Details

This part is reference material. Read a section only when you need it.

### Contents

| Section | What it answers |
|---|---|
| [The run](#the-run) | Where a step runs, what it sees, time limits, broken checks, the environment doctor, protected files |
| [The repair ladder](#the-repair-ladder) | Rungs, rounds, rollbacks and the guards inside a round |
| [The final validation](#the-final-validation) | How the whole-project check runs |
| [A stuck step is parked](#a-stuck-step-is-parked-not-the-end-of-the-plan) | Dependencies, automatic retries, notifications |
| [Run deadline and restarts](#run-deadline-and-restarts) | What survives a restart |
| [Leaving it overnight](#leaving-it-overnight) | Restarts, machines that go down, sleep |
| [When something goes wrong](#when-something-goes-wrong) | The four kinds of error, acceptance rules, what Fleet never does |
| [Run log events](#run-log-events) | The event names you can search for |
| [A plan made with GitHub Copilot](#a-plan-made-with-github-copilot) | Hand over a plan made in VS Code |
| [A plan file](#a-plan-file) | Write a plan as a Markdown file |
| [Tests first](#tests-first) | Shape, acceptance, freezing, disputes, requirements, coverage |
| [Why the checks matter](#why-the-checks-matter) | Required files, finishing checks, scratch files, starting state |
| [How much a model sees](#how-much-a-model-sees) | Context size and long steps |
| [What to expect from small local models](#what-to-expect-from-small-local-models) | Realistic expectations |
| [Diagrams on a plan card](#diagrams-on-a-plan-card) | Mermaid diagrams in a plan |
| [What plan mode does not do](#what-plan-mode-does-not-do) | Limits of plan mode |

### The second opinion

The second opinion is an extra read of a finished step by a model that did not write the code.

1. The reviewer is the hub model when hub rescue is allowed and the hub did not do the work. Otherwise it is another machine.
2. The reviewer can only read. It costs one extra model call per step.
3. If the reviewer answers pass, the step is accepted.
4. If the reviewer answers fail, its problems are sent back like a failing check. The step climbs the [repair ladder](#the-repair-ladder).

The review is skipped in three cases:

- the step names no files;
- nothing the step changed could be read;
- no independent machine is available.

If the reviewer times out or cannot answer, the step is accepted on its check.

### The run

After approval the runner works through the steps in the background. This section describes how one step is run, what happens when its check fails, and what happens when a step cannot be finished.

Two diagrams show the same path. [diagrams/plan-run-overview.html](diagrams/plan-run-overview.html) shows the whole run. [diagrams/step-repair-flow.html](diagrams/step-repair-flow.html) shows one step. See also [When something goes wrong](#when-something-goes-wrong).

![Overview of a plan run: steps, machines, checks, frozen tests, the repair ladder and why a step is parked](images/plan-run-overview.png)

*A plan run from approval to done or parked. Open [diagrams/plan-run-overview.html](diagrams/plan-run-overview.html) for the interactive version.*

#### Where a step runs and what it sees

Each step has two routes. One is the model that answers. The other is the worker workspace where file tools and checks run.

- A hub model rescue changes only the model route. The workspace machine and the requested task tier stay fixed.
- For unpinned steps in Aggressive mode, the hub may be the model from the first attempt. All project tools still use a worker.
- If a step's tier has no worker with a workspace, its project tools run on the nearest tier that has a ready worker with a workspace. The hub never has a workspace. The next tier up is tried first, then the next tier down.
- When this happens, the run log's `machine-selected` entry says so. The requested task tier stays as written. The model for the step's own tier still does the work. Only its files and checks run on the borrowed worker.
- A tier whose workers exist but are not ready is not moved. The step waits for its own tier.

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

#### Time limits

| Limit | Default | Setting | Environment variable | What happens |
|---|---|---|---|---|
| Model turn: tool rounds | 25 | `toolCallsPerRound` | `FLEET_PLAN_STEP_TOOL_ROUNDS` | The turn ends and the step's check decides. In the last five rounds the model is told how many are left, so it can leave the project in a working state. |
| Model turn: silence | 30 minutes | none | none | A model call that stays silent, with no tool call, for this long counts as a failed round. A model that hangs cannot hold a machine. Each tool call starts the wait again. |
| One round of model work | 30 minutes | `attemptMinutes`, or the machine's own `attemptMinutes` | `FLEET_PLAN_ATTEMPT_MINUTES` | The call is cut short. |
| Rounds on each rung of the repair ladder | 3 | `roundsPerStage` | `FLEET_PLAN_ROUNDS_PER_RUNG` | The step climbs to the next rung. |
| Attempts per step | 3 | `attemptsPerStep` | none | The step stops. The plan's automatic retries come on top, and so do the extra ones a step that keeps getting closer earns. |
| A step's working time | 4 hours | `stepMinutes` | `FLEET_PLAN_STEP_MINUTES` | A backstop on its model calls and checks. Time spent waiting for a machine does not count. The step stops with the log's `step-time-limit` line and everything it tried. Retrying the step gives it a fresh clock. |
| The whole plan | 8 hours | `runHours` | none | The run deadline. A model call is cut short when it would run past the step's backstop or the deadline. |

How the limits are read:

- The settings are the [`limits`](configuration.md#limits) block. Ranges and meaning are listed there.
- A limit that is not set there comes from its `FLEET_PLAN_*` environment variable when it has one. Otherwise the default applies.
- A run keeps the fleet-wide limits it started with.
- A machine's own time is read when each attempt starts.
- The run log's `harness-options` line names the limits in effect and where each came from. Each `attempt-started` line names that attempt's time limit.

The working-time backstop does not decide that a step is stuck. A step that is getting closer is not stopped for how long it has been at it. A step that stands still is moved up the ladder and then parked.

A model turn also ends early when the model makes the same call and gets the same error back:

- The third time, the result carries a short note ("this is not working, try a different approach").
- The fifth time ends the turn.
- Only failing calls count. Timings in the error text do not make two failures different.

#### A broken check is not a failing check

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

#### Environment doctor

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

#### Files the runner protects

In a Git project the runner protects tracked files in two ways.

- It restores a tracked file that a step deletes when no plan step names it, and it reports the path. A test can delete the project's own config file on every run.
- It notes the changed and new files before each attempt. When the attempt has deleted one or put it back to the committed version, the runner writes it back and logs `work-restored`. It does not do this when a step that has not finished yet names that file.

The runner does not commit between steps. Outside Git this protection does not exist. Put a project under Git before you leave a plan to run.

### The repair ladder

A failed check does not restart the model. The runner sends the check's real output back into the **same conversation**. It adds what changed since the round before: failing names fixed or new, and files changed. The model still has the task and everything it already did.

One **round** is: the model works, then the runner runs the approved check.

The step climbs a ladder. It gets three rounds on each rung by default (`roundsPerStage` in the [run limits](configuration.md#limits)).

| Rung | Who works | Conversation |
|---|---|---|
| 1 | The machine the step was given, at its own tier | The same one |
| 2 | The hub model, while file tools and checks stay on the selected worker. Only when the plan allows hub rescue, the Hub mode is Aggressive, and the hub answers a small test request | The same one |
| 3 | The hub when the plan allows it, otherwise a worker | A fresh one. It starts from a brief of what the earlier rounds tried and is told to find the root cause first |

A round that leaves fewer failing names than any round before it is progress. It does not count against the rung. A worker that goes from fourteen failing to nine to four is not moved up for having used three rounds. A worker that stands still is.

When a worker's call times out and hub rescue is allowed, the step is handed to the hub at once. A worker-only plan keeps its worker.

#### When the step climbs, rolls back or parks

| Rule | When it applies | What happens | Event |
|---|---|---|---|
| Climb at once | A round changed nothing (no edit, no file changed), or left the same failures with no file changed | The step climbs without waiting for its three rounds | `rung-changed` |
| Last rung exception | The same round happens on the last rung, which has nowhere to climb | The round is spent like any other. The step is parked when the rung's rounds are used up | `step-parked` |
| Roll back | A round leaves the step worse than its best round so far: more failing names, or code that stopped building | The runner puts the project's changed and new files back as they were after the best round. It tells the model what it broke | `round-rolled-back` |
| Park | The last rung has had its rounds, or the working time is used | The step is parked. The project is left at the best state it reached | `step-parked` |

More about these rules:

- Every climb is a `rung-changed` line in the run log with its reason.
- A failed run in which no test ran, such as a test suite that threw while it was being set up, counts as code that does not build. It has no failing names to count.
- Lock files and build caches that a round only rewrote as a side effect do not count as progress.

![Diagram of how one plan step is run, checked and repaired: worker round, the edit-loop guard, step check, skeleton check, final check, then the repair ladder, a fresh conversation, the automatic retry and parking for a human when checks fail](images/step-repair-flow.png)

*Read it from the top: the step's prompt goes to a worker round, then the step check and the whole-project final check. A failed check drops into the repair ladder: rounds on the requested tier, then the hub when the plan allows it, then a fresh conversation. The interactive version is [diagrams/step-repair-flow.html](diagrams/step-repair-flow.html).*

#### Guards inside a round

These guards act while the model works, before the round's check.

| Guard | What it does | Setting | Event |
|---|---|---|---|
| Known-failure hints | Adds a plain-words hint to the repair message when the output matches a well-known failure | none | none |
| Check after each edit | Runs the step's check after each file edit and tells the model the result in one line | `FLEET_PLAN_EDIT_CHECK` (on by default) | the attempt's event |
| Edit-loop guard | Ends the round when the same tests keep failing after edits | `FLEET_HARNESS_EDIT_LOOP_AFTER_RUNS` (default 3, 0 = off) | `edit-loop-ended` |
| Fail-first comparison | Checks whether a passing check also passes on the old code | `FLEET_PLAN_FAIL_FIRST` (off by default) | none |
| Best state | Remembers the best round so far | none | none |

##### Known-failure hints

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

##### Check after each edit

Inside a round, the step's check also runs after each file edit that a worker model makes. The model is told the result in one line after each edit.

- An edit that makes a project that loaded stop loading is undone at once. The file is exactly as it was, and the reply says what the problem was.
- After three edits in a row that do not improve the result (`FLEET_PLAN_EDIT_CHECK_PATIENCE`), the files go back to the best state so far. The model must read them again before it edits them.
- The check that runs here is the step's own check, on the same worker.
- It is not used for tests steps, because their tests may fail while they are written. It is not used for steps with no check. It is not used on the hub.
- A check that cannot finish within `FLEET_PLAN_EDIT_CHECK_SECONDS`, or that does not run at all, switches this guard off for the rest of the round. The edits made stay as they are, and the attempt's event says so.
- At the end of each round, the best state is put back before the files are synced to the hub, if the last state is worse.

##### Edit-loop guard

The guard watches the model's own test runs inside a round. It works on the hub and on a worker alike. It catches a model that edits files again and again but gets the same failing tests each time.

How it counts:

- A run counts when it fails on exactly the same named tests as the run before it, and the model edited files in between.
- Runs are matched by the failing test names, not by how the command is written.

What happens, with the default of three:

1. The first failing run starts the count.
2. The second run with the same failing tests gets a note in its result. The note says the edits are not changing the result and tells the model to change its approach.
3. The third run ends the round. The run log says `edit-loop-ended` with the names of the tests.
4. The round's check runs as usual. The round counts like any failed round.
5. The next round of the same attempt starts a **new conversation**. It holds the step, a brief of what was tried, and the last failure. No attempt is used.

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

##### Fail-first comparison

`FLEET_PLAN_FAIL_FIRST` is off by default. It has two other values, `warn` and `enforce`.

In `warn` or `enforce`, a passing step check also runs in a disposable copy of the worker's project. In that copy:

1. Each changed non-test file is put back to its content at the step's first attempt.
2. The test files are left as they are.

This shows whether the command failed before the implementation.

- `warn` records the result.
- `enforce` sends tests that pass on the old code back for repair.
- Missing snapshots and environment failures are recorded as unavailable. They do not block acceptance.

##### Best state

The best state is kept in memory. A backend restart forgets it. The step then goes on from the files as they are.

### The final validation

The last step's approved whole-project check is run by the runner on the worker after edits are synced.

- It records the source snapshot ID and bounded command output.
- Failures get the same repair rounds as any step.
- The requested task tier stays fixed.
- A permitted hub-model rescue does not move files or checks to the hub.

### A stuck step is parked, not the end of the plan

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
- an attempt ended before any model was called (`no-model-call`).

For `no-model-call`, the run log has the attempt's reason and no round is charged. The step stops at once, because more rounds would meet the same reason. Fix the cause, then retry the step. A worker workspace that cannot be reached is not this case: the step moves to another machine or waits.

What to do about a parked step is in [A step is parked: what to do](#a-step-is-parked-what-to-do).

Dependencies are checked when a plan is proposed. These are sent back to the planning model:

- a dependency on an unknown step;
- a dependency on itself;
- a dependency on a later step (this includes every cycle);
- a dependency between two steps of one parallel group.

In a plan file, a step can say `- Depends: 1, 3`.

#### Automatic retries

Before a step is parked, the runner retries it automatically. A retry is a fresh repair ladder. It starts from the project as the best round left it, with a note to the model about what went wrong.

- Each plan has a budget of 2 automatic retries per step. You can set 0 to 5 when approving.
- The run log shows each retry as a `step-retried` line with the count.
- Nobody is notified while retries remain.

**Progress-aware retries.** A step that is still getting better earns up to 2 extra retries beyond the budget.

- A pass earns one when its best round left fewer failing tests than the best round of the pass before. The run log's round lines show the signature size, for example 5 then 3.
- The `step-retried` line says so: "Trying it again: the failing checks went down from 5 to 3".
- The normal retries happen whatever the progress.
- Extra retries are for a check that keeps failing and for a step parked as `test-suspect`.
- These get no extra retries: a flat or rising count, a pass in which a check hung or was killed, a plan whose budget is 0, and every other cause.

When the budget and any extra retries are used, the step is parked and you are notified once. A retry you press yourself starts the budget again.

Some steps are never retried automatically:

- steps with environment problems (a missing runtime);
- steps with broken checks;
- steps with unknown failures;
- steps whose check ran no test;
- steps whose attempt ended before any model was called.

Nothing is retried after the run deadline. Approving a blocked plan again tries every parked step again.

#### Notifications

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
- a cause word: `check-kept-failing`, `check`, `environment`, `working-time`, `no-change`, `review`, `test-suspect`, `no-tests-ran`, `unknown-failure` or `no-model-call`.

It never holds a file's contents or a check's output.

### Run deadline and restarts

A plan has an eight-hour default run deadline (`runHours` in the [run limits](configuration.md#limits)).

- A cross-process lease prevents two backend instances from running it at once.
- Infrastructure waits, attempt counts and a step's place on the repair ladder survive backend restarts.
- The open conversation does not survive. A step resumes in a new conversation that starts from a brief of the rounds before.

What happens to the step that was running is described under [Leaving it overnight](#leaving-it-overnight).

### Leaving it overnight

This section covers what keeps a plan going when something happens in the night: a restart, a machine going down, or the hub going to sleep.

#### The backend restarts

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

#### A machine goes down or slows down

1. Each call goes to a ready machine of the step's tier.
2. A machine that is off, or fails a call, is replaced by the fallback machine.
3. A machine that times out rests for ten minutes, so the rest of the step does not wait for it again.
4. If no machine can answer at all (the network is down, the fallback is rebooting), the step waits and tries again.

How the waiting works:

- The pause doubles from 30 seconds to 15 minutes, plus a little jitter.
- A small real test request goes to the machine each time the step wakes.
- While a pause is longer than a minute and the machine is down, the fleet also asks the machine every minute. This is a cheap request. It ends the pause as soon as the machine answers.
- The step keeps waiting until the machine answers or the plan's run deadline passes.
- These waits do not count as attempts or rounds. The run log shows each one.

#### The hub goes to sleep

While a plan runs, the backend asks the operating system to stay awake. This works on Windows, macOS and Linux with systemd.

- It cannot stop someone closing a laptop's lid or choosing Sleep.
- It does nothing for the other machines. Set those to stay awake. The worker setup has a `-KeepAwake` option for this.

### When something goes wrong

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

#### A passing check is not always accepted

A step is accepted only when its check passes and the work is really there. Four rules apply.

| Rule | When it applies | What happens | Event or cause |
|---|---|---|---|
| Something changed | The step names files to change, its approved check passes, and nothing was changed | The round counts as failed and the step climbs the ladder. If it still changes nothing, it is parked | cause `no-change` |
| A test changed | The step names test files, and none of them changed. A step that names no files is not held to this. Neither is the last step of a plan with more than one step | The model is told to add or extend a test that fails without its change. The round counts as failed | none |
| The whole-project check passes | The step's own check passes. The plan's whole-project check (the last step's check) then runs | See the next table | none |
| Skeleton bodies throw | A skeleton step in a tests-first plan builds, but no body throws "not implemented" | The worker gets one more round. The step is never parked for this | `skeleton-bodies`, `skeleton-bodies-accepted` |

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

The skeleton rule is described in [The shape of a tests-first plan](#the-shape-of-a-tests-first-plan).

#### What Fleet never does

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

### Run log events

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
| `skeleton-bodies` | A skeleton step built but no body throws "not implemented". The worker gets one extra round |
| `skeleton-bodies-accepted` | The skeleton step was accepted although its bodies still do the work |
| `test-first` | A tests step was accepted or sent back, with the outcome and counts |
| `frozen-tests` | Accepted tests were frozen or restored in a round |
| `test-disputed` | The model disputed a frozen test |
| `step-baseline-taken`, `step-baseline-retaken`, `step-baseline-unsaved` | The step's starting state was recorded, taken again, or could not be saved |

### A plan made with GitHub Copilot

You can work a plan out with GitHub Copilot or any chat model in VS Code, and have the fleet carry it out. There are two ways.

#### Way 1: ask Copilot to hand it over

The extension gives Copilot a tool, **Run a plan on Agent Fleet** (`#fleetPlan`).

1. In agent mode, say "send this plan to the fleet" or "run it overnight on my machines".
2. Copilot sends the plan with a check command and a tier for every step.
3. The fleet reviews it as it would its own plan. It tells Copilot what to fix.
4. VS Code asks you to confirm, with the steps in front of you.
5. Once you allow it, the plan starts in the background.

The plan gets its own record in the fleet. It appears under **Sessions**. Every machine that runs a step is handed the plan's history. `#fleetStatus`, or `@fleet /status`, tells you how it is going.

#### Way 2: ask `@fleet`

1. Plan with Copilot in a chat.
2. In the same chat, send `@fleet /plan`, or `@fleet run the plan above`.
3. `@fleet` reads the rest of the chat with the chat's **Copy All** command and puts your clipboard text back afterwards. VS Code shows a chat participant only its own turns, which is why it does this. Turn this off with the `agentFleet.readWholeChat` setting.
4. The strongest machine keeps the plan's steps and decisions and checks them against the code.
5. It proposes them as a fleet plan with checks and tiers. You approve as usual.

Which to choose:

- Way 1 keeps Copilot's wording and needs no planning on your machines.
- Way 2 lets the fleet check the plan against the code first.

### A plan file

A plan written as a Markdown file in the format below is read by the fleet itself. Every step keeps its instructions exactly as written.

This matters for two reasons. The machine that runs a step sees only that step. A planning model asked to copy a long plan shortens it.

To use it, point the fleet at the file. Example: `@fleet /plan carry out the plan in C:\src\board\PLAN.md`. The proposal comes back for approval as usual, after the same review as any plan.

```markdown
# Plan: a reliable, tested board

Working directory: `C:\src\board`

Goal: one paragraph on what the plan achieves.

Decisions:
- Tests use node:test through tsx: no new dependencies.

## Step 1: Add a test runner

- Tier: light
- Files: `package.json`, `test/smoke.test.ts`
- Check: `npm test`

Everything after those lines is the step's instructions, kept as written: what to change, the names other steps rely
on, the cases its test must cover.

## Step 2: Holidays

- Tier: heavy
- Parallel group: core
- Files: `src/server/marketHours.ts`, `test/marketHours.test.ts`
- Check: `node --import tsx --test test/marketHours.test.ts`

...
```

| Field | Meaning |
|---|---|
| `Working directory` | Optional. The project folder. The file's folder is used otherwise. |
| `Goal`, `Decisions` (or `Assumptions`), `Risks` | Context for the plan. |
| `Tier` | `heavy`, `standard` or `light`. A light-tier step that names more than 2 files is raised to standard when the plan is saved. |
| `Parallel group` | Marks steps that do not depend on each other. With worker workspaces they still run one after another, because each step's changes sync back to the hub before the next one stages the project. |
| `Retries` | 0 to 5. How many times the fleet retries a parked step automatically before it waits for you. The plan's default applies if not set. |
| `Rescue` | `worker-only` or `allow-hub-rescue`. Overrides whether the hub model may take over if the worker's model fails. The plan's default applies if not set. Hub rescue is available only in Aggressive Hub mode, even when the recovery scope allows it. |
| `Review` | `off` or `auto`. Overrides whether a second opinion reads the step's changes before it is accepted. The plan's default applies if not set. |
| `Check` | The command the fleet runs to decide whether the step worked. |
| `Files` | The files the step changes. Name every file a step creates here. |
| `Depends` | The numbers of earlier steps this one needs first (`- Depends: 1, 3`). Without it a step needs the one before it. The last step always needs all of them. Use it for steps that really are independent, so that a stuck step holds back only what needs it. |

Other `##` sections after the steps (notes, an appendix) are ignored.

What the fleet does when your message names a plan file:

1. It checks the file first.
2. It tells the planning model to hand it over straight away, rather than reading around the project.
3. Whatever the planning model proposes in answer to that message, the steps come from the file. This holds even if the model proposes a plan of its own.
4. If the planning model retypes a plan file it read, or one named earlier in the chat, the fleet notices (the same number of steps) and takes the steps from the file too.

### Tests first

Tests-first planning has the planning model write tests before the code that must pass them. The fleet then freezes those tests, so the implementation cannot change them to pass.

- It is off by default. Set `FLEET_PLAN_TEST_FIRST=on` to turn it on. The backend reads it once at startup.
- Ordinary steps keep their usual rules.
- For the short version, see [Tests-first plans](#tests-first-plans).

| Topic | Section |
|---|---|
| Which steps a plan has | [The shape of a tests-first plan](#the-shape-of-a-tests-first-plan) |
| When a tests step is accepted | [When a tests step is accepted](#when-a-tests-step-is-accepted) |
| How tests are frozen | [Freezing accepted tests](#freezing-accepted-tests) |
| When the implementation step is accepted | [The implementation rule](#the-implementation-rule) |
| A test that seems wrong | [Disputing a frozen test](#disputing-a-frozen-test) |
| Requirements and coverage | [Requirements and coverage](#requirements-and-coverage) |

#### The shape of a tests-first plan

For each new behaviour, the plan uses these steps:

1. An ordinary **skeleton step**, if the code does not exist yet. It has names and signatures with bodies that throw "not implemented". A build or syntax check verifies it.
2. A step with `kind: "tests"`. It holds only test files. Its check runs just those tests. These tests must fail until the behaviour exists.
3. An ordinary **implementation step**. Its check runs those tests.

Other rules of the shape:

- The last step always runs the whole project's checks. It is never a tests step.
- These shape rules apply to plans the planning model proposes. Plans submitted through the API or a plan file keep their supplied shape.
- The API can carry `kind` on a step. The plan card labels tests steps with a small **tests** tag.

##### The skeleton-bodies rule

A skeleton step is known by its shape. Its text says "skeleton" and "not implemented", and its check is a build or syntax check.

The rule applies when a skeleton step is followed by a tests step and its build passes.

1. The runner reads the skeleton's code files. These are the files it lists and the files it changed. Tests, type declarations and dependency folders are left out.
2. It looks for a body that throws "not implemented". The throws it knows are `NotImplementedException`, `NotImplementedError`, `Error("not implemented")`, and Rust's `todo!()` and `unimplemented!()`.
3. If at least one file holds such a body, the step is accepted as usual.
4. If none does, the skeleton already does the work. The tests step after it could not fail on the missing behaviour.
5. The worker then gets one more round in the same conversation to put the throws back. The run log shows a `skeleton-bodies` event. This round happens once per attempt and is not charged to the repair ladder.
6. If the bodies still do the work after that round, the step is accepted anyway. The run log shows a `skeleton-bodies-accepted` event, and the step-done line carries a note.

This rule never climbs the ladder and never parks the step.

The tests step itself is not refused for this. When most of its tests already pass after a skeleton, the `test-first` event only carries a warning. A tests step cannot change the skeleton.

##### Who writes the tests

A tests step's writer is set by `plan.testWriterNode` (Settings, Run limits tab). The choices are:

- automatic (the default when it is unset);
- the step's own model;
- a named node.

Rules of the choice:

- Its files and checks stay in its worker workspace, whoever writes.
- Automatic uses the fallback node.
- If the recovery scope or Conservative mode excludes the hub, a non-hub heavy-tier node writes the tests instead.
- When the fleet has no such node, the step's own model writes them, as it would any other step.
- The attempt's run-log line says which writer was used, and whether that came from the setting or the default.
- A tests step has the same local project tools as an ordinary step. It is told to write only tests.

#### When a tests step is accepted

The runner accepts a tests step only when all of these hold:

- its check exits unsuccessfully;
- readable output shows at least one executed test and one named failing test (a test file that fails to load is not a named test);
- every changed file since the step started is a test path.

A tests step is sent back for repair in these cases:

| Case | Why |
|---|---|
| The tests pass | They must fail until the behaviour exists |
| The step wrote no file, or no tests | Nothing to freeze |
| Import failures, build errors or syntax errors | The tests did not run |
| Unreadable results | The runner cannot count tests |
| Implementation edits | A tests step must change only tests |
| Unknown changes, including files too large for the change snapshot | The runner cannot prove only tests changed |

A failing assertion whose message quotes an error (a parse error from a corrupt file, for example) is a failing test, not a build error. Only errors outside the failing tests' own detail lines, and files that did not load, are read as build or syntax errors.

Interrupted tests steps wait for review, because the original change snapshot is no longer available.

A tests step is only as good as its check command. A check that runs more than the new tests, such as the whole suite, can be satisfied by an unrelated failing test even when the new tests pass. So the planning model is told to run just those tests.

What tests steps skip:

- check auditing;
- check healing;
- comparison against old code;
- the second opinion;
- the edit-loop guard and the check after each edit.

Groups containing tests steps run in order, so another step cannot contaminate their change baseline.

The run log records each acceptance decision as a `test-first` event with its outcome and counts. Accepted tests are frozen for the rest of the plan.

Which test output is read:

- The counts come from the standard summaries of `dotnet test` and Node's test runner.
- They also come from the final summaries of pytest, jest and vitest.
- An unsupported output format is refused. Go's `go test` is not read yet.

#### Freezing accepted tests

When a tests step is accepted, the test files it changed are recorded with their SHA-256 hashes, together with that step's check command. In every later step, three things hold.

1. **Writes are refused.** The file tools refuse to write, edit, move or delete those files. The refusal says to change the code, not the test. This holds on the worker. It also holds on the hub when the step runs there, for example a plan run on the hub alone or a step the hub takes over after its worker failed.
2. **Files are put back.** Before each check, the runner compares the frozen files in the worker workspace with the accepted hashes. For a step that runs on the hub, it compares the files in the project folder. It puts back any file that a command changed or deleted. The model is told in its next round which files were put back. The run log records one `frozen-tests` event per round that froze or restored something.
3. **Sync never carries a frozen file.** The hub copy stays the accepted one. When a plan is staged again, a frozen file whose hub copy differs from the accepted hash is put back from the stored copy first, even when no sync record exists.

More about freezing:

- **Stored copies.** The accepted bytes are kept in a folder next to the plan file. Its name is the plan id with the suffix `.frozen`. It holds one file per accepted content, named by its SHA-256. A stored copy is trusted only while its bytes still hash to its name.
- **Older plans.** A plan frozen before stored copies existed has none. The worker restore then checks the hub copy against the hash as before. On the hub, a changed frozen file fails the round, because nothing is left to put back.
- **Hub commands.** Commands run on the hub (`run_command`, `run_git_command`) cannot be refused. A change they make to a frozen file is detected and put back before the check and before the implementation step's frozen run.
- **Folders.** A move or a delete of a folder that holds a frozen file is refused, on the worker and on the hub. A move whose destination is a folder that holds one is refused too, because the move would replace that file. Other moves and deletes are unaffected.
- **Windows names.** On a Windows worker or hub, a name that Windows reads as a frozen file is refused too. Examples are a trailing dot and a stream name such as `::$DATA`. A path in the short (8.3) form is refused while tests are frozen, because that form cannot be matched by name.

#### The implementation rule

The first ordinary step after a tests step that names a non-test code file is that set's implementation step.

1. The step's own check passes.
2. The frozen command then runs in the worker workspace.
3. The step is accepted only when that command finds tests and exits successfully.
4. Otherwise the step is sent back with the output and the message that the fixed tests still fail, or did not run.

Other steps keep only their own checks.

- With the setting off, nothing is frozen and no frozen command runs.
- When several tests steps name the same implementation step, every one of their commands must pass. A command that appears more than once runs once.
- A step that runs without a worker workspace gets the same refusal, restore and frozen run in the project folder. This covers a plan run on the hub alone, and a step handed to the hub after its worker could not finish it.

#### Disputing a frozen test

A frozen test can be wrong. An example is a test that builds the wrong value.

With `FLEET_PLAN_TEST_FIRST=on`, the model carrying out an ordinary step can say so with the `dispute_test` tool.

- It names the test, the specific assertion or value that is wrong, and what the task says instead.
- The tool is offered only on ordinary steps while frozen tests exist.
- A refused file write says to call `dispute_test` rather than to say so in the reply.

Fleet does not change a frozen test on a model's word.

1. The dispute is written to the run log as a `test-disputed` event with the tests it names and its reason.
2. The test stays as it is.
3. The repair ladder goes on as usual.

If the step still fails after a dispute, and every failing name is a test in a frozen file, it is parked. The cause is `test-suspect`. The note reads "The model says the fixed test <names> is wrong, and the fixed tests still fail: look at the test."

When a test is not suspect:

- A build or compiler error never makes a test suspect.
- A failure in a test the step added itself does not either.
- A failing line names a frozen test only when the test's name ends it. A parameter list or a duration after the name is allowed. A longer name that starts with a frozen name is not that test.

That cause is retried automatically, as `check-kept-failing` is.

#### Requirements and coverage

The planning model also lists the requirements the task states in `requirements`.

- Write one per must or should clause, named edge case or example.
- Write each so that a test can check it.
- The fleet numbers the list itself (R1, R2, ...). Any ids the model sends are ignored.
- Plans from a plan file or the API carry no list.

The plan is refused without a list in these cases:

| Case | Limit |
|---|---|
| The goal is long | Two or more sentences, or over 160 characters |
| A requirement is blank or repeated | Repeats are compared without case, spacing or punctuation |
| The list is long | More than 40 requirements |
| A requirement is long | Over 200 characters |

How coverage works:

1. The tests step is told the list. It is asked to start each test's name with the ids it covers. Examples: `test("R3 R4: rejects leading zeros", ...)`, or a C# method named `R3_R4_rejects_leading_zeros`.
2. When the last tests step is accepted, every requirement must be covered by at least one test name. The names are searched across the test files of all the plan's tests steps.
3. The fleet reads those files from the hub checkout, where a worker's edits are synced before the check is decided.
4. A requirement with no covering name refuses the step. The feedback holds the requirement's text. The outcome in the `test-first` event is `uncovered`.
5. Earlier tests steps are not held to the full list.
6. The names that cover each requirement are stored on the plan and shown on the plan card. The exported plan file lists them.

Coverage shows that a test is named after a requirement. It does not show that the test really checks it. That judgement stays with the fail-first run and the implementation steps.

How test names are read:

| Language | What counts as a test name |
|---|---|
| JavaScript and TypeScript | `test`, `it` and `describe` strings |
| C# | Methods with a test attribute (Fact, Theory, Test, TestMethod, TestCase), and `DisplayName` strings. A helper method named after an id does not count. A file with no such attribute at all is read as before |
| Python | `def test_`. A docstring is not read as code |
| Go | `func Test`. The id follows `Test`, as in `TestR3_rejects_zero` |

Other rules:

- A comment never counts.
- Ids match as whole tokens. R3 is not R30.
- A skipped test is read but covers nothing. Skips are JavaScript `skip` or `todo`, a C# `Skip` or `Ignore` attribute, and a Python skip decorator.
- A file whose names cannot be read at all is searched as plain text, comments included. The record says so.
- A file whose only tests are skipped is not searched as text.

### Why the checks matter

A step's check is the only thing that turns "the model says it is done" into "it is done". A weak check hides problems until a later step fails.

The planning model is told to write checks that exercise behavior and finish by themselves. They must never start a server or a watcher. If you see a plan with `echo done` as a check, reject it and ask for real ones.

#### Files a step must create

One rule is enforced by code. If a step names a file that did not exist when it started, that file must exist when it finishes, even if the check passes.

The reason: `node --test` exits successfully when there are no tests at all. A model that never wrote the test file would otherwise be accepted.

A step may name a pattern, such as `test/*.test.ts`. A `*` stays inside one folder. A `**` crosses folders. The rule counts as met once any file matches the pattern.

#### Checks must finish by themselves

A plan whose check starts a server or a watcher is not saved. This covers `npm run dev`, `npm start`, `vite`, `nodemon` and anything with `--watch`. An npm script is looked up in `package.json`.

The planning model is told to check the step with its tests or the build instead.

A plan saved before this rule stops at such a step before spending any attempt on it. It says why. Skip the step from the live view and start the server yourself.

#### Scratch files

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

#### The step's starting state

The files a step created are counted from the step's starting state. The starting state is what the project held, and which files the step had to create.

- The state is taken once, before the step's first model call.
- It is kept until the step is done. A retry, a re-approval or a restart counts from the same state.
- When the project changed while the step was stopped (parked, blocked, or the backend was shut down), the state is taken again. Files you added or edited in that time are not charged to the step. The files the step had to create stay required.
- A change made while the step was not marked as stopped, after a crash for example, still counts as the step's.

The run log shows:

- `step-baseline-taken` when the state is first recorded;
- `step-baseline-retaken` when it is taken again, with the reason;
- `step-baseline-unsaved` when it could not be saved and is kept only until the backend restarts.

### How much a model sees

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

#### Long steps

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

### What to expect from small local models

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
- From **Live**, you can choose another ready machine for a waiting, ready or failed step. Running steps and steps waiting for a dependency cannot be moved.
- Planning on a large model can take a few minutes, especially if the model does not fit in graphics memory.

A worker model that describes what it would do ("I'll read the file...") instead of calling its tools is too small for tool use. Give that machine a model that handles tool calls well. See [Choosing models](adding-machines.md#choosing-models).

### Diagrams on a plan card

A plan can include a diagram for changes that affect how several parts fit together. It can be a Mermaid flowchart, sequence diagram or class diagram. Small tasks do not need one.

How it is made:

1. The strongest model writes the diagram.
2. The backend checks it with the real Mermaid parser before saving.
3. If the diagram is broken, the model is told to fix it.
4. After one more failure, the plan is saved without the diagram and says so.

In normal chat, fenced Mermaid diagrams can be rendered inline from the answer.

The `validate_diagram` tool checks Mermaid source on its own. It returns the safely corrected source. It also says whether the source parsed, failed validation, or could not be checked because the web app was unavailable.

### What plan mode does not do

- One plan runs at a time. Approving another queues it.
- Steps run one at a time, including the steps of a parallel group, because each step's changes sync back before the next one starts.
- Plan mode covers work the assistant does through its tools. It does not review changes made by other means.
- There is no approval per step once a plan is approved. Approval is the gate, so read the plan.

Next: [Configuration](configuration.md) for the run limits and environment variables, or [Troubleshooting](troubleshooting.md) when a run does not behave.
