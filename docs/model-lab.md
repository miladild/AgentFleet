# Model lab

> **At a glance**
> - **What this page is for:** the model lab finds the largest context size each machine can use without losing much speed. It also shows how each model did on recent plan steps and on benchmark tasks.
> - **Who needs it:** operators who tune machines.
> - **Time:** your first measurement takes about 5 to 20 minutes.
> - **You need first:** a running fleet with at least one worker that runs Ollama, and no plan running. See [adding-machines.md](adding-machines.md).

See also: [Model lab: change a model and compare it](model-variants.md) for teaching a model with your own examples, model comparisons and settings variants.

## What the model lab is for

A **context size** is how much of a conversation a model can read at once, counted in tokens (short pieces of text). A bigger context size uses more graphics memory. If the model no longer fits in graphics memory, it runs partly on the processor and becomes slower.

The lab does three things:

- It measures speed and graphics memory use at several context sizes, and suggests one size per machine.
- It notices when that result gets worse.
- It counts how each model did on plan steps from real plans, and on small benchmark tasks (projects with tests that the models never see).

The lab never ranks models. Speed and fit are not coding skill. A fast model can still write poor code. Use the numbers as a guide, not as a verdict.

## Words used on this page

Terms such as hub, worker, step, plan and parked are in the [glossary](glossary.md). Words specific to this page:

- **Size**: one context size, such as 12K, which means 12,288 tokens.
- **Graphics memory**: the memory on a graphics card. **Ollama** is the program that runs the models on each machine. It keeps a model in graphics memory when it can.
- **Backend**: the server program on the hub that the web page talks to.
- **Vision machine**: a machine whose model reads images. It is never the fallback.
- **OpenAI-compatible API**: a machine served by a program other than Ollama, such as LM Studio. It chooses its own size, so the lab does not measure it.
- **Notice address**: a private-network address that you set as `notifyUrl`. The fleet sends it one short message when a plan needs you, or when a fit or model result gets worse.

## How to run your first fit measurement

1. Check that no plan is running or approved, and that no model comparison, training job, question to a trained model, Ollama update or engine install is running. A measurement is refused while one is.
2. Open the web UI. Go to **Config**, then the **Machines** tab.
3. Find the card of a worker. Press **Measure**. Vision machines and OpenAI-compatible machines have no **Measure** button.
4. Wait. The machine loads its model at each size from 12K to 32K (sizes above the model's own limit are skipped). At each size it answers a short question. Then it unloads the model. One size may take up to five minutes. The whole measurement stops after 20 minutes.
5. Read the result on the card (see the next section).
6. If the card offers **Use 16K and save** (your size may differ), press it to save the new size. Skip this step to change nothing.

You should see: a suggested size on the card, with the speed and the share of the model in graphics memory at each size.

If you measure the hub, a box asks first. It says the model will load on this computer for about five minutes. Choose **Measure now** or **Not now**.

A measurement does not change your settings. Only the **Use** click saves the new size. If the settings changed meanwhile, the save is refused and you are asked to reload.

## How to read a fit result

The suggestion is the largest size that keeps at least 70 percent of the speed of the smallest size measured. If the model fits fully in graphics memory at the smallest size, the suggested size must also keep at least 90 percent of the model there.

Example with made-up numbers. The smallest size, 12K, runs at 40 tokens per second with 100 percent of the model in graphics memory. At 24K the speed is 30 tokens per second, which is 75 percent of 40, and the model is still fully in graphics memory. At 32K the speed is 20, which is 50 percent. The suggestion is 24K.

What the labels mean:

- **Does not fully fit:** less than 90 percent of the model is in graphics memory even at the smallest size. Part of the model runs on the processor. The suggestion then needs at least 80 percent of the speed, and the graphics-memory test is dropped, because larger sizes spill further.
- **Did not fit:** one size where Ollama reported that the model does not fit in memory. This is not the same as **Does not fully fit**.
- **Measure again:** the measurement is out of date because the model or Ollama was updated. The **Use** button is hidden until you measure again.
- **Use 16K and save:** shown only when the suggestion differs from the current size and the measurement is up to date.

A size measured before is reused when the model and the Ollama version have not changed.

## How to read the Work line and the Model results check

Each machine card shows **Work last 7 days** for that machine and model, or "no plan record" when there is none. It counts plan steps from the last seven days:

- "N of M steps on its own": steps the model finished itself, out of the steps it worked on.
- "parked": times a step stopped and waited for you after this model tried it.
- "Rescued by the hub": steps this model tried that the hub then finished.
- "infrastructure problems": attempts lost to a machine or connection failure. They are not counted against the model.
- "skipped": steps you skipped. They count as done in the plan but not as this model's steps.

Under five steps, the line adds "(too few to judge)". There is no score.

The **Model results** check on the Setup tab compares the last seven days with the seven before.

- It fails when a model's own steps this week are half of last week's or fewer. Last week must have at least one such step, and both weeks must have at least five steps worked.
- Its text reads "N of M last week, K of L this week on model (machine)".
- It warns when a fit measurement is out of date.
- When a notice address is set, a drop also sends one message per machine per week.
- The check runs each time the Setup checklist loads.

## How to turn on the weekly measurement

It is off by default.

1. Open **Config**, then **Setup**.
2. Find **Weekly measurement** and turn it on.
3. Choose the day, the start hour and the window length (1 to 12 hours), in the machine's local time. The window may run past midnight.

You should see: the **Status** box under the switch shows the next window, the last run, and each worker's last measurement and any open regression.

How it behaves:

- Only worker machines are measured. Never the hub, never the fallback, never a vision machine or an OpenAI-compatible machine.
- A measurement starts only inside the window, one machine at a time. It also needs no plan running or approved, no other measurement, model comparison, training job, question to a trained model, Ollama update or engine install running, and no model loaded on that machine.
- The fleet checks every ten minutes. A busy machine is tried again at the next check. No new measurement starts after the window closes. One already running is not stopped.
- A machine is measured when its last measurement is more than six days old or it has none. Each weekly run measures every size again.
- A run that was stopped or cut short is neither counted nor compared. A run is compared only with an earlier run that measured the same sizes.

A **regression** is a weekly measurement that is worse than the previous one of the same machine and model. It means one of these:

- the suggested size went down,
- the model stopped fully fitting in graphics memory,
- the speed at one size fell by more than a quarter.

A first measurement, or one after a model change, is never a regression.

A regression shows as a warning named **Weekly fit measurement** on the Setup tab, until a later weekly run finds none. With a notice address set, one message is sent when a regression first appears. None is sent again while it stays.

## How to read benchmark results on the Models tab

A batch is one run of the bench script over the task list. Each task try in it counts as one **run**. The batch writes a `results.jsonl` file.

How to import a batch:

1. Open **Config**, then **Models**.
2. Choose the `results.jsonl` file from a finished batch. This is required. You can also choose the batch's `run.json`. Without `run.json`, type the model each machine ran.
3. Optional: type a label of up to 80 characters.
4. Import it.

You should see: a table with one row per machine and model. The file is read in the browser and sent once. Files over 2 MB are not sent. Importing the same file again adds nothing, because each run is recognised by its plan.

![The Models tab of Config: a table of runs by machine and model, and the form to import a benchmark run](images/models-tab.png)

*The Models tab with two imported batches. The counts are not a recommendation.*

The columns:

- **Machine**: the machine that did the work. A run that used several machines is one row, with their names joined by commas.
- **Model**: **not recorded** means the batch does not say which model a machine ran, or names no machine. **mixed** means the machines of one run ran different models.
- **Runs**: how many runs. **Too few to judge** means fewer than five.
- **Done and correct**: the plan finished and its hidden tests passed. Hidden tests are tests the models never see.
- **False accepts**: the plan said done but its hidden tests failed. These are never counted as successes.
- **Parked**, **Timed out**, **Errors**: runs in which a step was parked, the run timed out, or an error was recorded.

The counts do not rank models, show no run times, and say nothing about other tasks or settings. Imports add up, so runs with different settings add together when they share a machine and model. Import only the batches you want to compare. To take out one import and its runs, press **Remove**, then **Yes, remove**.

## How to try a candidate model

A candidate is a model you want to consider for one worker. `scripts\Test-CandidateModel.ps1` runs the benchmark tasks with it on that worker. It does not change your fleet. The model must already be on that machine. The script does not download it.

1. Preview first. This only prints the steps:

       .\scripts\Test-CandidateModel.ps1 -Node worker1 -Model qwen2.5-coder:7b -WhatIf

2. Run it:

       .\scripts\Test-CandidateModel.ps1 -Node worker1 -Model qwen2.5-coder:7b

3. Wait. The run time depends on the model and the machine. The bench README gives 20 to 60 minutes for every task run three times across the fleet.
4. Import `results.jsonl` in the Models tab, or send it to `POST /api/lab/results/import`.

You should see: results in `bench\results\candidate-<node>-<model>-<time>`, or in the folder you gave with `-OutDir`.

To see what each machine has installed, run `scripts\Get-FleetModels.ps1` on the hub.

## Details

### Long jobs that share the machines

Fit measurements, model comparisons, training jobs, questions to a trained model, Ollama updates and engine installs share the machines, so none of them starts while another one runs: the start is refused with `409` and a reason that names the job that runs. A comparison or a measurement stops when a plan starts. The others do not, so approving, resuming or retrying a plan is refused with `409` while one of them, or an update of the training engine, runs.

A training job has the graphics card of the computer the fleet runs on to itself. Other engines there give their model back first, and fleet requests that would load a model on that card are refused until the job ends. A question to a trained model holds the card in the same way. See [Fine-tuning](model-variants.md#fine-tuning).

### What the candidate script does

- It copies your configuration to a temporary folder with that one machine's model changed.
- It starts a throwaway backend (a second temporary copy of the backend) on port 8010, with an empty plans folder. A port is the number a program listens on. `-Port` picks another. It waits up to three minutes for that backend to answer.
- It runs the tasks on that worker alone. The hub's model is kept out, so a step that tries the hub fails at once instead of loading it.
- There is no reviewer model checking each step and no automatic retry. A repair step may still go to another worker, and the summary lists every machine that did work.
- By default every benchmark task runs once. `-Tasks` picks some. `-Repeat` sets how many times each task runs.
- Each task stops after 30 minutes by default (`-TimeoutMinutes`), or after 15 minutes without a finished round or check (`-NoProgressMinutes`). Set `-NoProgressMinutes 0` to disable the no-progress stop. The run header and `run.json` record both settings.
- The benchmark summary includes stalled rows and the median minutes per completed round.
- It never writes your configuration, and it checks at the end that the file is unchanged.
- The throwaway backend is stopped and its copy deleted even when the run fails. When a run fails, its backend logs are copied into the results folder.

It refuses, and starts nothing, when:

- the node name is not in the configuration (names must match exactly), or two nodes share it,
- the node is a vision machine or uses an OpenAI-compatible API,
- the node is the hub's machine, unless you pass `-AllowHub` (then the hub's model loads and the run is not limited to workers),
- no node is marked as the fallback,
- the port belongs to the live backend, the web page (3000) or Ollama (11434), or something already listens on it,
- the output folder already holds results,
- a plan on the live backend is running or approved (`-Force` runs anyway, and the candidate then shares the machine with the plan).

### Settings

| Setting | Default | Meaning |
|---|---|---|
| `lab.minSpeedFraction` | 0.70 | Speed a suggested size must keep, as a share of the smallest size's speed |
| `lab.fullFitShare` | 0.90 | Share of the model that must sit in graphics memory |
| `lab.constrainedSpeedFraction` | 0.80 | Stricter minimum speed when the model does not fully fit at the smallest size |
| `weeklyProbe.enabled` | `false` | Measure the workers once a week |
| `weeklyProbe.dayOfWeek` | `"sunday"` | Day the window opens |
| `weeklyProbe.startHour` | `2` | Hour the window opens, 0 to 23 |
| `weeklyProbe.hours` | `4` | Window length, 1 to 12 hours |
| `notifyUrl` | not set | Private-network address for notices, including fit and model regressions |
| `nodes[].contextLength` | `32768` | A machine's context size; the save button changes it |
| `FLEET_LAB_DIR` (environment) | `lab` beside the plans folder | Where fit history, weekly state, notice state and imports are kept |

### HTTP endpoints

An **endpoint** is an address on the backend that the web page or a script calls.

| Method and path | What it does |
|---|---|
| `POST /api/lab/fit` | Start a measurement: `{ "node", "force", "confirmHub" }`. `202` with the job id, or `409` with the reason. `force` measures every size again |
| `GET /api/lab/fit` | Recent measurement jobs, up to 20 |
| `GET /api/lab/fit/latest?node=` | The latest measurement of one machine, or `404` |
| `POST /api/lab/fit/{id}/cancel` | Stop a running measurement: `200`, or `404` |
| `GET /api/lab/weekly` | Weekly settings, next window, last run and each worker's status. Read only |
| `GET /api/lab/scorecards?days=` | Plan-step counts by machine and model. `days` 1 to 90, default 7 |
| `POST /api/lab/results/import` | Import a batch: `{ resultsJsonl, run?, models?, label? }`. Answers `{ imported, duplicates, skipped, models }`. `413` or `400` with a reason |
| `GET /api/lab/models?days=` | Benchmark counts by machine and model. `days` 1 to 3650; omitted means all |
| `DELETE /api/lab/results/{importId}` | Remove one import: `200` with `{ removed }`, or `404` |

The save button uses `PATCH /api/fleet-config/nodes/{name}/context`, which is outside `/api/lab`. [configuration.md](configuration.md) lists every setting, and [http-api.md](http-api.md) lists the rest of the HTTP interface.

Next: [Configuration](configuration.md), [Troubleshooting](troubleshooting.md)
