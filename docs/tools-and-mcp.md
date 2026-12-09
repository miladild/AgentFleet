# Tools and MCP

> **At a glance**
> - **What this page is for:** it lists every tool the assistant can use. It shows how to turn tools off and how to add your own command or MCP server.
> - **Who needs it:** users and operators.
> - **Time:** 5 minutes to read the table. 10 minutes to add a command tool or an MCP server.
> - **You need first:** a running fleet and the web UI open. Read [security.md](security.md) before you add tools that run commands or fetch pages.

A tool is an action the assistant can take, such as reading a file or running a command. This page covers built-in tools, your own command tools, [MCP](glossary.md#mcp) servers and tools in VS Code. Words such as hub, worker and step are in the [glossary](glossary.md).

## All built-in tools

The columns "Chat", "Plan mode" and "Plan steps" show where each tool is offered:

- **Chat:** ordinary conversation.
- **Plan mode:** the assistant is writing a plan that you have not approved yet. Only read-only tools exist.
- **Plan steps:** the approved plan is running.

| Tool | What it does | Who may use it | Limits |
|---|---|---|---|
| `read_file` | Reads a text file. A start and end line read only that part. | Chat, plan mode, plan steps | On the hub, a full path can read secret files too. |
| `write_file` | Creates a file or replaces one completely. | Chat, plan steps | Not offered in plan mode. |
| `edit_file` | Changes part of a file by replacing exact text. It cannot drop the rest of the file. | Chat, plan steps | Not offered in plan mode. |
| `list_directory` | Lists a folder, folders first. | Chat, plan mode, plan steps | None beyond the file rules below. |
| `find_files` | Finds files by pattern. `*.cs` matches file names anywhere below the folder. `src/**/*.tsx` matches the path below it. `*` and `?` stay inside one folder name. `**/` matches any number of folders, none included. Case is ignored. | Chat, plan mode, plan steps | At most 300 paths. |
| `search_files` | Searches file contents for a regular expression, like `grep -rn`. It can be limited to files whose name matches a pattern. | Chat, plan mode, plan steps | At most 100 matches. Skips dependency and build folders (`node_modules`, `bin`, `obj`, `.git`, `dist` and the like), binary files and files over 2 MB. |
| `project_overview` | Shows a project at a glance: folders, how to build and test it, and the start of its README. | Chat, plan mode, plan steps | Folders three levels deep by default, at most six. Dependencies and build output are skipped. Links are shown but not opened. Build and test commands come from `package.json` scripts, `.csproj`, `pyproject.toml`, `Cargo.toml`, `go.mod`, Makefile and similar files. |
| `move_file` | Moves or renames a file or folder. A file moved onto a folder lands inside it. | Chat, plan steps | Replaces an existing file only when told to. Never replaces a folder. Never moves the project folder itself. |
| `delete_file` | Deletes one file or an empty folder. | Chat, plan steps | Refuses a folder with contents and the project folder itself. |
| `run_command` | Runs a shell command: builds, tests, package installs, any installed tool. | Chat, plan steps | In chat it runs on the hub as the backend's account. In plan steps it runs on the selected worker. Chat asks first at the default approval level. |
| `run_git_command` | Runs git in a repository folder. | Chat | Chat asks first at the default approval level. Plan steps use a read-only Git tool instead. |
| `run_sandboxed_code` | Runs Python, JavaScript or bash in a throwaway Docker container. | Chat | Off when no Docker is found. Not available in plan steps. See [The sandbox](#the-sandbox). |
| `web_search` | Searches the web with DuckDuckGo. No key needed. | Chat, plan mode | Plan steps never get it. |
| `web_fetch` | Fetches a page and returns its readable text. | Chat, plan mode | Plan steps never get it. Refuses private and local addresses. Reads at most 2 MB. See [security.md](security.md#what-web_fetch-refuses). |
| `http_request` | Calls an HTTP API with any method, headers and body. Returns the status and the raw body (JSON is pretty-printed). | Chat | Not in plan steps. Chat asks first at the default approval level. |
| `validate_diagram` | Checks Mermaid diagram source with the real Mermaid parser and returns the corrected source. | Chat, plan mode | Read-only. |
| `record_decision` | Pins a decision or constraint so every later agent receives it. | Plan mode, plan steps, and in chat when you ask it to remember something | See [context.md](context.md#how-to-pin-a-decision). |
| `search_context` | Searches this conversation's durable record for a word. | Chat, plan mode, plan steps | See [context.md](context.md). |
| `propose_plan`, `get_plan` | Propose a plan. Read the saved plan. | Plan mode only | See [planning.md](planning.md). |
| `report_blocker`, `propose_check` | `report_blocker` lets a step's model say the check cannot pass or the machine stops the work. The runner verifies this against the check's own output. `propose_check` is how the auditor of a broken check proposes a replacement. | The plan runner only, never chat | See [plan-runs-reference.md](plan-runs-reference.md#a-broken-check-is-not-a-failing-check). |
| `dispute_test` | Says that a frozen test is wrong. | A plan step, only while tests are frozen | See [planning.md](tests-first.md#disputing-a-frozen-test). |

Where the file and command tools run:

- In chat, they work on **the hub machine's own disk**, as the account the backend runs as. Give full paths.
- During an approved plan step, they work in the step's copy of the project on the selected worker.
- The file tools behave the same in both places, with the same limits and replies.
- When `find_files`, `search_files` and `project_overview` walk a folder, they never follow a link. They never show secret or private files (`.env` files, keys, certificates, credential files). The project folder decides this when there is one. In chat on the hub, the folder the walk starts in decides. See [security.md](security.md#what-the-file-tools-show-and-hide).

Small local models do better with small precise tools than with big blunt ones. This is why there are separate search, read and edit tools.

## How to switch a tool off

1. Open the web UI and go to **Config**.
2. Under **Built-in tools**, clear the box next to the tool.

You should see: the change is saved at once. The next message no longer offers the tool. No restart is needed. A disabled tool is not offered to the model at all.

The same setting in `fleet.config.json` is `"tools": { "run_command": { "enabled": false } }`.

If you turn off `run_command`, `run_git_command` and `write_file`, the assistant can read and search but cannot change anything. This is a reasonable first setting on a machine where you do not fully trust the models.

## How to try a tool yourself

1. Open **Config > Tools**.
2. Find the tool and select its **Try** link.
3. Fill in its values and press **Run**.

You should see: exactly what the model would get back. The tool really runs, on the hub. Use this to check an MCP server or one of your own tools before you leave it to the model.

## How to add your own command tool

A command tool gives the assistant one fixed command that you wrote. You do not need to write code.

1. Open the web UI and go to **Config > Tools**.
2. Find **Your own tools** and select **New tool from a command**.
3. Optional: use **Start from** to load a template (.NET tests, an npm script, pytest or `dotnet format`).
4. Fill in the fields, using the example below as a guide.
5. Put `{name}` in the command wherever the model should fill in a value.
6. For each `{name}`, describe the value and say whether it is required.
7. Press **Try it**. Type values for it and run it.
8. Tick **it only reads** if the tool changes nothing, such as one that lists or checks.
9. Press **Add and save**.

You should see: the tool in the list. The next message can use it, in the web UI, in plan runs and in `@fleet`.

Example values:

| Field | Example |
|---|---|
| Name | `run_tests` |
| What it does (the model reads this) | Runs the .NET tests of a project and reports which failed. |
| Command | `dotnet test {project} --nologo` |
| Run it in (optional) | `C:\projects\shop`, or `{folder}` to let the model choose |

An optional value that the model leaves out drops its whole argument. `--filter={filter}` disappears. It does not become `--filter=`.

Rules for command tools:

- **No shell.** The command runs as a program with separate arguments, never through `cmd` or `sh`. Whatever the model fills in is always exactly one argument and cannot start a second command. The program itself is fixed. Only its arguments can be filled in.
- **Windows scripts.** A `.cmd` or `.bat` program (such as `npm`) is run by `cmd.exe`. For those, a value may not contain `" % ! & | < > ^`.
- **Pipes and several commands.** Write a script file and point the tool at it.
- **Read-only.** A tool marked **it only reads** is allowed while a plan waits for approval.
- **Time and output limits.** The default time limit is two minutes (up to ten). Long output is cut to its start and its end, where test summaries are.

### The same tool in `fleet.config.json`

```json
"customTools": {
  "run_tests": {
    "description": "Runs the .NET tests of a project and reports which failed.",
    "command": "dotnet test {project} --nologo",
    "parameters": [{ "name": "project", "description": "Path to the test project or solution", "required": true }],
    "workingDirectory": null,
    "timeoutSeconds": 300,
    "readOnly": false,
    "enabled": true
  }
}
```

### Example: check whether a model fits a machine

`fleet.config.example.json` ships a `model_fit` tool. It wraps [llmfit](https://github.com/AlexsJones/llmfit), which you install with `uv tool install llmfit`.

- The model passes a model id from llmfit's catalog and a context length.
- To score a machine other than the one the backend runs on, it also passes that machine's graphics memory, RAM and core count (`16G`, `64G`, `32`).
- llmfit answers with the memory the model needs. It also gives an estimated speed on the GPU, with part on the CPU, and on the CPU alone.
- These are estimates from a memory-bandwidth formula, not measurements. The [model lab](model-lab.md)'s fit measurement records the real split on a machine.
- If `llmfit` is not on the backend's PATH, put its full path at the start of the command.
- The tool is read-only, so it stays available while a plan waits for approval.

## How to add an MCP server

[MCP](https://modelcontextprotocol.io) (Model Context Protocol) is a standard way for a program to offer tools to an AI. There are servers for documentation search, GitHub, databases, browsers and more. The fleet can connect to them.

1. Open the web UI and go to **Config > Tools**.
2. Scroll to **MCP servers**.
3. Choose one of the four ways to add a server (listed below).
4. Press **Test**.
5. Read the result. If the server starts, it shows the tools it offers. If it does not start, it shows what the server printed, such as a missing `npx`, an npm 404 or a missing key. Fix that and press **Test** again.
6. Press **Add and save**.

You should see: the server in the list with its tools. It is connected straight away and the next message can use it. There is no restart.

![The Tools tab of Config: the chat approval choices, your own command tools, and the MCP servers section with its catalog](images/tools-tab.png)

*The Tools tab: chat approvals at the top, then your own tools and MCP servers.*

Each server then has **Turn off**, **Edit** and **Remove**. Each of its tools has its own switch.

The four ways to add a server:

1. **Pick from a list.** This is a catalog of servers that work well for coding. Categories: documentation (Microsoft Learn, Context7, DeepWiki, Hugging Face), browsers (Playwright, Chrome DevTools), code and files (GitHub, git for one repository, files in one folder), thinking and memory (sequential thinking, memory, time) and Azure. Each card says what it needs. It warns when that is missing on the hub: Node.js for `npx` servers, [uv](https://docs.astral.sh/uv/) for `uvx` ones. **Set up** fills in the form. A value it needs from you, such as a folder or repository, gets its own field. Anything to prepare, such as a token, is explained there.
2. **From your other apps.** These are servers you already set up in VS Code, Claude Desktop, Claude Code, Cursor or Windsurf on this computer. Tick the ones the fleet should have and press **Add the ticked ones**. The list never shows secret values. An entry with a secret written into it is flagged, because it would be copied into `fleet.config.json` as it is. An entry that uses VS Code's `${input:...}` is flagged too. The fleet cannot ask for a value, so edit it to use `${env:NAME}`.
3. **Custom server.** Enter a name. Then enter either a command to run on the hub (`npx -y ...`, `uvx ...`, a path to a program) or a web address. Add environment variables or headers if it needs a key.
4. **Paste mcp.json.** Paste the JSON from a server's README, from VS Code's `mcp.json`, or from a Claude or Cursor config. Both `"servers"` and `"mcpServers"` work. Names are tidied up.

### The same servers in `fleet.config.json`

```json
"mcpServers": {
  "microsoft-learn": {
    "type": "http",
    "url": "https://learn.microsoft.com/api/mcp"
  },
  "files": {
    "type": "stdio",
    "command": "npx",
    "args": ["-y", "@modelcontextprotocol/server-filesystem", "C:\\Users\\you\\notes"]
  }
}
```

The field names are the same as VS Code's `mcp.json`. A change made by hand in the file is picked up at the next backend start, or as soon as anything is saved from the Config panel.

### Rules for MCP servers

- **Names.** Tools are renamed `<server>_<tool>`, for example `microsoft-learn_microsoft_docs_search`. Servers often reuse names that built-in tools already have.
- **Secrets.** Never write a token into the file. Set it as an environment variable on the machine. Refer to it as `${env:NAME}` in `args`, `env`, `url` or `headers`. The Config panel warns when a value looks like a real secret. The backend reads its environment when it starts, so restart the backend once after you set a new variable.
- **Failures.** A server that will not start is skipped. The reason, including what it printed, is shown in the panel and in the log. It never stops the backend from starting.
- **Windows.** `npx`, `npm`, `pnpm` and `yarn` are run through `cmd.exe` for you.
- **Approval.** MCP tools run as soon as the model calls them. The default chat level (`risky`) does not ask for them. Only [chat approvals](configuration.md#chatapprovals) set to `all` ask, unless the tool is declared read-only. Look at what a server exposes before you enable it. For example, the reference server `server-everything` has a `get-env` tool that returns every environment variable, secrets included. Clear its box, or do not use that server.
- **Read-only servers.** A server that says a tool is read-only (a `readOnlyHint`) stays available in plan mode before a plan is approved.
- **Plan steps.** Unattended plan steps do not get MCP or command tools. See [security.md](security.md#worker-plan-workspaces).

## Tools in VS Code

`@fleet` gets its tools from four places. Only the last is VS Code's own configuration.

| | Built-in tools | Your own tools | Fleet MCP servers | VS Code tools |
|---|---|---|---|---|
| Defined in | the backend | `customTools` in `fleet.config.json` | `mcpServers` in `fleet.config.json` | `.vscode/mcp.json`, your user `mcp.json`, other extensions |
| Runs | on the hub, in the backend | on the hub, started by the backend | on the hub, started by the backend | through VS Code |
| In the web UI | yes | yes | yes | no |
| In `@fleet` | yes | yes | yes | yes |

`.vscode/mcp.json` configures VS Code, not the fleet. The backend never reads it. Configure a given server in one place only. Otherwise `@fleet` sees it twice under different names.

## Details

This part is reference. It has three sections:

1. [The sandbox](#the-sandbox): limits, the four choices and the `sandbox` settings.
2. [How to set up the sandbox over SSH](#how-to-set-up-the-sandbox-over-ssh): five steps.
3. [How to add a tool in code](#how-to-add-a-tool-in-code): for people who change the backend.

### The sandbox

`run_sandboxed_code` runs code in a Docker container with these limits:

- It has no saved state.
- It runs as an unprivileged user.
- It has a read-only file system and no Linux capabilities.
- It has a memory limit and a CPU limit.
- It has a short time limit: 20 seconds by default.

The container does have outbound network access, so package installs work. This also means it can reach other machines on your network.

How to set it up:

1. Open the web UI and go to **Config**, then **Sandbox**.
2. Choose where the container runs (the four choices are below).
3. Press **Test**.
4. Press **Save**.

You should see: the setting applies at once, without a restart.

The four choices:

| Choice | `mode` | Where the container runs | When to use it |
|---|---|---|---|
| **Automatic** (default) | `auto` | Docker on the hub, if it is installed | Most setups. If Docker is missing, the tool is not offered. |
| **This computer** | `local` | Docker Desktop (Windows, macOS) or Docker Engine (Linux) on the hub | The hub has Docker and you want to be explicit. |
| **Another machine, over SSH** | `ssh` | Docker on a Linux machine, reached over SSH with a key | The hub has no Docker. It also keeps model-written code off the hub entirely. |
| **Off** | `off` | Nowhere | You want no sandbox tool. |

**Test** checks these things in order and says what to do when one fails:

1. It signs in.
2. It checks that Docker runs there and that the account may use it. When it may not, it shows the exact `usermod` line.
3. It checks whether the two container images are already downloaded.
4. If they are not, **Download them now** fetches them (about 250 MB) and runs a real snippet.

This way the model's first call does not spend its time limit waiting for a download.

### How to set up the sandbox over SSH

1. On the sandbox machine, install an SSH server and Docker Engine (`curl -fsSL https://get.docker.com | sh`). Put the account in the `docker` group (`sudo usermod -aG docker <account>`), then sign out and in.
2. In **Config**, **Sandbox**, choose **Another machine, over SSH**. Type its address and the account.
3. Press **Create a key for the fleet**. The fleet makes its own key pair (`~/.ssh/agent-fleet_rsa` for the account the backend runs as, readable by that account only). The private half never leaves the hub. An existing key file is never overwritten.
4. Press **Add the key to that machine**. Type that account's password once. The fleet adds its public key to `~/.ssh/authorized_keys` there. The password is used for that one sign-in and is not saved or logged. On a machine that accepts only keys, or on a Windows machine, **Or do it by hand** shows the line to run there instead.
5. Press **Test**, then **Save**.

You should see: after the first successful test, the machine's identity (its SSH host key fingerprint). **Save** remembers it. From then on the fleet refuses to run code on a machine that answers with a different key. Something else that takes over that address therefore cannot receive your code. If you reinstall the sandbox machine, press **Test** and **Save** again to remember its new key.

The same settings are the `sandbox` section of `fleet.config.json`. A hand edit applies at the next start.

```json
"sandbox": { "mode": "ssh", "host": "192.0.2.30", "user": "builder", "keyPath": "C:\\Users\\me\\.ssh\\agent-fleet_rsa",
             "hostKey": "SHA256:..." }
```

| Setting | Meaning |
|---|---|
| `mode` | `auto`, `local`, `ssh` or `off`. |
| `host`, `user`, `keyPath`, `port` | For `ssh`. `port` is optional. |
| `sudo` | `true` is for an account that may run `sudo docker` without a password instead of being in the `docker` group. |
| `hostKey` | The remembered host key. Without it, any host key is accepted. |
| `timeoutSeconds` | The time limit per run in every mode. Range 1 to 120, default 20. |

### How to add a tool in code

Most tools do not need code: a command tool or an MCP server covers them. Write code only for something that has to live inside the backend.

1. Write a static method that returns a string (see `HubShellTools.cs`).
2. Add its description to the dictionary that `CreateDescriptions()` returns, in `BuiltInTools.Descriptions.cs`. That string is what the model reads and what the Config panel shows.
3. Wrap it with `AIFunctionFactory.Create(...)` in the matching `BuiltInTools.*.cs` file (for example `BuiltInTools.Workspace.cs`). Add it to the list in `OfferedTools` in `BuiltInTools.cs`.
4. Say when to use it in the agent's instructions (`Chat/AgentInstructions.cs`). If it changes anything, keep it out of the read-only set, because plan mode allows only read-only tools before approval.
5. Optional: add a renderer in `src/components/toolRenderers/` and register it in `src/components/toolRenderers/ToolRenderers.tsx`. Add tests in `agent.Tests`.

Two things trip people up with local models:

- A parameter that is optional needs a default (`= null`). Otherwise the model is told it is required.
- A raw JSON parameter needs a `[Description]`. Otherwise Ollama rejects the tool.

Next: [Security](security.md), [Planning](planning.md)
