# Configuration

> **At a glance**
> - **What this page is for:** changing how the fleet behaves, and looking up what each setting means.
> - **Who needs it:** the person who runs the [hub](glossary.md) and adds or tunes [worker](glossary.md) machines.
> - **Time:** 5 minutes for a task section. The Details part is a reference; you do not read it from start to end.
> - **You need first:** a running fleet (see [getting-started.md](getting-started.md)).

## The 5 settings most people change

1. **Machines** (`nodes`). Which computers do the work, and which model each one serves. See [Set limits per machine](#set-limits-per-machine) and [adding-machines.md](adding-machines.md).
2. **Attempt time** (`limits.attemptMinutes`). The longest the model may work in one round of a step. A slow machine needs more. See [Change how long a step may run](#change-how-long-a-step-may-run).
3. **Test writer** (`plan.testWriterNode`). Which machine writes tests in a tests-first plan. See [Choose who writes tests](#choose-who-writes-tests).
4. **Hub mode** (`mode`). Whether the hub's strongest model takes ordinary requests. See [Hub mode](adding-machines.md#hub-mode).
5. **Chat approvals** (`chatApprovals`). Whether chat asks before it runs a shell, Git or HTTP call. See [`chatApprovals`](#chatapprovals).

## In what order settings are read

The fleet looks for a setting in this order. The first place that has a valid value wins.

1. **The file `fleet.config.json`.** This is the source of truth.
2. **Environment variables.** These are fallbacks for some settings. Plan limits are the main example.
3. **The built-in default.**

The web UI does not keep its own settings. The **Config** panel reads and writes the file for you.

Two other facts:

- A few settings that belong to the computer rather than the fleet exist only as environment variables. See [Environment variables](environment-variables.md).
- A value outside its allowed range is refused when you save, and the message gives the range.

### Where the file is

| How you run it | Path |
|---|---|
| `npm run dev` | `agent-fleet\fleet.config.json` |
| Installed with `Install-Autostart.ps1` | `<install-root>\backend\fleet.config.json` (set `AGENT_FLEET_INSTALL_ROOT` or pass `-InstallRoot`) |
| Either, if you set `FLEET_CONFIG_PATH` | wherever you point it |

If the file does not exist, the backend creates one on first start. It has one node: this machine, running `qwen2.5-coder:7b`.
`agent-fleet\fleet.config.example.json` is a complete example.

The backend refuses to start on an invalid file and says what is wrong. Example: "Exactly one node must be the fallback, found 2."

### How to edit the file, and when a change applies

You can edit it by hand, in the web UI's **Config** panel, or with `Add-FleetNode.ps1`.

| Change | When it applies |
|---|---|
| Machines, triage model, tools, MCP servers, history, sandbox, saved from the Config panel (or through `PUT /api/fleet-config` and `PUT /api/setup/sandbox`) | At once |
| Mode and plan-mode switches | At once |
| A hand edit of the file | When the backend starts |
| Environment variables | When the backend starts |

## Change how long a step may run

Three limits control time. Each has a different scope.

| Limit | What it stops |
|---|---|
| `attemptMinutes` | The longest the model may work in one round of a step. The timer starts again for each round, and the check is not counted. Default 30 minutes. |
| `stepMinutes` | One whole step, with all its attempts and checks. Default 240 minutes. |
| `runHours` | The whole approved run. Default 8 hours. |

To change them in the web UI:

1. Open **Config**, then the **Run limits** tab.
2. Change the value you need. The allowed range is shown beside it.
3. Save.

You should see: the new value on the tab, and no error message.

![The Run limits tab of Config, listing each plan limit with its range and the value in effect](images/settings-run-limits.png)

*The Run limits tab shows each limit, its allowed range and where its value comes from.*

To change them in the file, add a `limits` block. Leave out a field to go back to the default.

```json
"limits": { "attemptMinutes": 45, "stepMinutes": 240, "runHours": 8 }
```

A run that is going on keeps the limits it started with. The next run uses the new ones. See [`limits`](#limits) for all seven limits.

## Choose who writes tests

This applies only when tests-first planning is on (`FLEET_PLAN_TEST_FIRST=on`). See [planning.md](tests-first.md).

1. Open **Config**, then the **Run limits** tab.
2. Find "Who writes the tests in a tests-first plan".
3. Choose Automatic, the step's own model, or one named machine.
4. Save.

You should see: the choice on the tab. Automatic also shows which machine it picks now.

![The Run limits tab, showing the choice of who writes the tests](images/settings-test-writer.png)

*The test writer choice. Automatic names the machine it would pick today.*

In the file this is `"plan": { "testWriterNode": "auto" }`. The values are `"auto"`, `"step"` or the name of a node. See [`plan`](#plan).

## Set limits per machine

A machine can have its own attempt time. Use it for a slow machine. Other machines keep the fleet-wide limit.

1. Open **Config**, then the **Machines** tab.
2. Open the machine's card and choose **Edit**.
3. Set the attempt time in minutes (5 to 240).
4. Save.

You should see: the plan run log's `attempt-started` line ends with the attempt's time limit and `machine` as its source.

In the file, set `attemptMinutes` on the node. A machine can also set `contextLength` (how much conversation its model sees) and a `workspace` (where plan steps run). See [`nodes`](#nodes).

## Details

Everything below is reference. You do not read it from start to end. Look up the setting you need.
The sections keep their names so that links from other pages still work.

**Contents of Details**

- [Reference table: the settings you are most likely to look up](#reference-table-the-settings-you-are-most-likely-to-look-up)
- [The file](#the-file)
  - [`nodes`](#nodes): [Worker workspace](#worker-workspace), [Updating Ollama](#updating-ollama)
  - [`tools`](#tools): [`webFetch`](#webfetch)
  - [`mcpServers`](#mcpservers)
  - [`customTools`](#customtools)
  - [`sandbox`](#sandbox)
  - [`history`](#history)
  - [`plan`](#plan)
  - [`limits`](#limits)
  - [`chatApprovals`](#chatapprovals)
  - [`notifyUrl`](#notifyurl)
  - [`weeklyProbe`](#weeklyprobe)
  - [`engines`](#engines)
- [Environment variables](environment-variables.md): [Fit measurement settings](environment-variables.md#fit-measurement-settings)
- [Windows tray configuration](#windows-tray-configuration)
- [Ports](#ports)
- [HTTP interface](http-api.md)

### Reference table: the settings you are most likely to look up

| Name | Default | Meaning | Example |
|---|---|---|---|
| `limits.attemptMinutes` | 30 | Longest the model may work in one round of a step, 5 to 240 | `"attemptMinutes": 45` |
| `limits.stepMinutes` | 240 | Working time of one step, 5 to 1440 | `"stepMinutes": 120` |
| `limits.runHours` | 8 | Length of an approved run, 1 to 48 | `"runHours": 12` |
| `limits.toolCallsPerRound` | 25 | Tool-call iterations in one round, 5 to 200 | `"toolCallsPerRound": 40` |
| `limits.roundsPerStage` | 3 | Rounds per rung of the repair ladder, 1 to 10 | `"roundsPerStage": 4` |
| `limits.attemptsPerStep` | 3 | Attempts a step gets, 1 to 10 | `"attemptsPerStep": 4` |
| `limits.modelWaitMinutes` | 10 | Wait for a step's own model before it borrows another one, 1 to 1440 | `"modelWaitMinutes": 20` |
| node `attemptMinutes` | the fleet limit | Longest attempt on one machine, 5 to 240 | `"attemptMinutes": 90` |
| node `contextLength` | 32768 | Most tokens the model may see | `"contextLength": 24576` |
| node `tier` | `standard` | `heavy`, `standard` or `light` | `"tier": "heavy"` |
| node `visionMode` | `ondemand` | `off`, `ondemand` or `always` | `"visionMode": "off"` |
| node `thinking` | `off` | `off` or `model` | `"thinking": "model"` |
| `plan.testWriterNode` | `auto` | Who writes tests steps | `"testWriterNode": "step"` |
| `plan.heavyStepsOnHub` | `false` | Whether the hub's model writes heavy steps in Conservative mode | `"heavyStepsOnHub": true` |
| `chatApprovals.mode` | `risky` | `off`, `risky` or `all` | `"mode": "all"` |
| `chatApprovals.timeoutSeconds` | 240 | Wait for an answer, 30 to 280 | `"timeoutSeconds": 120` |
| `history.deleteAfterDays` | 0 (keep all) | Delete idle chats after this many days, 1 to 3650 | `"deleteAfterDays": 90` |
| `sandbox.mode` | `auto` | `auto`, `local`, `ssh` or `off` | `"mode": "off"` |
| `sandbox.timeoutSeconds` | 20 | How long a snippet may run, 1 to 120 | `"timeoutSeconds": 30` |
| `notifyUrl` | off | Private address that gets a message when a plan needs you | `"notifyUrl": "http://192.0.2.10:8080/fleet"` |
| `weeklyProbe.enabled` | `false` | Measure context fit once a week | `"enabled": true` |
| `engines.turnOffUnused` | `true` | After switching a machine to another engine, turn off the engines it no longer uses | `"turnOffUnused": false` |
| `FLEET_CONFIG_PATH` | next to the program | The config file | `D:\fleet\fleet.config.json` |
| `FLEET_NETWORK_TIMEOUT_SECONDS` | 900 | Wait for one model reply, 10 to 900 | `600` |
| `FLEET_HEALTH_PROBE_TIMEOUT_SECONDS` | 3 | Health probe timeout, 1 to 30 | `5` |
| `FLEET_HEALTH_CACHE_SECONDS` | 10 | How often machines are probed, 1 to 300 | `30` |
| `FLEET_MAGNITUDE_API_KEY` | none | Key for a Magnitude server reached over the network (not needed on its own computer) | a long random key |
| `FLEET_STRATA_API_KEY` | none | Key for a Strata server reached over the network (not needed on its own computer) | a long random key |
| `FLEET_JUNIE_API_KEY` | none | Key for Junie Local, sent at any address to the machines whose `api` is `junie` (the Config panel's model list check sends it only to this computer or to an address a saved machine uses). Needed when Junie Local is not on the backend's own computer, or not on the port named in its settings (there the key is read from those settings) | a long random key |
| `FLEET_JUNIE_SETTINGS` | Junie Local's usual place in the user's profile | Where Junie Local's own settings file is, when it is somewhere else | `D:\tools\junie\server-config.json` |
| `SHELL_EXECUTION_TIMEOUT_SECONDS` | 120 | How long one `run_command` may run, 1 to 600 | `300` |
| `FLEET_PLAN_STEP_TOOL_ROUNDS` | 25 | Fallback for `limits.toolCallsPerRound` | `40` |
| `FLEET_PLAN_STEP_MINUTES` | 240 | Fallback for `limits.stepMinutes` | `120` |
| `FLEET_PLAN_ATTEMPT_MINUTES` | 30 | Fallback for `limits.attemptMinutes` | `45` |
| `FLEET_PLAN_ROUNDS_PER_RUNG` | 3 | Fallback for `limits.roundsPerStage` | `4` |
| `FLEET_PLAN_EDIT_CHECK` | `on` | Check after each file edit | `off` |
| `FLEET_PLAN_TEST_FIRST` | `off` | Tests-first planning | `on` |
| `FLEET_PLAN_FAIL_FIRST` | `off` | Fail-first evidence for changed tests | `warn` |
| `FLEET_HARNESS_EDIT_LOOP_AFTER_RUNS` | 3 | Identical failing test runs before a round ends | `4` |
| `FLEET_CONTEXT_LENGTH` | 32768 | Context size when a node sets none | `16384` |
| `FLEET_TELEMETRY` | `off` | `file` or `otlp` writes span records | `file` |
| `PORT` | 3000 | Web UI port | `3001` |

The sections below give the full text for each setting, and the settings the table leaves out.

### The file

The file is JSON. This is its shape:

```json
{
  "triageModel": "llama3.2:latest",
  "mode": "conservative",
  "planModeEnabled": false,
  "nodes": [ ... ],
  "tools": { ... },
  "mcpServers": { ... },
  "sandbox": { ... },
  "history": { "deleteAfterDays": 90 },
  "plan": { "testWriterNode": "auto", "heavyStepsOnHub": false },
  "limits": { ... },
  "chatApprovals": { "mode": "risky", "enabled": true, "timeoutSeconds": 240 },
  "weeklyProbe": { "enabled": false, "dayOfWeek": "sunday", "startHour": 2, "hours": 4 },
  "engines": { "turnOffUnused": true },
  "notifyUrl": "http://192.0.2.10:8080/fleet"
}
```

The file can also hold `customTools` and `lab`. `customTools` has its own section below. `lab` (the context-fit recommendation) is described in [Fit measurement settings](environment-variables.md#fit-measurement-settings).

| Field | Meaning |
|---|---|
| `triageModel` | The small model that decides which machine gets a request. |
| `mode` | `conservative` or `aggressive`. See [adding-machines.md](adding-machines.md#hub-mode). Changed from the web UI. |
| `planModeEnabled` | Plan mode on or off. Changed from the web UI. |

More about `triageModel`:

- It runs on the fallback node. Install it there.
- It is not used when there is only one text node.
- When it gives no answer, for example because the Ollama on the fallback node is switched off, a ready machine of the `light` tier picks with
  its own model. The routing model is then left alone for a minute. The light machine must run Ollama on another computer. Without one, the
  fallback node takes the request.

#### `nodes`

One entry per machine. Example:

```json
{
  "name": "worker1",
  "url": "http://192.0.2.21:11434/v1",
  "model": "qwen2.5-coder:7b",
  "purpose": "Ordinary coding work",
  "tier": "standard",
  "vision": false,
  "fallback": false,
  "caveman": "off",
  "ponytail": "off"
}
```

At least one text node (not vision) is required.

**Identity and routing**

| Field | Default | Meaning | Example |
|---|---|---|---|
| `name` | none, required | 1 to 32 lowercase letters, digits or hyphens. Must be unique. The router picks by this name and the UI shows it. | `"worker1"` |
| `url` | none, required | The machine's Ollama address, ending in `/v1`. Without `/v1`, it is added for you. | `"http://192.0.2.21:11434/v1"` |
| `model` | none, required | The model the machine serves. Write it as `ollama list` shows it on that machine. | `"qwen2.5-coder:7b"` |
| `purpose` | none | A note for humans. The UI shows it. The router does not read it. | `"Ordinary coding work"` |
| `tier` | `standard` | `heavy`, `standard` or `light`. Ignored for a vision node. | `"heavy"` |
| `vision` | `false` | The machine reads images. It is used only when a message contains one. It is never the fallback. | `true` |
| `fallback` | `false` | Exactly one node has this. If no node has it, the first heavy text node is the fallback. | `true` |
| `api` | `ollama` | `ollama` is Ollama's native API. It lets the fleet set the context size. `openai` is for any OpenAI-compatible server (LM Studio, vLLM, llama.cpp). That server chooses its own context size. `magnitude` is for a [Magnitude](https://github.com/magnitudedev/magnitude) server: its `url` ends in `/inference/v1` (port 10100 by default), it runs the GGUF models Ollama has downloaded (the `model` can be the Ollama name), loads a model on the first request for it and sets its own context size. Thinking `off` is sent as reasoning effort `none`. On a Magnitude fallback machine the routing model and downloads use the Ollama beside it on port 11434. `junie` is for a Junie Local server (the model server of the Junie coding agent): its `url` ends in `/v1` (port 19239 by default), it serves one model, named by its exact id, which it loads on the first request for it and unloads after it has been idle, and it sets its own context size. It asks for a key on every request, which the fleet takes from `FLEET_JUNIE_API_KEY` or, for an address on the backend's own computer at the port Junie Local's own settings name for its gateway, from those settings. Thinking `off` is sent as reasoning effort `none`. It answers one request at a time. A request that arrives while it is loading its model is waited for (up to three minutes) instead of failing, and the fleet loads the model when a plan that uses the machine starts. On a Junie Local fallback machine the routing model and downloads also use the Ollama beside it on port 11434. `strata` is for a Strata server, on this computer or another: its `url` ends in `/v1` (port 8080 by default), it serves one model, which it loads on the first request for it, and its context size is set where it is started, so give the same figure as `contextLength`. When it asks for a key, the fleet takes it from `FLEET_STRATA_API_KEY`. On a Strata fallback machine the routing model and downloads also use the Ollama beside it on port 11434. After a save that switches a machine to another engine, the engines it no longer uses are turned off: see [`engines`](#engines). When its gateway stops, the machines list can start it again on this computer, from a button: see [Starting Junie Local](#starting-junie-local). | `"magnitude"` |

**Model behaviour**

| Field | Default | Meaning | Example |
|---|---|---|---|
| `contextLength` | 32768, or `FLEET_CONTEXT_LENGTH` | The most tokens of conversation the model may be asked to see (Ollama's `num_ctx`). A chat request asks for what it needs, up to this size. A plan step asks for this full size from its first call. Lower it for a machine whose model spills out of graphics memory. For a machine that is not an Ollama it does not change the server: enter the size the server uses, so that long conversations are shortened to it and plan prompts are sized for it (16384 or less gives shorter ones). Without a value, only a `strata` machine gets long conversations shortened, to the default. See [planning.md](plan-runs-reference.md#how-much-a-model-sees). | `24576` |
| `thinking` | `off` | `off` tells a model that thinks before it answers not to. `model` leaves it to the model. | `"model"` |
| `caveman` | `off` | `off`, `lite`, `full` or `ultra`. Asks the model to answer more briefly and keep useful detail and safety conditions. | `"lite"` |
| `ponytail` | `off` | `off`, `lite`, `full` or `ultra`. Asks the model to make small, correct coding changes and avoid speculative work. | `"lite"` |
| `attemptMinutes` | the fleet limit | The longest the model may work in one round of a step on this machine, 5 to 240. Read when each attempt starts. | `90` |

Notes:

- A small model can spend its whole answer (4096 tokens) on thinking. It then ends the turn with no tool call and no text. On a 9B worker this happened in one turn out of three. Choose `thinking: "model"` only for a machine whose model does better with thinking.
- `caveman` and `ponytail` are prompt styles set per machine. They are not skills installed on worker computers.
- The chosen style follows a request through fallback. Set the same levels on machines that may hand work to each other.
- A machine's own `attemptMinutes` gives a slow machine more time without giving every machine more. See [`limits`](#limits).

**Vision machines**

| Field | Default | Meaning | Example |
|---|---|---|---|
| `visionMode` | `ondemand` | For vision machines only. See the table below. | `"off"` |

| `visionMode` value | What the health check does | What you see |
|---|---|---|
| `ondemand` | Only asks the machine for its model list. The vision model loads when an image arrives. It leaves after Ollama's own idle time. | The model is not loaded until an image comes. |
| `off` | Nothing contacts the machine. It takes no graphics memory. Its address and model are kept. | An image gets a note that says the machine is turned off. |
| `always` | Checked like a text machine, so the model stays loaded. | The model stays loaded. |

More about `visionMode`:

- Before this setting existed, a vision machine stayed loaded all the time. That is `always`. A vision machine without the setting now follows `ondemand`.
- Turn a machine off or on under **Machines**, or with `Set-FleetVision.ps1`.
- A machine that is turned off does not make the fleet's status degraded.

**Optional blocks**

| Field | Default | Meaning |
|---|---|---|
| `engineInstall` | none | `{ "enabled": true }` lets the fleet install and remove inference engines on this machine. Set it in the file; the web UI cannot. See [Installing inference engines](engines.md). |
| `freeGraphicsMemoryMiB` | a general rule | For a machine on the backend's own computer with an NVIDIA card: how many MiB of graphics memory must be free before its model is loaded, 256 to 1048576. For an Ollama machine it counts for the model the machine names, and what Ollama's own models hold counts as free. Set it in the file and restart the backend; the web UI keeps it but does not show it. Change it when you give the machine another model. See [One engine on the graphics card](#one-engine-on-the-graphics-card). |
| `ollamaUpdate` | none | How the Setup tab may update Ollama on this machine. See [Updating Ollama](#updating-ollama). Without it the Setup tab shows the manual steps. |
| `workspace` | none | Where approved plan steps run their file tools and checks on this machine, over SSH. See [Worker workspace](#worker-workspace). Not allowed on the hub or a vision node. |

##### Worker workspace

Set it in **Config > Machines**, or by hand:

```json
"workspace": {
  "host": "192.0.2.21",
  "port": 22,
  "user": "fleetwork",
  "keyPath": "C:\\Users\\me\\.ssh\\fleetwork",
  "hostKey": "SHA256:...",
  "root": "/C:/ProgramData/AgentFleet/Workspaces",
  "platform": "windows"
}
```

| Key | Default | Meaning | Example |
|---|---|---|---|
| `host` | none, required | The worker's SSH address. No user name and no path. | `"192.0.2.21"` |
| `port` | 22 | The worker's SSH port. | `22` |
| `user` | none, required | A dedicated SSH account without admin rights, used only for plan work. | `"fleetwork"` |
| `keyPath` | none, required | The private key on the hub that logs in as that account. | `"C:\\Users\\me\\.ssh\\fleetwork"` |
| `hostKey` | none, required | The worker's SSH host key fingerprint (`SHA256:...`), read on the worker itself. A machine that answers with another key is refused. | `"SHA256:..."` |
| `root` | none, required | The absolute folder on the worker that holds the plan workspaces. As SFTP sees it. Linux: `/home/agentfleet/workspaces`. Windows: put a `/` before the drive and use forward slashes, for example `/C:/ProgramData/AgentFleet/Workspaces` (the folder `Setup-WorkerWorkspace.ps1` creates). | `"/C:/ProgramData/AgentFleet/Workspaces"` |
| `platform` | none, required | `linux` or `windows`. | `"windows"` |

A workspace with a missing or invalid key is rejected when the configuration is saved or loaded.

Which worker runs a step:

1. A step runs on a worker of its own tier that has a workspace.
2. If the tier has none, the tier above is used first, then the tier below.
3. The hub never holds a workspace. A step that asks for the heavy tier, on a fleet whose only heavy machine is the hub, runs on a standard or light worker that has a workspace.

You should see: the run log says which machine was used and why. The step's tier does not change.

Full guide: [update-backup-uninstall.md](update-backup-uninstall.md#updating-ollama).

##### Updating Ollama

The Setup tab of the Config panel has an **Ollama versions** panel. It lists each distinct Ollama address once, even when machines share it. For each address it shows whether it answers and its version (`GET /api/version` on that machine).

What the buttons do:

- **Check for updates** is the only thing that contacts GitHub.
  - It asks `https://api.github.com/repos/ollama/ollama/releases/latest` once.
  - It sends a generic user agent and no credentials.
  - It reads the tag, the publish date and the SHA-256 that GitHub lists for each file.
  - It keeps the answer in memory. Drafts and pre-releases are ignored.
  - Nothing contacts GitHub at start-up, on a timer, or when the page opens.
- **Update** (per machine) and **Update all** are enabled only when all of these are true:
  - The release has been checked.
  - The machine answers.
  - Its version is older than the release. The panel never downgrades and never reinstalls the same version.
  - An update method is set for the machine.
  - No plan is running or approved.
- A confirmation says that Ollama is restarted on the machine and model use is interrupted.
- Machines are updated one at a time, in the background. A second update cannot start while one runs.
- Each start and finish is written to the log with the machine, the old version and the new one.
- A machine with no update method shows the verified download address, its SHA-256 and the silent install command for its platform. You run it by hand.

How the download is protected:

- The backend builds the download address and file name from the checked release. It never takes them from the request.
- The version must be three plain numbers. The file name must be on a fixed list.
- Nothing runs before the file's SHA-256 equals the one in the release.
- A release that lists no digest for the file is refused.

The `ollamaUpdate` block:

```json
"ollamaUpdate": {
  "method": "ssh-linux",
  "host": "192.0.2.21",
  "port": 22,
  "user": "fleet-updater",
  "keyPath": "C:\\Users\\me\\.ssh\\fleet-updater",
  "hostKey": "SHA256:..."
}
```

| `method` | What it does |
|---|---|
| `none` (default) | The panel only shows the version and the manual steps. |
| `local` | Updates the machine the fleet runs on. **Windows only.** See the steps below. |
| `ssh-linux` | Updates a Linux machine with systemd, over SSH. Needs `host`, `user`, `keyPath` and a pinned `hostKey` (`SHA256:...`). A machine with another key is refused. |

What `local` does, in order:

1. Downloads `OllamaSetup.exe` into a new temporary folder.
2. Checks its SHA-256.
3. Stops the `ollama` and `ollama app` processes.
4. Runs the installer silently (`/SILENT /NORESTART`).
5. Waits up to five minutes for the machine to report the new version. If nothing answers, it starts `ollama serve` hidden.
6. Deletes the temporary folder.

`local` is not offered when the fleet runs as a Windows service. The installer would put Ollama in the service account's profile. Run the fleet as a scheduled task, or update by hand.

Windows machines other than the fleet's own, and macOS, are not updated from the panel. They get the manual steps.

**The `ssh-linux` account.**

- It is not the worker workspace account. That account is deliberately unprivileged. It is refused if it has administrator rights.
- Make a separate account for updates. Allow key login only.
- Give it passwordless sudo for exactly these commands and nothing else. Replace `fleet-updater` and the home folder. The file is always `~/.ollama-update/ollama-linux-amd64.tar.zst`.

```
fleet-updater ALL=(root) NOPASSWD: /usr/bin/true, \
  /usr/bin/systemctl stop ollama, /usr/bin/systemctl start ollama, \
  /usr/bin/rm -rf /usr/lib/ollama, \
  /usr/bin/tar -I zstd -xf /home/fleet-updater/.ollama-update/ollama-linux-amd64.tar.zst -C /usr
```

The machine needs `curl` and `zstd`. The fleet does these steps in order:

1. Checks `sudo -n true`, `curl` and `zstd`.
2. Downloads the file with `curl -fsSL` into `~/.ollama-update` (mode 700).
3. Checks it with `sha256sum -c`.
4. Runs `sudo systemctl stop ollama`.
5. Runs `sudo rm -rf /usr/lib/ollama`.
6. Runs `sudo tar -I zstd -xf <file> -C /usr`.
7. Runs `sudo systemctl start ollama`.
8. Waits for the new version, then removes the file.

More about these steps:

- Each sudo command runs as `sudo -n`. A missing sudo rule fails at once instead of waiting for a password.
- Systemd override files are left alone.
- If a step fails after Ollama was stopped, the fleet tries to start it again. The job says exactly what failed.
- To read the host key fingerprint to pin, run `ssh-keyscan` and `ssh-keygen -lf -` against the machine. Do this on a network you trust.

The block is kept when the Config panel saves the machines. A hand edit applies at start-up.

##### Starting Junie Local

Junie Local's gateway can stop, for example after a restart of the computer. The machines list then shows the machine as down, with "nothing listens on port ...". For a machine that runs Junie Local on the backend's own computer, a **Start Junie Local** button shows under that line. The fleet never starts the gateway by itself: only a press of the button does.

The button shows when all of these are true:

- The machine's `api` is `junie`.
- Its address is on the backend's own computer (`127.0.0.1` or `localhost`).
- Its port is the one Junie Local's own settings name for its gateway (19239 when they name none).
- Junie Local's program is installed next to its settings file (see `FLEET_JUNIE_SETTINGS`), and its install is finished.
- The health check found nothing listening at the machine's address.

What a press does:

1. It checks the first four again. It runs nothing when one of them is false, when the gateway already answers, when another start is under way, or when a start was run in the last five minutes.
2. It runs `junie-local control start`. The program is the one in the folder of the installed version: the version the `current` file next to the settings file names, or the highest finished version when there is no `current` file. A `current` file that names anything else, or a version whose install is not finished, gives no start.
3. The arguments are the fixed words `control` and `start`. No shell and no window are used, the fleet's own engine keys are left out of the program's environment, and the program gets one minute to finish. Nothing it prints is read.
4. It asks the gateway for its model list every two seconds, for up to ninety seconds. The gateway stays up when its model unloads and answers this at once, so a list means the start worked.

You should see: one sentence under the machine. It says the gateway started, or that nothing was run and why, or that the program ran and the gateway did not come up (with the program's exit code). The machine turns ready on the next status read.

What a request can and cannot do:

- A request names a machine of the saved config and nothing else. Its body and query are ignored, so it cannot choose a program, an argument, a folder or an address.
- The answers and the log never hold the key, a file path or an address. The version is shown as a number such as `0.4.6`.
- The routes, `GET` and `POST /api/machines/{name}/engine`, are listed in [http-api.md](http-api.md#health-and-status).

##### Junie Local settings that suit the fleet

The fleet reads Junie Local's own settings only for its key and its gateway port, and never changes them. These are recommendations for you to set in Junie Local itself, where it has such a setting. The fleet has no setting for any of them.

- **Answer one request at a time.** If Junie Local lets you set how many requests it answers at once (parallel slots), keep it at one: the fleet's waits and timings are worked out for a machine that answers one request at a time. A request that arrives while another runs waits in the engine's queue, and the machines list says how many wait.
- **Keep its prefix cache on.** The calls of one step start with the same prompt, and an engine that keeps what it has already read does not read it again on the next call. The `model timings` line of a round says how many of its prompt tokens came from the engine's cache (see [Reading a plan run](reading-a-plan-run.md)). If a long run of calls never reports any, the cache may be off, or the start of the prompt keeps changing, which the `prefix:` part of the same line shows.
- **Choose a context limit the graphics card holds.** The fleet cannot change the limit set in Junie Local. Pick a size the card holds with the model loaded, enter the same figure as the machine's `contextLength` so that the fleet shortens a longer conversation before it sends it (without one it is sent as it is), and watch the graphics memory free in the machines list while a plan runs.
- **Allow long requests.** A step can wait for the model to load and then for a long answer. Where Junie Local has its own limits on how long a request and a session may last, set them to at least 900 seconds for a request and at least 1800 seconds for a session. The fleet itself waits up to 900 seconds for an answer (`FLEET_NETWORK_TIMEOUT_SECONDS`), and a shorter limit in Junie Local would cut off a request the fleet still waits for. Leave the time after which it unloads an idle model at its default.
- **Keep the routing model small.** The routing question goes to the Ollama beside Junie Local (see `api` above). Junie Local needs the graphics card to itself, so the fleet asks that Ollama to run the routing model on the processor alone (see [One engine on the graphics card](#one-engine-on-the-graphics-card)). A small model keeps that answer quick; a large one makes every chat message wait for the processor.
- **Start the gateway before you run plans.** A step that finds its machine down waits and asks the machine again, until the run's deadline. Press **Start Junie Local** (see above), or start it yourself, and check that the machines list shows the machine as ready before you approve the plan, so that no step has to wait for it.

##### One engine on the graphics card

Junie Local and Magnitude size themselves to the graphics memory that is free when they load their model, and Ollama does the same for its own models. Neither sees what the other takes afterwards, so two of them on one card can fill it, slow to a crawl, or freeze and restart the computer. The fleet keeps Ollama off the card whenever a Junie Local or Magnitude machine on the same computer is about to be used:

- Before a chat request goes to the engine, before the question that loads its model at the start of a plan run, and before **Start Junie Local** runs the program, the fleet asks the Ollama beside it (port 11434) which models it has loaded. Every model that holds graphics memory is unloaded (`keep_alive` 0, the call the engine turn-off below uses), and the fleet looks again for up to fifteen seconds. A clear answer is trusted for three seconds, so a run of requests does not ask each time.
- If a model will not leave, nothing is sent to the engine and nothing is started. The request, the check or the button answers with the reason: which model, how much graphics memory it holds, and how to unload it (`ollama stop` with its name) or stop Ollama. A refused request fails with an HTTP 409 error whose message is that reason, and a refused check shows as `inference_http_409` in the machine's health (see [troubleshooting](troubleshooting.md#a-junie-local-or-magnitude-machine-is-turned-away-because-ollama-holds-the-graphics-card)).
- Two machines on one computer that run on different engines (Junie Local, Magnitude, Strata) are kept apart too: before one loads its model the fleet has the other unload, waits up to fifteen seconds while it is busy, and refuses the request when it does not clearly say yes. The fleet can stop a Magnitude only on its own computer, so beside a running Magnitude on another computer the other engine is refused until you stop Magnitude there.
- On the backend's own computer the fleet also watches engines that run there although no machine names them: a Magnitude that is installed and listens on its usual port (10100), and a Junie Local that listens on the port its own settings name. A Magnitude can come back by itself, for example through a scheduled task. Before another engine or an Ollama there loads a model, and before a model lab job takes the card, such an engine is asked to unload like a listed one. An engine that does not listen is not asked, and a Magnitude on another port or an unlisted Strata is not found.
- **Limit:** stopping Magnitude's model ends an answer it is giving. The fleet does not stop it under a request of its own, but it cannot see requests that other programs send to Magnitude: Magnitude's model list and its `status` command say whether a model is loaded, not whether it is answering. If you use Magnitude from another program, do not let the fleet use another engine on that computer at the same time.
- Before an engine on the backend's own computer loads its model, the fleet reads the memory of the NVIDIA card with `nvidia-smi`, after the others were asked off, and waits up to fifteen seconds for memory that is still being given back. When too little is free, or the memory cannot be read twice in a row, the request is refused with the figures. `freeGraphicsMemoryMiB` on the machine says how much must be free. Without it, everything else on the card together may hold a quarter of it, and always 2048 MiB: a desktop with its programs usually stays below that, and a model worth a machine of its own does not. This rule cannot know the size of your model, so set the figure when the model needs most of the card: load it once with nothing else running, and compare the memory in use before and after. Several cards count as one, added together. On a computer without an NVIDIA card, and for an engine on another computer, nothing is read.
- Before an Ollama on the backend's own computer loads a model for the fleet, the card is read by the same rule, with the same wait and the same refusal. What Ollama's own models hold does not count, because Ollama makes room among them itself. A model that Ollama has loaded already, and one that runs on the processor alone (`num_gpu` 0), is not checked. While Ollama is still loading a model for the fleet, its other requests go through without a reading, because the memory in use cannot be told from that model's. After a refusal, requests in the next ten seconds do not wait: they are refused at once while the card is still too full. `freeGraphicsMemoryMiB` on an Ollama machine replaces the general rule for the model that machine names. On a small card the general rule can refuse a small model beside a busy desktop: set the figure there. An Ollama on another computer is not checked.
- An engine whose own model is loaded fills the card for a good reason, and is let through. Junie Local and Strata say so themselves. Magnitude does not, so the fleet remembers for an hour, the time Magnitude keeps an idle model, that it sent it a request. When it does not know (after a restart of the backend, for example) and the card is too full, it asks the engine to unload once and reads again, so that request waits for the model to load again.
- An Ollama that is not running holds nothing, and the engine goes ahead. A model that runs on the processor alone is left as it is. For an engine on another computer, an Ollama that cannot be read from here does not hold the engine back.
- The routing question beside such an engine is asked with no graphics layers (`num_gpu` 0), so the routing model runs on the processor. After each answer the fleet reads what Ollama holds. If the routing model is on the card after all, it is unloaded, and the routing question is not asked again until the fleet configuration is applied again or the backend restarts: chat messages then go to the hub, as they do when Ollama is not running. Plan runs never use the routing model.
- The Setup tab warns when an Ollama model holds graphics memory beside such an engine. It also tells a routing model that Ollama lists but whose weights file is not on disk from one that is there: Ollama lists a model from its manifest alone, so a download that was cut short still looks installed, and the model then fails to load. The files are looked at only for an Ollama on this computer, in the folder `OLLAMA_MODELS` names (else `.ollama/models` in your user folder). A recent Ollama keeps its model records in two folders there, `manifests` and the newer `manifests-v2`, and a model can be in both: it counts as whole when either record lists only files that are on disk, so an old stale record never reports a working model as broken.
- Ollama does not need to run beside Junie Local or Magnitude. Without it, every chat message goes to the hub, and the Setup tab says so as information, not as a failure.

You should see: in the backend log, one line each time the card changes hands, such as "Graphics card of this computer for: Strata. Unloaded: the model of Junie Local. Memory in use before: 14000 of 16376 MiB, after: 1900 of 16376 MiB. Result: it may use the card.", or the refusal with its reason. Later requests to the same engine leave no such line. The memory is "not read" on another computer or without an NVIDIA card. Magnitude confirms a stop also when it had no model loaded, so it can be named without having held one. The fleet cannot stop another program from loading an Ollama model while the engine already holds the card (for example by hand, or from Ollama's app starting at login); it clears the card at the engine's next request. Other programs that use the card, such as an image tool or a training program of your own, are not asked to stop. The memory they hold is seen when an engine or an Ollama on the backend's computer is about to load a model for the fleet, not when they start afterwards. The model lab's own training job is: it has the card to itself until it ends (see [Fine-tuning](model-variants.md#fine-tuning)).

#### `tools`

Switch a tool off with:

```json
"tools": { "run_command": { "enabled": false } }
```

A tool that is not listed is on. See [tools-and-mcp.md](tools-and-mcp.md) for the names.

##### `webFetch`

The optional `webFetch` entry sets the addresses that `web_fetch` may read.

```json
"tools": {
  "webFetch": { "enabled": true, "allowedInternalHosts": [], "allowedHosts": ["docs.example.com", "*.example.com"] }
}
```

| Field | Default | Meaning | Example |
|---|---|---|---|
| `enabled` | `true` | Whether `web_fetch` is on. | `false` |
| `allowedInternalHosts` | empty | Exact host names or IP addresses of trusted internal servers that `web_fetch` may read. Fleet node addresses stay blocked. | `["docs.internal"]` |
| `allowedHosts` | empty | Limits every fetch and redirect to these hosts. Empty means any public host that passes the address guard. | `["*.example.com"]` |

How `allowedInternalHosts` works:

- Leave it empty unless `web_fetch` must read a trusted internal documentation server.
- An internal host must be listed here, even if it is also in `allowedHosts`.
- Fleet node destinations stay blocked.

How `allowedHosts` matches:

- An entry is an exact host name, an IP literal or a wildcard such as `*.example.com`.
- A wildcard matches subdomains at any depth. It does not match `example.com` itself. List that name separately.
- Matching ignores case and a trailing dot.
- Entries are trimmed, lower-cased, deduplicated and sorted when loaded or saved.
- Unicode names are stored in their punycode form.
- Schemes, paths, ports, spaces and a bare wildcard are rejected.

How the keys are read:

- Property names are read without regard to case. `AllowedHosts` and `allowedHosts` are the same property.
- The tools key `webFetch` is read the same way. If both `webFetch` and `WebFetch` are present, `webFetch` wins.
- The lists are edited in the file. The Config panel keeps them when you save tool switches.

#### `mcpServers`

The shape is the same as VS Code's `mcp.json`.

| Field | For | Meaning |
|---|---|---|
| `type` | both | `stdio` (a program the backend starts) or `http` (a remote server) |
| `command`, `args`, `env` | stdio | What to run. `${env:NAME}` in any value is replaced with that environment variable. |
| `url`, `headers` | http | Where to connect. `${env:NAME}` works here too. |
| `enabled` | both | `false` keeps the entry but does not connect |

#### `customTools`

Custom tools are made from a command. You usually add them in **Config > Tools > Your own tools**. See [tools-and-mcp.md](tools-and-mcp.md#how-to-add-your-own-command-tool).

| Field | Default | Meaning |
|---|---|---|
| (the key) | none | The tool's name: 2 to 48 lowercase letters, digits or underscores. It must not be a built-in tool's name. |
| `description` | none | What the tool does. The model reads this to decide when to use it. |
| `command` | none | The command line, with `{name}` placeholders for what the model fills in. The program (first word) is fixed. |
| `parameters` | none | One `{ "name", "description", "required" }` per placeholder. |
| `workingDirectory` | the backend's working folder | Where it runs. It may contain placeholders. |
| `timeoutSeconds` | 120 | 1 to 600. |
| `readOnly` | `false` | It changes nothing, so it stays available while a plan waits for approval. |
| `enabled` | `true` | Offered to the model. |

#### `sandbox`

This sets where `run_sandboxed_code` runs its container. See [tools-and-mcp.md](tools-and-mcp.md#the-sandbox).

| Field | Default | Meaning |
|---|---|---|
| `mode` | `auto` | `auto`, `local`, `ssh` or `off`. |
| `host` | none | `ssh` mode: the machine with Docker. |
| `port` | 22 | `ssh` mode: its SSH port. |
| `user` | the current user | `ssh` mode: the account to log in as. |
| `keyPath` | `~/.ssh/id_ed25519` | `ssh` mode: the private key. |
| `sudo` | `false` | `ssh` mode: run Docker through sudo. |
| `hostKey` | none | `ssh` mode: that machine's SSH host key fingerprint (`SHA256:...`). The Sandbox tab saves it after a test. A machine with another key is refused. Missing means any key is accepted. |
| `timeoutSeconds` | 20 | How long a snippet may run, 1 to 120. |

The `SANDBOX_*` environment variables give the same values when the file does not. See [Environment variables](environment-variables.md).

#### `history`

This sets how long the durable record keeps chats. See [context.md](context.md#keeping-it-small).

| Field | Default | Meaning | Example |
|---|---|---|---|
| `deleteAfterDays` | 0 (keep everything) | Delete a chat and its record once nothing has happened in it for this many days, 1 to 3650. A chat that an unfinished plan runs in is kept. | `90` |

#### `plan`

This is optional routing for the steps of a plan. `testWriterNode` only matters when tests-first planning is on. Turn tests-first on with `FLEET_PLAN_TEST_FIRST=on`. See [planning.md](tests-first.md).

| Field | Default | Meaning | Example |
|---|---|---|---|
| `testWriterNode` | `auto` | Who writes tests steps. See the table below. | `"step"` |
| `heavyStepsOnHub` | `false` | Whether the hub's model writes heavy steps in Conservative mode. See below. | `true` |

| Value | Who writes the tests |
|---|---|
| `"auto"` (also when missing or `null`) | The fallback node (the hub), when the recovery scope and the fleet mode allow it. When they do not, a non-hub heavy-tier node. When there is none, the step's own model. |
| `"step"` | The step's own model, as for any other step. |
| a node name | That non-vision node. If it is the hub, the recovery scope and the fleet mode still apply, as for `"auto"`. |

More about `testWriterNode`:

- Any other word is refused when the config is loaded or saved.
- A node named here that the fleet does not have falls back to `"auto"` at run time.
- You can change it on the **Run limits** tab, under "Who writes the tests in a tests-first plan". The tab also shows what Automatic picks now.

You should see: the run log names the writer, and whether it came from the setting or the default. Look at the `harness-options` line and at each tests step's `attempt-started` line.

More about `heavyStepsOnHub`:

- It matters in Conservative [Hub mode](adding-machines.md#hub-mode) only. In Aggressive mode the hub already takes unpinned steps from the first attempt.
- When it is on, the hub's model writes a step of the `heavy` tier from the first round to the last. The step's files and its check stay on a worker.
- A step pinned to a machine, a tests step, and a step whose recovery is worker only stay with the worker.
- The hub's model also reads new tests before they are fixed, when the second opinion is on for the tests step.
- When the hub is not ready, its graphics card is in use, or its model call fails, the step goes on with its worker's model.
- A change applies to the next step that starts. You can make it on the **Run limits** tab, under "Heavy steps".

You should see: a `machine-selected` line in the run log that says the hub writes the step, or why it does not.

#### `limits`

This block is optional. It holds the fleet-wide limits of a plan run. Every field is optional. The **Run limits** tab of the Config panel edits them. Each machine's card on the **Machines** tab has its own attempt time.

```json
"limits": {
  "attemptMinutes": 30,
  "stepMinutes": 240,
  "runHours": 8,
  "toolCallsPerRound": 25,
  "roundsPerStage": 3,
  "attemptsPerStep": 3,
  "modelWaitMinutes": 10
}
```

| Field | Range | Default | Environment variable | Meaning |
|---|---|---|---|---|
| `attemptMinutes` | 5 to 240 | 30 | `FLEET_PLAN_ATTEMPT_MINUTES` | The longest the model may work in one round of a step. The timer starts again for each round. An attempt is one conversation with a model and holds several rounds, so one attempt can run longer than this. The check is not counted. A machine's own [`attemptMinutes`](#nodes) wins over this one. |
| `stepMinutes` | 5 to 1440 | 240 | `FLEET_PLAN_STEP_MINUTES` | The working time one step gets before it stops with what it tried. This counts model calls and checks. It does not count waiting for a machine. |
| `runHours` | 1 to 48 | 8 | none | How long an approved run may go on. The deadline is set when the plan is approved, or when a run starts on a plan that has none. |
| `toolCallsPerRound` | 5 to 200 | 25 | `FLEET_PLAN_STEP_TOOL_ROUNDS` | How many tool-call iterations the model may make in one round before its turn ends and the step's check decides. |
| `roundsPerStage` | 1 to 10 | 3 | `FLEET_PLAN_ROUNDS_PER_RUNG` | How many rounds a step gets on each rung of the repair ladder before it climbs to the next. |
| `attemptsPerStep` | 1 to 10 | 3 | none | How many attempts a step gets before it is stopped. The plan's automatic retries come on top of this. So do the up to two extra attempts that a step earns when its failing-check count keeps dropping. |
| `modelWaitMinutes` | 1 to 1440 | 10 | none | How long a step waits for its own model when that is gone, before it borrows another machine's model. See [A machine goes down or slows down](plan-runs-reference.md#a-machine-goes-down-or-slows-down). |

Which value applies:

1. The value in the `limits` block.
2. Else the environment variable, when it is set to a valid number.
3. Else the default.

Leave a field out, or set it to `null`, to go back to the environment variable or the default. A value out of range is refused when you save. The message gives the range.

When a change applies, without a restart:

| Limit | Read |
|---|---|
| Fleet-wide limits | When a run starts. A run that is going on keeps the ones it started with. |
| A machine's `attemptMinutes` | When each attempt starts. |
| `runHours` | When a plan is approved. |
| `toolCallsPerRound` | On each model round. |

You should see: each run's `harness-options` line in the run log ends with the limits in effect. It also names where each came from: `fleet`, `environment` or `default`. Each `attempt-started` line ends with that attempt's time limit and its source: `machine`, `fleet`, `environment` or `default`.

#### `chatApprovals`

This sets whether ordinary chat asks you before it runs a tool.

| `mode` value | What happens |
|---|---|
| `off` | Tools run without asking. |
| `risky` (default) | Chat asks before `run_command`, `run_git_command` and `http_request` run. |
| `all` | Chat asks before every tool that is not read-only or fleet bookkeeping. |

Rules that hold at every level:

- Read-only tools and the fleet's bookkeeping calls never wait.
- Approved plan runs stay unattended.

Choose a level and a wait time in the **Tools** tab of the Config panel.

| Field | Default | Meaning |
|---|---|---|
| `mode` | `risky` | `off`, `risky` or `all`, in any letter case. It takes precedence over `enabled`. An unknown value is rejected on save and treated as `all` on load. |
| `enabled` | derived | For older files and readers. In a block without `mode`, `true` means `all` and `false` means `off`. A block with neither `mode` nor `enabled` uses `risky`. A save writes both fields. `enabled` is true unless the level is `off`. |
| `timeoutSeconds` | 240 | How long a call waits for an answer before it is refused. A value outside 30 to 280 is brought into that range. |

Why 280 is the top: the web proxy drops a stream that stays silent for 300 seconds. The chat is silent while a call waits.

What happens to a call:

- A call that is rejected, or not answered in time, does not run.
- The model is told so and carries on. It can say what did not run.
- The web UI shows each waiting call as a card with **Approve** and **Reject**. The card is on the chat page and on the live view. A request that arrives while you look at the other page is still seen.
- A chat started from VS Code is asked too. The extension shows its own Allow and Refuse prompt. The web UI card still works.
- Waiting calls are listed at `GET /api/approvals`. Answer them with `POST /api/approvals/{id}/approve` or `/reject`. See the [HTTP interface](http-api.md).

Two things to know:

- **Migration.** A file without a `chatApprovals` block now asks before shell, Git and HTTP calls in chat. To keep the old behaviour, set `"chatApprovals": { "mode": "off" }`. A block that already has `enabled` keeps its meaning.
- **MCP servers and your own command tools are outside `risky`.** Choose `all` when you connect tools that can fetch or run things.

A script or another client that calls the chat endpoint directly has nothing to answer approvals. At the default level, a shell, Git or HTTP call is held for the wait (240 seconds by default) and then refused. For such callers choose `"mode": "off"`. Choose `all` only when the client does answer approvals.

#### `notifyUrl`

This is optional. It is off when missing. It is an address on the private network. The fleet sends it one small JSON message (`POST`) when a plan needs you.

The message is sent when:

- A step was parked.
- The run ended with steps waiting.
- The plan is done.
- The run deadline passed.

See [planning.md](planning.md).

| Rule | Detail |
|---|---|
| Allowed addresses | Loopback, private, link-local, a Tailscale address, or a name that resolves to one. The fleet is LAN-only. A public address is refused when the file loads. |
| Redirects | Not followed. |
| Credentials | There is no way to put a user name or password in the address. |
| Content of the message | The event, the plan's id and title, the step's number and title, the counts of done, parked and total steps, and a cause word. Never a file's contents or a check's output. |
| Where to edit | In the file. A save from the Config panel keeps it. |
| When a change applies | After the backend restarts. The notifier is built once, at start-up. |

#### `weeklyProbe`

This is off when missing. When it is on, the fleet measures the worker machines' context fit once a week, inside a window you set. It says so when a machine's fit has got worse since its last measurement. The measurement is the same as the fit check in the lab, started on a timer.

| Field | Default | Meaning | Example |
|---|---|---|---|
| `enabled` | `false` | `true` measures the workers once a week. Otherwise nothing is measured on a timer. | `true` |
| `dayOfWeek` | `"sunday"` | The day the window opens, as an English name, in any letter case. Anything else means `"sunday"`. | `"saturday"` |
| `startHour` | 2 | The hour the window opens, 0 to 23, in the machine's local time. Anything else means 2. | `1` |
| `hours` | 4 | How long the window stays open, 1 to 12. It may run past midnight. Anything else means 4. | `6` |

When a machine is measured:

- Its newest measurement is more than six days old, or there is none.
- The window is open.
- The fleet measures one machine at a time.
- A machine is skipped while a plan is running or approved. It is also skipped while it has a model loaded in memory, or when the measurement is refused for another reason.
- A skipped machine is tried again at the next check. The check runs every ten minutes, in the same window.
- No new measurement starts once the window has closed. A measurement that is already running is not cut short.

Which machines are never measured this way:

- The hub. It is the machine the backend runs on and the node that plans fall back to.
- Vision machines.
- OpenAI-compatible servers.

What counts as worse. The fit is worse than at the previous measurement of the same model when one of these is true:

- The recommended context size went down by at least one size.
- The model no longer fully fits on the graphics card.
- The speed at one size fell by more than a quarter.

A first measurement, or a machine whose model has changed, is never a regression.

You should see, when a fit is worse:

- A warning named "Weekly fit measurement" on the Setup tab, with the reason.
- If `notifyUrl` is set, one message to that address. It names the machine and the model. It gives the reason with the old and new numbers, where it has them. It says the change is about speed only, not coding skill.
- A regression is sent once. One that is still there the following week is not sent again.

State and status:

- The last run and any open regression are kept in `weekly-fit-state.json`, next to the measurement history.
- `GET /api/lab/weekly` shows the settings, the next window, the last complete run, and each worker's last measurement and any open regression. See the [HTTP interface](http-api.md).
- The block is read and saved through `GET` and `PUT /api/fleet-config`, like the other blocks.
- The Setup tab of the Config panel has the switch, the day, the start hour, the window length and this status.

#### `engines`

What the fleet does with the engines its machines run on (Ollama, Magnitude, Junie Local, Strata). On one computer these share the
graphics card, and an engine keeps its model in memory for a while after its last request: Ollama for its keep-alive (5 minutes
by default), Junie Local for 10 minutes, Magnitude for an hour. So after you switch a machine to another engine, the old one can
hold the memory the new one needs, and the new engine's first request fails, crawls or pushes something else out.

| Field | Default | Meaning | Example |
|---|---|---|---|
| `turnOffUnused` | `true` | After a save that switches a machine to another engine, turn off the engines that machine no longer uses. `false` leaves every engine as it is. | `false` |

```json
"engines": { "turnOffUnused": false }
```

When it happens. Only after a save from the Config panel that changed a machine's `api` or its `url`. Not when the backend starts,
and not after a save that changes neither (a new model, a context size, a tier). It runs after the save has been applied, in the
background: the save never waits for an engine and never fails because of one.

What is turned off. On each computer a switched machine pointed at, before or after the save, every engine that no machine uses
any more:

- An engine is one server: a computer and a port. Every address of the backend's own computer (`127.0.0.1`, `localhost`, its
  name) counts as one computer.
- A Magnitude, Junie Local or Strata machine also uses the Ollama beside it (port 11434), for the routing model and downloads. That Ollama
  keeps running. Only the models that no machine names on it any more are unloaded from it, and never the routing model
  (`triageModel`). Whatever it holds in graphics memory is unloaded before the engine is asked for anything, as
  [One engine on the graphics card](#one-engine-on-the-graphics-card) describes.
- A machine turned off by its setting (`visionMode` `off`) uses nothing.

How each engine is turned off. Always through the engine's own controls, never by ending its process, so it keeps running and
loads a model again on its next request. Nothing needs starting again by hand.

| Engine | How | On another computer |
|---|---|---|
| Ollama | Each model to unload that it lists as loaded (`/api/ps`) is asked for with `keep_alive` 0. A model that is not loaded is not asked for, since that would load it. | The same, through its API. |
| Junie Local | Its gateway's own unload request (`POST /v1/unload`), with its key (see `FLEET_JUNIE_API_KEY`). It refuses while it answers a request; that is reported and the engine is left on. | The same, through its API. |
| Magnitude | Its command-line program, run as `magnitude models stop --json`: fixed arguments, no shell, the program found in its install folder or on `PATH` by its exact name. Its inference API has no unload request. | Left on: its control API answers on its own computer only. It gives its memory back after it has been idle. |
| OpenAI-compatible server | Left on: there is no common way to turn one off. | Left on. |

When nothing is turned off. Every engine is left as it is while a plan is running or approved, or while a long lab job runs (a
model comparison or training, a question to a trained model, a context-fit measurement, an Ollama update). An engine is also left on while the fleet has a model
request open to it. Requests that other programs send to the engine are not seen by the fleet; Junie Local refuses an unload
while it answers any request, the others are not asked.

You should see, after such a save: under the save message in the Config panel, "Turning off the engines this switch left
unused...", then one line per engine, such as "Turned off Junie Local on this computer: its model is unloaded, and it loads it
again on its next request.", "Unloaded 1 model from Ollama on this computer: qwen3:14b." or "Could not turn off Junie Local on
machine "gpu-box": it could not be reached.". A machine on another computer is named by its machine name, never by its address.
Each line is also written to the backend's log. `GET /api/fleet-config/engine-turn-off` answers with the latest report (see the
[HTTP interface](http-api.md)).

The setting is read at each such save. Like the rest of the file, a hand edit to it applies after the backend restarts. A save from
the Config panel keeps it. It is not shown in the panel.

### Environment variables

Moved to [environment-variables.md](environment-variables.md). It lists every variable the backend, the web UI and the scripts read, with defaults and examples.

### Windows tray configuration

`Install-FleetTray.ps1` writes `fleet-install.json` in the install root, next to the `backend` folder.

- The tray reads this record to find the install and its two programs.
- It contains no credentials.
- When the file is absent, the tray derives the location and addresses from the registered backend and frontend, using the shared install resolver.
- An uninstalled release folder with `backend\AgentFleet.exe` beside `scripts` can also be opened as a portable install.

| Field | Meaning |
|---|---|
| `installRoot` | Absolute install folder |
| `backendUrl` | Backend address used for health and plan checks |
| `webUrl` | Web UI address opened in the browser |
| `backendTask` | Backend scheduled task name, or service name in Service mode |
| `frontendTask` | Frontend scheduled task name, or service name in Service mode |
| `mode` | `Task` or `Service` |
| `version` | Version recorded by the installer |

`scripts\Install-FleetTray.ps1` adds or updates the tray registration. It does not rebuild or copy the fleet.

| Option | Meaning |
|---|---|
| `-InstallRoot` | The install folder |
| `-BackendName`, `-FrontendName`, `-TrayName` | The names of the registered tasks or services |
| `-DesktopShortcut` | Also make a desktop shortcut |
| `-DryRun` | Show what would change |
| `-Uninstall` | Remove the tray registration |

How the tray starts:

- The task and the shortcuts launch the tray directly with `powershell.exe -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -STA -File "<scripts>\tray\Fleet-Tray.ps1"`.
- Shortcuts add `--open` and use a minimized window style.
- `--open` opens or starts the fleet. `--close` closes it.
- `Install-Autostart.ps1` adds the tray unless you pass `-NoTray`. It removes the tray on uninstall.
- Keep the scripts folder in place. The task and the shortcuts run from it.
- Linux and macOS are unchanged.

For isolated scripted checks:

- Set `FLEET_TRAY_NO_BROWSER=1` in the tray's environment. Open then records the web URL in `<install-root>\tray-open-url.txt` and launches no browser.
- The resident tray records its PID in `tray.pid` for cleanup.
- `-StartMenuFolder` and `-DesktopFolder` let installer checks keep shortcuts in a temporary folder.

### Ports

| Port | What |
|---|---|
| 3000 | Web UI |
| 8000 | Backend (also `@fleet`'s address) |
| 11434 | Ollama on each machine |

### HTTP interface

Moved to [http-api.md](http-api.md). It lists the paths the backend answers on port 8000.

Next: [Environment variables](environment-variables.md), [HTTP interface](http-api.md), then [Tools and MCP servers](tools-and-mcp.md).
