# Agent Fleet

A coding assistant that you host yourself. It shares the work between the PCs on your network and checks each change with a command, such as your tests.

[![Latest release](https://img.shields.io/github/v/release/miladild/AgentFleet)](https://github.com/miladild/AgentFleet/releases) ![.NET 10](https://img.shields.io/badge/.NET-10-512BD4) ![License: MIT](https://img.shields.io/badge/license-MIT-green)

![The live plan view: eight plan steps in a row, each marked as passed, the machines on the right, and the event journal at the bottom ending with "plan done"](docs/images/plan-finished.png)

*A finished plan: all eight steps passed their checks on a worker PC. The journal at the bottom ends with "plan done".*

> **At a glance**
> - **What it is:** a web UI and a VS Code extension that answer with local models run by [Ollama](https://ollama.com). Nothing is sent to a cloud model.
> - **Time to try:** about 30 minutes on one PC, most of it the model download.
> - **You need:** Windows or Linux for the download (macOS: run from source), [Node.js 20 or newer](https://nodejs.org), Ollama, and about 10 GB of free disk space. A graphics card with 8 GB of memory or more is best.

New to a word on this page? See the [glossary](docs/glossary.md).

## Why you might want this

- **Your code stays on your hardware.** There is no cloud account and no bill per token.
- **The PCs you already have do the work.** The strongest PC plans and answers hard questions. Older PCs and laptops take the smaller work.
- **You can leave a change running and come back to checked work.** Each step must pass its [check](docs/glossary.md#check) before it counts. A step that cannot pass is set aside with its reason, so you know what to look at.

## See it work

![The Setup tab: this computer's memory and graphics card, three suggested models with Download and use buttons, and a ready mark for each machine](docs/images/setup-checklist.png)

*Setup in the browser: Fleet suggests a model that fits your graphics card and downloads it with one button.*

![The live plan view during a run: eight of ten steps done, one worker busy, and the journal showing the model's latest edits and test runs](docs/images/plan-running.png)

*A plan while it runs: a worker does step 9, and the journal shows each edit and each check as it happens.*

![A plan with a parked step: a red banner names the step and the reason, with the buttons retry step and skip step and go on](docs/images/plan-parked.png)

*A step that keeps failing its check is parked. The banner says why, and you choose to retry it or skip it.*

## Start in 5 steps

These steps use a download. They take about 30 minutes, most of it the model download.

1. On the PC that will run Fleet (the [hub](docs/glossary.md#hub)), install [Node.js 20 or newer](https://nodejs.org) and [Ollama](https://ollama.com/download).
2. From the [Releases page](https://github.com/miladild/AgentFleet/releases), download `AgentFleet-<version>-win-x64.zip` (Windows) or `AgentFleet-<version>-linux-x64.tar.gz` (Linux). Unpack it to a folder that you keep. Do not use a temporary folder.
3. Start Fleet from that folder:
   - Windows: double-click **Start Agent Fleet.cmd**.
   - Linux: run `bash scripts/start-fleet.sh` and keep the terminal open.

   You should see: the web UI opens in your browser at <http://localhost:3000>.
4. Open **Config > Setup**. Next to the model marked **recommended**, press **Download and use** (or **Download**).

   You should see: a progress bar, then the words **in use** next to that model.
5. Type a question in the chat box and send it.

   You should see: an answer from your local model.

<details>
<summary>Run from source instead (Windows, Linux or macOS)</summary>

Running from source also needs the [.NET 10 SDK](https://dotnet.microsoft.com/download) and Python 3.13 or newer.
On Windows, `.\scripts\Install-FleetToolchains.ps1`, run once from an administrator PowerShell, installs them.
Run everything else as your normal user, not as administrator.

Windows (PowerShell):

```powershell
git clone https://github.com/miladild/AgentFleet.git
cd AgentFleet
.\scripts\Setup-Hub.ps1
cd agent-fleet
npm run dev
```

Linux or macOS:

```sh
git clone https://github.com/miladild/AgentFleet.git
cd AgentFleet
bash scripts/setup-hub.sh
cd agent-fleet
npm run dev
```

You should see: the backend starts on <http://localhost:8000> and the web UI on <http://localhost:3000>. Keep the terminal open.

</details>

Chat works on one PC. To run an approved plan you need at least one [worker](docs/glossary.md#worker): a second PC that runs Ollama. See [Adding machines](docs/adding-machines.md).
Every detail, including starting Fleet at logon, is in [Getting started](docs/getting-started.md).

## How it works

![Diagram: you work in the web UI or VS Code. Both send requests to the Fleet backend on the hub. The backend uses the strongest model on the hub, reads and edits your project folder with tools, and sends work to models on worker PCs](docs/images/fleet-at-a-glance.png)

*The hub runs the backend and the strongest model. Workers are optional PCs with smaller models.*

1. You ask in the web UI or in VS Code (`@fleet`).
2. The backend on the hub sends each request to the machine that fits it. A small router model makes that choice.
3. The assistant uses real tools: files, commands, git, HTTP, code in Docker, web search and your own [MCP](https://modelcontextprotocol.io) servers.
4. In plan mode the strongest model proposes small [steps](docs/glossary.md#step), each with a check. Nothing changes until you approve the plan.
5. Each step runs on a worker, in a copy of your project. Fleet runs the step's check. A failing step gets more tries. A step that still fails is [parked](docs/glossary.md#park).

How one step is checked and repaired: [Plan mode](docs/planning.md).

## Safe by default

- Fleet has **no login**. By default it listens only on the hub itself.
- **Never make Fleet reachable from the internet.** Anything that can reach the backend can make it read your files and run commands with your account's permissions.
- Read [Security](docs/security.md) before you add a second machine.

## Learn more

| I want to ... | Read |
|---|---|
| Install step by step, on Windows, Linux or macOS | [Getting started](docs/getting-started.md) |
| Look up a word such as hub, worker, step or park | [Glossary](docs/glossary.md) |
| Add a worker PC | [Adding machines](docs/adding-machines.md) |
| Plan a change, approve it and read the result | [Plan mode](docs/planning.md) |
| Know what is exposed and how to keep it small | [Security](docs/security.md) |
| Use Fleet from the VS Code chat panel | [VS Code extension](vscode-fleet/README.md) |
| Fix a red machine, a slow model or a blocked plan | [Troubleshooting](docs/troubleshooting.md) |
| See every page, in reading order | [Documentation index](docs/README.md) |
| Change the code | [Contributing](CONTRIBUTING.md) and [Architecture](docs/architecture.md) |

## Status

Fleet is used daily on one home network. Expect rough edges. Small local models give different results from run to run, and the router sometimes picks the wrong machine.

## License

[MIT](LICENSE). Report security issues privately through GitHub's **Report a vulnerability** form. See [SECURITY.md](SECURITY.md).

Next: [Getting started](docs/getting-started.md).
