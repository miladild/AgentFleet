# Agent Fleet

A self-hosted coding assistant for a home or small-office network. It spreads work across the PCs you already own and
answers with local models served by [Ollama](https://ollama.com). Nothing is sent to a cloud model.

![.NET 10](https://img.shields.io/badge/.NET-10-512BD4) ![License: MIT](https://img.shields.io/badge/license-MIT-green)

![The live plan view: a finished eight-step plan with every step passed, the machines panel, the plan goal and the event journal](docs/images/plan-finished.png)

*A finished plan in the live view: the eight steps across the top all passed their checks, the machines are idle on the
right, and the journal at the bottom ends with "plan done".*

## Why

- **Your code and models stay on your own hardware.** No cloud account, no API key, no per-token bill.
- **Use the GPUs you already have.** One strong PC (the hub) plus any older PCs, mini servers or laptops as workers.
  It also works on a single machine.
- **Small local models need a harness.** They make mistakes. Fleet runs a real check after each piece of work and
  repairs failures before it asks you for help.

## What it does

- **Chat that picks the machine.** A small model reads each request and routes it to the machine that fits: a strong one
  for hard work, a fast one for quick questions. Machines that are off are skipped.
- **Plan mode.** The strongest model reads your code with read-only tools and proposes a plan of small steps, each with
  a check command. After you approve, the backend runs the steps in the background.
- **Checked and repaired steps.** Each step runs on a worker in a staged copy of the project. Fleet runs the step's
  check. A failure goes back to the model, and the step climbs a **repair ladder** (more rounds, then a stronger model,
  then a fresh start) before it is **parked**: set aside, with its reason, until you look at it. How long a run, a step
  and a round may take, and how many attempts a step gets, are set in the Config panel's **Run limits** tab; a slow
  machine can be given more time per round.
- **Real tools.** Read, search and edit files, run commands and git, call HTTP APIs, run code in a throwaway Docker
  container, search the web (in chat and planning; plan steps never get the web tools). Add your own commands or [MCP](https://modelcontextprotocol.io) servers without code.
- **Two front ends.** A web UI and a VS Code extension (`@fleet`, or Fleet Router in the model picker). Both use the
  same local backend and the same saved conversation record.
- **Setup in the browser.** A checklist suggests a model for your hardware and downloads it.

## How it works

The backend is .NET 10, built on Microsoft.Extensions.AI and the Microsoft Agent Framework. The web UI is Next.js.
Every request goes to the backend on the hub, which routes it to a machine running Ollama.

```mermaid
flowchart LR
  VS["VS Code extension"] --> API
  UI["Web UI"] --> API
  subgraph Hub["Hub"]
    API["Backend: routing, planning, tools"]
    H["Ollama: strongest model"]
  end
  API --> H
  API --> W1["Worker: mid-size model"]
  API --> W2["Worker: small fast model"]
  API --> W3["Worker: vision model"]
```

In plan mode, each step follows this path. Each rung of the repair ladder allows a few rounds; a round that leaves fewer
failing tests than before does not use one up, so a step that is improving keeps going. When the step's model says a
fixed test is wrong, the claim is logged and the test is left alone; if in the end only fixed tests fail, the step is
parked as **test-suspect**, naming the test, for a person to check.

```mermaid
flowchart TD
  S["Step"] --> W["Worker round in a staged workspace"]
  W --> C{"Check passes?"}
  C -->|yes| D["Done"]
  C -->|no| L1["More rounds on the step's machine"]
  L1 --> L2["Hub model, same conversation (Aggressive hub mode)"]
  L2 --> L3["Fresh conversation with tools"]
  L3 --> R["Automatic retry"]
  R --> P["Parked for a human"]
  L1 -.->|"model disputes a fixed test"| T["Dispute logged"]
  T -.->|"only fixed tests fail"| P
  L1 -.->|"fewer failures each round"| W
```

![Diagram of how one plan step is run, checked and repaired: worker round, the edit-loop guard, step check, skeleton check, final check, then the repair ladder, a fresh conversation, the automatic retry and parking for a human when checks fail](docs/images/step-repair-flow.png)

*The same path with every check: follow the green arrows for a step that passes its own check and then the
whole-project final check, and the dashed arrows for what happens when a check fails.*

The full interactive diagram is in [docs/diagrams/step-repair-flow.html](docs/diagrams/step-repair-flow.html), and a
whole-run overview is in [docs/diagrams/plan-run-overview.html](docs/diagrams/plan-run-overview.html) (download
the files and open them in a browser; GitHub shows only their source). Details: [Plan mode](docs/planning.md) and
[Architecture](docs/architecture.md).

## Requirements

- The hub: Windows 10 or 11, Linux, or macOS, with [Node.js 20+](https://nodejs.org) and
  [Ollama](https://ollama.com/download). Running from source also needs the
  [.NET 10 SDK](https://dotnet.microsoft.com/download) and npm; a [download](#download) does not. On Windows,
  `Setup-Hub.ps1` offers to install them; on Linux and macOS, install them before running `scripts/setup-hub.sh`.
- On the hub, a graphics card with 8 GB of memory or more is best. Without one, 16 GB of RAM runs the smaller models,
  more slowly.
- Workers (optional): any number of other machines running Windows or Linux with
  [Ollama](https://ollama.com/download).

## Download

Ready-to-run builds are on the [Releases page](https://github.com/miladild/AgentFleet/releases):

| File | What | You need |
|---|---|---|
| `AgentFleet-<version>-win-x64.zip` | The fleet for Windows: backend and web UI, already built | [Node.js 20+](https://nodejs.org) and [Ollama](https://ollama.com) |
| `AgentFleet-<version>-linux-x64.tar.gz` | The same for Linux | Node.js 20+ and Ollama |
| `agent-fleet-chat-<version>.vsix` | The VS Code extension (`@fleet` and Fleet Router) | VS Code with GitHub Copilot Chat |

Unpack the fleet, then double-click **Start Agent Fleet.cmd** (Windows) or run `bash scripts/start-fleet.sh` (Linux). The
web UI opens in your browser, and its **Setup** tab picks a model that suits your computer and downloads it with one
button. The backend brings its own .NET runtime; nothing is built on your machine. `README.md` inside the download has
the details, including starting it at logon. Install the extension from VS Code: Extensions, the `...` menu, **Install
from VSIX**. `SHA256SUMS.txt` lists the checksums.

To change the code, or on macOS, use the source instead:

## Quick start from source (one machine, about 15 minutes, most of it downloading a model)

### Windows

```powershell
git clone https://github.com/miladild/AgentFleet.git
cd AgentFleet
.\scripts\Setup-Hub.ps1
cd agent-fleet
npm run dev
```

Open <http://localhost:3000> and ask something. Full walk-through: [docs/getting-started.md](docs/getting-started.md).

### Linux or macOS

Install the .NET 10 SDK, Node.js 20+ with npm, and Ollama from their official download pages, then:

```sh
git clone https://github.com/miladild/AgentFleet.git
cd AgentFleet
bash scripts/setup-hub.sh
cd agent-fleet
npm run dev
```

Open <http://localhost:3000>. The Unix script builds the backend and prepares local config, but does not install system
packages or change firewall and listening-address settings.

## Add more machines

On each extra machine:

```powershell
.\scripts\Setup-Worker.ps1 -AllowFrom <the hub's address>      # Windows, elevated PowerShell
sudo ./scripts/setup-worker.sh --allow-from <the hub's address>  # Linux
```

Then on the hub:

```powershell
.\scripts\Add-FleetNode.ps1 -Name worker1 -Address <worker address> -Model qwen2.5-coder:7b -Tier standard -Pull
.\scripts\Test-Fleet.ps1
```

Details, including which model suits which machine: [docs/adding-machines.md](docs/adding-machines.md).

## Security

Fleet is LAN-only by design and has **no login**. By default it listens only on your own machine, and it must never be
reachable from the internet. Anything that can reach the backend can make it read your files and run commands with
your account's permissions. Requests that carry a browser `Origin` are checked against the allowed hosts.

By default chat asks before it runs a shell, Git or HTTP call; at the `all` level it asks before any tool that can change
something (Config, Tools tab). Plan mode makes the assistant look and propose before it acts.
[docs/security.md](docs/security.md) explains the exact exposure and how to keep it small.

## Documentation

| | |
|---|---|
| [Documentation index](docs/README.md) | All of the guides below, in reading order, and the words they use |
| [Getting started](docs/getting-started.md) | Install, first run, first questions |
| [Adding machines](docs/adding-machines.md) | Workers, models, tiers, vision, firewalls |
| [Security](docs/security.md) | What is exposed, and how to keep it small |
| [Tools and MCP](docs/tools-and-mcp.md) | What the assistant can do, adding your own tools |
| [Configuration](docs/configuration.md) | Every setting in `fleet.config.json` and the environment |
| [Plan mode](docs/planning.md) | Plan first, approve, run overnight, read the result |
| [Durable context](docs/context.md) | What the fleet remembers across machines, front ends and restarts, and how to pin a decision |
| [Model lab](docs/model-lab.md) | Which context size fits each machine, weekly checks, benchmark counts and candidate models |
| [Troubleshooting](docs/troubleshooting.md) | A machine turns red, the model is slow, and other common problems |
| [Architecture](docs/architecture.md) | How it works, for people changing the code |
| [Step repair flow](docs/diagrams/step-repair-flow.html) | Interactive diagram of one plan step |
| [Plan run overview](docs/diagrams/plan-run-overview.html) | Interactive diagram of a whole plan run |
| [Scripts](scripts/README.md) | What each script does |
| [VS Code extension](vscode-fleet/README.md) | `@fleet` and Fleet Router in the model picker |

## Layout

```
agent-fleet/     the backend (.NET, agent/) and the web UI (Next.js, src/)
  agent.Tests/   unit tests for the backend
vscode-fleet/    the @fleet and Fleet Router extension for VS Code
scripts/         setup, deploy and health-check scripts
docs/            documentation
```

## Status and limits

A working project, used daily on one home network. Expect rough edges.

- Small local models vary a lot from run to run. The same plan can finish cleanly one time and park a step the next.
- The routing model is a small classifier and sometimes guesses wrong.
- In testing, a mixture-of-experts model (35B parameters, about 3B active per token) with its expert weights in system RAM ran a full eight-step test plan on a worker with an 8 GB graphics card, at about 37 tokens per second.
- Windows hub setup can install prerequisites. Linux and macOS expect you to install them first.

## License

[MIT](LICENSE).

Security issues should be reported privately through GitHub's **Report a vulnerability** form; see [SECURITY.md](SECURITY.md).
