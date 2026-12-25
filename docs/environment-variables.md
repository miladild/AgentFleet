# Environment variables

> **At a glance**
> - **What this page is for:** looking up the environment variables that the backend, the web UI and the scripts read.
> - **Who needs it:** the person who runs the [hub](glossary.md) and needs a setting that is not in the fleet config file.
> - **Time:** 2 minutes per lookup. It is a reference: you do not read it from start to end.
> - **You need first:** a running fleet (see [getting-started.md](getting-started.md)). Most settings live in the config file instead: see [configuration.md](configuration.md).

**Contents**

- [How the backend reads them](#how-the-backend-reads-them)
- [Fit measurement settings](#fit-measurement-settings)
- [Variables for the web UI and the scripts](#variables-for-the-web-ui-and-the-scripts)

## How the backend reads them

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
| `FLEET_MODELLAB_OLLAMA` | `http://127.0.0.1:11434/` | The address of this PC's own Ollama. The model lab unloads its models before training, and asks trained models questions there. Trained models are added there when another engine serves the hub. A hub that runs Ollama gets them at its own configured address, so keep the two the same. | `http://127.0.0.1:11434/` |
| `FLEET_MODELLAB_WSL_DISTRO` | `Ubuntu` | The WSL distro that holds the model lab training environment. | `Ubuntu` |
| `FLEET_FILES_ROOT` | the backend's working folder | What relative paths in file tools are relative to. | `D:\projects` |

A development run (`npm run dev`) sets the contexts, sessions and plans folders to `agent-fleet\data\contexts`, `agent-fleet\data\sessions` and `agent-fleet\data\plans`.

**Network and access**

| Variable | Default | Meaning | Example |
|---|---|---|---|
| `FLEET_ALLOWED_HOSTS` | none | Extra host names the backend answers to, comma separated. See [security.md](security.md). | `hub.local` |
| `FLEET_FRONTEND_URL` | `http://localhost:3000` | Where the backend finds the web UI. It is used to check plan diagrams. | `http://localhost:3001` |
| `FLEET_NETWORK_TIMEOUT_SECONDS` | 900 | How long to wait for one model reply, 10 to 900. See the note below. | `600` |
| `FLEET_HEALTH_PROBE_TIMEOUT_SECONDS` | 3 | Health probe timeout, 1 to 30. | `5` |
| `FLEET_HEALTH_CACHE_SECONDS` | 10 | How long a machine's health result is reused before it is checked again, 1 to 300. | `30` |
| `FLEET_MAGNITUDE_API_KEY` | none | The key a Magnitude server with network access asks for (its `network.apiKey`). Sent to machines whose `api` is `magnitude`. The Config panel's model list check sends it only to this computer or to an address a saved machine uses. Not needed when Magnitude runs on the backend's own computer. Kept here so it is never written into the config file. | a long random key |
| `FLEET_JUNIE_API_KEY` | none | The key Junie Local's gateway asks for. Sent to machines whose `api` is `junie`, at any address. The Config panel's model list check sends it only to this computer or to an address a saved machine uses (a machine not saved yet is asked without it). Neither this key nor the Magnitude one is passed on to a command a model runs on the hub. Not needed for an address on the backend's own computer (127.0.0.1, ::1 or localhost) at the port the settings file names for the gateway (19239 when it names none), while that file can be read: the key is taken from it for that address and port only and never written anywhere. Kept here so it is never written into the config file. | a long random key |
| `FLEET_JUNIE_SETTINGS` | `.local/share/junie-local/server-config.json` in the backend user's profile | Where Junie Local's own settings file is, when it is not in its usual place. Only its `api_key` and `port` fields are read. | `D:\tools\junie\server-config.json` |
| `SHELL_EXECUTION_TIMEOUT_SECONDS` | 120 | How long one `run_command` may run, 1 to 600. A bad value stops start-up. | `300` |

Note on `FLEET_NETWORK_TIMEOUT_SECONDS`:

- Ollama sends nothing while a model writes a tool call, such as a whole file.
- A slow machine is silent for as long as it takes to generate the answer. That is up to 4096 tokens: about 6 minutes at 11 tokens a second.
- A shorter wait throws that work away.
- A value outside 10 to 900 stops start-up with a message.

**Plan run limits (fallbacks for the `limits` block)**

These four are read once at start-up. The [`limits`](configuration.md#limits) block wins when it sets a value. A machine's own `attemptMinutes` wins over both for the attempts that run on it.

| Variable | Default | Range | Meaning | Example |
|---|---|---|---|---|
| `FLEET_PLAN_STEP_TOOL_ROUNDS` | 25 | 5 to 200 | How many rounds of tool calls one model turn at a plan step may make before it ends and the step's check decides. | `40` |
| `FLEET_PLAN_STEP_MINUTES` | 240 | 5 to 1440 | The most one plan step may work (model calls and checks, not waiting for a machine) before it stops with what it tried. It is a backstop. A step that is not getting anywhere is stopped by the repair ladder. A step that is getting closer is not stopped for how long it has been at it. | `120` |
| `FLEET_PLAN_ATTEMPT_MINUTES` | 30 | 5 to 240 | The longest the model may work in one round of a step. A slow machine (11 tokens a second) needs most of 20 minutes for a round that writes a test file. | `45` |
| `FLEET_PLAN_ROUNDS_PER_RUNG` | 3 | 1 to 10 | How many rounds a step gets on each rung of the repair ladder before it climbs to the next. A round is: the model works, then the approved check runs. | `4` |

**Plan checks and planning modes**

| Variable | Default | Meaning | Example |
|---|---|---|---|
| `FLEET_PLAN_EDIT_CHECK` | `on` | Runs the step's check after each file edit a worker model makes, inside the same round. `off`, `false` or `0` switches it off. Any other value leaves it on. See the notes below. | `off` |
| `FLEET_PLAN_EDIT_CHECK_SECONDS` | 20 | The longest one check after an edit may take, 5 to 120. A value outside the range means 20. | `60` |
| `FLEET_PLAN_EDIT_CHECK_PATIENCE` | 3 | How many edits in a row may fail to improve the check result before the files go back to the best state so far, 1 to 10. A value outside the range means 3. | `5` |
| `FLEET_PLAN_TEST_FIRST` | `off` | `on` proposes separate tests steps. It accepts them only when real tests fail before the implementation and only test paths changed. Other values warn once and mean off. Restart after a change. See [Tests first](tests-first.md). | `on` |
| `FLEET_PLAN_FAIL_FIRST` | `off` | `warn` records whether changed tests fail against the code from the step's first attempt. `enforce` requires that evidence before it accepts a passing check. Other values are ignored with a warning in the log and mean off. Restart after a change. See the note below. | `warn` |

Notes on the edit check:

- An edit that stops a project that loaded from loading is undone, and the model is told why.
- A run that stops improving goes back to its best state.
- A passing check does not end the round at once: the reply names the listed files that are still unchanged, or asks for a last look at the step's text. See [Check after each edit](plan-runs-reference.md#check-after-each-edit).
- When the check names no failing test before the first edit, as when the step writes the test file its check runs, the model only hears the result after each edit. Nothing is undone or put back, and a pass does not end the round.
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
| `FLEET_HARNESS_END_AFTER_READS` | 6 | 1 to 100 | At this many in a row, the round ends. The run log says `read-budget-ended`. Both limits also hold in a first round after it ended with reads only and the model was asked once more to do the work. | `8` |
| `FLEET_HARNESS_MAX_CALLS_REPAIR` | 10 | 1 to 200 | A repair round also ends after this many tool calls. The first round of a step reads as it needs to. | `12` |
| `FLEET_HARNESS_EDIT_LOOP_AFTER_RUNS` | 3 | `0`, or 2 to 20 | How many test runs in a row, with an edit before each, may fail on exactly the same named tests before the round ends. `0` switches it off. Any other number keeps 3. See the note below. | `4` |
| `FLEET_HARNESS_UNTOUCHED_SEND_BACKS` | 2 | 1 to 50 | How many times a step whose check passes is sent back for files it lists but left unchanged, after its one extra round. A file named in a `report_blocker` of the same round is not counted, also in the first round. After that the step is taken with those files named in its done note. The run log has an `untouched-files-accepted` line. | `3` |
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
- Each round of a plan step on an Ollama machine logs a `model-timings` line. It has the prompt tokens, the time Ollama took to read them, the answer tokens and the time to write them. A round on a Junie Local machine logs one too, with the token counts the engine reports, how many of the prompt tokens came from its cache, and the times the fleet measured (the wait for the first word, which includes a model load and a queue, and the whole call). See [architecture.md](architecture.md).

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
| `SANDBOX_MODE`, `SANDBOX_SSH_HOST`, `SANDBOX_SSH_PORT`, `SANDBOX_SSH_USER`, `SANDBOX_SSH_KEY_PATH`, `SANDBOX_SSH_SUDO`, `SANDBOX_EXECUTION_TIMEOUT_SECONDS` | see [`sandbox`](configuration.md#sandbox) | The same settings as the `sandbox` section. They are used when the file does not give them. | `SANDBOX_MODE=off` |
| `HUB_OLLAMA_URL`, `HUB_OLLAMA_MODEL`, `TRIAGE_OLLAMA_MODEL` | `http://127.0.0.1:11434/v1`, `qwen2.5-coder:7b`, `llama3.2:latest` | Seed values for the first-ever start only. They create the first config file. | `HUB_OLLAMA_MODEL=qwen2.5-coder:7b` |

What telemetry records:

- Span names, sizes, counts, durations, statuses and fleet identifiers.
- Never prompts, tool arguments or tool results.
- Only an allow-list of identifier, size and count tags is written. Tool definitions, prompts and tool text never are.

## Fit measurement settings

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

## Variables for the web UI and the scripts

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

Next: [Configuration](configuration.md) for the settings in the config file, or [HTTP interface](http-api.md) for the web addresses the backend answers.
