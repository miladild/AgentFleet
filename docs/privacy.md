# Privacy: what Fleet stores and what leaves your machine

> **At a glance**
> - **What this page is for:** it lists every place Fleet stores data, how long it keeps it, how to delete it, and every network connection it makes.
> - **Who needs it:** anyone deciding whether to try Fleet, and anyone who must answer "where does my code go?".
> - **Time:** about 10 minutes.
> - **You need first:** nothing. Words such as [hub](glossary.md#hub), [worker](glossary.md#worker) and [plan](glossary.md#plan) are in the glossary.

## The short answer

- Fleet runs on your own machines. The models run in Ollama on the [hub](glossary.md#hub) and on your [workers](glossary.md#worker).
- Your prompts, files and tool results go to the model servers you list in Fleet. Those are machines on your network.
- Fleet has no account, no cloud service of its own and no usage reporting.
- Fleet makes only the outside connections listed in [Connections that leave your network](#connections-that-leave-your-network). Each one is optional or starts only when you ask.
- Fleet stores data **unencrypted** on the hub. It is protected only by the file permissions of the account that runs Fleet.
- Fleet has no login. Anyone who can reach the backend can read the stored data through its API. Read [security.md](security.md#the-lan-only-rule) before you open it to your network.

## What Fleet stores on the hub

A folder name below is relative to the **backend folder**. Where that is depends on how you run Fleet.

| How you run Fleet | Backend folder |
|---|---|
| Download, started with `Start-Fleet` | `backend\` inside the folder you unpacked |
| Windows, `Install-Autostart.ps1` from source | `<install-root>\backend`. The default install root is `C:\ProgramData\AgentFleet`. Set `AGENT_FLEET_INSTALL_ROOT` or pass `-InstallRoot` to change it. |
| Linux, `install-autostart.sh` | `~/.local/share/agent-fleet/backend` |
| macOS, `install-autostart.sh` | `~/Library/Application Support/AgentFleet/backend` |
| Source checkout, `npm run dev` | Config in `agent-fleet\fleet.config.json`. Data in `agent-fleet\data\`. Logs in the build output folder of the backend (`agent\bin\...\logs\`). |

The settings `FLEET_CONFIG_PATH`, `FLEET_CONTEXTS_DIR`, `FLEET_PLANS_DIR`, `FLEET_LAB_DIR` and `FLEET_SESSIONS_DIR` move the first five items of the table below. See [configuration.md](configuration.md#environment-variables).

| What | Where | Contents | How long | How to delete |
|---|---|---|---|---|
| Conversation record (durable context) | `contexts\fleet-context.db`, plus `fleet-context.db-wal` and `fleet-context.db-shm` while the backend runs | Every message, which machine answered, every tool call with its arguments and the start of its result, pinned decisions, plan changes, check results, file names and hashes. File contents the model read can be in it. | Until you delete it. Set `history.deleteAfterDays` to delete idle chats on a schedule. The default is to keep everything. A chat that an unfinished plan uses is never deleted by age. | In the web UI: **Config > History > Delete chats not used for...**, or delete a chat from the Sessions list. This overwrites the deleted rows and shrinks the file. To remove everything: stop the backend and delete the `contexts` folder. See [context.md](context.md#keeping-it-small). |
| Old chat files | `sessions\` (only from versions before the database) | Chats saved as JSON by earlier versions. They are imported once and left as a backup. | Until you delete them. | Delete the `sessions` folder after you have checked that the chats are in the web UI. |
| Plan records and run logs | `plans\<id>.json` | The plan, its steps, results, and the run log of every event of the run. This can contain command output and file excerpts. | Until you delete the files. Fleet has no button that deletes a plan. | Stop the backend. Delete the files in `plans` whose names start with the plan id. Start the backend again. |
| Plan documents | `plans\<id>.md` and `plans\<id>.report.md` | A readable copy of the plan, and the run report once a run has ended. | As long as the plan files. | Stop the backend and delete them with the plan files. |
| Frozen tests and baselines | `plans\<id>.frozen\`, `plans\step-baselines\<id>\`, `plans\worker-baselines\<id>\` | Copies of test files and of project files as they were before a step. | As long as the plan files. | Stop the backend and delete them with the plan files. |
| Plan export in a project | `<project folder>\.agent-fleet\plans\<id>.md` | A markdown copy of a plan. Written only when you use the export to the project folder. | Until you delete it. | Delete the file or the `.agent-fleet` folder in the project. |
| Configuration | `fleet.config.json` | Machines and their addresses, models, tools, MCP servers, command tools, limits, the notification address, the worker workspace entries (host, user, key file path, host key). | Until you delete it. | Delete the file. Fleet writes a new default one when it starts. |
| Configuration backups | `fleet.config.json.<date>-<time>.bak`, next to the config | The previous config, made each time the Config panel saves. Fleet keeps the last ten. | The last ten saves. | Delete the `.bak` files. |
| Fit measurements | `lab\fit-history.jsonl`, `lab\weekly-fit-state.json` and imported benchmark results. The `lab` folder is beside the `plans` folder. | Speed and memory numbers of models on your machines, and benchmark counts. No prompts and no code. | Until you delete it. | Delete these files. Deleting the whole `lab` folder also deletes the model lab data in the next row. |
| Model lab data | `lab\model-lab-*` files and the `lab\model-lab-datasets` and `lab\model-lab-runs` folders | Training datasets: the examples you uploaded or took from the saved chats you picked. They can hold prompts, replies and code. Also the records of variants, comparisons and training jobs, the source folder setting, and each comparison's results, with the logs of its temporary benchmark backend when a run failed. | Until you delete it. | Delete a dataset, a variant or a training job in the model lab page. Comparisons have no delete button: stop the backend and delete `model-lab-comparisons.json` and the `model-lab-runs` folder. |
| Logs | `logs\agent-<date>.log` | What Fleet did: requests, which machine got a call, errors. The log records tool calls, so a path or a short argument can appear. | The last 14 daily files. | Delete the files. The web UI **Logs** button shows only the newest file. |
| Trace files | `logs\` (JSON lines), only when `FLEET_TELEMETRY` is `file` | Span names, sizes, counts, durations and statuses. Never prompts, tool arguments or tool results. | Until you delete them. | Delete the files, or leave `FLEET_TELEMETRY` unset. It is `off` by default. |
| Web UI log | `<install-root>\frontend.log` (Windows autostart) | Output of the web UI server. | Until you delete it. | Delete the file. |
| Install record | `<install-root>\fleet-install.json` (Windows tray) | Install folder, ports, task names and version. | Until you uninstall. | `Install-FleetTray.ps1 -Uninstall` removes it. |
| Temp folders for commands | `agentfleet-step-temp\` in the system temp folder of the hub | A fresh empty folder for each command that a plan step or a chat tool runs, used as `TEMP`, `TMP` and `TMPDIR`. | Removed when the command ends. Fleet also removes folders that were left behind for more than a day. | Delete the folder when Fleet is stopped. |

The web UI also uses the browser's local storage on the computer where you open it. It holds the id of the last open chat, the project folder you chose, the theme, the page layout, the look of the live view, the list of plan notices you dismissed, and the last recipe and view of the model lab. Clear it with your browser's "clear site data" for the web UI address. It holds no chat text.

## What Fleet stores on a worker

Only a worker that has a [worker workspace](configuration.md#worker-workspace) holds project files.

| What | Where | Contents | How long | How to delete |
|---|---|---|---|---|
| Staged project copy | `<workspace root>/agentfleet/plans/<plan id>/<machine>/project` | A copy of the project made for a plan. It leaves out `.git`, dependency and build folders, environment files, private notes, and key and certificate files. Results of the model's work and of checks are in it. | Until you delete it. | Delete the plan folder under the workspace root when no plan needs it. |
| Scratch and temp copies | Next to `project`: `project-scratch` and `project-tmp` | A throwaway copy used by a check, and the temp folders of commands. | Temp folders are removed when each command ends. | Delete them with the plan folder. |
| Ollama models | The Ollama model folder of the machine | Model files you downloaded. | Until you remove them. | `ollama rm <model>` on the worker. |

Fleet does not send the project history or remotes to a worker. A worker copy has local-only Git data. See [security.md](security.md#worker-plan-workspaces).

## What Fleet stores in other places

- **VS Code extension.** It keeps the plans it watches in VS Code's own extension state. It stores no chat text. The backend address is a VS Code setting.
- **Sandbox key.** If you use **Config > Sandbox**, Fleet makes an SSH key at `~/.ssh/agent-fleet_rsa` for the account that runs the backend. Delete that file to remove it.
- **Worker key.** You make the key for a worker workspace yourself. It stays where you put it, on the hub. See [adding-machines.md](adding-machines.md).
- **Model lab training, in WSL on the hub.** The setup script and every training job use the folder `~/fleet-modellab` in your Ubuntu home. It holds the Python environment, the downloaded base models and one folder per job with its adapter and GGUF files, and a `baselines` folder with untouched copies that later jobs use again. Deleting a job in the model lab page removes its job folder and its models, not those copies. To remove all of it, run `rm -rf ~/fleet-modellab` in WSL. A trained model is made from your dataset and can repeat text from it.
- **Model lab models in Ollama.** Variants and trained models are Ollama models whose names start with `lab-`. Variants sit on the machine you made them on. Trained models are added to the hub's Ollama. A question you ask them in the model lab, and the answers, are kept in memory only, until the backend restarts. The model lab page deletes the ones it made. `ollama rm lab-<name>` removes one by hand.

## Connections that leave your network

Almost every connection goes to a machine on your own network. These are the connections that do not, or that you control.

| Connection | When it happens | What is sent | How to switch it off |
|---|---|---|---|
| Model servers (Ollama) on the hub and the workers | Every chat and plan call | Prompts, file contents, tool results. These go to the addresses you list in **Config > Machines**. | Remove the machine. Use only addresses you trust. |
| `web_search` | In ordinary chat, when you or the model use it | The search words go to DuckDuckGo (`html.duckduckgo.com`). | Switch the tool off in **Config > Tools**. Plan steps never get it. |
| `web_fetch` | In ordinary chat, when you or the model use it | A request to the page address that you or the model chose. It refuses local and private addresses. | Switch the tool off in **Config > Tools**, or limit it with `tools.webFetch.allowedHosts`. Plan steps never get it. |
| MCP servers you add | When the model calls a tool of that server | Whatever the model puts in the tool call. A remote server receives it. A local server may contact the internet itself. | Remove the server in **Config > Tools**, under **MCP servers**. See [tools-and-mcp.md](tools-and-mcp.md). |
| Command tools you add, and `http_request` | When the model calls them | Whatever the command or request does. Fleet asks first by default for `http_request` in chat. | Switch the tool off, or leave **chatApprovals** at `risky` or `all`. |
| Check for updates (Ollama) | Only when you press **Check for updates** in the Setup tab | One request to `api.github.com`. It sends a generic user agent and no credentials. A download from `github.com` starts only after you confirm an Update. | Do not press the button. Nothing contacts GitHub at start-up or on a timer. See [Updating Ollama](update-backup-uninstall.md#updating-ollama). |
| Model downloads | When you press a download button, or run `ollama pull` or `Add-FleetNode.ps1 -Pull` | The model name goes to the Ollama library, through the Ollama on that machine. | Do not download. Copy models by hand. |
| Model lab training downloads | When a training job uses a base model that is not downloaded yet, and when you run the model lab setup script | The base model's files are downloaded from Hugging Face into WSL. The setup script downloads `uv`, Python packages and llama.cpp. | Do not run the setup script or start training. See [model-variants.md](model-variants.md#fine-tuning). |
| Notification address | When a plan needs you, if you set `notifyUrl` | A small JSON message with the plan and step names, and the reason. | Remove `notifyUrl` from the config. Use only an address on a private network. |
| Trace export (OTLP) | Only when `FLEET_TELEMETRY` is `otlp` | Span names, sizes, counts and durations to `OTEL_EXPORTER_OTLP_ENDPOINT`. Never prompts or results. | Leave `FLEET_TELEMETRY` unset. |
| Installing tools | When you run `Setup-Hub.ps1`, `Install-FleetToolchains.ps1`, `npm install` or `dotnet restore`, or the Ollama installer | Package downloads from their own sources. Your data is not sent. | Install the runtimes by hand from your own sources. |

Fleet has no connection to a stock, finance or data provider. If you want one, add it yourself as an MCP server or a command tool. Then it is on the list above.

Fleet itself never sends your config, your chats or your plans to the project's authors or to any third party.

## What is never sent anywhere

- Fleet makes no call to any service run by its authors. There is no account, no licence check and no usage reporting.
- Telemetry is off by default. With `file` or `otlp` it never contains prompts, tool arguments or tool results.
- The conversation record, the plan records and the run logs stay on the hub.
- Secret files (`.env`, keys, certificates, `.npmrc`, `fleet.config.json`) are kept out of file listings and searches, and out of the staged copy on a worker.
- Unattended plan steps cannot use `web_search`, `web_fetch`, `http_request`, MCP tools or command tools.

Two cautions. A model can still read a secret file by its full path in chat on the hub. Text that a model reads from a web page or a file can steer it. See [security.md](security.md#what-the-model-can-do-to-you).

## Details

### Where to look for a store

1. Open the web UI.
2. Use **Config** and the **Logs** button for the config and the log.
3. In a terminal, run `Get-Content "$env:ProgramData\AgentFleet\fleet-install.json"` on a Windows install. It names the install root.
4. Open the folders named above.

### Keeping a copy before you delete

Use **Export JSON** in a chat's Context panel to keep one chat. To keep everything, follow [Back up what matters](update-backup-uninstall.md#back-up-what-matters).

Next: [Update, back up and uninstall](update-backup-uninstall.md), or [Security](security.md) for the risks that remain.
