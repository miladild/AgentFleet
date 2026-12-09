# Configuration

> **At a glance**
> - **What this page is for:** changing how the fleet behaves, and looking up what each setting means.
> - **Who needs it:** the person who runs the [hub](glossary.md) and adds or tunes [worker](glossary.md) machines.
> - **Time:** 5 minutes for a task section. The Details part is a reference; you do not read it from start to end.
> - **You need first:** a running fleet (see [getting-started.md](getting-started.md)).

## The 5 settings most people change

1. **Machines** (`nodes`). Which computers do the work, and which model each one serves. See [Set limits per machine](#set-limits-per-machine) and [adding-machines.md](adding-machines.md).
2. **Attempt time** (`limits.attemptMinutes`). The longest one model attempt at a step may take. A slow machine needs more. See [Change how long a step may run](#change-how-long-a-step-may-run).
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
| `attemptMinutes` | The longest one model attempt at a step may take (an attempt is one conversation with a model and holds several rounds; the check is not counted). Default 30 minutes. |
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
- [Environment variables](#environment-variables): [Fit measurement settings](#fit-measurement-settings)
- [Windows tray configuration](#windows-tray-configuration)
- [Ports](#ports)
- [HTTP interface](#http-interface)

### Reference table: the settings you are most likely to look up

| Name | Default | Meaning | Example |
|---|---|---|---|
| `limits.attemptMinutes` | 30 | Longest one model attempt at a step may take, 5 to 240 | `"attemptMinutes": 45` |
| `limits.stepMinutes` | 240 | Working time of one step, 5 to 1440 | `"stepMinutes": 120` |
| `limits.runHours` | 8 | Length of an approved run, 1 to 48 | `"runHours": 12` |
| `limits.toolCallsPerRound` | 25 | Tool-call rounds in one attempt, 5 to 200 | `"toolCallsPerRound": 40` |
| `limits.roundsPerStage` | 3 | Rounds per rung of the repair ladder, 1 to 10 | `"roundsPerStage": 4` |
| `limits.attemptsPerStep` | 3 | Attempts a step gets, 1 to 10 | `"attemptsPerStep": 4` |
| node `attemptMinutes` | the fleet limit | Longest attempt on one machine, 5 to 240 | `"attemptMinutes": 90` |
| node `contextLength` | 32768 | Most tokens the model may see | `"contextLength": 24576` |
| node `tier` | `standard` | `heavy`, `standard` or `light` | `"tier": "heavy"` |
| node `visionMode` | `ondemand` | `off`, `ondemand` or `always` | `"visionMode": "off"` |
| node `thinking` | `off` | `off` or `model` | `"thinking": "model"` |
| `plan.testWriterNode` | `auto` | Who writes tests steps | `"testWriterNode": "step"` |
| `chatApprovals.mode` | `risky` | `off`, `risky` or `all` | `"mode": "all"` |
| `chatApprovals.timeoutSeconds` | 240 | Wait for an answer, 30 to 280 | `"timeoutSeconds": 120` |
| `history.deleteAfterDays` | 0 (keep all) | Delete idle chats after this many days, 1 to 3650 | `"deleteAfterDays": 90` |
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
  "plan": { "testWriterNode": "auto" },
  "limits": { ... },
  "chatApprovals": { "mode": "risky", "enabled": true, "timeoutSeconds": 240 },
  "weeklyProbe": { "enabled": false, "dayOfWeek": "sunday", "startHour": 2, "hours": 4 },
  "notifyUrl": "http://192.0.2.10:8080/fleet"
}
```

The file can also hold `customTools` and `lab`. Both have their own sections below.

| Field | Meaning |
|---|---|
| `triageModel` | The small model that decides which machine gets a request. |
| `mode` | `conservative` or `aggressive`. See [adding-machines.md](adding-machines.md#hub-mode). Changed from the web UI. |
| `planModeEnabled` | Plan mode on or off. Changed from the web UI. |

More about `triageModel`:

- It runs on the fallback node. Install it there.
- It is not used when there is only one text node.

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
| `api` | `ollama` | `ollama` is Ollama's native API. It lets the fleet set the context size. `openai` is for any OpenAI-compatible server (LM Studio, vLLM, llama.cpp). That server chooses its own context size. | `"openai"` |

**Model behaviour**

| Field | Default | Meaning | Example |
|---|---|---|---|
| `contextLength` | 32768, or `FLEET_CONTEXT_LENGTH` | The most tokens of conversation the model may be asked to see (Ollama's `num_ctx`). A chat request asks for what it needs, up to this size. A plan step asks for this full size from its first call. Lower it for a machine whose model spills out of graphics memory. See [planning.md](planning.md#how-much-a-model-sees). | `24576` |
| `thinking` | `off` | `off` tells a model that thinks before it answers not to. `model` leaves it to the model. | `"model"` |
| `caveman` | `off` | `off`, `lite`, `full` or `ultra`. Asks the model to answer more briefly and keep useful detail and safety conditions. | `"lite"` |
| `ponytail` | `off` | `off`, `lite`, `full` or `ultra`. Asks the model to make small, correct coding changes and avoid speculative work. | `"lite"` |
| `attemptMinutes` | the fleet limit | The longest one model attempt at a step may take on this machine, 5 to 240. Read when each attempt starts. | `90` |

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
  "root": "D:/fleet-work",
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
| `root` | none, required | The absolute folder on the worker that holds the plan workspaces. Use `/...` on Linux and `C:/...` on Windows (forward slashes). | `"D:/fleet-work"` |
| `platform` | none, required | `linux` or `windows`. | `"windows"` |

A workspace with a missing or invalid key is rejected when the configuration is saved or loaded.

Which worker runs a step:

1. A step runs on a worker of its own tier that has a workspace.
2. If the tier has none, the tier above is used first, then the tier below.
3. The hub never holds a workspace. A step that asks for the heavy tier, on a fleet whose only heavy machine is the hub, runs on a standard or light worker that has a workspace.

You should see: the run log says which machine was used and why. The step's tier does not change.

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

The `SANDBOX_*` environment variables give the same values when the file does not. See [Environment variables](#environment-variables).

#### `history`

This sets how long the durable record keeps chats. See [context.md](context.md#keeping-it-small).

| Field | Default | Meaning | Example |
|---|---|---|---|
| `deleteAfterDays` | 0 (keep everything) | Delete a chat and its record once nothing has happened in it for this many days, 1 to 3650. A chat that an unfinished plan runs in is kept. | `90` |

#### `plan`

This is optional routing for tests steps when tests-first planning is on. Turn tests-first on with `FLEET_PLAN_TEST_FIRST=on`. See [planning.md](planning.md#tests-first).

| Field | Default | Meaning | Example |
|---|---|---|---|
| `testWriterNode` | `auto` | Who writes tests steps. See the table below. | `"step"` |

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

#### `limits`

This block is optional. It holds the fleet-wide limits of a plan run. Every field is optional. The **Run limits** tab of the Config panel edits them. Each machine's card on the **Machines** tab has its own attempt time.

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
| `attemptMinutes` | 5 to 240 | 30 | `FLEET_PLAN_ATTEMPT_MINUTES` | The longest one model attempt at a step may take. An attempt is one conversation with a model. It holds several rounds. The check is not counted. A machine's own [`attemptMinutes`](#nodes) wins over this one. |
| `stepMinutes` | 5 to 1440 | 240 | `FLEET_PLAN_STEP_MINUTES` | The working time one step gets before it stops with what it tried. This counts model calls and checks. It does not count waiting for a machine. |
| `runHours` | 1 to 48 | 8 | none | How long an approved run may go on. The deadline is set when the plan is approved, or when a run starts on a plan that has none. |
| `toolCallsPerRound` | 5 to 200 | 25 | `FLEET_PLAN_STEP_TOOL_ROUNDS` | How many rounds of tool calls one model attempt may make before its turn ends and the step's check decides. |
| `roundsPerStage` | 1 to 10 | 3 | `FLEET_PLAN_ROUNDS_PER_RUNG` | How many rounds a step gets on each rung of the repair ladder before it climbs to the next. |
| `attemptsPerStep` | 1 to 10 | 3 | none | How many attempts a step gets before it is stopped. The plan's automatic retries come on top of this. So do the up to two extra attempts that a step earns when its failing-check count keeps dropping. |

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
- Waiting calls are listed at `GET /api/approvals`. Answer them with `POST /api/approvals/{id}/approve` or `/reject`. See the [HTTP interface](#http-interface).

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
- `GET /api/lab/weekly` shows the settings, the next window, the last complete run, and each worker's last measurement and any open regression. See the [HTTP interface](#http-interface).
- The block is read and saved through `GET` and `PUT /api/fleet-config`, like the other blocks.
- The Setup tab of the Config panel has the switch, the day, the start hour, the window length and this status.

### Environment variables

The backend reads these from its own environment. It does not read `.env.local`.

- When you run it with `npm run dev` or as a task, set them in your user environment variables.
- For a Windows service, set them on the service.
- Most of them are read once at start-up. Restart the backend after a change.

**Folders and files**

| Variable | Default | Meaning | Example |
|---|---|---|---|
| `FLEET_CONFIG_PATH` | next to the backend program | The config file. | `D:\fleet\fleet.config.json` |
| `FLEET_CONTEXTS_DIR` | `contexts` next to the program | The durable record. It is one SQLite database with every conversation, tool call, decision, plan step, handoff and file hash. See [context.md](context.md). | `D:\fleet\contexts` |
| `FLEET_SESSIONS_DIR` | `sessions` next to the program | Old JSON sessions. They are imported into the record once at start-up. | `D:\fleet\sessions` |
| `FLEET_PLANS_DIR` | `plans` next to the program | Saved plans. | `D:\fleet\plans` |
| `FLEET_LAB_DIR` | `lab` beside the plans folder | Where fit-measurement history, scorecard notification state and imported benchmark results are stored. | `D:\fleet\lab` |
| `FLEET_FILES_ROOT` | the backend's working folder | What relative paths in file tools are relative to. | `D:\projects` |

**Network and access**

| Variable | Default | Meaning | Example |
|---|---|---|---|
| `FLEET_ALLOWED_HOSTS` | none | Extra host names the backend answers to, comma separated. See [security.md](security.md). | `hub.local` |
| `FLEET_FRONTEND_URL` | `http://localhost:3000` | Where the backend finds the web UI. It is used to check plan diagrams. | `http://localhost:3001` |
| `FLEET_NETWORK_TIMEOUT_SECONDS` | 900 | How long to wait for one model reply, 10 to 900. See the note below. | `600` |
| `FLEET_HEALTH_PROBE_TIMEOUT_SECONDS` | 3 | Health probe timeout, 1 to 30. | `5` |
| `FLEET_HEALTH_CACHE_SECONDS` | 10 | How often nodes are probed, 1 to 300. | `30` |
| `SHELL_EXECUTION_TIMEOUT_SECONDS` | 120 | How long one `run_command` may run, 1 to 600. A bad value stops start-up. | `300` |

Note on `FLEET_NETWORK_TIMEOUT_SECONDS`:

- Ollama sends nothing while a model writes a tool call, such as a whole file.
- A slow machine is silent for as long as it takes to generate the answer. That is up to 4096 tokens: about 6 minutes at 11 tokens a second.
- A shorter wait throws that work away.
- A value outside 10 to 900 stops start-up with a message.

**Plan run limits (fallbacks for the `limits` block)**

These four are read once at start-up. The [`limits`](#limits) block wins when it sets a value. A machine's own `attemptMinutes` wins over both for the attempts that run on it.

| Variable | Default | Range | Meaning | Example |
|---|---|---|---|---|
| `FLEET_PLAN_STEP_TOOL_ROUNDS` | 25 | 5 to 200 | How many rounds of tool calls one model turn at a plan step may make before it ends and the step's check decides. | `40` |
| `FLEET_PLAN_STEP_MINUTES` | 240 | 5 to 1440 | The most one plan step may work (model calls and checks, not waiting for a machine) before it stops with what it tried. It is a backstop. A step that is not getting anywhere is stopped by the repair ladder. A step that is getting closer is not stopped for how long it has been at it. | `120` |
| `FLEET_PLAN_ATTEMPT_MINUTES` | 30 | 5 to 240 | The longest one model attempt at a step may take. A slow machine (11 tokens a second) needs most of 20 minutes for a round that writes a test file. | `45` |
| `FLEET_PLAN_ROUNDS_PER_RUNG` | 3 | 1 to 10 | How many rounds a step gets on each rung of the repair ladder before it climbs to the next. A round is: the model works, then the approved check runs. | `4` |

**Plan checks and planning modes**

| Variable | Default | Meaning | Example |
|---|---|---|---|
| `FLEET_PLAN_EDIT_CHECK` | `on` | Runs the step's check after each file edit a worker model makes, inside the same round. `off`, `false` or `0` switches it off. Any other value leaves it on. See the notes below. | `off` |
| `FLEET_PLAN_EDIT_CHECK_SECONDS` | 20 | The longest one check after an edit may take, 5 to 120. A value outside the range means 20. | `60` |
| `FLEET_PLAN_EDIT_CHECK_PATIENCE` | 3 | How many edits in a row may fail to improve the check result before the files go back to the best state so far, 1 to 10. A value outside the range means 3. | `5` |
| `FLEET_PLAN_TEST_FIRST` | `off` | `on` proposes separate tests steps. It accepts them only when real tests fail before the implementation and only test paths changed. Other values warn once and mean off. Restart after a change. See [Tests first](planning.md#tests-first). | `on` |
| `FLEET_PLAN_FAIL_FIRST` | `off` | `warn` records whether changed tests fail against the code from the step's first attempt. `enforce` requires that evidence before it accepts a passing check. Other values are ignored with a warning in the log and mean off. Restart after a change. See the note below. | `warn` |

Notes on the edit check:

- An edit that stops a project that loaded from loading is undone, and the model is told why.
- A run that stops improving goes back to its best state.
- It is not used for tests steps, for a step with no check, or on the hub.
- A check that takes longer than `FLEET_PLAN_EDIT_CHECK_SECONDS`, or fails to run, switches the check off for the rest of that round. The edits made stay as they are.

Note on `FLEET_PLAN_FAIL_FIRST`: each check copies the worker's whole project folder, installed dependencies included. It adds time on projects with large dependency folders. Try `warn` on a short run first.

**Repair-loop switches (`FLEET_HARNESS_*`)**

Each one is read once at start-up. Every part is on unless a setting turns it off. A true or false switch accepts `true` or `false`. A number outside its range keeps the default.

| Variable | Default | Range | Meaning | Example |
|---|---|---|---|---|
| `FLEET_HARNESS_ENABLE_FILE_GUARD` | `true` | true or false | A plan step's model may not change the project's dependencies or settings unless the step lists the file. See the note below. | `false` |
| `FLEET_HARNESS_ENABLE_CONTEXT_PACKET` | `true` | true or false | Every repair round starts with one message in a fixed order. See the note below. `false` sends the shorter message used before. | `false` |
| `FLEET_HARNESS_MAX_PACKET_TOKENS` | 24000 | 1000 to 200000 | The size limit of that message. The fleet shortens the largest files that are not failing. A failing test is never shortened. | `30000` |
| `FLEET_HARNESS_ENABLE_BUDGET_FILTER` | `true` | true or false | A repair round already holds the step's files, so a model that only looks is pushed to write. See the note below. | `false` |
| `FLEET_HARNESS_NUDGE_AFTER_READS` | 4 | 1 to 100 | At this many reads, searches or commands in a row without a working edit, the tool's result ends with a line telling the model to edit next. | `5` |
| `FLEET_HARNESS_END_AFTER_READS` | 6 | 1 to 100 | At this many in a row, the round ends. The run log says `read-budget-ended`. | `8` |
| `FLEET_HARNESS_MAX_CALLS_REPAIR` | 10 | 1 to 200 | A repair round also ends after this many tool calls. The first round of a step reads as it needs to. | `12` |
| `FLEET_HARNESS_EDIT_LOOP_AFTER_RUNS` | 3 | `0`, or 2 to 20 | How many test runs in a row, with an edit before each, may fail on exactly the same named tests before the round ends. `0` switches it off. Any other number keeps 3. See the note below. | `4` |
| `FLEET_HARNESS_UNTOUCHED_SEND_BACKS` | 2 | 1 to 50 | How many times a step whose check passes is sent back for files it lists but left unchanged, after its one extra round. After that the step is taken with those files named in its done note. The run log has an `untouched-files-accepted` line. | `3` |
| `FLEET_HARNESS_ENABLE_PREPARE_DEPENDENCIES` | `true` | true or false | Before the first model round of a plan on a worker, a Node project gets exactly its locked packages there with `npm ci`. See the note below. | `false` |
| `FLEET_HARNESS_ENABLE_REVERT_NOTES` | `true` | true or false | When a round was undone, the next round's message says so. | `false` |
| `FLEET_HARNESS_ENABLE_NEW_PRINT_CHECK` | `true` | true or false | A step is refused when it adds new print calls to a file that existed before, unless the step asks for logging or printing. | `false` |
| `FLEET_HARNESS_STUCK_GUARD_ENABLED` | `true` | true or false | The stuck guard counts how many times in a row a test run comes back with the same infrastructure outcome (time limit, crash at exit, open handle, rejected cleanup). `false` switches it off. | `false` |
| `FLEET_HARNESS_STUCK_NOTE_AFTER` | 2 | 1 to 10 | Stuck guard: the repeat that gets a note with a diagnosis. | `3` |
| `FLEET_HARNESS_STUCK_STOP_AFTER` | 3 | 2 to 20 | Stuck guard: the repeat that ends the round. The next round starts fresh with the diagnosis. A value below the note's setting is raised to it. | `4` |
| `FLEET_HARNESS_STUCK_UNCHARGED_ROUNDS_PER_ATTEMPT` | 3 | 0 to 10 | How many rounds per attempt whose check hit an infrastructure problem (time limit, crash, open handle) are not counted against the rung of the repair ladder. `0` counts every round. | `2` |

An unknown `FLEET_HARNESS_` name is ignored. So are the names of switches that were removed.

What you should see in the log:

- Every run's log starts with a `harness-options` line. It names the values the run used.
- Each round of a plan step on an Ollama machine logs a `model-timings` line. It has the prompt tokens, the time Ollama took to read them, the answer tokens and the time to write them.

Notes on the switches:

- **File guard.**
  - Writes to `package.json`, lock files, `tsconfig*.json` and `node_modules` are refused.
  - Commands that install, remove or update packages are refused too: `npm install <package>`, `pnpm add`, `pip install`, `npx -y`.
  - The refusal goes back to the model as the tool's result, and the round goes on.
  - Restoring what the lock file names (`npm install`, `npm ci`) and running what is installed (`npx tsc`) stay allowed.
- **Context packet.** The message holds these parts, in this order:
  1. The step and the files it may write.
  2. Each failing test file whole, with the failing lines marked `>>>`.
  3. The step's files as they are now.
  4. What changed in them since the step began.
  5. A note when the last round was undone.
  6. What was already tried (the latest five).
  7. The check's failures, split into tests that existed before the step, tests the step created and compiler errors.
  8. The check's output as printed.
- **Budget filter.** It nudges a model that only reads. It then ends the round. See `NUDGE_AFTER_READS`, `END_AFTER_READS` and `MAX_CALLS_REPAIR` above.
- **Edit loop.**
  - The run before the limit gets a note in its result: `[Fleet edit-loop guard]`.
  - At the limit the round ends. The run log says `edit-loop-ended`.
  - The next round of the same attempt starts a new conversation with the last failure. No attempt is used.
  - Runs are matched by the failing test names, however the command is written.
  - These do not add to the count: a rerun with no edit, a different set of failing tests, a pass, a time limit and a crash.
  - Output that names no failing test is not counted.
  - It is not used for the tests step of tests-first mode.
- **Prepare dependencies.**
  - It runs for a project with `package-lock.json` or `npm-shrinkwrap.json` and no yarn or pnpm lock.
  - It runs once for each plan and machine. The run log has an `environment-repaired` line.
  - Without it, a fresh worker copy has no packages, and the model's first test run fails.

**Context and model settings**

| Variable | Default | Meaning | Example |
|---|---|---|---|
| `FLEET_CONTEXT_LENGTH` | 32768 | The most tokens of context a machine is asked for when it does not set `contextLength`. Accepted range: 2048 to 1048576. A value outside it is ignored. | `16384` |
| `FLEET_CONTEXT_FIT` | unset, which means `maf-collapse` | The policy for shortening a conversation that exceeds the model's window. See the table below. Applies to every machine's model calls except the routing model. | `classic` |
| `FLEET_STEP_GUIDANCE` | unset | `tests` adds experimental test-writing guidance to plan steps that list test files. The log warns when it is on. | `tests` |
| `FLEET_CHAT_RECOVERY_NOTE` | `off` | `on` reminds the model about recorded tool calls that are missing from the current chat transcript. | `on` |

| `FLEET_CONTEXT_FIT` value | What it does |
|---|---|
| unset or `maf-collapse` | Agent Framework's truncation plus tool-result collapsing. This is the default. |
| `maf-truncate` | Agent Framework's truncation only. |
| `classic` | The fleet's own rules. Kept for comparison runs. |

Both Agent Framework policies change the start of the prompt only every few calls. Ollama's prompt cache favours that. An unknown value warns in the log and uses `maf-collapse`. A value other than `maf-collapse` is named in a log warning at start-up. Leave it unset unless you are comparing policies.

**Telemetry and other settings**

| Variable | Default | Meaning | Example |
|---|---|---|---|
| `FLEET_TELEMETRY` | `off` | `file` writes span JSONL files beside the logs. `otlp` sends spans to the endpoint in `OTEL_EXPORTER_OTLP_ENDPOINT` (by default a collector on this computer). An unknown value is ignored with a warning, and telemetry stays off. | `file` |
| `SANDBOX_MODE`, `SANDBOX_SSH_HOST`, `SANDBOX_SSH_PORT`, `SANDBOX_SSH_USER`, `SANDBOX_SSH_KEY_PATH`, `SANDBOX_SSH_SUDO`, `SANDBOX_EXECUTION_TIMEOUT_SECONDS` | see [`sandbox`](#sandbox) | The same settings as the `sandbox` section. They are used when the file does not give them. | `SANDBOX_MODE=off` |
| `HUB_OLLAMA_URL`, `HUB_OLLAMA_MODEL`, `TRIAGE_OLLAMA_MODEL` | `http://127.0.0.1:11434/v1`, `qwen2.5-coder:7b`, `llama3.2:latest` | Seed values for the first-ever start only. They create the first config file. | `HUB_OLLAMA_MODEL=qwen2.5-coder:7b` |

What telemetry records:

- Span names, sizes, counts, durations, statuses and fleet identifiers.
- Never prompts, tool arguments or tool results.
- Only an allow-list of identifier, size and count tags is written. Tool definitions, prompts and tool text never are.

#### Fit measurement settings

The optional `lab` object in `fleet.config.json` controls the context-fit recommendation.

```json
"lab": {
  "minSpeedFraction": 0.70,
  "fullFitShare": 0.90,
  "constrainedSpeedFraction": 0.80
}
```

| Field | Default | Meaning |
|---|---|---|
| `minSpeedFraction` | 0.70 | The minimum fraction of the speed at the smallest tested context that a recommended size must keep. |
| `fullFitShare` | 0.90 | The share of the model that must sit on the graphics card. |
| `constrainedSpeedFraction` | 0.80 | A stricter speed floor for a model that already spills at the smallest size. The larger of this and `minSpeedFraction` applies. Each larger size spills more. |

What `fullFitShare` does:

- A machine whose model fits at the smallest size is only offered sizes that still fit.
- A machine that already spills at the smallest size is flagged "does not fully fit".
- The web UI words each size ("stays on the graphics card" or "runs partly on the processor") by the same `fullFitShare`. The latest measurement carries it.

These defaults keep the recommendation speed-based. They do not score coding ability or rank models.

The Models tab of the Config panel shows benchmark counts by machine and model. It takes new imports. The counts are not a recommendation.

**Variables for the web UI** (`agent-fleet\.env.local`, or the environment):

| Variable | Default | Meaning | Example |
|---|---|---|---|
| `AGENT_URL` | `http://localhost:8000` | Where the backend is. | `http://localhost:8000` |
| `FLEET_WEB_HOST` | `127.0.0.1` | The address the web UI listens on. `0.0.0.0` lets other machines open it. | `0.0.0.0` |
| `PORT` | 3000 | The web UI's port. | `3001` |

**Variables for the PowerShell scripts in `scripts\`:**

| Variable | Default | Meaning |
|---|---|---|
| `AGENT_FLEET_INSTALL_ROOT` | the configured install folder, else the standard application-data folder | Where `Install-Autostart.ps1` installs. Also where `Deploy-Fleet.ps1`, `Test-Fleet.ps1`, `Add-FleetNode.ps1` and `Get-FleetModels.ps1` look. `-InstallRoot` on any of them wins. |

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

The backend answers these on port 8000. The web UI and the VS Code extension use them.

There is no authentication. See [security.md](security.md).

**Health and status**

| Path | What |
|---|---|
| `GET /health` | Overall status and each node. 503 if the fallback node is down. |
| `GET /api/fleet-status` | Nodes with recent activity. |
| `GET /api/logs/tail?lines=` | End of today's log. |

**Configuration**

| Path | What |
|---|---|
| `GET`, `PUT /api/fleet-config` | Read or change the configuration. The read also answers `limits` (as saved, `null` when not set), `limitsInEffect` (each limit's `value` and `source`) and `limitRanges` (each limit's `min`, `max`, `default`, `unit`, `environmentKey` and `fallback`). A save may send `limits`, which replaces the whole block. See [`limits`](#limits). |
| `GET /api/fleet-config/models?url=` | Models installed at an Ollama address. |
| `PATCH /api/fleet-config/nodes/{name}/context` | Change only one node's `contextLength` with `{ "contextLength": 24576, "ifVersion": "..." }`. A stale version returns `409`. A successful save creates the normal timestamped config backup. |
| `GET`, `POST /api/fleet-mode`, `/api/plan-mode` | The two switches. |

**Plans**

| Path | What |
|---|---|
| `GET /api/plans`, `/api/plans/{id}`, `/api/plans/{id}/markdown`, `/api/plans/{id}/report` | Plans, a readable copy, and the run report. |
| `POST /api/plans/{id}/approve`, `/reject`, `/stop` | Act on a plan. Approve takes the options in the table below. |
| `POST /api/plans/{id}/retry?step=`, `/skip?step=` | Try one parked or stopped step again with a fresh repair ladder, or count it as done without its check. The rest of the plan is left alone. |
| `POST /api/plans` | Save a plan written elsewhere (the VS Code extension's tool uses it). See the notes below the table. |

Options of `POST /api/plans/{id}/approve`:

| Option | Values | Default | Meaning |
|---|---|---|---|
| `recoveryScope` | `allow-hub-rescue`, `worker-only` | `allow-hub-rescue` | Whether the hub may rescue a step. |
| `healChecks` | `auto`, `ask` | `auto` | Whether the fleet repairs a broken check by itself. |
| `autoRetries` | 0 to 5 | 2 | How many times the fleet retries a parked step before it waits for you. |
| `review` | `auto`, `off` | `off` | Whether a second-opinion reviewer reads each step's changed files. |

Notes on `POST /api/plans`:

- Send `title`, `goal`, `workingDirectory` and `steps`, as in `propose_plan`.
- Each step may also include `retries` (0 to 5), `rescue` (`worker-only` or `allow-hub-rescue`) and `review` (`off` or `auto`). They override the plan's settings for that step only. Unknown values are ignored.
- `dryRun` only reviews the plan. `approve` starts it.
- A plan that would fail is refused with its `problems`.

**Chat approvals**

| Path | What |
|---|---|
| `GET /api/approvals` | Chat tool calls waiting for an answer. See [`chatApprovals`](#chatapprovals). Each has its id, chat, tool, arguments, the times and `secondsLeft`. |
| `POST /api/approvals/{id}/approve`, `/reject` | Answer one waiting call. `200` with `{"decided": true}`, or `404` when the call is unknown, already answered or timed out. |

**Chats and the durable record**

| Path | What |
|---|---|
| `GET`, `PUT`, `DELETE /api/sessions[/{id}]` | Saved conversations (the visible chats of the durable record). |
| `GET /api/contexts`, `/api/contexts/{id}` and its `/events`, `/deliveries`, `/artifacts` and `/export`; `POST .../decisions`, `.../compact` | The durable record. See [context.md](context.md). |
| `GET /api/contexts/storage?olderThanDays=`, `POST /api/contexts/cleanup` | The record's size and a preview of a cleanup. Delete chats not used for a number of days. |
| `POST /api/contexts/{id}/feedback` `{rating, messageId, excerpt}`, `GET /api/feedback` | A thumbs up or down on an answer, kept with the machine that answered. Counts per machine. |
| `POST /` | The chat itself, over the [AG-UI](https://github.com/ag-ui-protocol/ag-ui) protocol. |

**Lab: fit measurement and benchmarks**

| Path | What |
|---|---|
| `POST /api/lab/fit` | Start a context-fit measurement with `{ "node": "name", "force": false, "confirmHub": false }`. Returns `202` with the job id, or `409` with a refusal reason. |
| `GET /api/lab/fit`, `GET /api/lab/fit/latest?node=name`, `POST /api/lab/fit/{id}/cancel` | List recent measurement jobs, get a node's latest result, or cancel a job. |
| `GET /api/lab/weekly` | The weekly fit measurement. See [`weeklyProbe`](#weeklyprobe). Read only. |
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

**Setup**

| Path | What |
|---|---|
| `GET /api/setup` | The Setup tab's checklist: this computer's hardware, suggested models and every check with its fix. |
| `GET /api/setup/hub` | This computer's name and private addresses (for the worker setup commands). |
| `POST /api/setup/pull` `{url, model}`, `GET /api/setup/pulls`, `POST /api/setup/pulls/{id}/cancel` | Download a model onto a machine in the background, and follow or cancel it. |
| `GET /api/setup/ollama-versions` | Each distinct Ollama address: its machines, whether it answers, its version, whether it may be updated now and if not why, and the manual steps. Contacts only the fleet's own machines. |
| `POST /api/setup/ollama-versions/check` | The one call that contacts GitHub. It looks up the newest stable Ollama release and keeps it in memory. |
| `POST /api/setup/ollama-update` `{url}` or `{all: true}`, `GET /api/setup/ollama-updates` | Update one machine, or every machine that may be updated, one at a time in the background. Then follow the jobs. Answers `202`, or `409` when nothing was checked, a plan is running or approved, an update is already running, or the machine may not be updated. |
| `POST /api/setup/start-ollama` | Start the Ollama app on this computer (not when the backend runs as a Windows service). |
| `GET`, `PUT /api/setup/sandbox` | The sandbox settings. A PUT applies them at once. |
| `POST /api/setup/sandbox/key`, `/test`, `/install-key`, `/prepare` | Make the fleet's SSH key. Test a sandbox setting. Add the key to a machine with its password (used once, never stored). Download the container images. |

**Tools**

| Path | What |
|---|---|
| `POST /api/tools/run` `{name, arguments}` | Run one tool as the model would (the Try links). Plan and context tools are refused. |
| `POST /api/tools/custom/test` `{name, tool, arguments}` | Run a command tool that is not saved yet. |
| `GET /api/tools/prerequisites` | Whether `npx`, `uvx`, `docker` and `git` are on the backend's PATH. |
| `GET`, `POST /api/tools/import` | MCP servers found in other apps' settings (secrets masked), and adding chosen ones. |

Next: [Tools and MCP servers](tools-and-mcp.md), then [Adding machines](adding-machines.md).
