# HTTP interface

> **At a glance**
> - **What this page is for:** listing the web addresses (paths) that the backend answers on port 8000.
> - **Who needs it:** a person who writes a script or a tool that talks to the [hub](glossary.md). The web UI and the VS Code extension use the same paths.
> - **Time:** 2 minutes per lookup. It is a reference.
> - **You need first:** a running backend. There is no authentication, so read [security.md](security.md) first.

**Contents**

- [Health and status](#health-and-status)
- [Configuration](#configuration)
- [Plans](#plans)
- [Chat approvals](#chat-approvals)
- [Chats and the durable record](#chats-and-the-durable-record)
- [Lab: fit measurement and benchmarks](#lab-fit-measurement-and-benchmarks)
- [Model lab: variants, comparisons, datasets and training](#model-lab-variants-comparisons-datasets-and-training)
- [Setup](#setup)
- [Tools](#tools)

The backend answers these on port 8000. The web UI and the VS Code extension use them.

There is no authentication. See [security.md](security.md).

## Health and status

| Path | What |
|---|---|
| `GET /health` | Overall status and each node, with a `diagnosis` for a node that is down, and an `engine` for a Junie Local node (see below). 503 if the fallback node is down. |
| `GET /api/fleet-status` | Nodes with recent activity. A node also says `canStartEngine`: true when the fleet can start its engine on this computer, which only a press of a button does (see [Starting Junie Local](configuration.md#starting-junie-local)), and, for a Junie Local node, an `engine` (see below). |
| `GET /api/machines?refresh=` | One entry per Ollama server: the config entries that use it, whether it answers, its installed models (size, parameters, quantization, which entries use each) and configured models it lacks, and its graphics cards, VRAM and RAM (read locally for the hub, over the worker workspace SSH account for others, unknown without one; cached 30 minutes, `refresh=true` reads again). Names no address, account or key. |
| `GET /api/machines/{name}/engine` | Whether the fleet can start this machine's engine now, as `{ "canStart", "version" }`. `version` is a number such as `0.4.6`, never a path. 404 for a name that is not a configured machine. |
| `POST /api/machines/{name}/engine` | Starts Junie Local on this computer for the named machine. Only a press of the button sends it: the fleet never starts the gateway by itself. The body and the query are ignored, so nothing in the request chooses what runs. It answers when the gateway lists its model, or after about ninety seconds. 200 `{ "started": true, "message" }`; 409 `{ "error" }` when the fleet may not start it (nothing was run, and the sentence says why); 502 `{ "error" }` when the program ran and the gateway did not come up; 404 for a name that is not a configured machine. The sentences hold no key, path or address. See [Starting Junie Local](configuration.md#starting-junie-local). |
| `GET /api/logs/tail?lines=` | End of today's log. |

The `engine` of a node is what Junie Local last said about its model: `{ "activity", "running", "waiting", "gpuFreeMiB", "gpuTotalMiB", "contextLimit", "readAtUtc" }`.

- `activity` is `unloaded`, `loading`, `idle` or `busy`. It is `unknown` when the engine's status does not say whether the model is loaded.
- `running` and `waiting` count the requests the model is working on and the ones that wait behind them.
- `gpuFreeMiB` and `gpuTotalMiB` give the graphics memory in MiB. They are given only while the model is loaded.
- `contextLimit` is the context size the model is served with, in tokens.
- A figure the status does not give is `null`.
- The `engine` itself is `null` for a node that is not a Junie Local node, and when its status was not read in the last minute.

Only the phase word and numbers are passed on. Nothing the engine writes as text is. The machines list in the web UI shows the same: whether the model is loaded, loading or answering, and the graphics memory and context size when they are known.

## Configuration

| Path | What |
|---|---|
| `GET`, `PUT /api/fleet-config` | Read or change the configuration. The read also answers `limits` (as saved, `null` when not set), `limitsInEffect` (each limit's `value` and `source`) and `limitRanges` (each limit's `min`, `max`, `default`, `unit`, `environmentKey` and `fallback`). A save may send `limits`, which replaces the whole block. See [`limits`](configuration.md#limits). A save that switched a machine to another engine or address also answers `engineTurnOff`: `{ "id", "state": "running", "items": [] }` while the engines it left unused are turned off in the background, or `null` when it turns none off. See [`engines`](configuration.md#engines). |
| `GET /api/fleet-config/engine-turn-off` | The latest turn-off of unused engines since the backend started, as `{ "report": { "id", "state", "items" } }`, or `{ "report": null }`. `state` is `running` or `done`. Each item has `engine` (`ollama`, `junie`, `magnitude` or `openai`), `outcome` (`turnedOff`, `nothing`, `skipped` or `failed`) and `message`, one sentence that names no key and no address. |
| `GET /api/fleet-tools` | The name, source, description and input schema of each enabled fleet tool. No URLs or headers. |
| `GET /api/fleet-config/models?url=` | Models installed at an Ollama address. |
| `PATCH /api/fleet-config/nodes/{name}/context` | Change only one node's `contextLength` with `{ "contextLength": 24576, "ifVersion": "..." }`. A stale version returns `409`. A successful save creates the normal timestamped config backup. |
| `GET`, `POST /api/fleet-mode`, `/api/plan-mode` | The two switches. |

## Plans

| Path | What |
|---|---|
| `GET /api/plans`, `/api/plans/{id}`, `/api/plans/{id}/markdown`, `/api/plans/{id}/report` | Plans, a readable copy, and the run report. |
| `POST /api/plans/{id}/approve`, `/reject`, `/stop` | Act on a plan. Approve takes the options in the table below. Approve, and a retry or skip that resumes a blocked plan, answer `409` while a model lab training job, a question to a trained model, a training engine update, an Ollama update or an engine install runs. |
| `POST /api/plans/{id}/retry?step=`, `/skip?step=&resume=` | Try one parked or stopped step again with a fresh repair ladder, or count it as done without its check. The rest of the plan is left alone. With `resume=true`, a blocked plan is approved again right after the skip. |
| `POST /api/plans/{id}/machine` `{stepId, machine}` | Pin a ready, failed or parked step to another worker for its next attempt. The worker must have its own workspace and match the step's tier. An empty `machine` clears the pin. `404` for an unknown plan or step, `409` when the step cannot be moved now. |
| `POST /api/plans` | Save a plan written elsewhere (the VS Code extension's tool uses it). See the notes below the table. |

Options of `POST /api/plans/{id}/approve`:

| Option | Values | Default | Meaning |
|---|---|---|---|
| `recoveryScope` | `allow-hub-rescue`, `worker-only` | `allow-hub-rescue` | Whether the hub may rescue a step. |
| `healChecks` | `auto`, `ask` | `auto` | Whether the fleet repairs a broken check by itself. |
| `autoRetries` | 0 to 5 | 2 | How many times the fleet retries a parked step before it waits for you. |
| `review` | `auto`, `off` | `off` | Whether a second-opinion reviewer reads each step's changed files. |
| `exportToProject` | `true`, `false` | `false` | Save a Markdown copy of the plan in `<project>/.agent-fleet/plans/<id>.md`. If the file cannot be written, the approval is refused with `400`. See [planning.md](planning.md). |

Notes on `POST /api/plans`:

- Send `title`, `goal`, `workingDirectory` and `steps`, as in `propose_plan`.
- Each step may also include `retries` (0 to 5), `rescue` (`worker-only` or `allow-hub-rescue`) and `review` (`off` or `auto`). They override the plan's settings for that step only. Unknown values are ignored.
- `requirements` is optional: a list of short texts, each of which a test can check. With tests first on, the tests step must cover every one. See [Requirements and coverage](tests-first.md#requirements-and-coverage).
- `dryRun` only reviews the plan. `approve` starts it.
- A plan that would fail is refused with its `problems`.

## Chat approvals

| Path | What |
|---|---|
| `GET /api/approvals` | Chat tool calls waiting for an answer. See [`chatApprovals`](configuration.md#chatapprovals). Each has its id, chat, tool, arguments, the times and `secondsLeft`. |
| `POST /api/approvals/{id}/approve`, `/reject` | Answer one waiting call. `200` with `{"decided": true}`, or `404` when the call is unknown, already answered or timed out. |

## Chats and the durable record

| Path | What |
|---|---|
| `GET`, `PUT`, `DELETE /api/sessions[/{id}]` | Saved conversations (the visible chats of the durable record). |
| `GET /api/contexts`, `/api/contexts/{id}` and its `/events`, `/deliveries`, `/artifacts` and `/export`; `POST .../decisions`, `.../compact` | The durable record. See [context.md](context.md). |
| `GET /api/contexts/storage?olderThanDays=`, `POST /api/contexts/cleanup` | The record's size and a preview of a cleanup. Delete chats not used for a number of days. |
| `POST /api/contexts/{id}/events/{n}/pin?pinned=` | Pin an event so a cleanup keeps it (`pinned=false` unpins). See [context.md](context.md). |
| `POST /api/contexts/{id}/feedback` `{rating, messageId, excerpt}`, `GET /api/feedback` | A thumbs up or down on an answer, kept with the machine that answered. Counts per machine. |
| `POST /` | The chat itself, over the [AG-UI](https://github.com/ag-ui-protocol/ag-ui) protocol (the chat streaming protocol). |

## Lab: fit measurement and benchmarks

| Path | What |
|---|---|
| `POST /api/lab/fit` | Start a context-fit measurement with `{ "node": "name", "force": false, "confirmHub": false }`. Returns `202` with the job id, or `409` with a refusal reason. |
| `GET /api/lab/fit`, `GET /api/lab/fit/latest?node=name`, `POST /api/lab/fit/{id}/cancel` | List recent measurement jobs, get a node's latest result, or cancel a job. |
| `GET /api/lab/weekly` | The weekly fit measurement. See [`weeklyProbe`](configuration.md#weeklyprobe). Read only. |
| `GET /api/lab/scorecards?days=7` | Count recent plan-step outcomes by machine and model. `days` defaults to 7 and must be 1 to 90. |
| `POST /api/lab/results/import` | Keep a finished benchmark batch. See the notes below the table. |
| `GET /api/lab/models?days=` | Benchmark counts by machine and model. See the notes below the table. |
| `DELETE /api/lab/results/{importId}` | Remove one import. `200` with `{ removed }`, or `404` when there is no such import. |

Notes on `POST /api/lab/results/import`:

- The body is `{ "resultsJsonl": "...", "run": the run.json content (optional), "models": { "node": "model" } (optional, used when run.json names no machines), "label": up to 80 characters (optional) }`.
- It answers `{ imported, duplicates, skipped, models }`.
- A plan already stored counts as a duplicate, so the same file twice adds nothing.
- `413` for text over 2 MB or a body over 8 MB.
- `400` for an empty results file, a label over 80 characters, or a body that is not an import.
- See [importing results](../bench/README.md#importing-results).

Notes on `GET /api/lab/models`:

- It returns runs, done and correct, false accepts, parked, timed out, errors, distinct tasks, too few to judge, and the last run. It also lists the imports they came from.
- `days` (1 to 3650) counts only runs that started in that window. For an import with no recorded batch start, the import time is used. Omitted means all.
- It returns counts only. There is no ranking, no fraction and no speed.

## Model lab: variants, comparisons, datasets and training

The rules behind these paths are in [model-variants.md](model-variants.md). A failure answers `{ "error": "..." }` with `400` (bad request), `404` (unknown id), `409` (cannot be done now, for example another lab job or a plan is running), `413` (too large) or `502` (Ollama or WSL failed).

| Path | What |
|---|---|
| `GET /api/model-lab/machines`, `GET /api/model-lab/models?node=` | The text machines that run Ollama, and the models installed on one of them. |
| `GET /api/model-lab/base?node=&model=` | An installed model's own settings, and which of them reach plan runs. |
| `GET`, `POST /api/model-lab/variants`, `DELETE /api/model-lab/variants/{id}` | List the variants, make one with `{ node, baseModel, name, parameters, system }` (`201`), or delete one with its model on the machine (`204`). |
| `GET`, `PUT /api/model-lab/settings` | The source folder that comparisons and training run from: `{ "sourceDir": "..." }`. |
| `GET /api/model-lab/tasks` | The benchmark task ids in the source folder. |
| `POST /api/model-lab/comparisons` | Start a comparison with `{ node, baseline, candidate, tasks, repeat }`. `202` with the comparison. |
| `GET /api/model-lab/comparisons`, `/api/model-lab/comparisons/{id}`, `POST /api/model-lab/comparisons/{id}/stop` | List the comparisons, read one, or stop one. |
| `POST /api/model-lab/datasets/preview` | Read examples from `{ jsonl, chatIds }` without saving them. Answers the examples and the problems found. |
| `POST /api/model-lab/datasets`, `GET /api/model-lab/datasets`, `DELETE /api/model-lab/datasets/{id}` | Save a dataset with `{ name, jsonl, chatIds, excluded, includeFlagged }` (`201`), list them, or delete one (`204`). A body may be up to 64 MB. |
| `GET /api/model-lab/datasets/{id}/lengths` | The length of every example in tokens, in the order of the file: `{ approximate, lengths }`. Four characters count as one token. |
| `GET /api/model-lab/status` | Whether a long job or a plan keeps the lab busy now, and the reason. |
| `GET /api/model-lab/training/bases?refresh=` | `bases`, `environment` and `hardware`, see below. The environment check is kept for 60 seconds; `refresh=true` asks WSL again. |
| `POST /api/model-lab/training/ready` | Everything that stands in the way of a start, at once. Takes the body of a start and starts nothing. See below. |
| `POST /api/model-lab/training` | Start a training job, see below. `202` with the job. |
| `GET /api/model-lab/training`, `/api/model-lab/training/{id}`, `POST /api/model-lab/training/{id}/stop`, `DELETE /api/model-lab/training/{id}` | List the jobs, read one, stop one, or delete one with its models and files (`204`). |
| `POST /api/model-lab/training/{id}/register` | Add the finished models of an ended job that Ollama did not take (`notAdded`). `202` with the job, which shows as running until it is over. `409` when there is nothing to add, the file is gone, Ollama is off or lacks the stock model, or the lab, a plan or an engine on the graphics card is busy. |
| `POST /api/model-lab/training/{id}/ask` | Put one question to the models of a finished job with `{ question }`, up to 4,000 characters. `202`; the answers come in the background. `409` when the job has no trained model, the lab or a plan is busy, or Ollama is not running or lacks a model. |
| `GET /api/model-lab/training/{id}/ask` | The last question of the job as `{ ask }`, or `null` when there was none since the backend started. |
| `POST /api/model-lab/training/runtime/check` | The installed training engine and the newest releases. |
| `GET`, `POST /api/model-lab/training/runtime/update`, `POST /api/model-lab/training/runtime/update/stop` | Read the latest update of the training engine, start one with `{ unslothVersion, unslothZooVersion }` (`202`), or stop it. |
| `POST /api/model-lab/training/runtime/rollback` | Use the earlier training engine again. Answers `{ version }`. |

**Start and ready checks**

- The body is `{ baseModel, stockModel, datasetId, name, epochs, maxSteps, learningRate, maxSeqLength, includeBaseline, loraRank, batchSize, compression }`. [Make a model](model-variants.md#make-a-model) has the accepted values.
- `loraRank`, `batchSize` and `compression` may be left out. Then they are 16, 2 and `q4_k_m`. Without `includeBaseline` no untouched copy is made.
- `stockModel` may be left out for a listed base model.
- `ready` answers `{ ready, checks }`. Each check has `id` (`engine`, `name`, `ollama`, `card`, `disk`, `plan` or `lab`), `ok`, `text` and `fix`, which is `null` when the check is in order. A wrong setting answers `400`, as at the start.
- A start makes the same checks again. The first one that fails refuses it, mostly with `409`. A name that is not allowed, a missing training script, a job larger than the graphics card and too little disk space answer `400`. A start is also refused with `409` when an engine does not give the graphics card back, or when other programs hold too much of its memory.

**Base models and hardware**

- Each entry of `bases` has `id`, `stockModel`, `note` and `size`: `weightsB`, `layers`, `width`, `loraWidths`, `contextBytesPerToken` and `tokensPerSecond`. `tokensPerSecond` is an assumption, not a measurement.
- `environment` has `ready`, `problem` and `runtime`.
- `hardware` has `cardName`, `cardGb`, `ramGb` and `freeDiskGb`. A figure that could not be read is `null`. `freeDiskGb` is the smaller of the free space on the WSL drive and on the lab folder's drive.

**A training job**

- `status` is `running`, `done`, `failed`, `stopped` or `interrupted`. `stage` is `starting`, `loading`, `training`, `saving`, `exporting`, `registering` or `done`.
- `run` is the part that is active, or was the last one: `{ kind, number, count }`, with `kind` `baseline` or `trained`.
- `step`, `totalSteps` and `loss` give the progress. `lossHistory` is a list of `{ step, loss }`, oldest first, with at most 200 points.
- `rowsDropped` counts the examples left out. `lossWarning` is set when the model learned from the full text instead of the answers only.
- `settings` holds the settings the job was started with.
- `suggestion` is given for a failure the lab knows: `{ code, text, changes }`. `code` is `out-of-memory`, `all-too-long` or `disk-full`. `changes` holds the settings to change and can be empty.
- `models` lists the models added to Ollama, each with `kind`, `name` and `toolsSupported`.
- `notAdded` names the finished models that Ollama did not take, for example because it was off. The job is `done` all the same, and `error` says why they are missing.
- `heldReason` is set while WSL does not say whether the run has ended. The graphics card stays reserved until then, and the text says what to do.
- `error`, `failureTail`, `logPath`, `versions`, `baselineCached` and `elapsedSeconds` say more about the run.

**A question**

`ask` is `{ question, status, baseline, trained, error }`. `status` is `running`, `done` or `failed`. An answer is `{ model, text, seconds }`. It is `null` until it is there, and stays `null` for a job without that model. Read it again until `status` is no longer `running`.

## Setup

| Path | What |
|---|---|
| `GET /api/setup` | The Setup tab's checklist: this computer's hardware, suggested models and every check with its fix. |
| `GET /api/setup/hub` | This computer's name and private addresses (for the worker setup commands). |
| `POST /api/setup/pull` `{url, model}`, `GET /api/setup/pulls`, `POST /api/setup/pulls/{id}/cancel` | Download a model onto a machine in the background, and follow or cancel it. |
| `GET /api/setup/ollama-versions` | Each distinct Ollama address: its machines, whether it answers, its version, whether it may be updated now and if not why, and the manual steps. Contacts only the fleet's own machines. |
| `POST /api/setup/ollama-versions/check` | The one call that contacts GitHub. It looks up the newest stable Ollama release and keeps it in memory. |
| `POST /api/setup/ollama-update` `{url}` or `{all: true}`, `GET /api/setup/ollama-updates` | Update one machine, or every machine that may be updated, one at a time in the background. Then follow the jobs. Answers `202`, or `409` when nothing was checked, a plan is running or approved, a model lab job or fit measurement is running, an update is already running, or the machine may not be updated. |
| `POST /api/setup/start-ollama` | Start the Ollama app on this computer (not when the backend runs as a Windows service). |
| `GET`, `PUT /api/setup/sandbox` | The sandbox settings. A PUT applies them at once. |
| `POST /api/setup/sandbox/key`, `/test`, `/install-key`, `/prepare` | Make the fleet's SSH key. Test a sandbox setting. Add the key to a machine with its password (used once, never stored). Download the container images. |

## Engines

Finding, installing and removing inference engines. See [Installing inference engines](engines.md). The POST calls are answered only when they come from the backend's own computer (`403` otherwise). Errors are `{ error }`: `400` for a bad body or an unknown name, `403` when installs are off for the machine or the confirmation is not valid, `409` when the action is not possible now.

| Path | What |
|---|---|
| `GET /api/engines` | `{ machines: [{ name, os, installsEnabled, engines }] }`. Each engine has `id`, `label`, `state` (`installed`, `absent`, `unknown`), `version`, `fit` (`fits`, `warning`, `blocked`, `unknown`), `reason`, `canInstall`, `canUninstall` and `manualSteps`. A look at the machines is kept for 30 seconds. |
| `POST /api/engines/confirm` `{machine, engine, action}` | `action` is `install` or `uninstall`. Answers `{ token, expiresAtUtc }`. The token works once, for two minutes. |
| `POST /api/engines/jobs` `{machine, engine, action, token}` | Starts the action in the background. `202` with `{ id }`. |
| `GET /api/engines/jobs` | `{ jobs: [{ id, machine, engine, action, state, stage, doneBytes, totalBytes, message }] }`. `state` is `running`, `done`, `failed` or `cancelled`. An ended job is listed for 15 minutes. |
| `POST /api/engines/jobs/{id}/cancel` | Asks the job to stop. `202`. |

## Tools

| Path | What |
|---|---|
| `POST /api/tools/run` `{name, arguments}` | Run one tool as the model would (the Try links). Plan and context tools are refused. |
| `POST /api/tools/custom/test` `{name, tool, arguments}` | Run a command tool that is not saved yet. |
| `GET /api/tools/prerequisites` | Whether `npx`, `uvx`, `docker` and `git` are on the backend's PATH. |
| `GET`, `POST /api/tools/import` | MCP servers found in other apps' settings (secrets masked), and adding chosen ones. |
| `POST /api/mcp/test` `{name, server}` | Start an MCP server entry that is not saved yet, once, and list its tools. `server` has the shape of an [`mcpServers`](configuration.md#mcpservers) entry. A `stdio` entry runs its command on the hub. Answers `{ ok, tools, error }`, or `400` when the type is not `stdio` or `http`, or the command or URL is missing. |

Next: [Configuration](configuration.md) for the settings behind these paths, or [Tools and MCP servers](tools-and-mcp.md).
