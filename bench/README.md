# Fleet benchmark

> **At a glance**
> - **What this page is for:** measure whether you can leave the fleet running on a task and trust what comes back.
> - **Who needs it:** people who tune the fleet, compare settings, or test a new model on a worker.
> - **Time:** about 20 to 60 minutes per task run. A comparison of two settings keeps the machines busy for about three hours per arm.
> - **You need first:** a working fleet with ready machines, and PowerShell. The benchmark uses the machines in your fleet configuration, so they are busy while it runs.
>
> Back to the [docs index](../docs/README.md). Words such as [step](../docs/glossary.md#step), [check](../docs/glossary.md#check), [park](../docs/glossary.md#park), [repair ladder](../docs/glossary.md#repair-ladder) and [mode](../docs/glossary.md#hub-mode) are in the [glossary](../docs/glossary.md).

Each task is a small project, a plan for the fleet to carry out, and **hidden acceptance tests that no model ever sees**. A run is judged by those tests, not by the plan saying "done".

## The scripts

| Script | What it does | When to use it | Example |
|---|---|---|---|
| `Test-BenchTasks.ps1` | Proves each task is sound. No model is involved. With `-BaseUrl` it also asks a backend whether it would accept the plan | Before a run, and after you add or change a task | `.\bench\Test-BenchTasks.ps1` |
| `Start-BenchBackend.ps1` | Publishes the current source as a second backend on port 8010 (`-Port` changes it). It uses a copy of your configuration and an empty plans folder, so your own plans are not touched. `-Stop` stops it, and only it: another program on the port is left running | Before `Invoke-Bench.ps1` | `.\bench\Start-BenchBackend.ps1` |
| `Invoke-Bench.ps1` | Runs the tasks as plans on a backend and scores them with the hidden tests | The benchmark itself | `.\bench\Invoke-Bench.ps1 -Repeat 3` |
| `Test-BenchHarness.ps1` | Offline self-test of the bench scripts | After you change the bench scripts | `.\bench\Test-BenchHarness.ps1` |
| `Test-CandidateWrapper.ps1` | Offline self-test of the candidate-model script | After you change `scripts\Test-CandidateModel.ps1` | `.\bench\Test-CandidateWrapper.ps1` |
| `Test-BenchEvidence.ps1` | Offline self-test that the hidden test output is kept as evidence | After you change `Invoke-Hidden` in `Invoke-Bench.ps1` | `.\bench\Test-BenchEvidence.ps1` |
| `BenchSettings.ps1` | Shared settings helpers. Not run directly | Never directly | - |
| `..\scripts\Test-CandidateModel.ps1` | Runs the tasks with one model on one worker, without changing your fleet | To try a model. See [Trying a candidate model](#trying-a-candidate-model) | `.\scripts\Test-CandidateModel.ps1 -Node worker-1 -Model llama3.2:3b -WhatIf` |

The three offline self-tests need no model and no backend, and start nothing. Each prints PASS lines and stops with an error at the first failed check.

## How to run the benchmark

1. Check that every task is sound. No model is involved.

   ```powershell
   .\bench\Test-BenchTasks.ps1
   ```

   You should see: each task reported as sound (see [A task](#a-task)).

2. Start a second backend on port 8010 with a copy of your configuration.

   ```powershell
   .\bench\Start-BenchBackend.ps1
   ```

   You should see: the backend answering on `/health`.

3. Run every task three times. This takes about 20 to 60 minutes per run.

   ```powershell
   .\bench\Invoke-Bench.ps1 -Repeat 3
   ```

   You should see: a progress line per run, then a summary.

4. Stop the second backend.

   ```powershell
   .\bench\Start-BenchBackend.ps1 -Stop
   ```

5. Open the results under `bench\results\<time>`:
   - `results.jsonl` and `results.json`: one row per run.
   - `summary.md`: the summary and the [gate](#what-the-summary-checks-the-gate).
   - `run.json`: describes the batch. See [Importing results](#importing-results).

### Options of `Invoke-Bench.ps1`

| Option | Meaning |
|---|---|
| `-Tasks early-close,slugify` | Run only these tasks. Default: all |
| `-Repeat <n>` | Run each task n times. Default 1 |
| `-WorkerOnly` | Never use the hub |
| `-Review off` | No second opinion. Default `auto` |
| `-AutoRetries 0` | No automatic retries of parked steps. The [repair ladder](../docs/glossary.md#repair-ladder) still runs its rounds and conversations |
| `-Tier light` | Send every step at that tier. Values: `as-written` (default), `light`, `standard`, `heavy` |
| `-TimeoutMinutes <n>` | Deadline per task. Default 120 |
| `-NoProgressMinutes <n>` | Stop a row when no round or check has finished for n minutes. Default 0, which leaves this stop off |
| `-MaxHours <n>` | Stop the batch from starting new runs after n hours of awake time. Default 4 |
| `-BaseUrl <url>` | The backend to use. Default `http://localhost:8010` |
| `-OutDir <path>` | Where the results go |
| `-Arm <label>` | A label for one side of a comparison. See [Comparing a setting](#comparing-a-setting) |

The eight algorithm tasks are written at the `standard` tier. Two small repairs to existing code, `light-display-label` and `light-request-options`, are written at the `light` tier. Each changes one helper plus its tests.

### How to measure the light-tier repairs on their own

Use this when you calibrate the light tier.

```powershell
.\bench\Invoke-Bench.ps1 -Tasks light-display-label,light-request-options -WorkerOnly -AutoRetries 0 -Repeat 3
```

### How to measure the workers alone

Use this so that the hub's large model is never loaded. It fills the hub machine's graphics memory and slows it.

1. Start the backend with `-NoHubModel`.
2. Run with `-WorkerOnly`.

```powershell
.\bench\Start-BenchBackend.ps1 -NoHubModel
.\bench\Invoke-Bench.ps1 -WorkerOnly -Tier standard -AutoRetries 0   # the standard-tier worker; -Tier light for the light-tier worker
```

What this does:

- `-NoHubModel` points the copied configuration's hub node at a closed local port. A plan that tries to use the hub fails at once instead of loading it.
- The backend's `/health` then says `unhealthy` (503) because of the hub node. The workers are listed as ready.
- With `-WorkerOnly`, the second opinion comes from the other worker. Run one machine's batch at a time. Leave the other machine alone while it runs.

### Rules for fair comparisons

- Use the same explicit task list and settings for before and after comparisons.
- A partial run does not give a completion rate for tasks it never reached.
- Forcing standard tasks to `light` measures a harder workload than these small repairs.

## Comparing a setting

Two arms of the same tasks differ in one backend setting. `Start-BenchBackend.ps1` gives the setting to the side backend when it starts. Each batch records it, so the arms can be told apart afterwards.

Only these settings are accepted:

- `FLEET_PLAN_TEST_FIRST`: `off` or `on`
- `FLEET_PLAN_FAIL_FIRST`: `off`, `warn` or `enforce`

A value the launching shell already holds for either name is not passed on. A name that is not given is removed from the backend's environment while it starts. The shell gets its own value back afterwards.

### How to compare test-first off against on

1. Start arm 1 with the setting off, on the original tasks.

   ```powershell
   .\bench\Start-BenchBackend.ps1 -Setting FLEET_PLAN_TEST_FIRST=off
   .\bench\Invoke-Bench.ps1 -Tasks lru-cache,slugify,semver-compare -Repeat 3 -Arm test-first-off
   ```

2. When arm 1 has finished, start arm 2 with the setting on, on the test-first copies of the same tasks.

   ```powershell
   .\bench\Start-BenchBackend.ps1 -Setting FLEET_PLAN_TEST_FIRST=on
   .\bench\Invoke-Bench.ps1 -Tasks lru-cache-tf,slugify-tf,semver-compare-tf -Repeat 3 -Arm test-first-on
   ```

The test-first copies (`lru-cache-tf`, `slugify-tf`, `semver-compare-tf`) start with a tests step. That step runs only when `FLEET_PLAN_TEST_FIRST` is on. With the setting off it can never pass. Run these tasks only in the "on" arm. See [frozen tests](../docs/glossary.md#frozen-tests).

### How to compare fail-first off against enforce

Use the same tasks in both arms.

```powershell
.\bench\Start-BenchBackend.ps1 -Setting FLEET_PLAN_FAIL_FIRST=off
.\bench\Invoke-Bench.ps1 -Tasks lru-cache,slugify,semver-compare -Repeat 3 -Arm fail-first-off

.\bench\Start-BenchBackend.ps1 -Setting FLEET_PLAN_FAIL_FIRST=enforce
.\bench\Invoke-Bench.ps1 -Tasks lru-cache,slugify,semver-compare -Repeat 3 -Arm fail-first-enforce
```

### What to keep equal between the arms

- the machines and models (the same fleet configuration)
- the tasks
- `-Repeat`
- the other options: `-Tier`, `-Review`, `-AutoRetries`, `-TimeoutMinutes`

For a worker-only comparison, start both arms with `-NoHubModel` and run both with `-WorkerOnly`, as described above.

### Where the arm is recorded

- `run.json` in the batch folder holds `arm` (the `-Arm` label, or null) and `settings` (what the backend was started with, or null when that is unknown).
- The settings come from `backend.settings.json` in the work folder. It records the port the backend started on and when it started.
- A batch uses that file only when its port is the one in `-BaseUrl`. Otherwise it warns and records `settings` as null.
- `-Stop` removes the file, because the backend it describes is gone.
- `summary.md` has a "Settings" line near the top.
- The rows in `results.jsonl` do not carry the arm, and the fleet's import does not store it. Keep each arm's batch folder and import them one at a time.

### Time and machine use

Each arm keeps the machines busy for about three hours. Run only one arm at a time on a machine. Two arms on the same machine share its model and distort both. Starting an arm stops the backend of the previous one and replaces its settings file.

## Trying a candidate model

`scripts\Test-CandidateModel.ps1` runs the benchmark tasks with one model on one worker, without changing your fleet.

1. Preview first. This lists the steps and the one configuration change, and starts nothing.

   ```powershell
   .\scripts\Test-CandidateModel.ps1 -Node worker-1 -Model llama3.2:3b -WhatIf
   ```

2. Pull the model on that worker first. The command does not pull it.
3. Run the benchmark.

   ```powershell
   .\scripts\Test-CandidateModel.ps1 -Node worker-1 -Model llama3.2:3b
   ```

4. Read the results in `bench\results\candidate-<node>-<model>-<time>`. `-OutDir` picks another folder.

You should see: a summary of the run, and the throwaway backend stopped at the end.

To run every step on the candidate alone, including a model on the hub's machine, add `-SingleNode`. The copy then keeps only that node, marked fallback, with the candidate model, so no step uses another model. `-SingleNode` implies `-AllowHub`, and the run is never limited to workers.

```powershell
.\scripts\Test-CandidateModel.ps1 -Node hub -Model llama3.2:3b -SingleNode -WhatIf
```

The live-plan check and the port checks still apply. Without `-SingleNode` the hub's machine is refused unless you pass `-AllowHub`.

### What the command does

1. It copies your configuration to a temporary folder with that worker's model replaced.
2. It starts a throwaway backend on port 8010 (`-Port` picks another) with that copy and an empty plans folder.
3. It waits up to three minutes for `/health`.
4. It runs the benchmark tasks with `-WorkerOnly`, with the hub's model kept out of the run, no second opinion (`-Review off`) and no automatic retries (`-AutoRetries 0`). With `-SingleNode` it does not use `-WorkerOnly`, and the copy holds only the candidate's node.
5. It stops the throwaway backend and deletes the temporary copy. It does this also when the run fails or is interrupted.

Details:

- Repair steps may still go to another worker. The summary's models column lists the machines that did the work.
- `-Tasks` and `-Repeat` work as they do for `Invoke-Bench.ps1`.
- When a run fails, the backend's log files are copied into the results folder. Addresses and this machine's folder paths are taken out. This is best effort: a name written without a folder path is not removed.

### Time limits

- Each task has a 30-minute timeout by default (`-TimeoutMinutes`).
- A task is also stopped after 15 minutes without a finished round or check (`-NoProgressMinutes`). Set this option to `0` to disable that stop.
- A new round-classified, check-passed, or check-failed event restarts the no-progress window.
- The window is wall-clock time. If the computer sleeps longer than the window, a healthy task can be stopped as stalled. Such a row shows the asleep minutes. Run it again.
- The candidate run header and `run.json` record both settings.

### Safety rules, because the worker is one of the machines of your live fleet

- The command refuses while a plan on the live backend is running or approved. It also refuses when the live backend does not answer its plan list, because that cannot show the fleet is idle. It checks once, when it starts, so do not start plans while it runs. `-Force` runs anyway.
- It never writes your configuration, never uses the live backend's data folder or port, and checks afterwards that the configuration file is unchanged.
- The model must already be pulled on that machine.
- A worker that answers on the same Ollama address as another node shares that machine's models. The command warns, because loading the candidate there can unload the other node's model while the run goes on.

### When the command refuses to start

It refuses before anything starts in these cases:

- The node is not in the configuration. Names must match exactly.
- The node is the hub's machine. That is the node marked `"fallback": true`, or a node whose address is this computer's own (localhost, this computer's name, one of its addresses, or a name that resolves to one of those). `-AllowHub` tests it anyway. The hub's model is then loaded, and the run is not limited to workers.
- The node uses the `openai` API, or is a vision node.
- The port is a live backend's, the web UI's (including the address the installer recorded), Ollama's, or the port of any node's address in the configuration. Or something already listens on it.
- The output folder already holds results.
- The configuration marks no fallback node, because the hub's model could then not be kept out of the run.

### What the fit measurement is not

The fit measurement, on a machine's card under Config > Machines, only measures speed and how much of a model fits in graphics memory. It does not choose models. Only the task results say whether a candidate works.

To keep the results, see [Importing results](#importing-results).

## What the summary checks (the gate)

1. **No false accept:** no plan ends `done` while the hidden tests fail.
2. **Completion:** at least 80% of the runs end `done` with the hidden tests passing.
3. **Nothing silent:** every other run ends blocked with a reason. None is stuck, times out or errors.
4. **No environment parks:** no step is parked for an environment problem. That would mean the fleet and not the work was at fault.

The gate cannot promise that the models solve every task. It shows, with numbers, how often they do, and whether a failure is honest.

The summary also lists stalled rows separately and reports the median minutes per completed round. A stalled row is also marked timed out and records how long it had gone without progress.

## Importing results

`run.json` is written first in each batch folder. It holds when the batch started, the options it used, and the machines and models of the backend it ran on. It holds names and models only, no addresses or paths.

To keep a finished batch in the fleet's own record, send its two files to the backend that should keep them. This is normally the fleet's backend on port 8000. You can also import `results.jsonl` in the Models tab, or send it through `POST /api/lab/results/import`.

1. Open PowerShell in the repository root.
2. Replace `<time>` with the batch folder name and run:

   ```powershell
   $body = @{
       resultsJsonl = Get-Content -Raw .\bench\results\<time>\results.jsonl
       run          = Get-Content -Raw .\bench\results\<time>\run.json
       label        = 'standard tier, worker only'
   } | ConvertTo-Json
   Invoke-RestMethod -Uri http://localhost:8000/api/lab/results/import -Method Post -ContentType 'application/json' -Body $body
   ```

You should see: an answer with how many runs were imported, how many were already stored (importing the same file again adds nothing), and how many lines were skipped.

A line is skipped when it cannot be read or has no plan id, task or status. A run whose plan was never created, for example because the backend did not answer, has no plan id, so its line is skipped. A run that has a plan but records no machine is not skipped. It is counted under "not recorded" for its machine and model.

Other calls:

- `GET /api/lab/models` lists the counts by machine and model.
- `DELETE /api/lab/results/{importId}` removes one import.

### What the counts mean

The counts say how many runs each machine and model did and how each one ended.

- A run is counted as done and correct only when its plan finished and the hidden tests passed.
- A plan that said done while the hidden tests failed is a false accept. It is counted on its own, never as a success.
- Parked, timed-out and errored runs are counted as well.
- A machine and model with fewer than five runs is marked too few to judge.

### What the counts do not mean

- They do not rank models.
- They do not measure speed. Run times are not shown.
- They do not promise anything about other tasks or settings.
- Every import still stored is added up. Runs with different tiers or settings add together when they share a machine and model. Import only the batches you want to compare, or delete the others. The label helps tell them apart.

## A task

```
tasks/<id>/
  task.json     id (the folder name), goal, steps[] (title, detail, files, verify, tier, retrySafe)
  project/      the starting project: package.json, a stub, no tests
  hidden/       *.test.js acceptance tests, run only after the plan has finished, never copied to a machine
  solution/     files that overlay project/ to make a correct solution (used only to prove the task can be won)
```

Rules that keep a task fair:

- Plain Node.js (CommonJS, no dependencies). The tests run with `node --test`, so any worker with Node can do the task.
- `package.json` has `"test": "node --test"`. The last step of the plan runs `npm test` and names no files.
- The step text states **every** rule and example the hidden tests depend on, with the exported function names. A model that does what the text says must be able to pass. If a hidden test needs something the text does not say, the task is unfair.
- The first step names the source file and the test file the model is to write (`src/<x>.js`, `test/<x>.test.js`). The starting project has the stub and no test file.
- The hidden tests use fixed values (fixed instants, fixed inputs), never the clock or randomness.
- `Test-BenchTasks.ps1` proves each task is sound. The hidden tests **fail** on `project/` (otherwise they prove nothing). They **pass** on `project/` plus `solution/` (otherwise the task cannot be won). With `-BaseUrl` it also asks a backend whether it would accept the plan.

## Adding a task

1. Copy `tasks/early-close`. It is the model of everything above.
2. Write the starting project, the text, the hidden tests and the solution.
3. Run `.\bench\Test-BenchTasks.ps1 -Tasks <id>`.
4. Repeat step 3 until it says the task is sound.

## Common mistakes

- **Running two arms at the same time on one machine.** They share the model and distort both. Run one arm at a time.
- **Running the test-first copies in the "off" arm.** Their tests step can never pass with the setting off.
- **Starting plans on the live fleet while a candidate-model run is going.** The command checks only once, when it starts.
- **Forgetting to pull the candidate model first.** The command does not pull it.
- **Importing every batch together.** Different tiers and settings add up when they share a machine and model. Import only the batches you want to compare.
- **Letting the computer sleep during a run.** A long sleep can stop a healthy task as stalled.
- **Reading a partial run as a completion rate.** Tasks it never reached are not counted.

Next: [Adding machines](../docs/adding-machines.md), or [Model lab](../docs/model-lab.md) for the imported counts.
