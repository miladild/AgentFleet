# Agent Fleet chat participant

> **At a glance**
> - **What this page is for:** install and use the VS Code extension that adds `@fleet` to the Chat panel and adds **Fleet Router** as a chat model.
> - **Who needs it:** anyone who wants to use the fleet from VS Code.
> - **Time:** about 10 minutes to install and try.
> - **You need first:** the Agent Fleet backend running and reachable from the machine where VS Code runs, VS Code 1.104 or newer, and Node.js with npm to build the extension.
>
> Back to the [docs index](../docs/README.md). Words such as [hub](../docs/glossary.md#hub), [step](../docs/glossary.md#step) and [check](../docs/glossary.md#check) are explained in the [glossary](../docs/glossary.md).

The extension has two parts. Both call your Agent Fleet backend, which routes work across the machines and models you configured.

- **`@fleet`** is a chat participant. It has plan buttons and session integration.
- **Fleet Router** is a model in the VS Code model picker. It works in ordinary chat and agent workflows.

The extension talks straight to the backend (default port 8000). It does not go through the web UI.

## How to set the backend address

The address is the setting **`agentFleet.backendUrl`**.

1. Open VS Code settings and search for `agentFleet.backendUrl`.
2. If VS Code runs on the same machine as the backend, leave the default `http://localhost:8000`.
3. If VS Code runs on another machine on your network, set it to the [hub](../docs/glossary.md#hub)'s address. Example: `http://192.0.2.10:8000`.
4. Give the hub a fixed address (a DHCP reservation on your router). The setting then keeps working when the lease changes.

## How to install the extension

1. Open a terminal in `vscode-fleet/` and run:

   ```powershell
   npm install
   npm run compile
   npx --yes @vscode/vsce package --allow-missing-repository
   code --uninstall-extension local.agent-fleet-chat
   code --install-extension agent-fleet-chat-<version>.vsix
   ```

   Uninstalling first stops VS Code from keeping an old copy next to the new one.

2. If you also use VS Code Insiders, repeat the two `code` commands with `code-insiders`. The two builds keep separate extension folders.
3. **Fully close and reopen VS Code.** "Developer: Reload Window" does not reliably load a freshly installed `.vsix`.
4. Open VS Code Chat and type `@fleet what does the % operator do in Python?`

You should see: a streamed answer that ends in `via <machine>`.

If typing `@fleet` shows a list of workspace files instead of a chat participant, the extension is not loaded in that VS Code build. Run `code --list-extensions` and `code-insiders --list-extensions`. Install into the one you use.

The script `scripts/Install-VSCodeExtension.ps1` does the build and install for both VS Code and Insiders. See the [scripts page](../scripts/README.md).

## How to select Fleet Router in the model picker

1. Install the extension and reopen VS Code.
2. Open the Chat model picker.
3. Select **Agent Fleet · Fleet Router**.
4. If it is hidden, run **Chat: Manage Language Models**, find Agent Fleet, and make Fleet Router visible.

You should see: Fleet Router as the selected model in the chat input.

What Fleet Router is:

- It is the fleet's existing routing policy. It is not a selector for one machine or one Ollama model.
- Its requests go directly to the configured backend, use its fleet tools, and keep the same backend URL and LAN boundary as `@fleet`.
- It advertises tool calling for agent mode and streams text and tool calls.
- Image input is not supported.
- In backend [plan mode](../docs/planning.md), a proposed plan is shown in chat as text. Type `approve` to approve it, or give feedback to revise it. The Approve and Reject buttons are only in `@fleet`.

The provider API needs VS Code 1.104 or newer. Current VS Code BYOK model access supports chat without a Copilot plan. Business and Enterprise policies can restrict BYOK models.

## How to run a plan from VS Code

1. Start the request with `/plan`. Example: `@fleet /plan add rate limiting to the API in C:\src\myapp`.
2. Wait for the answer. The strongest machine explores the code with read-only tools. It answers with a plan: the goal, the steps, which kind of machine does each step, and any diagram.
3. Choose a button under the plan:
   - **Approve and run** starts the plan in the background on the backend, one [step](../docs/glossary.md#step) at a time. The fleet runs each step's own [check](../docs/glossary.md#check).
   - **Reject** discards it. To change the plan instead, reply with what to change.
   - **Stop** halts a running plan. The plan card also shows the plan's status.
4. You can close VS Code once a plan is approved.

You should see: the plan start, and a progress notification in VS Code.

What `/plan` does:

- Plan mode applies to that chat and its follow-ups, whatever the web UI's switch says. The web UI's switch still turns it on for every chat.
- Typing `approve` in the chat also approves the pending plan.

What the backend does after approval:

- It keeps running the plan after you close VS Code.
- It spreads the steps over your machines by tier.
- It keeps its place after a restart. If a step was interrupted in a worker workspace, it waits for your approval.

### How to see how a plan is going

1. Type `@fleet /status`.
2. Read the report in the chat: steps, attempts, which machine did what, and the files changed.
3. Use **Stop it**, or **Approve and resume** when the plan is blocked.

The web UI's **Plans** button shows the same report.

While a plan runs, VS Code shows a progress notification. It reconnects to the plan after VS Code restarts. When the plan finishes or blocks, the notification offers **Open report** and **Watch it live**. Backend and stream failures are written in the chat.

For a partial answer or an earlier agent failure, open the web UI's **Context** panel. It shows the error, any partial output, the next handoff, and what each agent received. See [durable context](../docs/context.md#errors-and-recovery).

### How to watch a plan live

Choose **Watch it live** in any of these places:

- as soon as `@fleet /plan` starts
- under a proposed plan
- under `@fleet /status`
- after approving
- the command **Agent Fleet: Watch the running plan live**

It opens the web UI's live view in VS Code's Simple Browser. The view shows these in order:

1. While the plan is worked out: the files and searches the strongest machine goes through.
2. The plan, with approve and reject.
3. The run: the steps as a pipeline, the machine on each, and a log of what they do. It updates every two seconds.

A blocked plan says why and offers to retry or skip the step.

The extension looks for the web UI on the backend's machine at port 3000. The setting `agentFleet.webUrl` sets another address.

### What the live view and report do not show

- The live view shows the machine and tier assigned to a step. It does not put that machine's exact Ollama model alias on each agent card.
- A plan report lists the files Git detected as changed, when the project is a Git repository. It is a file list, not an inline patch viewer.
- For a normal `@fleet` coding turn, inspect the workspace's Source Control changes to review the edits.

## How to hand a plan from Copilot to the fleet

Work the plan out with Copilot first. Then hand it over in one of two ways.

**In agent mode:**

1. Ask Copilot to send the plan to the fleet. Example: "run this plan on my machines overnight". Or mention `#fleetPlan`.
2. Copilot calls the extension's **Run a plan on Agent Fleet** tool with a check command and a tier for every step.
3. The fleet reviews the plan and tells Copilot what to fix.
4. VS Code shows you the steps and asks before it starts.

`#fleetStatus` lets Copilot report how the plan is going.

**In the same chat:**

1. Send `@fleet /plan` or `@fleet run the plan above`.
2. The extension reads the rest of the chat with the chat's **Copy All** command and puts your clipboard text back. An image on the clipboard is lost. The reason: VS Code gives `@fleet` only its own turns.
3. The strongest machine turns the plan into a fleet plan for you to approve.

The setting `agentFleet.readWholeChat` turns this off.

## Which tools does `@fleet` see?

`@fleet` gets tools from four places. They are configured in different files. Only the last is VS Code's own configuration.

| | Built-in tools | Your own tools | Fleet MCP servers | VS Code tools |
|---|---|---|---|---|
| Examples | `read_file`, `edit_file`, `search_files`, `find_files`, `write_file`, `run_command`, `run_git_command`, `web_search`, `web_fetch` | A command you define, such as a project script | Any MCP server you add to the fleet | Tools from VS Code's `mcp.json`, and other extensions' language model tools |
| Defined in | C# in `agent-fleet/agent/Tools/BuiltInTools.cs` | `customTools` in `fleet.config.json`, or the web UI's Config panel | `mcpServers` in `fleet.config.json`, or the web UI's Config panel | `.vscode/mcp.json`, or the user-level `mcp.json` |
| Turned on or off in | `fleet.config.json` or the Config panel | The same, per tool | The same, per server and per tool | `mcp.json` (add or remove the server) |
| Runs | On the hub, inside the backend | On the hub, started by the backend | On the hub, started by the backend | Through VS Code: a local process it launches, or a remote server it calls |
| In the web UI at `localhost:3000` | Yes | Yes | Yes | **No** |
| In `@fleet` inside VS Code | Yes | Yes | Yes | Yes |
| Confirmation | `run_command`, `run_git_command` and `http_request` ask first by default. At the `all` level every tool that is not read-only asks (an Allow / Refuse prompt). Other tools run without a prompt at the default level | No prompt at the default level. At the `all` level an Allow / Refuse prompt | No prompt at the default level. At the `all` level an Allow / Refuse prompt (a tool a server marks read-only never asks) | The tool can ask inline through VS Code's native confirmation flow. MCP servers also have a trust prompt |

The rule: **`.vscode/mcp.json` configures VS Code, not the fleet.** The backend never reads that file.

- To give the web UI a tool too, add the MCP server to the fleet. Use the Config panel, "MCP servers". It uses the same field names as `mcp.json`, so an entry can be pasted across.
- The extension hides a VS Code MCP tool when its full description and normalized input schema uniquely match an enabled fleet MCP tool.
- If the schemas differ, both tools may still appear. Configure a given server in one place to avoid that.

How a tool call works:

1. The fleet's routed model decides whether to call a tool.
2. The selected model provider calls the backend for generation.
3. VS Code runs any tool the model requests and hands the result back, so the fleet can continue.
4. In the `@fleet` flow, the extension passes VS Code's chat invocation token to `vscode.lm.invokeTool`. A tool that asks for confirmation through its `prepareInvocation` hook gets the native inline Continue/Cancel prompt.

Chat approvals (Config, Tools tab) are on at the `risky` level by default. A shell, Git or HTTP call waits for your answer before it runs. At the `all` level every tool that is not read-only waits. The extension shows its own Allow and Refuse prompt for the chats it started. The web UI card still works.

### How to add an MCP server for `@fleet` only (VS Code's config)

`@fleet` picks up whatever VS Code has registered in `vscode.lm.tools`. You configure these the normal VS Code way. There are two scopes:

- **One workspace:** `.vscode/mcp.json` in that workspace's folder.
- **Every workspace:** run **MCP: Open User Configuration** from the Command Palette and add the server there.

Format, for example with Microsoft Learn's documentation server:

```json
{
  "servers": {
    "microsoft-learn": {
      "type": "http",
      "url": "https://learn.microsoft.com/api/mcp"
    }
  }
}
```

Local servers that run as a process use `"type": "stdio"` with `command` and `args` instead of `url`.

After you add or change a server:

1. Approve the trust prompt. VS Code shows it the first time a server starts or its config changes. **MCP: Reset Trust** undoes that decision.
2. Restart VS Code if the tools do not appear. **MCP: List Servers** shows each server and its state. The **Configure Tools** button in the chat input lists the available tools.
3. Ask `@fleet` something that needs the tool.

You should see: a "Running ..." progress line when `@fleet` calls the tool.

## Settings

| Setting | Default | What it does |
|---|---|---|
| `agentFleet.backendUrl` | `http://localhost:8000` | Address of the backend |
| `agentFleet.webUrl` | empty | Address of the web UI, for **Watch it live**. Empty means the backend's machine on port 3000 |
| `agentFleet.instructionFiles` | `[".github/copilot-instructions.md"]` | Custom instruction files `@fleet` sends with every turn, relative to the workspace folder. The first one that exists is used |
| `agentFleet.readWholeChat` | `true` | Lets `@fleet` read the turns of a chat it was not part of, so "run the plan above" works |
| `agentFleet.contextCarrier` | `false` | Experimental. Lets the Fleet Router entry keep one durable context across turns. See [the experimental carrier](#details-the-model-pickers-experimental-carrier) |

## Editor context

The request includes bounded text from these sources:

- file attachments and `#file` references
- attached selections
- the active selection
- the active editor's path

Limits: at most 12,000 characters per item and 24,000 in total. The prompt marks this content as untrusted project data.

If VS Code and the backend run on different machines, file tools still run on the hub. The extension provides attached content and workspace-relative paths as context. The hub cannot write into a separate VS Code machine's workspace.

## Custom instructions and sessions

- `@fleet` reads `.github/copilot-instructions.md` from your workspace, if it has one, and sends it with every turn. To use other files, list them in `agentFleet.instructionFiles`, with paths relative to the workspace folder. Example: `["AGENTS.md", ".github/copilot-instructions.md"]`. The first one that exists is sent.
- The extension tells the fleet which local workspace folders are open, so a request such as "run the tests" has a project location. It sends paths only when the backend URL is loopback and the workspace uses local files. Remote workspaces and a backend on another machine are left out.
- Conversations are saved to the same record as the web UI. A chat started in VS Code can be resumed from the web UI's Sessions list. For the other direction, see [How to continue a fleet chat](#how-to-continue-a-fleet-chat).

Each `@fleet` chat has a **context id**. It is the id of that conversation in the fleet's durable record ([durable context](../docs/context.md) explains the record).

The extension keeps it in the metadata of every response. VS Code returns it in the history of the next turn of the same chat. So a chat keeps its pinned decisions, plans and handoffs across turns, machines and restarts of the backend. Nothing is inferred from what you typed.

## How to continue a fleet chat

1. Run **Agent Fleet: Continue a fleet chat** from the Command Palette. Or click the Fleet item in the status bar once it shows.
2. Pick a chat from the fleet's Sessions list. It can have been started in the web UI or with `@fleet`.
3. Pick how to continue it.

**In a new @fleet chat:**

- A new chat opens with `@fleet` typed in. Its first message joins the picked conversation.
- From then on `@fleet` sends the conversation's saved transcript with every turn. Turns made in the web UI in the meantime are part of it and stay in it.
- Undoing or editing an earlier request in this VS Code chat does not change that transcript.

**With the Fleet Router model:**

- Every chat with **Agent Fleet - Fleet Router** in this workspace joins the picked conversation until you remove the link.
- The status bar shows the link. **Agent Fleet: Stop linking the Fleet Router model to a fleet chat** removes it.
- The backend hands the model the conversation's pinned decisions, recorded files and latest turns.
- What you say in the model picker is added to the conversation's record. It does not replace the transcript the web UI shows, because VS Code sends its own prompt along with it.
- While the link is on, side requests VS Code makes with this model (chat titles, for example) are recorded too.

## How to change the extension

1. Press F5 (Run > Start Debugging) to try changes in an Extension Development Host. This does not touch the installed copy.
2. To install a change for real, raise `version` in `package.json`.
3. Repeat the steps in [How to install the extension](#how-to-install-the-extension).

Tests: `npm test` compiles the extension and runs the tests of the parts that do not need VS Code (`test/`). The rest is checked by hand in VS Code.

## Known limitations

These match the fleet's own design choices.

- Text-file attachments and selections are passed as context. Image attachments are not forwarded. Use the web UI at `localhost:3000` for screenshots.
- Hub tools run with the backend's permissions. Chat approvals are on by default at the `risky` level: `run_command`, `run_git_command` and `http_request` ask first. File tools such as `write_file` and `edit_file` run without asking unless you set the level to `all` (see [chatApprovals](../docs/configuration.md#chatapprovals)). VS Code tools can request their own native confirmation.
- The model picker entry reports fixed context and output limits and uses approximate token counting. Actual model limits vary with the fleet config.

## Common mistakes

- **Reloading the window instead of restarting VS Code.** "Developer: Reload Window" does not reliably load a new `.vsix`. Close VS Code fully.
- **Not uninstalling the old version first.** VS Code can keep both copies.
- **Installing into the wrong VS Code.** VS Code and Insiders keep separate extensions. Check both with `--list-extensions`.
- **Leaving `agentFleet.backendUrl` on `localhost` when VS Code runs on another machine.** Set it to the hub's address.
- **Putting a tool only in `.vscode/mcp.json` and expecting it in the web UI.** The backend does not read that file. Add the server to the fleet instead.
- **Expecting Approve and Reject buttons in the model picker.** They exist only in `@fleet`. In the model picker, type `approve`.

## Details: the model picker's experimental carrier

Without a link, the **Fleet Router** entry in the model picker has no id of its own. Its context carrier is experimental and off by default. To test it:

1. Set `agentFleet.contextCarrier` to `true` in VS Code's settings.
2. Choose **Agent Fleet - Fleet Router** in the model picker. Send two messages in the same chat.
3. Open the web UI's Sessions list (or `GET /api/contexts`). If the chat shows up **once** and holds both turns, your VS Code build returns the carrier. Fully restart VS Code, send a third message, and check that it joins the same entry.
4. If the chat appears again on every turn, or not at all, turn the setting off. VS Code is not returning the data part, and model-picker chats are then not recorded. `@fleet` is unaffected.

Requests without a carrier are never recorded. So side requests that VS Code makes with the same model (titles, summaries) do not create contexts.

Next: [Plan mode](../docs/planning.md), or [Tools and MCP](../docs/tools-and-mcp.md).
