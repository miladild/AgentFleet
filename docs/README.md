# Documentation

> **At a glance**
> - **What this page is for:** finding the right page quickly.
> - **Time:** 1 minute.
> - **You need first:** nothing.

This page is a map. Find what you want to do, then open the page next to it. The project overview is in the top-level README.

## Start here: new user

1. [getting-started.md](getting-started.md): install the fleet on one machine with one model and send the first request.
2. [concepts.md](concepts.md): the ideas in five minutes (hub, worker, step, check, park).
3. [security.md](security.md): what the fleet protects and the network rules. Read it before you add a second PC.
4. [adding-machines.md](adding-machines.md): add worker machines. Needed to run approved plans.
5. [planning.md](planning.md): leave a job running and read the result. Then [writing-plan-requests.md](writing-plan-requests.md) and [reading-a-plan-run.md](reading-a-plan-run.md).
6. [faq.md](faq.md): short answers to common questions. The [glossary](glossary.md) explains the words.

## Run and look after it: operator

- [troubleshooting.md](troubleshooting.md): fix a red machine, a failed chat or a blocked plan.
- [configuration.md](configuration.md), [environment-variables.md](environment-variables.md), [tools-and-mcp.md](tools-and-mcp.md): change settings and tools.
- [engines.md](engines.md): let the fleet install Strata, Magnitude or Ollama on a machine.
- [privacy.md](privacy.md): what is stored where, and what leaves the machine.
- [update-backup-uninstall.md](update-backup-uninstall.md): update, back up, restore and remove.
- [plan-runs-reference.md](plan-runs-reference.md), [tests-first.md](tests-first.md), [plan-files.md](plan-files.md), [context.md](context.md), [model-lab.md](model-lab.md): the exact rules.
- [Scripts](../scripts/README.md), [VS Code extension](../vscode-fleet/README.md), [Benchmark](../bench/README.md).

## Build on it: contributor and script writer

- [architecture.md](architecture.md): how the parts fit and where the code is.
- [http-api.md](http-api.md): the HTTP interface.
- [Contributing](../CONTRIBUTING.md): change the code and send a change.

## I want to ... read ...

| I want to ... | Read |
|---|---|
| Install and ask my first question | [getting-started.md](getting-started.md) |
| Understand the main ideas fast | [concepts.md](concepts.md) |
| Look up a word | [glossary.md](glossary.md) |
| Get a quick answer | [faq.md](faq.md) |
| Add a second computer | [adding-machines.md](adding-machines.md) |
| Know what is protected | [security.md](security.md) |
| Write a request that plans well | [writing-plan-requests.md](writing-plan-requests.md) |
| Leave a job running overnight | [planning.md](planning.md) |
| Understand a finished or parked run | [reading-a-plan-run.md](reading-a-plan-run.md) |
| Know the exact rules of a run | [plan-runs-reference.md](plan-runs-reference.md) |
| Use tests-first planning | [tests-first.md](tests-first.md) |
| Write a plan as a file | [plan-files.md](plan-files.md) |
| Switch tools off or add MCP servers | [tools-and-mcp.md](tools-and-mcp.md) |
| Change a setting | [configuration.md](configuration.md) |
| Look up an environment variable | [environment-variables.md](environment-variables.md) |
| Use the HTTP API | [http-api.md](http-api.md) |
| See what is recorded, or delete it | [context.md](context.md), [privacy.md](privacy.md) |
| Update, back up or uninstall | [update-backup-uninstall.md](update-backup-uninstall.md) |
| Measure what a machine can handle | [model-lab.md](model-lab.md) |
| Change a model's settings, compare two models, or fine-tune one | [model-variants.md](model-variants.md) |
| Fix a problem | [troubleshooting.md](troubleshooting.md) |
| See how the parts fit | [architecture.md](architecture.md) |
| Compare models or settings | [Benchmark](../bench/README.md) |

## Diagrams

These diagrams are standalone pages. Download one and open it in a browser.

- [diagrams/step-repair-flow.html](diagrams/step-repair-flow.html) shows how one plan step is run, checked and repaired: the repair ladder, the whole-project final check, disputed tests, retries and parking.
- [diagrams/fleet-at-a-glance.html](diagrams/fleet-at-a-glance.html) shows the parts: you, the web UI, the hub, workers and models.
- [diagrams/plan-run-overview.html](diagrams/plan-run-overview.html) shows a whole plan run: steps, machines, checks, frozen tests, the repair ladder and the reasons a step is parked.

## Code graph

You can build a navigable graph of the code locally with the open-source graphify tool. Run `graphify update .` from the repository root. The output stays on your machine and is not committed.

Next: [getting-started.md](getting-started.md).
