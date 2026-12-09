# Documentation

> **At a glance**
> - **For:** finding the right page quickly.
> - **Time:** 1 minute.
> - **You need first:** nothing.

This page is a map. Find what you want to do, then open the page next to it. The project overview is in the top-level README.

## Reading order for a new user

1. [getting-started.md](getting-started.md): install the fleet on one machine with one model and send the first request.
2. [glossary.md](glossary.md): the words these pages use (hub, worker, step, round and others).
3. [planning.md](planning.md): plan mode. How a plan is proposed, approved, run in the background, checked and repaired.
4. [adding-machines.md](adding-machines.md): add worker machines. Needed to run approved plans.
5. [security.md](security.md): what the fleet protects, what it does not, and the network rules. Read before you use more than one PC.

The other pages are for when you need them.

## I want to ... read ...

| I want to ... | Read |
|---|---|
| Install the fleet and ask my first question | [getting-started.md](getting-started.md) |
| Look up a word such as hub, worker, step or park | [glossary.md](glossary.md) |
| Leave a job running overnight and read the result | [planning.md](planning.md) |
| Add a second computer and choose its tier | [adding-machines.md](adding-machines.md) |
| Know what is protected and what network rules to follow | [security.md](security.md) |
| Switch tools off or add MCP servers | [tools-and-mcp.md](tools-and-mcp.md) |
| Change a setting, an environment variable or use the HTTP API | [configuration.md](configuration.md) |
| See what the fleet records, pin a decision or delete a record | [context.md](context.md) |
| Measure the context size a machine can use at good speed | [model-lab.md](model-lab.md) |
| Fix a red machine, a failed chat or a blocked plan | [troubleshooting.md](troubleshooting.md) |
| Understand how the parts fit together or find the code | [architecture.md](architecture.md) |

## Who reads what

| Page | Who should read it |
|---|---|
| [getting-started.md](getting-started.md) | Everyone |
| [adding-machines.md](adding-machines.md) | Anyone with more than one computer |
| [security.md](security.md) | Anyone using more than one PC |
| [tools-and-mcp.md](tools-and-mcp.md) | Users and operators |
| [configuration.md](configuration.md) | Operators |
| [planning.md](planning.md) | Users who leave jobs running overnight |
| [context.md](context.md) | Users and operators |
| [model-lab.md](model-lab.md) | Operators tuning machines |
| [troubleshooting.md](troubleshooting.md) | Anyone stuck |
| [architecture.md](architecture.md) | Contributors |

## Diagrams

Both diagrams are standalone pages. Download one and open it in a browser.

- [diagrams/step-repair-flow.html](diagrams/step-repair-flow.html) shows how one plan step is run, checked and repaired: the repair ladder, the whole-project final check, disputed tests, retries and parking.
- [diagrams/plan-run-overview.html](diagrams/plan-run-overview.html) shows a whole plan run: steps, machines, checks, frozen tests, the repair ladder and the reasons a step is parked.

## Code graph

You can build a navigable graph of the code locally with the open-source graphify tool. Run `graphify update .` from the repository root. The output stays on your machine and is not committed.

Next: [getting-started.md](getting-started.md).
