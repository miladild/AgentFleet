# Documentation

Start with [getting-started.md](getting-started.md) if you are new. The project overview is in the top-level README.

## Pages

| Page | What it is for | Who should read it |
|---|---|---|
| [getting-started.md](getting-started.md) | Install the fleet on one Windows machine with one model and send the first request | Everyone |
| [adding-machines.md](adding-machines.md) | Add worker machines that run Ollama, and choose a tier for each | Anyone with more than one computer |
| [planning.md](planning.md) | Plan mode: how a plan is proposed, approved, run in the background, checked and repaired, and how to read the result | Users who leave jobs running overnight |
| [context.md](context.md) | What the fleet records about a conversation, what each model receives, and how to pin, inspect and delete it | Users and operators |
| [tools-and-mcp.md](tools-and-mcp.md) | The tools the assistant can use, how to switch them off, and how to add MCP servers | Users and operators |
| [configuration.md](configuration.md) | Every setting in `fleet.config.json`, the environment variables, and the HTTP API | Operators |
| [security.md](security.md) | What the fleet protects, what it does not, and the network rules to follow | Read before using more than one PC |
| [troubleshooting.md](troubleshooting.md) | Symptoms, causes and fixes: red machines, failed chats, blocked plans | Anyone stuck |
| [model-lab.md](model-lab.md) | Measure the context size each machine can use at good speed, and benchmark counts | Operators tuning machines |
| [architecture.md](architecture.md) | How the backend, web UI and VS Code extension fit together, and where the code is | Contributors |

## Diagrams

[diagrams/step-repair-flow.html](diagrams/step-repair-flow.html) shows how one plan step is run, checked and repaired: the
repair ladder, test rulings, the whole-project final check and retries. It is a standalone page; open it in a browser.

## Code graph

You can build a navigable graph of the code locally with the open-source graphify tool. Run `graphify update .` from the
repository root. The output stays on your machine and is not committed.
