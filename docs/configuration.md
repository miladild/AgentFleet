# Configuration

> **At a glance**
> - **What this page is for:** changing how the fleet behaves, and looking up what each setting means.
> - **Who needs it:** the person who runs the [hub](glossary.md) and adds or tunes [worker](glossary.md) machines.
> - **Time:** 5 minutes for a task section. The Details part is a reference; you do not read it from start to end.
> - **You need first:** a running fleet (see [getting-started.md](getting-started.md)).

## The 5 settings most people change

1. **Machines** (`nodes`). Which computers do the work, and which model each one serves. See [Set limits per machine](#set-limits-per-machine) and [adding-machines.md](adding-machines.md).
2. **Attempt time** (`limits.attemptMinutes`). How long one round of model work in an attempt may run. A slow machine needs more. See [Change how long a step may run](#change-how-long-a-step-may-run).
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

- A few settings that belong to the computer rather than the fleet exist only as environment variables. See [Environment variables](#environment-variables).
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
| `attemptMinutes` | The time one round of model work may take inside an attempt (an attempt is one conversation with a model and holds several rounds; the check is not counted). Default 30 minutes. |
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

A run that is going on keeps the limits it started with. The next run uses the new ones. See [`limits`](#limits) for all six limits.

## Choose who writes tests

This applies only when tests-first planning is on (`FLEET_PLAN_TEST_FIRST=on`). See [planning.md](planning.md#tests-first).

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

Everything below is reference. The sections keep their names so that links from other pages still work.

### Reference table: the settings you are most likely to look up

| Name | Default | Meaning | Example |
|---|---|---|---|
| `limits.attemptMinutes` | 30 | Longest one model attempt, 5 to 240 | `"attemptMinutes": 45` |
| `limits.stepMinutes` | 240 | Working time of one step, 5 to 1440 | `"stepMinutes": 120` |
| `limits.runHours` | 8 | Length of an approved run, 1 to 48 | `"runHours": 12` |
| `limits.toolCallsPerRound` | 25 | Tool-call rounds in one attempt, 5 to 200 | `"toolCallsPerRound": 40` |
| `limits.roundsPerStage` | 3 | Rounds per rung of the repair ladder, 1 to 10 | `"roundsPerStage": 4` |
| `limits.attemptsPerStep` | 3 | Attempts a step gets, 1 to 10 | `"attemptsPerStep": 4` |
| node `attemptMinutes` | the fleet limit | Attempt time for one machine, 5 to 240 | `"attemptMinutes": 90` |
| node `contextLength` | 32768 | Most tokens the model may see | `"contextLength": 24576` |
| node `tier` | `standard` | `heavy`, `standard` or `light` | `"tier": "heavy"` |
| node `visionMode` | `ondemand` | `off`, `ondemand` or `always` | `"visionMode": "off"` |
| node `thinking` | `off` | `off` or `model` | `"thinking": "model"` |
| `plan.testWriterNode` | `auto` | Who writes tests steps | `"testWriterNode": "step"` |
| `chatApprovals.mode` | `risky` | `off`, `risky` or `all` | `"mode": "all"` |
| `chatApprovals.timeoutSeconds` | 240 | Wait for an answer, 30 to 280 | `"timeoutSeconds": 120` |
| `history.deleteAfterDays` | 0 (keep all) | Delete idle chats after this many days | `"deleteAfterDays": 90` |
| `sandbox.mode` | `auto` | `auto`, `local`, `ssh` or `off` | `"mode": "off"` |
| `sandbox.timeoutSeconds` | 20 | How long a snippet may run, 1 to 120 | `"timeoutSeconds": 30` |
| `notifyUrl` | off | Private address that gets a message when a plan needs you | `"notifyUrl": "http://192.0.2.10:8080/fleet"` |
| `weeklyProbe.enabled` | `false` | Measure context fit once a week | `"enabled": true` |
| `FLEET_CONFIG_PATH` | next to the program | The config file | `D:\fleet\fleet.config.json` |
| `FLEET_NETWORK_TIMEOUT_SECONDS` | 900 | Wait for one model reply, 10 to 900 | `600` |
| `FLEET_HEALTH_PROBE_TIMEOUT_SECONDS` | 3 | Health probe timeout, 1 to 30 | `5` |
| `FLEET_HEALTH_CACHE_SECONDS` | 10 | How often machines are probed, 1 to 300 | `30` |
| `SHELL_EXECUTION_TIMEOUT_SECONDS` | 120 | How long one `run_command` may run, 1 to 600 | `300` |
| `FLEET_PLAN_STEP_TOOL_ROUNDS` | 25 | Fallback for `limits.toolCallsPerRound` | `40` |
| `FLEET_PLAN_STEP_MINUTES` | 240 | Fallback for `limits.stepMinutes` | `120` |
| `FLEET_PLAN_ATTEMPT_MINUTES` | 30 | Fallback for `limits.attemptMinutes` | `45` |
| `FLEET_PLAN_ROUNDS_PER_RUNG` | 3 | Fallback for `limits.roundsPerStage` | `4` |
| `FLEET_PLAN_EDIT_CHECK` | `on` | Check after each file edit | `off` |
| `FLEET_PLAN_TEST_FIRST` | `off` | Tests-first planning | `on` |
| `FLEET_PLAN_FAIL_FIRST` | `off` | Fail-first evidence for changed tests | `warn` |
| `FLEET_CONTEXT_LENGTH` | 32768 | Context size when a node sets none | `16384` |
| `FLEET_TELEMETRY` | `off` | `file` or `otlp` writes span records | `file` |
| `PORT` | 3000 | Web UI port | `3001` |

The sections below give the full text for each setting, and the ones the table leaves out.

### The file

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
  "chatApprovals": { "mode": "risky", "enabled": true, "timeoutSeconds": 240 },
  "weeklyProbe": { "enabled": false, "dayOfWeek": "sunday", "startHour": 2, "hours": 4 },
  "notifyUrl": "http://192.0.2.10:8080/fleet"
}
```

| Field | Meaning |
|---|---|
| `triageModel` | The small model that decides which machine gets a request. It runs on the fallback node, so install it there. Not used when there is only one text node. |
| `mode` | `conservative` or `aggressive`. See [adding-machines.md](adding-machines.md#hub-mode). Changed from the web UI. |
| `planModeEnabled` | Plan mode on or off. Changed from the web UI. |

#### `nodes`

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

| Field | Meaning |
|---|---|
| `name` | 1 to 32 lowercase letters, digits or hyphens. Must be unique. It is what the router picks, and what the UI shows. |
| `url` | The machine's Ollama address, ending in `/v1`. Without it, `/v1` is added for you. |
| `model` | The model that machine serves, exactly as `ollama list` shows it there. |
| `purpose` | A note for humans. Shown in the UI; the router does not read it. |
| `tier` | `heavy`, `standard` or `light`. Missing means `standard`. Ignored for a vision node. |
| `vision` | Reads images. Used only when a message contains one. Never the fallback. |
| `fallback` | Exactly one node has this. Missing everywhere means the first heavy text node. |
| `contextLength` | The most tokens of conversation this machine's model may be asked to see (Ollama's `num_ctx`). A chat request asks for what it needs, up to this; a plan step asks for this full size from its first call. Missing means 32768 (or `FLEET_CONTEXT_LENGTH`). Lower it for a machine whose model spills out of graphics memory; see [planning.md](planning.md#how-much-a-model-sees) |
| `api` | `ollama` (default): Ollama's native API, which is what lets the fleet set the context size. `openai`: any OpenAI-compatible server (LM Studio, vLLM, llama.cpp); it then chooses its own context size |
| `caveman` | `off`, `lite`, `full` or `ultra`: asks this machine's model to answer more briefly while preserving useful detail and safety conditions. Missing means `off`. |
| `ponytail` | `off`, `lite`, `full` or `ultra`: asks this machine's model to make small, correct coding changes and avoid speculative work. Missing means `off`. |
| `visionMode` | Vision machines only. `ondemand` (the default when missing): the health check only asks the machine for its model list, so the vision model loads when an image arrives and leaves after Ollama's own idle time. `off`: nothing contacts the machine, so it takes no graphics memory; images get a note that says it is turned off. Its address and model are kept. `always`: checked like a text machine, so the model stays loaded. Before this setting existed a vision machine stayed loaded all the time, which is `always`; a vision machine without the setting now follows `ondemand`. Turn a machine off or on under Machines, or with `Set-FleetVision.ps1`. A machine that is turned off does not make the fleet's status degraded. |
| `thinking` | `off` (default) or `model`. A model that thinks before it answers is told not to (`off`); `model` leaves it to the model. A small model can spend its whole answer (4096 tokens) on thinking and end the turn with no tool call and no text: measured on a 9B worker, one turn in three. Choose `model` only for a machine whose model does better thinking. |
| `ollamaUpdate` | Optional. How the Setup tab may update Ollama on this machine. See [Updating Ollama](#updating-ollama). Missing means it cannot, and the Setup tab shows the manual steps instead. |
| `attemptMinutes` | Optional. The longest one plan-step attempt whose model runs on this machine may take, in minutes (5 to 240). Missing means the fleet-wide limit ([`limits.attemptMinutes`](#limits)). Give a slow machine more time without giving every machine more. Read when each attempt starts, so a change applies to the next attempt. |
| `workspace` | Optional. Where approved plan steps run their file tools and checks on this machine, over SSH. See [Worker workspace](#worker-workspace). Not allowed on the hub or a vision node. |

At least one text node (not vision) is required.

`caveman` and `ponytail` are prompt styles configured per machine, not skills installed on worker computers. The selected style follows a
request through fallback; set the same levels on machines that may hand work to each other when you want consistent
responses.

##### Worker workspace

Set it in **Config > Machines**, or by hand:

```json
"workspace": {
  "host": "192.0.2.21",
  "port": 22,
  "user": "fleetwork",
  "keyPath": "C:\\Users\\me\\.ssh\\fleetwork",
  "hostKey": "SHA256:...",
  "root": "D:/fleet-work",
  "platform": "windows"
}
```

| Key | Meaning |
|---|---|
| `host`, `port` | The worker's SSH address, without a user name or path. `port` defaults to 22. |
| `user` | A dedicated SSH account without admin rights, used only for plan work. |
| `keyPath` | The private key on the hub that logs in as that account. |
| `hostKey` | The worker's SSH host key fingerprint (`SHA256:...`), read on the worker itself. A machine answering with another key is refused. |
| `root` | The absolute folder on the worker that holds the plan workspaces: `/...` on Linux, `C:/...` on Windows (backslashes become forward slashes). |
| `platform` | `linux` or `windows`. |

A workspace with any of these missing or invalid is rejected when the configuration is saved or loaded.

A plan step whose tier has no worker with a workspace uses the nearest tier that has one: the tier above first, then the tier below. The run log says which machine was used and why, and the step's tier is unchanged. The hub never holds a workspace, so a step asked for the heavy tier on a fleet whose only heavy machine is the hub runs on a standard or light worker that has one.

##### Updating Ollama

The Setup tab of the Config panel has an **Ollama versions** panel. It lists each distinct Ollama address (machines that
share an address are listed once) with whether it answers and the version it reports (`GET /api/version` on that machine).

- **Check for updates** is the only thing that contacts GitHub. It asks `https://api.github.com/repos/ollama/ollama/releases/latest`
  once, with a generic user agent and no credentials, reads the tag, the publish date and the SHA-256 GitHub lists for each
  file, and keeps the answer in memory. Drafts and pre-releases are ignored. Nothing contacts GitHub at start-up, on a timer,
  or when the page opens.
- **Update** (per machine) and **Update all** are enabled only when the release has been checked, the machine answers, its
  version is older than the release (never a downgrade, never a reinstall of the same version), an update method is set for
  it, and no plan is running or approved. A confirmation says that Ollama is restarted on the machine and model use is
  interrupted. Machines are updated one at a time, in the background; a second update cannot start while one runs. Each start
  and finish is written to the log with the machine, the old version and the new one.
- A machine with no update method shows the verified download address, its SHA-256, and the silent install command for its
  platform, to run by hand.

The download address and file name are built by the backend from the checked release (the version must be three plain
numbers, the file name must be on a fixed list), never from the request. Nothing is run before the file's SHA-256 equals the
one in the release; a release that lists no digest for the file is refused.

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
| `local` | The machine the fleet runs on, **Windows only**. Downloads `OllamaSetup.exe` into a new temporary folder, checks its SHA-256, stops the `ollama` and `ollama app` processes, runs the installer silently (`/SILENT /NORESTART`), then waits up to five minutes for the machine to report the new version, starting `ollama serve` hidden if nothing answers. The temporary folder is deleted afterwards. It is not offered when the fleet runs as a Windows service, because the installer would put Ollama in the service account's profile; run the fleet as a scheduled task, or update by hand. |
| `ssh-linux` | A Linux machine with systemd, over SSH. Needs `host`, `user`, `keyPath` and a pinned `hostKey` (`SHA256:...`, a machine with another key is refused). |

Windows machines other than the fleet's own, and macOS, are not updated from the panel; they get the manual steps.

**The `ssh-linux` account.** It is not the worker workspace account: that account is deliberately unprivileged and is refused
if it has administrator rights. Make a separate account for updates, key login only, with passwordless sudo for exactly these
commands and nothing else (replace `fleet-updater` and the home folder; the file is always `~/.ollama-update/ollama-linux-amd64.tar.zst`):

```
fleet-updater ALL=(root) NOPASSWD: /usr/bin/true, \
  /usr/bin/systemctl stop ollama, /usr/bin/systemctl start ollama, \
  /usr/bin/rm -rf /usr/lib/ollama, \
  /usr/bin/tar -I zstd -xf /home/fleet-updater/.ollama-update/ollama-linux-amd64.tar.zst -C /usr
```

The machine needs `curl` and `zstd`. The fleet first checks `sudo -n true`, `curl` and `zstd`, then downloads the file with
`curl -fsSL` into `~/.ollama-update` (mode 700), checks it with `sha256sum -c`, runs `sudo systemctl stop ollama`,
`sudo rm -rf /usr/lib/ollama`, `sudo tar -I zstd -xf <file> -C /usr` and `sudo systemctl start ollama` (each run as `sudo -n`,
so a missing sudo rule fails at once instead of waiting for a password), waits for the new version, and removes the file. Systemd override files are left alone. If a step fails after Ollama was stopped, the fleet
tries to start it again, and the job says exactly what failed. Run `ssh-keyscan` and `ssh-keygen -lf -` against the machine,
on a network you trust, to read the host key fingerprint to pin.

The block is kept when the Config panel saves the machines. A hand edit applies at start-up.

#### `tools`

`"tools": { "run_command": { "enabled": false } }`. A tool that is not listed is on. See
[tools-and-mcp.md](tools-and-mcp.md) for the names.

The optional `webFetch` entry configures the addresses `web_fetch` may read:

```json
"tools": {
  "webFetch": { "enabled": true, "allowedInternalHosts": [], "allowedHosts": ["docs.example.com", "*.example.com"] }
}
```

`allowedInternalHosts` is empty by default. Add an exact host name or IP address only when `web_fetch` needs to read a
trusted internal documentation server. Fleet node addresses remain blocked. The list is edited in the file and is kept
when tool switches are saved in the Config panel.

`allowedHosts` is optional and empty by default, so public hosts that pass the address guard remain reachable. A non-empty
list limits every fetch and redirect to an exact host name, IP literal or wildcard such as `*.example.com`. The wildcard
matches subdomains at any depth but does not match `example.com` itself; list that name separately when needed. Matching
ignores case and a trailing dot. Entries are trimmed, lower-cased, deduplicated and sorted when loaded or saved; Unicode
names are stored in their punycode form; schemes, paths, ports, spaces and a bare wildcard are rejected. Property names in the file
are read without regard to case, so `AllowedHosts` and `allowedHosts` are the same property; the tools key `webFetch` is
read the same way (`WebFetch` carries its list too, and if both spellings are present the exact `webFetch` wins). An internal host must also pass `allowedInternalHosts`, and fleet
node destinations remain blocked. The Config panel keeps this file-configured list when saving tool switches.

#### `mcpServers`

Same shape as VS Code's `mcp.json`:

| Field | For | Meaning |
|---|---|---|
| `type` | both | `stdio` (a program the backend starts) or `http` (a remote server) |
| `command`, `args`, `env` | stdio | What to run. `${env:NAME}` in any value is replaced with that environment variable. |
| `url`, `headers` | http | Where to connect. `${env:NAME}` works here too. |
| `enabled` | both | `false` keeps the entry but does not connect |

#### `customTools`

Tools made from a command, usually from **Config > Tools > Your own tools**. See
[tools-and-mcp.md](tools-and-mcp.md#how-to-add-your-own-command-tool).

| Field | Meaning |
|---|---|
| (the key) | The tool's name: 2 to 48 lowercase letters, digits or underscores, not a built-in tool's name |
| `description` | What it does; the model reads this to decide when to use it |
| `command` | The command line with `{name}` placeholders for what the model fills in. The program (first word) is fixed |
| `parameters` | One `{ "name", "description", "required" }` per placeholder |
| `workingDirectory` | Where it runs; may contain placeholders. Missing means the backend's working folder |
| `timeoutSeconds` | 1 to 600, default 120 |
| `readOnly` | It changes nothing, so it stays available while a plan waits for approval |
| `enabled` | Offered to the model |

#### `sandbox`

Where `run_sandboxed_code` runs its container. See [tools-and-mcp.md](tools-and-mcp.md#the-sandbox).

| Field | Meaning |
|---|---|
| `mode` | `auto` (default), `local`, `ssh` or `off` |
| `host`, `port`, `user`, `keyPath`, `sudo` | For `ssh` mode: the machine with Docker, and how to log in to it with a key |
| `hostKey` | For `ssh` mode: that machine's SSH host key fingerprint (`SHA256:...`), saved by the Sandbox tab after a test. A machine answering with another key is refused. Missing means any key is accepted |
| `timeoutSeconds` | How long a snippet may run, 1 to 120 (default 20) |

#### `history`

How long the durable record keeps chats. See [context.md](context.md#keeping-it-small).

| Field | Meaning |
|---|---|
| `deleteAfterDays` | Delete a chat and its record once nothing has happened in it for this many days, 1 to 3650. `0` or missing keeps everything. A chat an unfinished plan runs in is kept. |

#### `plan`

Optional routing for tests steps when tests-first planning is on. See [planning.md](planning.md#tests-first).

| Field | Meaning |
|---|---|
| `testWriterNode` | Who writes tests steps: `"auto"`, `"step"` or the name of a configured non-vision node. Missing or `null` uses the built-in default, `"auto"`. `"auto"` uses the fallback node (the hub) when recovery scope and fleet mode allow it; when they do not, a non-hub heavy-tier node is used, or the step's own model when there is none. `"step"` always uses the step's own model, as for any other step. A named node writes the tests; if it is the hub, recovery scope and fleet mode still apply as for `"auto"`. Any other word is refused when the config is loaded or saved. Settings shows it on the Run limits tab as "Who writes the tests in a tests-first plan", with what Automatic picks now. The run log names the writer and whether it came from the setting or the default (`harness-options` and each tests step's `attempt-started` line). |

#### `limits`

Optional. The fleet-wide limits of a plan run. Every field is optional. The **Run limits** tab of the Config panel edits them,
and each machine's card on the **Machines** tab has its own attempt time.

```json
"limits": {
  "attemptMinutes": 30,
  "stepMinutes": 240,
  "runHours": 8,
  "toolCallsPerRound": 25,
  "roundsPerStage": 3,
  "attemptsPerStep": 3
}
```

| Field | Range | Default | Environment variable | Meaning |
|---|---|---|---|---|
| `attemptMinutes` | 5 to 240 | 30 | `FLEET_PLAN_ATTEMPT_MINUTES` | The longest one round of model work in an attempt (an attempt is one conversation with a model and holds several rounds; the check is not counted) may run. A machine's own [`attemptMinutes`](#nodes) wins over this one |
| `stepMinutes` | 5 to 1440 | 240 | `FLEET_PLAN_STEP_MINUTES` | The working time one step gets (its model calls and checks, not waiting for a machine) before it stops with what it tried |
| `runHours` | 1 to 48 | 8 | none | How long an approved run may go on. The deadline is set when the plan is approved (or when a run starts on a plan that has none) |
| `toolCallsPerRound` | 5 to 200 | 25 | `FLEET_PLAN_STEP_TOOL_ROUNDS` | How many rounds of tool calls one model attempt may make before its turn ends and the step's check decides |
| `roundsPerStage` | 1 to 10 | 3 | `FLEET_PLAN_ROUNDS_PER_RUNG` | How many rounds a step gets on each stage of the repair ladder before it climbs to the next |
| `attemptsPerStep` | 1 to 10 | 3 | none | How many attempts (conversations with a model) a step gets before it is stopped. The plan's automatic retries, and the up to two extra ones a step whose failing-check count keeps dropping can earn, come on top of this and are unchanged |

Which value applies: the value here, else the environment variable when it is set to a valid number, else the default. A value out
of range is refused when the configuration is saved, with the range in the message. Leaving a field out (or `null`) goes back to the
environment variable or the default.

When a change applies, without a restart: the fleet-wide limits are read when a run starts and hold for that run; a machine's
`attemptMinutes` when each attempt starts; `runHours` when a plan is approved; `toolCallsPerRound` on each model round. A run that
is going on keeps the fleet-wide limits it started with. Each run's `harness-options` line in the run log ends with the limits in
effect and where each came from (`fleet`, `environment` or `default`), and each `attempt-started` line ends with the attempt's time
limit and its source (`machine`, `fleet`, `environment` or `default`).

#### `chatApprovals`

The default is `risky`: ordinary chat asks before `run_command`, `run_git_command` and `http_request` run. `all` asks
before every tool that is not read-only or fleet bookkeeping; `off` runs tools without asking. Read-only tools and the
fleet's bookkeeping calls never wait. Approved plan runs stay unattended in every level. Choose a level and wait time
in the Tools tab of the Config panel.

| Field | Meaning |
|---|---|
| `mode` | `off`, `risky` or `all`, in any letter case. Takes precedence over `enabled`. Unknown values are rejected on save and treated as `all` on load. |
| `enabled` | Compatibility for older files and readers. In a block without `mode`, `true` means `all` and `false` means `off`. A block with neither `mode` nor `enabled` (for example only `timeoutSeconds`) uses the default level, `risky`. Saves write both fields, with `enabled` true unless the level is `off`. |
| `timeoutSeconds` | How long a call waits for an answer before it is refused. Missing means 240. A value outside 30 to 280 is brought into that range: the web proxy drops a stream that stays silent for 300 seconds, and the chat is silent while a call waits. |

Migration: a file without a `chatApprovals` block now asks before shell, Git and HTTP calls in chat. Set
`"chatApprovals": { "mode": "off" }` to keep the old behaviour. A block that already has `enabled` keeps its meaning, and a block with neither `mode` nor `enabled` uses the default level, `risky`.
MCP servers and command tools made in Config are outside `risky`; choose `all` when connecting tools that can fetch or run things.

A caller that uses the chat endpoint directly, from a script or another client with nothing to answer approvals, should
know that with the default level a shell, Git or HTTP call is held for the wait (240 seconds by default) and then refused.
For such callers choose `"mode": "off"`, or `all` when the client does answer approvals.

A call that is rejected, or not answered in time, does not run. The model is told so and carries on, and can say what did not
run. The web UI shows each waiting call as a card with **Approve** and **Reject** on the chat page and on the live view, so a
request that arrives while you look at the other page is still seen. A chat started from VS Code is asked too: the
extension shows its own Allow and Refuse prompt for it, and the web UI card still works. Waiting calls are listed at
`GET /api/approvals` and answered with `POST /api/approvals/{id}/approve` or `/reject`; see the [HTTP interface](#http-interface).

#### `notifyUrl`

Optional, off when missing. An address on the private network that gets one small JSON message (`POST`) when a plan needs
you: a step was parked, the run ended with steps waiting, the plan is done, the run deadline passed. See
[planning.md](planning.md). The fleet is LAN-only, so the address must be loopback, a private or link-local address, a
Tailscale address, or a name that resolves to one; a public address is refused when the file loads. Redirects are not
followed, and there is no way to put a user name or password in the address. The message carries the event, the plan's id
and title, the step's number and title, the counts of done, parked and total steps and a cause word, never a file's
contents or a check's output. It is edited in the file; a save from the Config panel keeps it. A changed address takes effect after the backend restarts, because the notifier is built once, at startup.

#### `weeklyProbe`

Off when missing. When it is on, the worker machines' context fit is measured once a week, inside a window you set, and the
fleet says so when a machine's fit has got worse since its last measurement. The measurement is the same one as the fit check
in the lab, started on a timer.

| Field | Meaning |
|---|---|
| `enabled` | `true` to measure the workers once a week. Missing or `false` means nothing is measured on a timer. |
| `dayOfWeek` | The day the window opens, as an English name such as `"sunday"`, in any letter case. Anything else means `"sunday"`. |
| `startHour` | The hour the window opens, `0` to `23`, in the machine's local time. Anything else means `2`. |
| `hours` | How long the window stays open, `1` to `12`. It may run past midnight. Anything else means `4`. |

A machine is measured when its newest measurement is more than six days old or there is none. The fleet measures one machine
at a time, and only while the window is open. A machine is skipped while a plan is running or approved, while it has a model
loaded in memory, or when the measurement is refused for another reason. A skipped machine is tried again at the next check,
every ten minutes, in the same window. No new measurement starts once the window has closed. A measurement that is already
running is not cut short by the window.

The hub is never measured this way. The hub is the machine the backend runs on, and the node the plans fall back to. Vision
machines and OpenAI-compatible servers are not measured either.

When a machine's fit is worse than at its previous measurement of the same model, the Setup tab shows a warning named "Weekly
fit measurement" with the reason, and, if `notifyUrl` is set, one message goes to that address. The message names the machine
and the model, gives the reason with the old and new numbers where it has them, and says it is about speed only, not coding skill. A regression is sent once:
one that is still there the following week is not sent again. The reasons are: the recommended context size went down by at
least one size, the model no longer fully fits on the graphics card, or the speed at one size fell by more than a quarter.
A first measurement, or a machine whose model has changed, is never a regression. The last run and any open regression are
kept in `weekly-fit-state.json`, next to the measurement history.

`GET /api/lab/weekly` shows these settings, the next window, the last complete run, and for each worker its last measurement
and any open regression (see the [HTTP interface](#http-interface)). The block is read and saved through
`GET` and `PUT /api/fleet-config` like the other blocks. The Setup tab of the Config panel in the web UI has the switch, the
day, start hour and window length, and this status.

### Environment variables

The backend reads these from its own environment, not from `.env.local`. When you run it with `npm run dev` or as a task,
set them in your user environment variables. For a Windows service set them on the service.

| Variable | Default | Meaning |
|---|---|---|
| `FLEET_CONFIG_PATH` | next to the backend program | The config file |
| `FLEET_CONTEXTS_DIR` | `contexts` next to the program | The durable record: one SQLite database with every conversation, tool call, decision, plan step, handoff and file hash. See [context.md](context.md) |
| `FLEET_SESSIONS_DIR` | `sessions` next to the program | Old JSON sessions, imported into the record once at startup |
| `FLEET_PLANS_DIR` | `plans` next to the program | Saved plans |
| `FLEET_FILES_ROOT` | the backend's working folder | What relative paths in file tools are relative to |
| `FLEET_ALLOWED_HOSTS` | none | Extra host names the backend answers to (comma separated). See [security.md](security.md) |
| `FLEET_FRONTEND_URL` | `http://localhost:3000` | Where the backend finds the web UI, used to check plan diagrams |
| `FLEET_NETWORK_TIMEOUT_SECONDS` | 900 | How long to wait for one model reply (10 to 900). Ollama sends nothing while a model writes a tool call such as a whole file, so a slow machine is silent for as long as it takes to generate the answer (up to 4096 tokens: about 6 minutes at 11 tokens a second); a shorter wait throws that work away |
| `FLEET_HEALTH_PROBE_TIMEOUT_SECONDS` | 3 | Health probe timeout (1 to 30) |
| `FLEET_HEALTH_CACHE_SECONDS` | 10 | How often nodes are probed (1 to 300) |
| `SHELL_EXECUTION_TIMEOUT_SECONDS` | 120 | How long one `run_command` may run |
| `FLEET_PLAN_STEP_TOOL_ROUNDS` | 25 | How many rounds of tool calls one model turn at a plan step may make before it ends and the step's check decides (5 to 200) |
| `FLEET_PLAN_STEP_MINUTES` | 240 | The most one plan step may work (its model calls and checks, not waiting for a machine) before it stops with what it tried (5 to 1440). A backstop: what stops a step that is not getting anywhere is the repair ladder, and a step that is getting closer is not stopped for how long it has been at it |
| `FLEET_PLAN_ATTEMPT_MINUTES` | 30 | The longest one round of model work (its tool calls, not the check) may run (5 to 240). A slow machine, 11 tokens a second, needs most of 20 minutes for a round that writes a test file |
| `FLEET_PLAN_ROUNDS_PER_RUNG` | 3 | How many rounds (the model works, then the approved check runs) a plan step gets on each rung of the repair ladder before it climbs to the next (1 to 10) |
| `FLEET_PLAN_EDIT_CHECK` | `on` | Runs the step's check after each file edit a worker model makes, inside the same round. An edit that stops a project that loaded from loading is undone and the model is told why; a run that stops improving goes back to its best state. Set to `off`, `false` or `0` to switch it off. Not used for tests steps, for a step with no check, or on the hub |
| `FLEET_PLAN_EDIT_CHECK_SECONDS` | 20 | The longest one check after an edit may take (5 to 120). A check that takes longer, or fails to run, switches the check off for the rest of that round, and the edits made stay as they are |
| `FLEET_PLAN_EDIT_CHECK_PATIENCE` | 3 | How many edits in a row may fail to improve the check result before the files go back to the best state so far (1 to 10) |
| `FLEET_HARNESS_ENABLE_FILE_GUARD` | `true` | A plan step's model may not change the project's dependencies or settings unless the step lists the file: writes to `package.json`, lock files, `tsconfig*.json` and `node_modules` are refused, and so are commands that install, remove or update packages (`npm install <package>`, `pnpm add`, `pip install`, `npx -y`). The refusal goes back to the model as the tool's result and the round goes on. Restoring what the lock file names (`npm install`, `npm ci`) and running what is installed (`npx tsc`) stay allowed. Set to `false` to switch it off |
| `FLEET_HARNESS_ENABLE_CONTEXT_PACKET` | `true` | Every repair round of a plan step starts with one message in a fixed order: the step and the files it may write, each failing test file whole with the failing lines marked `>>>`, the step's files as they are now, what changed in them since the step began, a note when the last round was undone, what was already tried (the latest five), and the check's failures split into tests that existed before the step, tests the step created and compiler errors, followed by the check's output as printed. The packet is kept within `FLEET_HARNESS_MAX_PACKET_TOKENS` (default 24000) by shortening the largest files that are not failing; a failing test is never shortened. `false` sends the shorter message used before. |
| `FLEET_HARNESS_ENABLE_BUDGET_FILTER` | `true` | A repair round already holds the step's files, so a model that only looks is pushed to write: from the `NUDGE_AFTER_READS`th (4) read, search or command in a row without a working edit, the tool's result ends with a line telling it to edit next, and at the `END_AFTER_READS`th (6) the round ends and the run log says so (`read-budget-ended`). A repair round also ends after `MAX_CALLS_REPAIR` (10) tool calls. The first round of a step reads as it needs to. `false` switches it off |
| `FLEET_HARNESS_EDIT_LOOP_AFTER_RUNS` | 3 | How many test runs in a row, with an edit before each, may fail on exactly the same named tests before the round of a plan step ends. The run before that gets a note in its result (`[Fleet edit-loop guard]`); at the limit the round ends, the run log says so (`edit-loop-ended`), and the next round of the same attempt starts a new conversation with the last failure, so no attempt is used. Runs are matched by the failing test names, however the command is written; a rerun with no edit, a different set of failing tests, a pass, a time limit or a crash do not add to the count, and output that names no failing test is not counted. Not used for the tests step of test-first mode. `0` switches it off; 2 to 20, anything else keeps 3 |
| `FLEET_HARNESS_UNTOUCHED_SEND_BACKS` | 2 | How many times a plan step whose check passes is sent back for files it lists but left unchanged, after its one extra round, before it is taken with those files named in its done note and an `untouched-files-accepted` line in the run log (1 to 50) |
| `FLEET_HARNESS_ENABLE_PREPARE_DEPENDENCIES` | true | Before the first model round of a plan on a worker, a Node project with `package-lock.json` or `npm-shrinkwrap.json` (and no yarn or pnpm lock) gets exactly its locked packages there with `npm ci`, once for each plan and machine, logged as an `environment-repaired` line. Without it a fresh worker copy has no packages and the model's first test run fails. `false` switches it off |
| `FLEET_HARNESS_*` | | The other switches and limits of the repair-loop hardening, read once at startup: `ENABLE_CONTEXT_PACKET`, `ENABLE_REVERT_NOTES`, `ENABLE_BUDGET_FILTER`, `ENABLE_NEW_PRINT_CHECK`, `STUCK_GUARD_ENABLED` (true or false; all on) and `MAX_CALLS_REPAIR` (10), `NUDGE_AFTER_READS` (4), `END_AFTER_READS` (6), `MAX_PACKET_TOKENS` (24000), `STUCK_NOTE_AFTER` (2), `STUCK_STOP_AFTER` (3), `STUCK_UNCHARGED_ROUNDS_PER_ATTEMPT` (3). An unknown `FLEET_HARNESS_` name is ignored, and so are the names of switches that were removed. Every run's log starts with a `harness-options` line naming the values it used, and each round of a plan step on an Ollama machine logs a `model-timings` line with the prompt tokens and the time Ollama took to read them, and the answer tokens and the time to write them |
| `FLEET_PLAN_FAIL_FIRST` | `off` | Set to `warn` to record whether changed tests fail against the code from the step's first attempt, or `enforce` to require that evidence before accepting a passing check. The default is `off`. Each check copies the worker's whole project folder, installed dependencies included, so it adds time on projects with large dependency folders; try `warn` on a short run first. Any other value is ignored with a warning in the log, and the setting is read once at startup, so a restart is needed after a change. |
| `FLEET_PLAN_TEST_FIRST` | `off` | Set to `on` to propose separate tests steps and accept them only when real tests fail before implementation and only test paths changed. Other values warn once and mean off. Read once at startup; restart after changing it. See [Tests first](planning.md#tests-first). |
| `FLEET_CONTEXT_LENGTH` | 32768 | The most tokens of context a machine is asked for when it does not set `contextLength` |
| `FLEET_CONTEXT_FIT` | `classic` | The policy for shortening conversations that exceed the model's window: `classic` (the default), `maf-truncate` (Agent Framework's truncation), or `maf-collapse` (Agent Framework's truncation plus tool-result collapsing). Both Agent Framework policies are designed to change the start of the prompt only every few calls, which Ollama's prompt cache favours. Experimental; leave unset unless you are comparing policies. Applies to every machine's model calls except the routing model. |
| `FLEET_LAB_DIR` | `lab` beside the plans folder | Where fit-measurement history, scorecard notification state and imported benchmark results are stored. The Models tab of the Config panel shows the benchmark counts by machine and model and takes new imports; the counts are not a recommendation. |
| `FLEET_STEP_GUIDANCE` | unset | Set to `tests` to add experimental test-writing guidance to plan steps that list test files. |
| `FLEET_CHAT_RECOVERY_NOTE` | `off` | Set to `on` to remind the model about recorded tool calls missing from the current chat transcript. |
| `FLEET_TELEMETRY` | `off` | Set to `file` to write span JSONL files beside the logs, or `otlp` to send spans to the endpoint in `OTEL_EXPORTER_OTLP_ENDPOINT` (by default a collector on this computer). An unknown value is ignored with a warning and telemetry stays off. Records span names, sizes, counts, durations, statuses and fleet identifiers, never prompts, tool arguments or tool results. Only an allow-list of identifier, size and count tags is written, so tool definitions, prompts and tool text never are. |
| `SANDBOX_*` | | The same settings as the `sandbox` section, used when the file does not give them |
| `HUB_OLLAMA_URL`, `HUB_OLLAMA_MODEL`, `TRIAGE_OLLAMA_MODEL` | | Seed values for the first-ever start only |

The four limits `FLEET_PLAN_STEP_TOOL_ROUNDS`, `FLEET_PLAN_STEP_MINUTES`, `FLEET_PLAN_ATTEMPT_MINUTES` and
`FLEET_PLAN_ROUNDS_PER_RUNG` are fallbacks: the configuration's [`limits`](#limits) block, when it sets a value, wins, and a
machine's own `attemptMinutes` wins over both for the attempts that run on it.

#### Fit measurement settings

The optional `lab` object in `fleet.config.json` controls the context-fit recommendation:

```json
"lab": {
  "minSpeedFraction": 0.70,
  "fullFitShare": 0.90,
  "constrainedSpeedFraction": 0.80
}
```

`minSpeedFraction` is the minimum fraction of the speed at the smallest tested context that a recommended size must keep. `fullFitShare` is the share of the model that must sit on the graphics card: a machine whose model fits at the smallest size is only offered sizes that still fit, and one that already spills at the smallest size is flagged "does not fully fit". For that second case `constrainedSpeedFraction` (the larger of it and `minSpeedFraction` applies) is the stricter speed floor, because each larger size spills more. The web UI words each size ("stays on the graphics card" or "runs partly on the processor") by the same `fullFitShare`, which the latest measurement carries. These defaults keep the recommendation speed-based; they do not score coding ability or rank models.

For the web UI (`agent-fleet\.env.local`, or the environment):

| Variable | Default | Meaning |
|---|---|---|
| `AGENT_URL` | `http://localhost:8000` | Where the backend is |
| `FLEET_WEB_HOST` | `127.0.0.1` | The address the web UI listens on. `0.0.0.0` lets other machines open it. |
| `PORT` | 3000 | The web UI's port |

For the PowerShell scripts in `scripts\`:

| Variable | Default | Meaning |
|---|---|---|
| `AGENT_FLEET_INSTALL_ROOT` | the configured install folder, else the standard application-data folder | Where `Install-Autostart.ps1` installs, and where `Deploy-Fleet.ps1`, `Test-Fleet.ps1`, `Add-FleetNode.ps1` and `Get-FleetModels.ps1` look. `-InstallRoot` on any of them wins. |

### Windows tray configuration

`Install-FleetTray.ps1` writes `fleet-install.json` in the install root, alongside the `backend` folder. The tray reads
this record to find the install and its two programs. It contains no credentials. When it is absent, the tray derives
the location and addresses from the registered backend and frontend, using the shared install resolver. An uninstalled
release folder with `backend\AgentFleet.exe` beside `scripts` can also be opened as a portable install.

| Field | Meaning |
|---|---|
| `installRoot` | Absolute install folder |
| `backendUrl` | Backend address used for health and plan checks |
| `webUrl` | Web UI address opened in the browser |
| `backendTask` | Backend scheduled task name, or service name in Service mode |
| `frontendTask` | Frontend scheduled task name, or service name in Service mode |
| `mode` | `Task` or `Service` |
| `version` | Version recorded by the installer |

`scripts\Install-FleetTray.ps1` adds or updates the tray registration without rebuilding or copying the fleet. It
supports `-InstallRoot`, `-BackendName`, `-FrontendName`, `-TrayName`, `-DesktopShortcut`, `-DryRun` and `-Uninstall`.
The task and shortcuts launch the tray directly with
`powershell.exe -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -STA -File "<scripts>\tray\Fleet-Tray.ps1"`.
Shortcuts add `--open` and use a minimized window style. `--open` opens or starts the fleet and
`--close` closes it. `Install-Autostart.ps1` adds the tray unless `-NoTray` is supplied and removes it on uninstall.
Keep the scripts folder in place because the task and shortcuts run from it. Linux and macOS are unchanged.

For isolated scripted checks, set `FLEET_TRAY_NO_BROWSER=1` in the tray's environment. Open then records the web URL in
`<install-root>\tray-open-url.txt`, and the resident tray records its PID in `tray.pid` for cleanup. It launches no
browser. `-StartMenuFolder` and `-DesktopFolder` let installer checks keep shortcuts in a temporary folder.

### Ports

| Port | What |
|---|---|
| 3000 | Web UI |
| 8000 | Backend (also `@fleet`'s address) |
| 11434 | Ollama on each machine |

### HTTP interface

The backend answers these on port 8000. They are what the web UI and the VS Code extension use.

| Path | What |
|---|---|
| `GET /health` | Overall status and each node. 503 if the fallback node is down. |
| `GET /api/fleet-status` | Nodes with recent activity |
| `GET`, `PUT /api/fleet-config` | Read or change the configuration. The read also answers `limits` (as saved, `null` when not set), `limitsInEffect` (each limit's `value` and `source`) and `limitRanges` (each limit's `min`, `max`, `default`, `unit`, `environmentKey` and `fallback`); a save may send `limits`, which replaces the whole block (see [`limits`](#limits)) |
| `GET /api/fleet-config/models?url=` | Models installed at an Ollama address |
| `GET`, `POST /api/fleet-mode`, `/api/plan-mode` | The two switches |
| `GET /api/plans`, `/api/plans/{id}`, `/api/plans/{id}/markdown`, `/api/plans/{id}/report` | Plans, a readable copy, and the run report |
| `POST /api/plans/{id}/approve`, `/reject`, `/stop` | Act on a plan. Approve accepts `recoveryScope` (`allow-hub-rescue`, the default, or `worker-only`), `healChecks` (`auto`, the default, or `ask`), `autoRetries` (0 to 5, default 2: how many times a parked step is retried by the fleet itself before it waits for you), and `review` (`auto` or `off`, default `off`: whether a second opinion reviewer reads each step's changed files) |
| `POST /api/plans/{id}/retry?step=`, `/skip?step=` | Try one parked or stopped step again with a fresh repair ladder, or count it as done without its check; the rest of the plan is left alone |
| `POST /api/plans` | Save a plan written elsewhere (the VS Code extension's Copilot tool uses it): `title`, `goal`, `workingDirectory` and `steps` as in `propose_plan`; each step may also include optional `retries` (0 to 5), `rescue` (`worker-only` or `allow-hub-rescue`), and `review` (`off` or `auto`) to override the plan's settings for that step only; unknown values are ignored. `dryRun` only reviews it, `approve` starts it. A plan that would fail is refused with its `problems` |
| `GET /api/approvals` | Chat tool calls waiting for an answer (see [`chatApprovals`](#chatapprovals)): each one's id, chat, tool, arguments, the times, and `secondsLeft` |
| `POST /api/approvals/{id}/approve`, `/reject` | Answer one waiting call. `200` with `{"decided": true}`, or `404` when the call is unknown or was already answered or timed out |
| `GET`, `PUT`, `DELETE /api/sessions[/{id}]` | Saved conversations (the visible chats of the durable record) |
| `GET /api/contexts`, `/api/contexts/{id}` and its `/events`, `/deliveries`, `/artifacts` and `/export`; `POST .../decisions`, `.../compact` | The durable record. See [context.md](context.md) |
| `GET /api/contexts/storage?olderThanDays=`, `POST /api/contexts/cleanup` | The record's size and a preview of a cleanup; deleting chats not used for a number of days |
| `GET /api/logs/tail?lines=` | End of today's log |
| `GET /api/setup` | The Setup tab's checklist: this computer's hardware, suggested models and every check with its fix |
| `POST /api/lab/fit` | Start a context-fit measurement with `{ "node": "name", "force": false, "confirmHub": false }`; returns `202` with the job id, or `409` with a refusal reason |
| `GET /api/lab/fit`, `GET /api/lab/fit/latest?node=name`, `POST /api/lab/fit/{id}/cancel` | List recent measurement jobs, get a node's latest result, or cancel a job |
| `GET /api/lab/weekly` | The weekly fit measurement (see [`weeklyProbe`](#weeklyprobe)): its settings, its next window, its last complete run, and each worker's last measurement and any open regression. Read only |
| `GET /api/lab/scorecards?days=7` | Count recent plan-step outcomes by machine and model; `days` defaults to 7 and must be 1 to 90 |
| `POST /api/lab/results/import` | Keep a finished benchmark batch: `{ "resultsJsonl": "...", "run": the run.json content (optional), "models": { "node": "model" } (optional, used when run.json names no machines), "label": up to 80 characters (optional) }`. Answers `{ imported, duplicates, skipped, models }`. A plan already stored counts as a duplicate, so the same file twice adds nothing. `413` for text over 2 MB or a body over 8 MB, `400` for an empty results file, a label over 80 characters, or a body that is not an import. See [importing results](../bench/README.md#importing-results) |
| `GET /api/lab/models?days=` | Benchmark counts by machine and model: runs, done and correct, false accepts, parked, timed out, errors, distinct tasks, too few to judge, and the last run, plus the imports they came from. `days` (1 to 3650) counts only runs that started in that window (the import time, when the batch start is not recorded); omitted means all. Counts only: no ranking, no fraction, no speed |
| `DELETE /api/lab/results/{importId}` | Remove one import. `200` with `{ removed }`, or `404` when there is no such import |
| `PATCH /api/fleet-config/nodes/{name}/context` | Change only one node's `contextLength` with `{ "contextLength": 24576, "ifVersion": "..." }`; a stale version returns `409`. A successful save creates the normal timestamped config backup. |
| `GET /api/setup/hub` | This computer's name and private addresses (for the worker setup commands) |
| `POST /api/setup/pull` `{url, model}`, `GET /api/setup/pulls`, `POST /api/setup/pulls/{id}/cancel` | Download a model onto a machine in the background, and follow or cancel it |
| `GET /api/setup/ollama-versions` | Each distinct Ollama address: its machines, whether it answers, its version, whether it may be updated now and if not why, and the manual steps. Contacts only the fleet's own machines |
| `POST /api/setup/ollama-versions/check` | The one call that contacts GitHub: looks up the newest stable Ollama release and keeps it in memory |
| `POST /api/setup/ollama-update` `{url}` or `{all: true}`, `GET /api/setup/ollama-updates` | Update one machine, or every machine that may be updated, one at a time in the background (`202`; `409` when nothing was checked, a plan is running or approved, an update is already running, or the machine may not be updated), and follow the jobs |
| `POST /api/setup/start-ollama` | Start the Ollama app on this computer (not when the backend runs as a Windows service) |
| `GET`, `PUT /api/setup/sandbox` | The sandbox settings; a PUT applies them at once |
| `POST /api/setup/sandbox/key`, `/test`, `/install-key`, `/prepare` | Make the fleet's SSH key, test a sandbox setting, add the key to a machine with its password (used once, never stored), download the container images |
| `POST /api/contexts/{id}/feedback` `{rating, messageId, excerpt}`, `GET /api/feedback` | A thumbs up or down on an answer, kept with the machine that answered; counts per machine |
| `POST /api/tools/run` `{name, arguments}` | Run one tool as the model would (the Try links); plan and context tools are refused |
| `POST /api/tools/custom/test` `{name, tool, arguments}` | Run a command tool that is not saved yet |
| `GET /api/tools/prerequisites` | Whether `npx`, `uvx`, `docker` and `git` are on the backend's PATH |
| `GET`, `POST /api/tools/import` | MCP servers found in other apps' settings (secrets masked), and adding chosen ones |
| `POST /` | The chat itself, over the [AG-UI](https://github.com/ag-ui-protocol/ag-ui) protocol |

There is no authentication. See [security.md](security.md).

Next: [Tools and MCP servers](tools-and-mcp.md), then [Adding machines](adding-machines.md).
