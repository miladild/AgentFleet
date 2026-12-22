# Reading a plan run

> **At a glance**
> - **What this page is for:** how to read the live view of a plan run, line by line, and what to do when a step is parked.
> - **Who needs it:** anyone who approved a plan and wants to know what it did.
> - **Time:** about 10 minutes.
> - **You need first:** a plan that is running or has finished. See [Plan mode](planning.md). Words such as [step](glossary.md#step), [check](glossary.md#check), [round](glossary.md#round) and [park](glossary.md#park) are in the [glossary](glossary.md).

The example is a plan called "Price alerts on the board". It adds price alerts to a small web project. The screenshots come from real runs of this plan on one worker. Machine names are the generic `hub`, `worker-1` and `worker-2`.

Open the live view at `http://localhost:3000/live`. See [Open the live view](planning.md#open-the-live-view).

## The whole page

![A finished plan in the live view: a top bar with eight numbered stages, the pipeline of eight passed steps, the machines panel with all machines idle, the plan goal, and the journal ending with plan done](images/plan-finished.png)

*A finished plan. Top bar, pipeline, machines panel, plan goal and journal.*

The page has four parts:

1. The **top bar**: the state of the whole plan.
2. The **pipeline**: one card per step.
3. The **machines** panel: what each machine does now.
4. The **journal**: every event, newest at the bottom.

## How to read the top bar

Read it from left to right.

| Part | Example | What it means |
|---|---|---|
| Numbered squares | `1 2 3 4 5 6 7 8` | One square per stage. A stage is a group of steps that can start at the same time. Green is done, amber is parked, light blue is running, grey is waiting. Hover a square to see its steps. |
| Title | Price alerts on the board | The plan's title. |
| Status | `DONE`, `RUNNING`, `BLOCKED` | How the plan stands. `BLOCKED` means nothing more can run. |
| `8/8` | `8/8` | Steps done out of all steps. |
| Pause mark and number | `1` | Shown only when steps are parked. It is the number of parked steps. |
| Stopwatch | `1:19:13` | Time since you approved the plan. It stops when the plan ends. |
| Clock | `19:37` | The current time. |
| Machine names | `hub`, `worker-1` | One dot per machine. A filled circle means busy. Grey means not ready. |
| `stop` | | Shown while the plan runs. It halts the plan. |

You should see: for a finished plan, `DONE`, all squares green and the stopwatch frozen.

## How to read the pipeline row

The pipeline shows the steps from left to right, in order. A line joins a step to the step it waits for.

![The pipeline row of a plan with ten steps: every card shows a number, a tier, a title, a machine chip and a line that says passed its check. Steps 6 and 7 also show a repair rung and round](images/plan-pipeline.png)

*The pipeline of a plan with ten steps. Each card is one step.*

Each card has the same parts:

- `#6` is the step number.
- `standard` is the tier: the kind of machine the step asked for.
- The title says what the step does.
- The dark chip, `worker-1`, is the machine that did the work.
- The last line is the outcome.

Read the last line like this:

| Last line | What it means |
|---|---|
| `passed its check` | The check passed on the first round. |
| `pa… ↻ rung 1 · round 3` | The step passed, but only after it needed repair. It passed in round 3 on rung 1 of the [repair ladder](glossary.md#repair-ladder). |
| `↻ rung 1 · round 2` | The check failed once. The second round passed. |
| `passed … after it was retried` | An automatic retry was used. |
| `waiting on #2` | The step waits for step 2. |
| `check: node --test …` | The step has not started. This is its check. |

In this example, steps 1 to 5 and 8 to 10 passed on the first round. Steps 6 and 7 needed more rounds on rung 1. That is normal for small models. A check that fails once and then passes shows that the check works.

Click a card to see the step's instructions, its check and the output of its last check. Step 10 is the final validation: the whole-project check.

## How to read the machines panel

The panel lists every machine, what it works on and whether it is busy.

![The live view of a plan in progress: eight of ten steps done, and the machines panel shows worker-1 busy with step 9 while the other machines are idle](images/plan-running.png)

*A plan in progress. Step 9 is running, and `worker-1` is busy.*

- `idle` means the machine has no work.
- `#9 model: Health endpoint repor…` means the machine runs step 9, and a model call is open.
- `turned off by setting` means the vision machine is switched off in its setting. It is not an error.
- The line above the list, for example `1 busy`, counts busy machines.

You should see: while a plan runs, one machine busy at a time. Steps run one after another. See [What plan mode does not do](plan-runs-reference.md#what-plan-mode-does-not-do).

## How to read the journal

The journal is the event log of the plan. Each line has four columns: the time, who wrote it (a machine name or `fleet`), the step number, and the message.

![The end of the journal of a finished plan: model timings, workspace synced, final validation started, round 1 passed, check passed, step done, plan done and files changed](images/plan-journal.png)

*The last lines of a finished plan, for step 10.*

Here is each line from the top. The times are an example.

| Line | What it means |
|---|---|
| `model timings` | How long the model took: tokens read and written, and tokens per second. Use it to see whether a machine is slow. On a Junie Local machine it also says how many prompt tokens came from the engine's cache, and its read time is the wait for the first word, which includes a model load and a queue. |
| `workspace synced … before verification` | Fleet copied the worker's changed files to the hub checkout before it ran the check. |
| `final validation started` | Fleet runs the approved whole-project check, here `npm run typecheck && npm test`. |
| `workspace synced … after verification` | The checked changes are now in the hub checkout. |
| `round 1 (rung 1): passed` | Round 1 on rung 1 passed. It also lists the files changed. |
| `check passed` | The check exited successfully. |
| `final validation passed` | The whole-project check passed. |
| `step done` | The step is accepted. The text says what the evidence was: its own check, or an independent review if you turned on the second opinion. |
| `plan done` | Every step passed its check. |
| `files changed` | The files Git sees as changed in your project. Shown when the project is a Git repository. |
| `the plan has stopped changing` | The journal has no more lines to show. |

The tabs above the journal filter it: **all**, one tab per step, and **errors**. Press `#6` to see only step 6.

Other names you will meet are in [Run log events](plan-runs-reference.md#run-log-events). Lines such as `rung changed`, `round rolled back`, `step retried` and `step parked` tell you the repair story of a step.

## How to read the report

The journal is the live view. The report is the saved summary. Open the plan in the **Plans** panel and press **Open the full report**. The report has these parts, in order:

1. The header: status, recovery scope, retries, second opinion and broken checks settings.
2. The time the run started and how long it took.
3. A summary, such as `8 of 10 steps done, 1 parked or stopped`.
4. **Where it stopped** and **What to do next**, only when the plan is blocked.
5. **Files changed (git status)**.
6. **Checks changed by Fleet**, only when Fleet replaced a broken check. See [A broken check is not a failing check](plan-runs-reference.md#a-broken-check-is-not-a-failing-check).
7. **Environment repairs**, only when Fleet installed a dependency the project declares.
8. **Steps**: one line per step. `[x]` is done, `[p]` is parked, `[!]` is failed, `[~]` is running. Each line has the tier, the attempts and the time.
9. **Timeline**: every event, in your local time.

## What to do when a step is parked

A parked step is set aside, with its reason. The steps that do not depend on it keep running. This is the live view of a plan with a parked step.

![A plan blocked by a parked step: a red banner names step 2 and the reason, with the buttons retry step, skip step and go on, and details; the step is dashed and amber and the steps after it say waiting on](images/plan-parked.png)

*A blocked plan. The banner names the parked step and offers three buttons.*

Read the screenshot like this:

- `BLOCKED` in the top bar, and `1/10` steps done. The pause mark shows `1` parked step.
- The banner says which step is parked (`#2 Alert store tests`) and why: it did not pass its check after 6 rounds over 2 attempts, and every rung of the repair ladder had its rounds.
- The pipeline shows step 2 dashed and amber. The steps that need it say `waiting on #2`.
- The last journal lines say `step parked` and `plan blocked`. Your files stay as they are.

Do this:

1. Read the reason in the banner. The report has the last failing check output.
2. Match the cause word to the table in [A step is parked: what to do](planning.md#a-step-is-parked-what-to-do). Fix the cause if you can. For example, install a missing tool on the worker.
3. Press **retry step** for a fresh repair ladder for that step. Or press **skip step and go on** if the work is already in place. A skipped step counts as done without its check.
4. Optional: pick another ready machine in the step panel before you retry.

You should see: the step runs again, and the steps that waited for it start when it passes.

For help on a cause word, see [Troubleshooting: Plan](troubleshooting.md#plan).

## Details

### What the screenshots show

| Image | Plan | State |
|---|---|---|
| `plan-finished.png` | 8 steps | Done in 1 hour 19 minutes |
| `plan-running.png` | 10 steps | Running, step 9 of 10 |
| `plan-parked.png` | 10 steps | Blocked at step 2 |
| `plan-pipeline.png` | 10 steps | Done, steps 6 and 7 needed repair |
| `plan-journal.png` | 10 steps | The last lines of a finished run |

They are different runs of the same example plan, so step numbers differ between them.

### How often the page updates

The live view asks the backend for news every two seconds while the plan runs, and every fifteen seconds after it stops. It stops asking while the browser tab is hidden. See [What the live view shows](planning.md#what-the-live-view-shows).

Next: [Write plan requests that work](writing-plan-requests.md), or [Troubleshooting](troubleshooting.md#plan) when a step is parked.
