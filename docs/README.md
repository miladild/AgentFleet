# Documentation

Start with [getting-started.md](getting-started.md) if you are new. The project overview is in the top-level README.

## Pages

In reading order:

| Page | What it is for | Who should read it |
|---|---|---|
| [getting-started.md](getting-started.md) | Install the fleet on one machine with one model and send the first request | Everyone |
| [adding-machines.md](adding-machines.md) | Add worker machines that run Ollama, and choose a tier for each | Anyone with more than one computer |
| [security.md](security.md) | What the fleet protects, what it does not, and the network rules to follow | Read before using more than one PC |
| [tools-and-mcp.md](tools-and-mcp.md) | The tools the assistant can use, how to switch them off, and how to add MCP servers | Users and operators |
| [configuration.md](configuration.md) | Every setting in `fleet.config.json`, the environment variables, and the HTTP API | Operators |
| [planning.md](planning.md) | Plan mode: how a plan is proposed, approved, run in the background, checked and repaired, and how to read the result | Users who leave jobs running overnight |
| [context.md](context.md) | What the fleet records about a conversation, what each model receives, and how to pin, inspect and delete it | Users and operators |
| [model-lab.md](model-lab.md) | Measure the context size each machine can use at good speed, and benchmark counts | Operators tuning machines |
| [troubleshooting.md](troubleshooting.md) | Symptoms, causes and fixes: red machines, failed chats, blocked plans | Anyone stuck |
| [architecture.md](architecture.md) | How the backend, web UI and VS Code extension fit together, and where the code is | Contributors |

## Words used in these pages

| Word | Meaning |
|---|---|
| **Hub** | The machine that runs the fleet's backend and web UI. It usually also runs the strongest model. |
| **Worker** | Any other machine on your network that runs Ollama and takes work from the hub. |
| **Node** | One machine in `fleet.config.json`: the hub or a worker. |
| **Tier** | What kind of work a node gets: `heavy`, `standard` or `light`. |
| **Fallback** | The one node that answers when routing fails or another machine is down. |
| **Hub mode** | *Conservative* keeps the hub's model for hard work; *Aggressive* lets it take ordinary work and rescue plan steps. |
| **Plan**, **step** | In plan mode the assistant proposes a plan of small steps. Nothing runs until you approve it. |
| **Check** | The command a step must pass, such as `npm test`. Only a passing check marks a step done. |
| **Final check** | The last step's whole-project build or test command. It also runs after each step's own check passes, to catch a step that broke something else. |
| **Round** | The model works on a step once, then the fleet runs the check. |
| **Repair ladder**, **rung** | What happens when a step's check keeps failing. Each rung gives the step a few more rounds: first on its own machine, then on the hub's model (in Aggressive hub mode), then in a fresh conversation. |
| **Parked** | A step the fleet could not finish. It is set aside with its reason, only the steps that need it wait, and you decide: retry it or skip it. |
| **Run log** | The record of everything a plan run did, shown under the plan and in its report. |

## Diagrams

[diagrams/step-repair-flow.html](diagrams/step-repair-flow.html) shows how one plan step is run, checked and repaired: the
repair ladder, the whole-project final check, disputed tests, retries and parking. It is a standalone page; download it and open it
in a browser. [diagrams/plan-run-overview.html](diagrams/plan-run-overview.html) shows a whole plan run: steps, machines,
checks, frozen tests, the repair ladder and the reasons a step is parked.

## Code graph

You can build a navigable graph of the code locally with the open-source graphify tool. Run `graphify update .` from the
repository root. The output stays on your machine and is not committed.
