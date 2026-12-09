# Agent Fleet

Agent Fleet is a coding assistant that you host yourself. It spreads work across the PCs on your home or small-office
network and answers with local models run by [Ollama](https://ollama.com). Nothing is sent to a cloud model.

![.NET 10](https://img.shields.io/badge/.NET-10-512BD4) ![License: MIT](https://img.shields.io/badge/license-MIT-green)

![The live plan view: a finished eight-step plan with every step passed, the machines panel, the plan goal and the event journal](docs/images/plan-finished.png)

*A finished plan in the live view: all eight steps passed their checks, and the journal at the bottom ends with "plan done".*

> **At a glance**
> - **What this page is for:** a short overview of Fleet and where to read more.
> - **Who needs it:** anyone who is deciding whether to try Fleet.
> - **Time:** 3 minutes to read. About 15 minutes to install on one machine, most of it downloading a model.
> - **You need first:** nothing to read this page. To install, see [Requirements](#requirements).

## Who it is for

- People who want their code and models to stay on their own hardware, with no cloud account and no per-token bill.
- People with one strong PC and, optionally, older PCs or laptops that can share the work.
- People who accept that small local models make mistakes, and want a tool that checks and repairs their work.

New to a word on this page? See the [glossary](docs/glossary.md).

## Start in 5 steps

1. Install [Node.js 20+](https://nodejs.org) and [Ollama](https://ollama.com/download) on the hub, the machine that runs Fleet.
2. Get Fleet: download a build from the [Releases page](https://github.com/miladild/AgentFleet/releases), or clone the repository to run from source.
3. Start it: on Windows run **Start Agent Fleet.cmd** (download) or `scripts\Setup-Hub.ps1` (source). On Linux run `bash scripts/start-fleet.sh` (download) or `bash scripts/setup-hub.sh` (source). From source, then run `npm run dev` in `agent-fleet`.
4. Open <http://localhost:3000>. Use the **Setup** tab to pick a model for your hardware and download it.
5. Ask a question in the chat.

You should see: an answer from your local model.

Details, including macOS, the VS Code extension and starting Fleet at logon: [Getting started](docs/getting-started.md).
To add more machines, see [Adding machines](docs/adding-machines.md).

## What Fleet does

- **Chat that picks the machine.** A small router model sends each request to the machine that fits it.
- **Plan mode.** The strongest model reads your code and proposes small steps, each with a check. You approve the plan before anything changes.
- **Checked and repaired steps.** Each step runs on a worker, and Fleet runs its check. A failing step is repaired or parked for you.
- **Real tools.** Read and edit files, run commands and git, call HTTP APIs, run code in Docker, search the web, and add your own [MCP](https://modelcontextprotocol.io) servers.
- **Two front ends.** A web UI and a VS Code extension (`@fleet`). Both use the same backend.
- **Setup in the browser.** A checklist suggests a model for your hardware and downloads it.

## How the parts fit together

The backend is .NET 10. The web UI is Next.js. Every request goes to the backend on the hub, which sends it to a machine running Ollama.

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

*The extension and the web UI talk to the backend on the hub. The backend sends work to the hub's own model or to a worker.*

How a plan step is run, checked and repaired is shown in [Plan mode](docs/planning.md) and in two diagrams:
[step repair flow](docs/diagrams/step-repair-flow.html) and [plan run overview](docs/diagrams/plan-run-overview.html).
Download an HTML file and open it in a browser. GitHub shows only its source.

## Security

Fleet is for your local network only and has **no login**. By default it listens only on your own machine.
**Never make it reachable from the internet.** Anything that can reach the backend can make it read your files and run commands with your account's permissions.
Read [Security](docs/security.md) before you add a second machine.

## Documentation

| Page | What it covers |
|---|---|
| [Documentation index](docs/README.md) | All pages in reading order |
| [Glossary](docs/glossary.md) | The words the docs use |
| [Getting started](docs/getting-started.md) | Install, first run, first questions |
| [Adding machines](docs/adding-machines.md) | Workers, models, tiers, vision, firewalls |
| [Security](docs/security.md) | What is exposed, and how to keep it small |
| [Tools and MCP](docs/tools-and-mcp.md) | What the assistant can do, and how to add tools |
| [Configuration](docs/configuration.md) | Every setting in `fleet.config.json` and the environment |
| [Plan mode](docs/planning.md) | Plan, approve, run in the background, read the result |
| [Durable context](docs/context.md) | What Fleet remembers, and how to pin a decision |
| [Model lab](docs/model-lab.md) | Which context size fits each machine |
| [Troubleshooting](docs/troubleshooting.md) | Red machines, slow models and other problems |
| [Architecture](docs/architecture.md) | How it works, for people changing the code |
| [Scripts](scripts/README.md) | What each script does |
| [VS Code extension](vscode-fleet/README.md) | `@fleet` and Fleet Router in the model picker |
| [Benchmark](bench/README.md) | Measure whether a plan run can be trusted, or compare a model |
| [Contributing](CONTRIBUTING.md) | How to change the code and send a change |

## Requirements

- Hub: Windows 10 or 11, Linux or macOS, with [Node.js 20+](https://nodejs.org) and [Ollama](https://ollama.com/download).
- To run from source, also the [.NET 10 SDK](https://dotnet.microsoft.com/download) and npm. A download does not need them.
- A graphics card with 8 GB of memory or more is best on the hub. Without one, 16 GB of RAM runs the smaller models, more slowly.
- Workers are optional: any other Windows or Linux machines that run Ollama.
- The VS Code extension needs VS Code with GitHub Copilot Chat.

## Status and limits

Fleet is used daily on one home network. Expect rough edges. Small local models vary from run to run, and the router sometimes guesses wrong.

## License

[MIT](LICENSE). Report security issues privately through GitHub's **Report a vulnerability** form. See [SECURITY.md](SECURITY.md).

Next: [Getting started](docs/getting-started.md).
