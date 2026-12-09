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

Reference material. Read a part only when you need it.

- [The run](#the-run): where a step runs, time limits, broken checks, the environment doctor, protected files
- [The repair ladder](#the-repair-ladder): rungs, rounds, rollbacks and in-round guards
- [The final validation](#the-final-validation)
- [Parked steps, dependencies, retries, notifications](#a-stuck-step-is-parked-not-the-end-of-the-plan)
- [Run deadline and restarts](#run-deadline-and-restarts)
- [Leaving it overnight](#leaving-it-overnight)
- [When something goes wrong](#when-something-goes-wrong): the four kinds of error, acceptance rules, what Fleet never does
- [A plan made with GitHub Copilot](#a-plan-made-with-github-copilot)
- [A plan file](#a-plan-file)
- [Tests first](#tests-first): shape, acceptance, freezing, disputes, requirements and coverage
- [Why the checks matter](#why-the-checks-matter): required files, finishing checks, scratch files, starting state
- [How much a model sees](#how-much-a-model-sees)
- [What to expect from small local models](#what-to-expect-from-small-local-models)
- [Diagrams on a plan card](#diagrams-on-a-plan-card)
- [What plan mode does not do](#what-plan-mode-does-not-do)

### The second opinion

The reviewer is the hub model when hub rescue is allowed and the hub did not do the work. Otherwise it is another machine. It can only read. It costs one extra model call per step. It is skipped when the step names no files, nothing it changed could be read, or no independent machine is available. If the reviewer times out or cannot answer, the step is accepted on its check. On fail, the reviewer's problems are sent back like a failing check and the step climbs the repair ladder.

### The run

After approval the runner works through the steps in the background. This part describes how one step is run, what happens when its check fails, and what happens when a step cannot be finished. Two diagrams show the same path: [diagrams/plan-run-overview.html](diagrams/plan-run-overview.html) for the whole run and [diagrams/step-repair-flow.html](diagrams/step-repair-flow.html) for one step. See [When something goes wrong](#when-something-goes-wrong).

![Overview of a plan run: steps, machines, checks, frozen tests, the repair ladder and why a step is parked](images/plan-run-overview.png)

*A plan run from approval to done or parked. Open [diagrams/plan-run-overview.html](diagrams/plan-run-overview.html) for the interactive version.*

#### Where a step runs and what it sees

- Each step has two visible routes: the model that answers and the worker workspace where file tools and checks run. A hub model rescue changes only the model route. The workspace machine and requested task tier stay fixed. For unpinned steps in Aggressive mode, the hub may be the model from the first attempt while all project tools still use a worker.
- A step whose tier has no worker with a workspace (the hub never has one) runs its project tools on the nearest tier that has a ready worker with a workspace: the next tier up first, then the next tier down. The run log's machine-selected entry says so, and the requested task tier stays as written. The model for the step's own tier still does the work. Only its files and checks run on the borrowed worker. A tier whose workers exist but are not ready is not moved. The step waits for its own tier as before.
- The model starts in a fresh session that sees only the goal, the assumptions, the step itself, a summary of earlier steps, and bounded context from the files the step names. The runner reads up to eight project-local text files (32 KiB each, 48,000 characters total) before each attempt. Missing, binary, linked, unreadable and out-of-project files are skipped. The contents are labeled as untrusted data, never as instructions.
- File tools, shell commands and checks run on the selected worker. Git inspection goes through the dedicated read-only tool. Git and GitHub CLI commands through the shell are blocked. External web, HTTP, MCP/custom, GitHub CLI, publishing, deployment and known remote-shell commands are blocked at the tool boundary too.
- The runner syncs changed files back to the hub checkout before and after checks. Content hashes detect conflicting worker or hub edits and block instead of overwriting. Existing worker files that differ from the hub are preserved and staging stops.
- Provision coding workers with their required runtimes before approval. Windows setup supports `Setup-Worker.ps1 -AllowFrom <hub-private-ip> -InstallToolchains`. Other platforms use the operator's trusted package manager. If a check reports a missing runtime or incompatible .NET SDK, Fleet may start a fresh conversation on another ready worker at the same tier while attempts remain. If no candidate can run the check, it stops and identifies the worker so its toolchain can be installed. Plan proposal checks the syntax and declared paths but does not assume a worker has the hub's toolchain.
- If worker staging fails to connect before model tools or edits run, Fleet can move to another ready worker at the same tier. It waits for the original worker when no alternative is ready. Workspace conflicts, security or configuration failures and sync failures stop for review.

#### Time limits

| Limit | Default | Setting | Environment variable | What happens |
|---|---|---|---|---|
| Model turn: tool rounds | 25 | `toolCallsPerRound` | `FLEET_PLAN_STEP_TOOL_ROUNDS` | The turn ends and the step's check decides. In the last five rounds the model is told how many are left, so it can leave the project in a working state. |
| Model turn: silence | 30 minutes | none | none | A model call that stays silent, with no tool call, for this long counts as a failed round, so a model that hangs cannot hold a machine. Each tool call starts the wait again. |
| One round of model work | 30 minutes | `attemptMinutes`, or the machine's own `attemptMinutes` | `FLEET_PLAN_ATTEMPT_MINUTES` | The call is cut short. |
| Rounds on each rung of the repair ladder | 3 | `roundsPerStage` | `FLEET_PLAN_ROUNDS_PER_RUNG` | The step climbs to the next rung (see below). |
| Attempts per step | 3 | `attemptsPerStep` | none | The step stops. The plan's automatic retries, and the extra ones a step that keeps getting closer earns, come on top. |
| A step's working time | 4 hours | `stepMinutes` | `FLEET_PLAN_STEP_MINUTES` | A backstop on its model calls and checks, not on time spent waiting for a machine. The step stops with the log's **step time limit** line and everything it tried. Retrying the step gives it a fresh clock. |
| The whole plan | 8 hours | `runHours` | none | The run deadline. A model call is cut short when it would run past the step's backstop or the deadline. |

The settings are the [`limits`](configuration.md#limits) block (ranges and meaning are listed there). A limit that is not set there comes from its `FLEET_PLAN_*` environment variable when it has one, else the default. A run keeps the fleet-wide limits it started with. A machine's own time is read when each attempt starts. The run log's `harness-options` line names the limits in effect and where each came from, and each `attempt-started` line names that attempt's time limit.

The working-time backstop is not what decides that a step is stuck. A step that is getting closer is not stopped for how long it has been at it. One that stands still is moved up the ladder and then parked (see below).

A turn also ends early when the model makes the same call and gets the same error back. The third time, the result carries a short note ("this is not working, try a different approach"). The fifth ends the turn. Only failing calls count, and timings in the error text do not make two failures different.

#### A broken check is not a failing check

Fleet tells these apart. A failing test, an assertion or a compiler error is a verdict: only the model changes the code, and the check is never edited. A check that cannot run or finish is a defect of the plan, and spending a round on it only wastes the night.

The signs of a broken check:

- a command that never exits (a dev server, a watcher);
- a command the machine's shell cannot parse (Windows PowerShell 5.1 has no `&&`);
- a program or file the check names that is not there;
- a check stopped at its time limit twice with the same output;
- a model's `report_blocker` call (`check_cannot_pass`) whose evidence is really in the check's output.

A sign only starts an **audit**. The hub's model (when the plan allows hub rescue; otherwise the model of the worker that did the work) reads the project with read-only tools and proposes one replacement with `propose_check`. It may also answer that the check is fine. A fixed set of rules, not the model, decides whether the proposal is used. It must:

- be one line that finishes;
- name only programs and files that exist (or that a step creates);
- not pass whatever happens (`echo`, `true`, `exit 0`, version probes, `|| true`);
- be either the same programs and arguments written so that the shell accepts them, or still run the project's tests, typecheck or build and keep everything the original ran.

The last step's check must still be the whole-project build and tests. A refused proposal gets one more try with the reason. After that the step stops with what was refused and why. A step's check changes at most twice, and a sign that two audits found nothing behind is ignored for the rest of the step.

The original is kept on the step (`originalVerify`, shown on its card). The run log has a **check healed** line with the check before and after, and the report lists **Checks changed by Fleet**. A healed check runs again at once in the same workspace and costs no round. With **Ask me first**, the step stops with the proposal instead. Approve again with **Fix automatically** to apply it.

Details on a hung node test run: when a plain node test run is killed, the next message names the tests that failed or took five seconds or more and says plainly that it hung. Later rounds of that step run it with a ten-second limit per test. A plain node test command that a worker runs itself gets a thirty-second limit per test and exits when the tests are done.

#### Environment doctor

When a check fails because the machine lacks what the project itself declares (a fresh worker copy has no `node_modules`), the runner repairs it once per cause and step and runs the check again without costing a round. The commands come from a fixed list. They run in the project folder as the limited worker account: never a global install, never elevation, never a package the project does not declare (that is for the model to add).

| Problem | Repair |
|---|---|
| A package declared in `package.json` is missing | `npm ci` (`npm install` when there is no lock file) |
| The tool asks for a restore | `dotnet restore` |
| Python requirements | `pip install -r requirements.txt`, only into the project's own virtual environment |

A yarn or pnpm project, a Python project without a virtual environment and a missing `.env` are not repaired. The check's output that the model sees ends with a note saying exactly what is missing. Fleet does not create a `.env` from `.env.example`, because worker copies exclude `.env` files and a created one would sync back into your project. Each repair is an **environment repaired** line in the run log and a section of the report.

#### Files the runner protects

In a Git project, the runner restores a tracked file that a step deletes when no plan step names it, and reports the path (a test can delete the project's own config file on every run). It notes the changed and new files before each attempt. When the attempt has deleted one or put it back to the committed version, the runner writes it back and logs **work-restored**, unless a step that has not finished yet names that file. The runner does not commit between steps. Outside git this protection does not exist, so put a project under git before leaving a plan to run.

### The repair ladder

A failed check does not restart the model. The runner sends the check's real output back into the **same conversation**, with what changed since the round before (failing names fixed or new, files changed). The model still has the task and everything it already did. One **round** is: the model works, then the runner runs the approved check.

The step climbs a ladder, three rounds on each rung by default (`roundsPerStage` in the [run limits](configuration.md#limits)):

| Rung | Who works | Conversation |
|---|---|---|
| 1 | The machine the step was given, at its own tier | The same one |
| 2 | The hub model, while file tools and checks stay on the selected worker. Only when the plan allows hub rescue, the Hub mode is Aggressive, and the hub answers a small test request | The same one |
| 3 | The hub when the plan allows it, otherwise a worker | A fresh one, started from a brief of what the earlier rounds tried and told to find the root cause first |

A round that leaves fewer failing names than any round before it is progress and does not count against the rung. A worker that goes from fourteen failing to nine to four is not moved up for having used three rounds. One that stands still is.

When a worker's call times out and hub rescue is allowed, the step is handed to the hub at once. A worker-only plan keeps its worker.

Climbing and rolling back:

- A round that changed nothing (no edit, and no file changed), or that leaves the same failures with no file changed, does not wait for its three rounds: the step climbs at once. The exception is the last rung, which has nowhere to climb to. There such a round is spent like any other, and the step is parked when the rung's rounds are used up.
- Every climb is a **rung changed** line in the run log with its reason.
- A round that leaves the step worse than its best round so far (more failing names, or code that stopped building) is **undone**. A failed run in which no test ran, such as a test suite that threw while it was being set up, counts as code that does not build and has no failing names to count. Before the next round, the runner puts the project's changed and new files back as they were after the best round. It tells the model what it broke and logs **round rolled back**.
- Lock files and build caches that a round only rewrote as a side effect do not count as progress.
- When the last rung has had its rounds, or the working time is used, the step is parked (see below) with the project left at the best state it reached.

![Diagram of how one plan step is run, checked and repaired: worker round, the edit-loop guard, step check, skeleton check, final check, then the repair ladder, a fresh conversation, the automatic retry and parking for a human when checks fail](images/step-repair-flow.png)

*Read it from the top: the step's prompt goes to a worker round, then the step check and the whole-project final check. A failed check drops into the repair ladder: rounds on the requested tier, then the hub when the plan allows it, then a fresh conversation. The interactive version is [diagrams/step-repair-flow.html](diagrams/step-repair-flow.html).*

#### Guards inside a round

- **Known-failure hints.** When the check's output matches a well-known failure, a short hint in plain words is added to the repair message. The hints cover: a test that connects to `0.0.0.0` (address not available), a port that is already in use, a request sent before the server listens, a wrong import path or module not found, mixed ES module and CommonJS styles, a test that never finishes, and a test written in a style the project's runner does not have (`expect`, `jest` or `vi` in a `node:test` project, or `describe` and `it` used without an import). The last hint says to use `node:test` and `node:assert/strict` and not to install another framework. A message carries at most two hints, and each hint is given at most twice per step.
- **Check after each edit.** Inside a round, the step's check also runs after each file edit a worker model makes (`FLEET_PLAN_EDIT_CHECK`, on by default). The model is told the result in one line after each edit. An edit that makes a project that loaded stop loading is undone at once: the file is exactly as it was, and the reply says what the problem was. After three edits in a row that do not improve the result (`FLEET_PLAN_EDIT_CHECK_PATIENCE`), the files go back to the best state so far and the model must read them again before it edits them. The check that runs here is the step's own check, on the same worker. It is not used for tests steps (their tests may fail while they are written), for steps with no check, or on the hub. A check that cannot finish within `FLEET_PLAN_EDIT_CHECK_SECONDS`, or that does not run at all, switches the check off for the rest of the round. The edits made stay as they are, and the attempt's event says so. At the end of each round the best state is put back before the files are synced to the hub if the last state is worse.
- **Edit loops end the round.** Inside a round, the model's own test runs are watched too, on the hub and on a worker alike. When a test run fails on exactly the same named tests as the run before it, although the model edited files in between, the edits are going round in circles. With the default of three (`FLEET_HARNESS_EDIT_LOOP_AFTER_RUNS`), the second such run gets a note in its result and the third ends the round. The run log says **edit-loop ended** with the tests' names. The round's check then runs as usual and the round counts like any failed round. The next round of the same attempt starts a **new conversation** with the step, a brief of what was tried and the last failure, as after a call that stopped answering, so no attempt is used. A climb of the ladder in the same round decides first. Runs are matched by the failing test names, not by how the command is written. A rerun with no edit, a different set of failing tests, a pass, a time limit or a crash do not add to the count. Output that names no failing test (only compiler error codes, for example) is not counted. The tests step of test-first mode is left out: its tests are meant to fail while it writes them.
- **Fail-first comparison.** `FLEET_PLAN_FAIL_FIRST` is off by default. In `warn` or `enforce`, a passing step check is also run in a disposable copy of the worker's project. There, each changed non-test file is put back to its content at the step's first attempt and the test files are left as they are. This checks whether the command failed before the implementation. `warn` records the result. `enforce` sends tests that pass on the old code back for repair. Missing snapshots and environment failures are recorded as unavailable and do not block acceptance.
- **Best state.** It is kept in memory: a backend restart forgets it, and the step goes on from the files as they are.

### The final validation

The last step's approved whole-project check is run by the runner on the worker after edits are synced. It records the source snapshot ID and bounded command output, and gives failures the same repair rounds. The requested task tier stays fixed. A permitted hub-model rescue does not move files or checks to the hub.

### A stuck step is parked, not the end of the plan

A plan is a graph, not a queue. Each step may say which earlier steps it needs (`dependsOn`). By default each step needs the one before it (a parallel group's steps need what came before the group). The last step, the final validation, always needs every other step.

When a step cannot be finished it is **parked** with its reason, and only the steps that depend on it wait. A step is parked when:

- its repair ladder is spent;
- its check is broken beyond repair;
- the machine cannot run it;
- its working time is used;
- it keeps failing in a way nobody understands;
- an attempt ended before any model was called (`no-model-call`): the run log has the attempt's reason, no round is charged, and the step stops at once instead of spending rounds that would meet the same reason. Fix the cause, then retry the step. A worker workspace that cannot be reached is not this: the step moves to another machine or waits.

What to do about a parked step is in [A step is parked: what to do](#a-step-is-parked-what-to-do).

Dependencies are checked when a plan is proposed. These are sent back to the planning model: a dependency on an unknown step, on itself or on a later step (that includes every cycle), or between two steps of one parallel group. In a plan file, a step can say `- Depends: 1, 3`.

#### Automatic retries

Before a step is parked, the runner retries it automatically: a fresh repair ladder that starts from the project as the best round left it, with a note to the model about what went wrong. Each plan has a budget of 2 automatic retries per step (0 to 5, set when approving). The run log shows each one as a "step retried" line with the count, and nobody is notified while retries remain.

**Progress-aware retries.** A step that is still getting better earns up to 2 extra retries beyond the budget. A pass earns one when its best round left fewer failing tests than the best round of the pass before (the signature size in the run log's round lines, for example 5 then 3). The "step retried" line says so: "Trying it again: the failing checks went down from 5 to 3". The normal retries happen whatever the progress. Extra retries are for a check that keeps failing and for a step parked as `test-suspect`. A flat or rising count, a pass in which a check hung or was killed, a plan whose budget is 0, and every other cause get none.

When the budget and any extra retries are used, the step is parked and you are notified once. A retry you press yourself starts the budget again. Steps with environment problems (a missing runtime), broken checks, unknown failures, a check that ran no test, or an attempt that ended before any model was called are not retried automatically, and nothing is retried after the run deadline. Approving a blocked plan again tries every parked step again.

#### Notifications

The user is told once when a step is parked, when the run ends with steps that need you, when the plan is done, and when the run deadline passes:

- a line in the run log (**step parked**, **plan needs attention**, **plan done**, **run deadline exceeded**);
- one message in VS Code per new parked step (never repeated for the same count, not even after a reload);
- if `notifyUrl` is set in the fleet config ([configuration.md](configuration.md#notifyurl)), one small JSON message to that address. It holds the event, the plan's and the step's titles, the counts of done and parked steps and a cause word (`check-kept-failing`, `check`, `environment`, `working-time`, `no-change`, `review`, `test-suspect`, `no-tests-ran`, `unknown-failure`, `no-model-call`). It never holds a file's contents or a check's output.

### Run deadline and restarts

A plan has an eight-hour default run deadline (`runHours` in the [run limits](configuration.md#limits)). A cross-process lease prevents two backend instances from running it at once. Infrastructure waits, attempt counts and a step's place on the repair ladder survive backend restarts. The open conversation does not, so a step resumes in a new conversation that starts from a brief of the rounds before. What happens to the step that was running is described under [Leaving it overnight](#leaving-it-overnight).

### Leaving it overnight

This part covers what keeps a plan going when something happens in the night: a restart, a machine going down, or the hub going to sleep.

- **The backend restarts** (a crash, a Windows update, a reboot). The plan, every step's status and the whole record of the conversation are on disk, and finished steps are not redone. Plan files are flushed to disk before they replace the old one, so a power cut cannot leave a half-written plan. What happens to the step that was running depends on its worker's copy, which the fleet first compares with the files it staged there:
  - If the worker holds changes that conflict with the hub's copy, or that touch files the step does not name, the plan stops for review and nothing is overwritten.
  - If the worker holds changes that do not conflict, the fleet keeps them, runs the step's check on them as one round, and goes on from the result.
  - If nothing changed, the step runs again when it is marked restart-safe or had not yet made a changing tool call. Otherwise the plan stops for review.
  - Any other step that is not marked restart-safe also stops the plan for review. You approve the plan to go on.

  Run as a Windows service (`Install-Autostart.ps1 -Mode Service`), the backend is started again within seconds if it stops unexpectedly, and at boot. The scheduled tasks start it again within five minutes if it is not running (in one test, four minutes after the process was killed). The web UI service starts a little after boot and is started again if it stops. It runs from the source folder, which may be on a disk that comes up late (on a USB drive it can fail at boot and stay down).
- **A machine goes down or slows down.** Each call goes to a ready machine of the step's tier. A machine that is off, or fails a call, is replaced by the fallback machine. A machine that times out rests for ten minutes, so the rest of the step does not wait for it again. If no machine can answer at all (the network is down, the fallback is rebooting), the step waits and tries again:
  - the pause doubles from 30 seconds to 15 minutes (plus a little jitter), and a small real test request goes to the machine each time the step wakes;
  - while a pause is longer than a minute and the machine is down, the fleet also asks the machine every minute (a cheap request while it is down) and ends the pause as soon as the machine answers, so a machine that comes back after a minute does not leave the step idle for fifteen;
  - it keeps waiting until the machine answers or the plan's run deadline passes. Those waits do not count as attempts or rounds. The run log shows each one.
- **The hub goes to sleep.** While a plan runs, the backend asks the operating system to stay awake (Windows, macOS and Linux with systemd). It cannot stop someone closing a laptop's lid or choosing Sleep, and it does nothing for the other machines. Set those to stay awake (the worker setup's `-KeepAwake`).

### When something goes wrong

A plan that runs while you sleep meets errors. Fleet sorts them into four kinds and deals with each in its own way. All of it stays inside the plan's run deadline (eight hours by default). Everything it does shows in the run log and the report.

The diagram under [The repair ladder](#the-repair-ladder) follows one step through a worker round, the checks and the repair ladder. [diagrams/plan-run-overview.html](diagrams/plan-run-overview.html) gives a wider overview of a plan run (steps, machines, checks, frozen tests, the repair ladder and why a step is parked).

| What went wrong | What Fleet does by itself | What stops it |
|---|---|---|
| **A machine cannot answer** (off, rebooting, overloaded, the network is down) | Waits with growing pauses, asks the machine for a small real answer each time, and carries on when it can. Moves to another ready machine of the same tier, or to the hub when the plan allows it, but never to a machine that just failed without waiting first. No attempt is spent. | The run deadline. The plan stops as blocked and says so once. |
| **The model's work is wrong** (the check ran and failed) | Sends the real output back into the same conversation. Climbs the repair ladder: more rounds on the step's machine, then the hub model in the same conversation, then a fresh conversation with a brief of what was tried. Undoes a round that made things worse. Stops a model that repeats one failing call. | The ladder is spent or the step's working time backstop (4 hours by default) is used: the step is **parked**. |
| **The check itself is broken** (it never exits, the shell cannot run it, a program or file it names is not there, it timed out twice the same way) | Asks a model to audit it and applies a replacement only if fixed rules allow it. Keeps the original and logs both. Costs no round. | Two changes to one step, a refused replacement, or **Ask me first**: the step is parked with the reason. |
| **The machine lacks what the project declares** (no `node_modules`, no restored packages) | Installs it once with the project's own command, as the limited worker account, and runs the check again. | Anything the project does not declare, another package manager, no virtual environment: the step's model is told exactly what is missing. |

A **parked** step is set aside with its reason. Only the steps that depend on it wait. The rest of the plan goes on. When nothing more can run, the plan is blocked and the report says what is done, what is parked, what waited for it, and what to do next. You retry or skip one step, or approve the plan again to retry them all. You are told once when a step is parked, when the run ends with steps waiting, when the plan is done, and when the run deadline passes.

#### A passing check is not always accepted

A step is accepted only when its check passes and the work is really there:

- **Nothing changed.** A step that names files to change is not accepted when its approved check passes but nothing was changed. The round counts as failed and the step climbs the repair ladder. If it still changes nothing it is parked with cause `no-change`, because a check that already passes cannot show that the work is done. An edit by the model's file tools, or any project file git sees changed (lock files and build caches excepted), counts as a change, in this round or an earlier one. Where git cannot say what changed, the model is given the benefit of the doubt. Retry gives the model another go. Skip is for work that is already in place. If it happens often, the plan's check is too weak: use one that fails until the work is done, such as a test the step adds.
- **No test changed.** If a step names test files, at least one of those must also have changed before the check's pass is accepted, because a check that only runs existing tests says nothing about the new work. The model is told to add or extend a test that fails without its change. A step that names no files is not held to this. Neither is the last step of a plan with more than one step, which is the whole-project check. Test files are recognised by name: `test/` or `tests/` folders, `__tests__`, `foo.test.ts`, `foo.spec.ts`, `foo_test.go`, `FooTests.cs`, `test_foo.py`.
- **The whole-project check fails.** When a step's own check passes, the plan's whole-project check (the last step's check) also runs before the step is accepted. If it fails, the worker gets extra rounds in the same conversation to fix it:
  - A step that broke a check that was green after the step before it gets up to two extra rounds. If the check still fails it is not accepted: the round counts as failed on the repair ladder, and the message names the test or file that broke.
  - A failure that was already there when the step started (the check was already red after an earlier step, or no earlier step ran it) gets one extra round and is then accepted.

#### What Fleet never does

However stuck a step is, Fleet never does any of these:

- Edit, weaken or skip a check that ran and failed on its merits. A failing test is the model's to fix.
- Change a check to one that passes whatever the code does (`echo ok`, `exit 0`, `|| true`), or to one that runs less than the original did.
- Change a security setting or the configuration of a machine: the execution policy, the firewall, Defender, the registry, services, scheduled tasks, accounts, permissions, environment variables, or a global package. A command that tries is refused before it runs, and so is a check that contains one.
- Install anything outside the project, or use elevated rights.
- Go outside the approved machines, reach a remote service, change repository history, or touch a path above the project.
- Hide what it did. Every wait, climb, undone round, changed check and repair is a line in the run log and a section of the report.

Some stops are never healed, because a person has to look first: the run deadline, a backend restart in the middle of a step that is not safe to repeat, a worker whose files conflict with the hub's, and a permission or security failure.

### A plan made with GitHub Copilot

You can work a plan out with Copilot (or any chat model in VS Code) and have the fleet carry it out. There are two ways.

- **Ask Copilot to hand it over.** The extension gives Copilot a tool, **Run a plan on Agent Fleet** (`#fleetPlan`). In agent mode, say "send this plan to the fleet" or "run it overnight on my machines". Copilot sends the plan with a check command and a tier for every step. The fleet reviews it as it would its own (and tells Copilot what to fix). VS Code asks you to confirm with the steps in front of you. Once you allow it, the plan starts in the background. The plan gets its own record in the fleet (it appears under **Sessions**), so every machine that runs a step is handed the plan's history. `#fleetStatus`, or `@fleet /status`, tells you how it is going.
- **Ask `@fleet`.** After planning with Copilot in a chat, send `@fleet /plan` (or `@fleet run the plan above`) in the same chat. VS Code shows a chat participant only its own turns, so `@fleet` reads the rest of the chat with the chat's **Copy All** command and puts your clipboard text back afterwards (turn this off with the `agentFleet.readWholeChat` setting). The strongest machine keeps the plan's steps and decisions, checks them against the code, and proposes them as a fleet plan with checks and tiers, for you to approve as usual.

The first way keeps Copilot's wording and needs no planning on your machines. The second lets the fleet check the plan against the code first.

### A plan file

A plan written as a Markdown file in the format below is read by the fleet itself, so every step keeps its instructions exactly as written. That matters: the machine that runs a step sees only that step, and a planning model asked to copy a long plan shortens it. Point the fleet at the file, for example `@fleet /plan carry out the plan in C:\src\board\PLAN.md`. The proposal comes back for approval as usual, after the same review as any plan.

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

- `Working directory` is optional (the file's folder otherwise). So are `Goal`, `Decisions` (or `Assumptions`) and `Risks`.
- `Tier` is heavy, standard or light. A light-tier step that names more than 2 files is raised to standard when the plan is saved.
- `Parallel group` (optional) marks steps that do not depend on each other. With worker workspaces they still run one after another, because each step's changes sync back to the hub before the next one stages the project.
- `Retries` (optional, 0 to 5) is how many times the fleet retries a parked step automatically before it waits for you. The plan's default applies if not set.
- `Rescue` (optional, `worker-only` or `allow-hub-rescue`) overrides whether the hub model may take over if the worker's model fails. The plan's default applies if not set. Hub rescue is available only in Aggressive Hub mode, even when the recovery scope allows it.
- `Review` (optional, `off` or `auto`) overrides whether a second opinion reads the step's changes before it is accepted. The plan's default applies if not set.
- `Check` is the command the fleet runs to decide whether the step worked. Name the files a step creates in `Files`.
- `Depends` (optional) lists the numbers of earlier steps this one needs finished first (`- Depends: 1, 3`). Without it a step needs the one before it, and the last step always needs all of them. Use it for steps that really are independent, so that one that gets stuck holds back only what needs it.
- Other `##` sections after the steps (notes, an appendix) are ignored.

When your message names a file in this format, the fleet checks it first and tells the planning model to hand it over straight away, rather than reading around the project. Whatever the planning model then proposes in answer to that message, the steps come from the file, even if the model proposes a plan of its own. If the planning model retypes a plan file it read, or one named earlier in the chat, the fleet notices (the same number of steps) and takes the steps from the file too.

### Tests first

Tests-first planning has the planning model write tests before the code that must pass them, and the fleet then freezes those tests so the implementation cannot change them to pass. It is off by default: set `FLEET_PLAN_TEST_FIRST=on` (read once at startup) to turn it on. Ordinary steps keep their usual rules. For the short version, see [Tests-first plans](#tests-first-plans).

#### The shape of a tests-first plan

For each new behaviour, the plan uses:

1. An ordinary skeleton step if the code does not exist yet: names and signatures with bodies that throw "not implemented", checked by a build or syntax check.
2. A step with `kind: "tests"`, only test files, and a check that runs just those tests. These tests must fail until the behaviour exists.
3. An ordinary implementation step whose check runs those tests.

A skeleton step is known by its shape: its text says "skeleton" and "not implemented", and its check is a build or syntax check. When one is followed by a tests step and its build passes, the runner reads its code files (the files it lists and the files it changed, not tests, type declarations or dependency folders). If none of them holds a body that throws "not implemented" (`NotImplementedException`, `NotImplementedError`, `Error("not implemented")`, Rust's `todo!()` or `unimplemented!()`), the skeleton already does the work and the tests step after it could not fail on the missing behaviour. The worker then gets one more round in the same conversation to put the throws back, once per attempt and not charged to the repair ladder. The run log shows a `skeleton-bodies` event. If the bodies still do the work after that round, the step is accepted anyway with a `skeleton-bodies-accepted` event and a note in its step-done line, so this rule never climbs the ladder or parks the step. The tests step itself is not refused for it: when most of its tests already pass after a skeleton, the `test-first` event only carries a warning, because a tests step cannot change the skeleton.

The last step always runs the whole project's checks and is never a tests step. These shape rules apply to plans the planning model proposes. Plans submitted through the API or a plan file keep their supplied shape. The API can carry `kind` on a step, and the plan card labels tests steps with a small **tests** tag.

A tests step's writer is set by `plan.testWriterNode` (Settings, Run limits tab): automatic (the default when it is unset), the step's own model, or a named node. Its files and checks stay in its worker workspace whoever writes. Automatic uses the fallback node. If recovery scope or Conservative mode excludes the hub, a non-hub heavy-tier node writes the tests instead. When the fleet has no such node, the step's own model writes them, as it would any other step. The attempt's run-log line says which writer was used and whether that came from the setting or the default. A tests step has the same local project tools as an ordinary step and is told to write only tests.

#### When a tests step is accepted

The runner accepts a tests step only when all of these hold:

- its check exits unsuccessfully;
- readable output shows at least one executed test and one named failing test (a test file that fails to load is not a named test);
- every changed file since the step started is a test path.

Sent back for repair: passing tests, a step that wrote no file, no tests, import failures, build or syntax errors, unreadable results and implementation edits. A failing assertion whose message quotes an error (a parse error from a corrupt file, for example) is a failing test, not a build error. Only errors outside the failing tests' own detail lines, and files that did not load, are read as build or syntax errors. Unknown changes, including files too large for the change snapshot, are also refused. Interrupted tests steps wait for review because the original change snapshot is no longer available.

A tests step is only as good as its check command. A check that runs more than the new tests, such as the whole suite, can be satisfied by an unrelated failing test even when the new tests pass. So the planning model is told to run just those tests.

Tests steps skip check auditing, check healing, comparison against old code and second opinion. Groups containing them run in order so another step cannot contaminate their change baseline. The run log records each acceptance decision as a `test-first` event with its outcome and counts. Accepted tests are frozen for the rest of the plan, as described next.

The test counts are read from the standard test summaries of `dotnet test` and Node's test runner, and from the final summaries of pytest, jest and vitest. An unsupported output format is refused (Go's `go test` is not read yet).

#### Freezing accepted tests

When a tests step is accepted, the test files it changed are recorded with their SHA-256 hashes, together with that step's check command. From then on, in every later step:

- The file tools refuse to write, edit, move or delete those files, and the refusal says to change the code, not the test. This holds on the worker, and on the hub when the step runs there (a plan run on the hub alone, or a step the hub takes over after its worker failed).
- Before each check, the runner compares the frozen files in the worker workspace (or in the project folder, for a step that runs on the hub) with the accepted hashes. It puts back any file that a command changed or deleted. The model is told in its next round which files were put back, and the run log records one `frozen-tests` event per round that froze or restored something.
- The sync from the worker to the hub copy never carries a frozen file, so the hub copy stays the accepted one. When a plan is staged again, a frozen file whose hub copy differs from the accepted hash is put back from the stored copy first, even when no sync record exists.

More about freezing:

- The accepted bytes are kept in the plan's storage: a folder next to the plan file, named after the plan id with the suffix `.frozen`, holding one file per accepted content, named by its SHA-256. A stored copy is trusted only while its bytes still hash to its name. A plan frozen before this was added has no stored copy. The worker restore then checks the hub copy against the hash as before, and on the hub a changed frozen file fails the round, because nothing is left to put back.
- Commands run on the hub (run_command, run_git_command) cannot be refused. A change they make to a frozen file is detected and put back before the check and before the implementation step's frozen run.
- A move or a delete of a folder that holds a frozen file is refused, on the worker and on the hub. So is a move whose destination is a folder that holds one (the move would replace that file). Other moves and deletes are unaffected.
- On a Windows worker or hub a name that Windows reads as a frozen file (a trailing dot, or a stream name such as `::$DATA`) is refused too. So is a path in the short (8.3) form while tests are frozen, because that form cannot be matched by name.

#### The implementation rule

The first ordinary step after a tests step that names a non-test code file is that set's implementation step. After its own check passes, the frozen command runs in the worker workspace. The step is accepted only when that command finds tests and exits successfully. Otherwise the step is sent back with the output and the message that the fixed tests still fail, or did not run. Other steps keep only their own checks.

- With the setting off, nothing is frozen and no frozen command runs.
- When several tests steps name the same implementation step, every one of their commands must pass. A command that appears more than once runs once.
- A step that runs without a worker workspace, such as a plan run on the hub alone or a step handed to the hub after its worker could not finish it, gets the same refusal, restore and frozen run in the project folder.

#### Disputing a frozen test

A frozen test can be wrong: a test that builds the wrong value, for example. With `FLEET_PLAN_TEST_FIRST=on`, the model carrying out an ordinary step can say so with the `dispute_test` tool. It names the test, the specific assertion or value that is wrong, and what the task says instead. The tool is offered only on ordinary steps while frozen tests exist. A refused file write says to call `dispute_test` rather than to say so in the reply.

Fleet does not change a frozen test on a model's word. The dispute is written to the run log as a `test-disputed` event with the tests it names and its reason. The test stays as it is, and the repair ladder goes on as usual.

If the step still fails after a dispute, and every failing name is a test in a frozen file, it is parked with cause `test-suspect` and the note "The model says the fixed test <names> is wrong, and the fixed tests still fail: look at the test." A build or compiler error never makes a test suspect, and neither does a failure in a test the step added itself. A failing line names a frozen test only when the test's name ends it (a parameter list or a duration after the name is allowed), so a longer name that starts with a frozen name is not that test. That cause is retried automatically, as `check-kept-failing` is.

#### Requirements and coverage

The planning model also lists the requirements the task states in `requirements`: one per must or should clause, named edge case or example, each written so a test can check it. The fleet numbers the list itself (R1, R2, ...). Any ids it sends are ignored. Plans from a plan file or the API carry no list. The plan is refused without a list when:

- its goal runs to two or more sentences, or is over 160 characters;
- a requirement is blank or repeated (repeats are compared without case, spacing or punctuation);
- the list holds more than 40 requirements;
- a requirement is longer than 200 characters.

The tests step is told the list and asked to start each test's name with the ids of the requirements it covers, for example `test("R3 R4: rejects leading zeros", ...)`, or a C# method named `R3_R4_rejects_leading_zeros`. When the last tests step is accepted, every requirement must be covered by at least one test name across the test files of all the plan's tests steps. The fleet reads those files from the hub checkout, where a worker's edits are synced before the check is decided. A requirement with no covering name refuses the step with the requirement's text in the feedback (outcome `uncovered` in the `test-first` event). Earlier tests steps are not held to the full list. The names that cover each requirement are stored on the plan and shown on the plan card, and the exported plan file lists them.

Coverage shows that a test is named after a requirement, not that the test really checks it. That judgement stays with the fail-first run and the implementation steps.

How test names are read:

- An id counts only in a name the fleet reads as a test name: JavaScript and TypeScript `test`, `it` and `describe` strings, C# methods and `DisplayName` strings, Python `def test_`, Go `func Test`. A comment never counts.
- Ids match as whole tokens (R3 is not R30).
- A file whose names cannot be read at all is searched as plain text, comments included, and the record says so. A file whose only tests are skipped is not searched as text.
- A skipped test (JavaScript `skip` or `todo`, a C# `Skip` or `Ignore` attribute, a Python skip decorator) is read but covers nothing.
- In C# only a method with a test attribute (Fact, Theory, Test, TestMethod, TestCase) counts, so a helper method named after an id does not. A file with no such attribute at all is read as before.
- In Python a docstring is not read as code.
- A Go test counts when its name starts with `Test` and the id follows it, as in `TestR3_rejects_zero`.

### Why the checks matter

A step's check is the only thing that turns "the model says it is done" into "it is done", so a weak check hides problems until a later step fails. This part lists the rules the fleet enforces around checks. The planning model is told to write checks that exercise behavior and finish by themselves (never a server or a watcher). If you see a plan with `echo done` as a check, reject it and ask for real ones.

#### Files a step must create

Each step's check is run by the fleet, and one more rule is enforced by code: if a step names a file that did not exist when it started, that file must exist when it finishes, even if the check passes. (`node --test` exits successfully when there are no tests at all, so a model that never wrote the test file would otherwise be waved through.) A step may name a pattern, such as `test/*.test.ts` (`*` stays inside one folder, `**` crosses folders). It counts once any file matches it.

#### Checks must finish by themselves

A plan whose check starts a server or a watcher (`npm run dev`, `npm start`, `vite`, `nodemon`, anything with `--watch`; an npm script is looked up in `package.json`) is not saved. The planning model is told to check the step with its tests or the build instead. A plan saved before that rule stops at such a step before spending any attempt on it, and says why. Skip the step from the live view and start the server yourself.

#### Scratch files

The runner notices **scratch files**: files a step created that no step of the plan names (a model that writes `test-x.js` next to the real test, which `node --test` then runs). A failing step is told about them so it can clean up, and the run log notes them when a step is done.

After a step's check, and after a worker's own test run, the fleet removes the new untracked files that run left in the project folder, of any type, and the run log lists them. It never removes:

- a file git tracks, or a file that was already untracked before the run;
- a file a step of the plan lists (as a file, a folder or a pattern);
- anything in a folder git ignores or in a dependency or version-control folder;
- the fleet's own files.

If git cannot list the files, a file would be outside the project folder, or the run left more than 500 new files, nothing is removed and the files are only reported. When a step passes, files that are certainly scratch are removed in the same way. These are files under a `tmp` or `temp` folder, files named like `debug.*` or `test3.json`, and data files such as `.json` or `.csv` with a generated id in the name, like `alerts-<guid>.json`.

#### The step's starting state

The files a step created are counted from the step's starting state: what the project held, and which files the step had to create. The state is taken once, before the step's first model call, and kept until the step is done, so a retry, a re-approval or a restart counts from the same state. When the project changed while the step was stopped (parked, blocked, or the backend was shut down), the state is taken again. Files you added or edited in that time are not charged to the step, while the files the step had to create stay required. A change made while the step was not marked as stopped, after a crash for example, still counts as the step's.

The run log shows `step-baseline-taken` when the state is first recorded, `step-baseline-retaken` when it is taken again (with the reason), and `step-baseline-unsaved` when it could not be saved and is kept only until the backend restarts.

### How much a model sees

This part explains how big a window each request asks Ollama for, and what the fleet does when a long step outgrows it.

Each request tells Ollama how much of the conversation the model should see (its context size). A chat request asks for enough for that request, in a few fixed sizes from 8K tokens up. Every call of a plan step asks for the machine's full size from the first call, so the size never changes inside a step: a change makes Ollama reload the model and read the whole prompt again. The size is at most 32K unless a machine sets its own `contextLength` ([configuration.md](configuration.md#nodes)), and never more than the model supports. For the same reason the tools a step's model is offered stay the same for the whole step. The web tools are never among them. Ollama's own default is 4K, which is less than the fleet's instructions and tools on their own. Before the fleet set the size, Ollama quietly dropped the start of every request and a step's model could lose its task. A larger context takes more graphics memory: a model that no longer fits runs partly on the processor and becomes much slower. On a machine with a small card, lower its `contextLength` or give it a smaller model.

#### Long steps

A long step keeps growing: every tool call and its output stays in the conversation. When it would outgrow the most a machine may use, the fleet shortens the oldest tool outputs and the file contents of old calls. It keeps the instructions, the task and the latest turns whole. Left to Ollama, the start of the conversation (the task) would go first. When the latest turns alone are too big (a whole file written and read back), those are shortened too, except the last call and its result. The size is estimated at 2.5 characters per token, the worst case measured on fleet traffic (tool calls full of paths and JSON). Ollama reports the real size of each prompt. When one turns out to have filled its window, the log says so, the request is asked again with a bigger window, and that machine's later requests are sized larger.

### What to expect from small local models

Small local models make more mistakes than large ones, and the plan machinery is built around that.

They are noisy. Expect a step to need a repair round or two, an occasional climb to the hub, occasionally a plan that needs a second proposal, and now and then a step that blocks. That is what the repair rounds and the checks are for. A block is a good outcome compared with a confident wrong answer. The strongest machine plans. Ordinary steps start on the machine assigned to their tier, and retries keep that task tier. From Live, choose another ready machine for an awaiting, ready, or failed step. Running and dependency-waiting steps cannot be moved. Planning on a large model can take a few minutes, especially if the model does not fit in graphics memory. A worker model that describes what it would do ("I'll read the file...") instead of calling its tools is a sign it is too small for tool use. Give that machine a model that handles tool calls well (see [Choosing models](adding-machines.md#choosing-models)).

### Diagrams on a plan card

A plan can include a diagram (a Mermaid flowchart, sequence or class diagram) for changes that affect how several parts fit together. The strongest model writes it, and the backend checks it with the real Mermaid parser before saving. If the diagram is broken, the model is told to fix it. After one more failure the plan is saved without it and says so. Small tasks do not need one. In normal chat, fenced Mermaid diagrams can be rendered inline from the answer. The `validate_diagram` tool checks Mermaid source independently. It returns the safely corrected source plus whether it parsed, failed validation, or could not be checked because the web app was unavailable.

### What plan mode does not do

- One plan runs at a time. Approving another queues it.
- Steps run one at a time, including the steps of a parallel group, because each step's changes sync back before the next one starts.
- Plan mode covers work the assistant does through its tools. It does not review changes made by other means.
- There is no approval per step once a plan is approved. Approval is the gate, so read the plan.

Next: [Configuration](configuration.md) for the run limits and environment variables, or [Troubleshooting](troubleshooting.md) when a run does not behave.
