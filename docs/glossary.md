# Glossary

> **At a glance**
> - **What this page is for:** one short meaning, one example and one link for each word the Fleet docs use.
> - **Who needs it:** anyone who meets a word they do not know.
> - **Time:** look up one word in under a minute.
> - **You need first:** nothing.

The words are in alphabetical order. The docs use each word for one thing only.

## Aggressive mode

The other hub mode. The hub's model also takes ordinary work and can rescue a plan step that a worker could not finish.
Example: rung 2 of the repair ladder runs only in Aggressive mode.
Explained in [Adding machines: Hub mode](adding-machines.md#hub-mode).

## Attempt

One try at a step by a model. An attempt is made of one or more rounds.
The rounds of an attempt normally share one conversation. The fleet can open a new conversation inside the same attempt, for example after a round ends early because the model keeps rerunning the same failing tests.
Example: a step with the default limit gets 3 attempts before it stops. Automatic retries come on top.
The time limit `attemptMinutes` does not cover a whole attempt. It covers the model's work in one round, and the timer starts again for each round.
Explained in [Plan mode: time limits](plan-runs-reference.md#time-limits).

## Check

The command a step must pass. Only a passing check marks a step done.
Example: `npm test`.
Explained in [Plan mode](planning.md).

## Conservative mode

The default hub mode. The hub's strongest model is kept for complex work, and your graphics card stays free for other things.
Example: in Conservative mode the hub's model gets one last try at a failing step, after the workers have used up theirs.
Explained in [Adding machines: Hub mode](adding-machines.md#hub-mode). See also [Hub mode](#hub-mode) and [Aggressive mode](#aggressive-mode).

## Fallback

The one machine that answers when routing fails or another machine is down.
Example: the fallback also holds the small routing model.
Explained in [Adding machines](adding-machines.md).

## Final check

The whole-project build or test command of the last step. It also runs after each step's own check passes, to catch a step that broke something else.
Example: `npm test` for the whole project.
Explained in [Plan mode](planning.md).

## Frozen tests

Test files from an accepted tests step. The file tools refuse to change them for the rest of the plan, so code cannot pass by editing its tests.
Example: after a tests step is accepted, a later step that tries to edit `tests/parser.test.js` is told to change the code instead.
Explained in [Plan mode: freezing accepted tests](tests-first.md#freezing-accepted-tests). Frozen tests need `FLEET_PLAN_TEST_FIRST=on`.

## Hub

The machine that runs the backend and the web UI. It usually also runs the strongest model.
Example: the PC under your desk with the best graphics card.
Explained in [Getting started](getting-started.md).

## Hub mode

The switch in the web UI that decides how freely the hub's strongest model is used: [Conservative](#conservative-mode) or [Aggressive](#aggressive-mode).
Example: switch to Aggressive to let the hub take ordinary work.
Explained in [Adding machines: Hub mode](adding-machines.md#hub-mode).

## Journal

Two things have this name. The conversation journal is a database that records routes, tool calls and model output for each conversation. The event journal is the live log under a plan.
Example: the journal at the bottom of the plan view ends with "plan done".
Explained in [Durable context](context.md) and [Plan mode](planning.md).

## MCP

Model Context Protocol. A standard way to give the assistant extra tools from a separate program, without changing Fleet's code.
Example: an MCP server that searches your issue tracker.
Explained in [Tools and MCP](tools-and-mcp.md).

## Mode

A word with three uses. Chat mode and plan mode are the two ways to work. [Hub mode](#hub-mode) is Conservative or Aggressive. A vision machine also has a mode.
Example: "plan mode" means the assistant proposes a plan before it acts.
Explained in [Plan mode](planning.md) and [Adding machines](adding-machines.md).

## Node

One machine in `fleet.config.json`: the hub or a worker.
Example: a node named `worker-1`.
Explained in [Configuration](configuration.md).

## Ollama

The program that runs a model on a machine. Every hub and worker runs it.
Example: `ollama pull qwen2.5-coder:7b` downloads a model.
Explained in [Getting started](getting-started.md).

## Park

To set a step aside, with its reason, when Fleet could not finish it. Only the steps that depend on it wait. You then retry it or skip it.
Example: a step whose check still fails after the last rung is parked.
Explained in [Plan mode: a stuck step is parked](plan-runs-reference.md#a-stuck-step-is-parked-not-the-end-of-the-plan).

## Plan

A list of small steps that the planning model proposes. Nothing runs until you approve it.
Example: "Add a login page" becomes eight steps.
Explained in [Plan mode](planning.md).

## Project folder

The folder on the hub that holds the code a plan changes. You name it when you ask for a change.
Example: `C:\work\my-app`.
Explained in [Plan mode](planning.md).

## Repair ladder

What happens when a step's check keeps failing. The step climbs one rung at a time and gets a few more rounds on each.
Example: rung 1 is the step's own machine, rung 2 is the hub's model, rung 3 is a fresh conversation.
Explained in [Plan mode: the repair ladder](plan-runs-reference.md#the-repair-ladder).

## Round

The model works on a step once, then Fleet runs the check.
Example: round 2 on rung 1.
Explained in [Plan mode: the repair ladder](plan-runs-reference.md#the-repair-ladder).

## Route, router

To route is to choose which machine answers a request. The router is the small model that makes that choice. With only one text machine, routing is skipped.
Example: a quick question goes to the fast machine, and a hard one to the strong machine.
Explained in [Adding machines](adding-machines.md) and [Architecture](architecture.md).

## Run limits

The time and count limits for a plan run, edited in the **Run limits** tab of the Config panel: working time, rounds per rung, attempts per step and more.
Example: `attemptMinutes` is 30 by default. It is the longest the model may work in one round.
Explained in [Plan mode: time limits](plan-runs-reference.md#time-limits) and [Configuration: limits](configuration.md#limits).

## Rung

One level of the repair ladder. Each rung gives the step a few more rounds, by default three.
Example: `rung 2 · round 2` on a plan card.
Explained in [Plan mode: the repair ladder](plan-runs-reference.md#the-repair-ladder).

## Run log

The record of everything a plan run did. It is shown under the plan and in the plan's report.
Example: a **rung changed** line.
Explained in [Plan mode](planning.md).

## Skeleton step

A step that creates names and signatures whose bodies throw "not implemented", so the tests step after it can fail for the right reason. Its check is a build.
Example: a class whose methods throw `NotImplementedException`.
Explained in [Plan mode: tests first](tests-first.md).

## Staged copy

The copy of the project that Fleet puts on a worker before a step runs. The worker edits and checks that copy. Changes then sync back to the hub.
Example: the worker's workspace folder with your project's files.
Explained in [Plan mode](planning.md) and [Architecture](architecture.md).

## Step

One small piece of a plan, with its own check.
Example: "Add the parser", with the check `npm test`.
Explained in [Plan mode](planning.md).

## Test-suspect

A parked step whose model says a frozen test is wrong, while only frozen tests still fail. Fleet leaves the test alone and asks a person to look.
Example: a step parked as `test-suspect`, naming the test.
Explained in [Plan mode: disputing a frozen test](tests-first.md#disputing-a-frozen-test).

## Tests step

A step that writes only test files. Its check must fail until the behaviour exists. Fleet then freezes the tests. It is part of tests-first planning, which needs `FLEET_PLAN_TEST_FIRST=on`.
Example: a step tagged **tests** on the plan card.
Explained in [Plan mode: tests first](tests-first.md).

## Tier

What kind of work a node gets: `heavy`, `standard` or `light`.
Example: a small, fast model on a `light` node.
Explained in [Adding machines](adding-machines.md).

## Worker

Any machine other than the hub that runs Ollama and takes work from the hub.
Example: an older laptop with a 7B model.
Explained in [Adding machines](adding-machines.md).

Next: [Documentation index](README.md), or [Getting started](getting-started.md).
