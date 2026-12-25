# Plan mode: plan first, then act

> **At a glance**
>
> - **What this page is for:** how to ask for a plan, approve it, follow the run, and fix a step that is stuck.
> - **Who needs it:** anyone who wants the fleet to do larger work in the background, for example overnight.
> - **Time:** this page takes about 10 minutes to read. The rules behind a run are on three other pages, listed at the bottom: read them only when you need them.
> - **You need first:** a working fleet with at least one worker that has a [worker workspace](configuration.md#worker-workspace). See [Getting started](getting-started.md). Terms such as [hub](glossary.md), [worker](glossary.md), [step](glossary.md) and [park](glossary.md) are explained in the [glossary](glossary.md).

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
6. After each step the fleet runs the check. If the check fails, the step is repaired in several rounds, climbing the [repair ladder](plan-runs-reference.md#the-repair-ladder).
7. If a step cannot be finished, it is **parked**. Only the steps that depend on it wait. You decide later: retry or skip.
8. When the plan ends, you read the run log and the report. Closing the browser does not stop the plan.

## Read this first

These four things matter most. Read them before your first run.

1. **Modes.** The fleet has a [Hub mode](adding-machines.md#hub-mode): *Conservative* (the default) or *Aggressive*. In Conservative mode the workers do the work, and the hub's own model gets [one last try](plan-runs-reference.md#the-hubs-last-try) at a step the workers could not finish. In Aggressive mode the hub model takes over a failing step much earlier.
2. **Run limits.** Every plan has limits: 8 hours for the whole run, 4 hours of working time per step, 3 rounds on each [rung](glossary.md#rung) of the repair ladder, and more. They are set in the **Run limits** tab of the Config panel. See [Change the limits](#change-the-limits).
3. **What parked means.** A parked step is set aside with a reason. The rest of the plan goes on with every step that does not depend on it. Nothing is deleted and nothing is overwritten. See [A step is parked: what to do](#a-step-is-parked-what-to-do).
4. **Where to look when it stops.** Open the plan in the **Plans** panel, expand **Run log**, and press **Open the full report**. See [Where to look when a plan stops](#where-to-look-when-a-plan-stops).

Also: tests-first planning is off by default (see [Tests-first plans](tests-first.md)). Put the project under Git before you leave a plan to run. Several protections work only in a Git project (see [Files the runner protects](plan-runs-reference.md#files-the-runner-protects)).

## Create a plan

1. **Turn plan mode on.** Use the **Plan mode** switch in the web UI, at the message box or in the status line, depending on the layout. The backend stores the setting, so the web UI and `@fleet` in VS Code both follow it. In VS Code you can instead start the request with **`@fleet /plan`**. Plan mode then applies to that chat only, and stays on for its follow-ups, whatever the switch says.
2. **Ask for the change** in plain words, with the project folder. Example: `In C:\src\shop, add rate limiting to the login endpoint.`
3. **Wait while the assistant explores.** The strongest machine reads your code with read-only tools: read, list, find, search, web search. It cannot write files or run commands at this stage. Code enforces this: write tools are not offered, a call to one is turned into an explanation, and the execution layer refuses it as well.
4. **Read the plan card.** The assistant calls `propose_plan`. You should see a card with the goal, assumptions, risks, an optional [diagram](plan-runs-reference.md#diagrams-on-a-plan-card) and numbered steps. Each step names the files it touches. Each step has a **check** (a command that must succeed, such as `dotnet build` or `npm test`) and a [tier](glossary.md#tier) (which kind of machine should do it). The plan is saved as a file.

![A plan card: the goal, the assumptions and the numbered steps with their checks. This one waits for approval: the Approve and run button is at the bottom](images/plan-new.png)

*A plan card, scrolled to the bottom. A plan waiting for approval shows an Approve and run button. Read each step's check before you approve.*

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

- **From a plan file.** See [A plan file](plan-files.md#a-plan-file).
- **With GitHub Copilot in VS Code.** See [A plan made with GitHub Copilot](plan-files.md#a-plan-made-with-github-copilot).

## Approve and run

1. **Decide.** Press **Approve and run**, press **Reject**, or reply in the chat with what to change. The assistant then proposes a revised plan. Typing `approve` also works. (`approve the idea but change step 3` counts as feedback, not approval.)
2. **Review the settings on the card** before you approve:

   | Setting | What it decides |
   |---|---|
   | **Recovery** | Whether the hub model may take over a step when its worker cannot get a failing check to pass (see [the repair ladder](plan-runs-reference.md#the-repair-ladder)). Hub rescue is allowed by default. How much the hub helps depends on the [Hub mode](adding-machines.md#hub-mode): in *Aggressive* mode it takes over early, and in the default *Conservative* mode it gets [one last try](plan-runs-reference.md#the-hubs-last-try) after the workers have used up theirs. **Worker only** keeps every model call on the step's workers in either mode. Existing plans keep their saved recovery scope. |
   | **Broken checks** | What happens when a step's check is itself broken rather than failing (see [broken checks](plan-runs-reference.md#a-broken-check-is-not-a-failing-check)): **Fix automatically** (the default) or **Ask me first**. |
   | **Second opinion** | Whether a model that did not write the code reads each step's changed files against the step's text and answers pass or fail before the step is accepted: **Off** (the default) or **A second model reads each step**. See [The second opinion](plan-runs-reference.md#the-second-opinion). |
   | **Restart** (per step) | Whether the step may resume by itself after a backend restart. Steps not marked restart-safe stop for review if interrupted. |
   | **Parked steps** | How many automatic retries a parked step gets (0 to 5, default 2). See [Automatic retries](plan-runs-reference.md#automatic-retries). |
   | **Save a Markdown copy** | Web UI only, off by default: writes the plan into the project folder shown on the card. |

3. **Optional: override a setting for one step.** Any step can override the plan's Recovery, Parked steps or Second opinion setting for itself only. Use this to keep a sensitive step on its worker only (Rescue: worker-only), to wait for you rather than retry (Parked steps: 0), or to skip a trivial step's review (Review: off). The step's own setting is shown on its row in the plan card.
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

*A plan at step 9 of 10. The pipeline at the top shows the passed steps, some with the repair rung and round they needed (`rung 1 · round 2`). On the right, worker-1 is busy with step 9. The log at the bottom shows its latest model and tool calls.*

### What the live view shows

- **Planning.** While the strongest machine works out a plan, the page shows it at the centre of a map. Every file, folder and search it goes through lands around it, the latest one lit. Under the map you see what it last said and how long it has been thinking. Once it proposes the plan, the page shows the plan. When it answers in the chat without a plan (it had a question, or the request was not for one), the page says so and shows the answer.
- **Pipeline.** The steps run from left to right in stages, by how far they are from the start of the plan. Steps that do not depend on each other stand side by side (top to bottom in a narrow pane). A line joins a step to what it waits for. A running step glows. It labels the model machine separately from its worker workspace, alongside its latest tool call. Data flows along the edges into it. A step that needed repair shows where it is on the repair ladder (`↻ rung 2 · round 2`) and keeps its requested tier visible. The machine chip and run log show the machine chosen and the machine that really answered, including an automatic climb to the hub. Hover a step for its latest lines. Click it for its instructions, its check, its next-attempt machine selector and the output of its last check.
- **What needs you.** A plan waiting for approval has **approve and run** and **reject** at the top. A blocked plan says at which step, after how many rounds and on which machines, and why in plain words (the check's failing line, a check that never finishes, a file that was never created). It offers **retry** (a fresh repair ladder for that step), **skip the step and go on** (it counts as done without its check) and **details**. A stopped plan offers **resume**.
- **Machines.** Each machine, what it is working on, and its tool calls over the last two minutes.
- **Log.** Everything the machines do, as a terminal: model calls, tool calls and results, what the model said, and the runner's own events with the attempt, rung and round. Filter it by step, or to errors only.

The page asks the web server for news every two seconds while the plan runs (every fifteen once it has stopped), and not at all while the tab is hidden. Each answer carries only what is new, cut down to a line per event. Animations move only what the graphics card can move cheaply, pause in a hidden tab, and stop for anyone whose system asks for less motion.

### Move a step to another machine

In **Live**, select a step that is ready (everything it waits for is done), failed or parked, and pin a configured text machine for its next attempt. That choice takes precedence over automatic rerouting. Before you approve, you can do this for any step. A running step, or a step still waiting for an earlier step, cannot be moved. Clear the selection to restore automatic tier routing.

### Where to look when a plan stops

Every plan keeps a **run log**. It records:

- when the run started;
- each round with its rung, the tier and the machine that answered;
- what the model said it did;
- whether the check passed (and, when it failed, the real output);
- every climb up the repair ladder with its reason, timeouts, and how the run ended.

To read it:

1. Open the **Plans** panel and open the plan.

   ![The Plans panel: a list of plans, each with a status dot, its title, how many steps are done and when it ran, and a Live button](images/plan-list.png)

   *The Plans panel lists every plan, newest first.*

2. Expand **Run log**.
3. Press **Open the full report** for a readable page.

The report shows how the run ended, where it stopped and why, the files git says changed (when the project is a git repository), per-step attempts, repair rounds and timings, and the timeline in your local time. In VS Code, **Show status** opens the same report. The report is also saved next to the plan as `<id>.report.md` and served at `/api/plans/<id>/report`. The log is trimmed to about 400 lines. It keeps the first line and everything about steps that are not done yet, and drops the oldest lines of finished steps first. It never grows past 2000 lines. Long outputs are cut, so it stays small however long a plan retries.

In VS Code, **`@fleet /status`** shows the current plan's report in the chat, with **Stop it**, or **Approve and resume** for a blocked plan. The **Plans** button in the web UI lists every plan and how far it got.

![A finished plan in the web UI: all steps passed, with the final report link](images/plan-finished.png)

*A finished plan. Every step is done and the report is available.*

### Where plans are stored

Each plan is stored in the backend's `plans` folder as `<id>.json` (status, attempts and notes per step) and `<id>.md` (a readable copy). The backend also serves it at `/api/plans/<id>/markdown`. When approving in the web UI, you can check **Save a Markdown copy** to export an approved snapshot to `<project>/.agent-fleet/plans/<id>.md`.

The folder is created if needed. This is optional and unchecked by default. If the file cannot be written, approval does not start. Approving by typing in chat or from VS Code does not export a copy.

## A step is parked: what to do

A step is **parked** when it cannot be finished. It is set aside with its reason. Only the steps that depend on it wait. The runner goes on with every step that does not.

![A plan with a parked step: the parked step is dashed and amber, the steps waiting for it say waiting on, and a banner offers retry and skip](images/plan-parked.png)

*A parked step in the live view. The banner names each parked step and its reason, with **retry step**, **skip step and go on** and **details**.*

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
| `check` | The check is broken beyond repair (see [broken checks](plan-runs-reference.md#a-broken-check-is-not-a-failing-check)). | Fix the check command, then retry. |
| `environment` | The worker lacks a runtime or tool the project needs. | Install the toolchain on the worker, then retry. |
| `working-time` | The step used its working-time backstop (4 hours by default). | Retry (a fresh clock), or raise `stepMinutes`. |
| `no-change` | The check passed but nothing was changed. | Retry, or skip if the work is already in place. Use a check that fails until the work is done. |
| `review` | The second opinion kept finding problems. | Read the reviewer's problems in the report. |
| `test-suspect` | The model says a frozen test is wrong, and the frozen tests still fail. | Look at the test. See [Disputing a frozen test](tests-first.md#disputing-a-frozen-test). |
| `no-tests-ran` | The check ran no test. | Fix the check so it runs tests. |
| `unknown-failure` | The step keeps failing in a way nobody understands. | Read the report, then retry or skip. |
| `no-model-call` | An attempt ended before any model was called. | Fix the cause named in the run log, then retry. |
| `hub-unavailable` | The workers used up their tries, and the hub was not ready for [its last try](plan-runs-reference.md#the-hubs-last-try). | Retry when the hub is free. |

Waiting for a machine to come back is not parking. See [Leaving it overnight](plan-runs-reference.md#leaving-it-overnight).

The harder stops still end the whole run: the run deadline, and a restart in the middle of a step that is not safe to repeat. When nothing more can run, the plan stops as **Blocked**. The report names the first parked step's reason, the steps that were not run, and what is done. The steps that did finish stay done, and your files stay as they are.

Fleet also tells you once when a step is parked. See [Notifications](plan-runs-reference.md#notifications).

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

The limits and their defaults are in the table under [Time limits](plan-runs-reference.md#time-limits).

## More pages

The rules behind a run are on three other pages. Read them only when you need them.

| Page | What it answers |
|---|---|
| [How a plan run works](plan-runs-reference.md) | The repair ladder, time limits, guards, parked steps, restarts, the run log events and what Fleet never does |
| [Tests-first plans](tests-first.md) | Tests before code: the steps, frozen tests, disputes and coverage |
| [Plan files](plan-files.md) | Write a plan as a Markdown file, or hand over a plan made with GitHub Copilot |

Next: [Configuration](configuration.md) for the run limits and environment variables, or [Troubleshooting](troubleshooting.md) when a run does not behave.
