# Concepts in 5 minutes

> **At a glance**
> - **What this page is for:** the twelve ideas you need to understand Fleet, each in one to three sentences.
> - **Who needs it:** anyone new to Fleet, before or after the first install.
> - **Time:** about 5 minutes.
> - **You need first:** nothing. Each idea links to its [glossary](glossary.md) entry and to the page that explains it in depth.

## The picture in words

You work in the web UI or in VS Code. Both talk to the backend on the hub. The hub sends work to models on itself and on workers.

```
You (web UI or VS Code)
        |
        v
   HUB: backend + strongest model
        |  chat: the router picks a machine
        |  plan: steps go to workers
        v
   WORKERS: older PCs with smaller models
        |
        v
   each step: model works -> check runs -> pass, repair or park
```

![Overview of a plan run: steps, machines, checks, frozen tests, the repair ladder and why a step is parked](images/plan-run-overview.png)

*A plan run from approval to done or parked. The interactive version is [diagrams/plan-run-overview.html](diagrams/plan-run-overview.html).*

## The machines and the models

### Hub

The hub is the machine that runs the backend and the web UI. It usually also runs the strongest model, and it plans.
Glossary: [hub](glossary.md#hub). Deep: [Getting started](getting-started.md).

### Worker

A worker is any other machine that runs Ollama and takes work from the hub. Chat needs no worker. An approved plan needs at least one worker with a worker workspace.
Glossary: [worker](glossary.md#worker). Deep: [Adding machines](adding-machines.md).

### Model

A model is the program that writes the answers. [Ollama](glossary.md#ollama) runs it on each machine, so no request goes to a cloud model. A small model is faster but makes more mistakes.
Glossary: [Ollama](glossary.md#ollama). Deep: [Choosing models](adding-machines.md#choosing-models).

### Router

The router is a small model that chooses which machine answers a chat request. With only one text machine, routing is skipped.
Glossary: [route, router](glossary.md#route-router). Deep: [Which machine gets which job](adding-machines.md#which-machine-gets-which-job).

## The two ways to work

### Chat mode and plan mode

In **chat mode** you ask and the assistant answers right away. It can use tools, and by default it asks before it runs a command, a Git command or an HTTP call.
In **plan mode** the assistant first reads your code with read-only tools and proposes a plan. Nothing changes until you approve it. The approved plan then runs in the background on workers.
Glossary: [mode](glossary.md#mode), [plan](glossary.md#plan). Deep: [Plan mode](planning.md).

## What happens inside a plan

### Step

A step is one small piece of a plan. It names the files it changes and has its own check.
Glossary: [step](glossary.md#step). Deep: [Write plan requests that work](writing-plan-requests.md).

### Check

A check is the command a step must pass, for example `npm test`. Only a passing check marks a step done. Fleet never edits a check that failed on its merits.
Glossary: [check](glossary.md#check). Deep: [Why the checks matter](plan-runs-reference.md#why-the-checks-matter).

### Round

A round is one turn of work: the model works on the step, then Fleet runs the check. A failed check sends its real output back into the same conversation.
Glossary: [round](glossary.md#round). Deep: [The repair ladder](plan-runs-reference.md#the-repair-ladder).

### Attempt

An attempt is one try at a step by a model. It is made of one or more rounds. By default a step gets 3 attempts, and automatic retries come on top.
Glossary: [attempt](glossary.md#attempt). Deep: [Time limits](plan-runs-reference.md#time-limits).

### Repair ladder

The repair ladder is what happens when a check keeps failing. The step climbs one rung at a time and gets a few more rounds on each. Rung 1 is the step's own machine. Rung 2 is the hub's model, and only when the plan allows it and the hub mode is Aggressive. Rung 3 is a fresh conversation. In Conservative mode the hub gets one last try after the workers have used up all of theirs.
Glossary: [repair ladder](glossary.md#repair-ladder), [rung](glossary.md#rung). Deep: [The repair ladder](plan-runs-reference.md#the-repair-ladder).

### Park

To park a step is to set it aside, with its reason, when Fleet could not finish it. Only the steps that depend on it wait. You then retry it or skip it.
Glossary: [park](glossary.md#park). Deep: [A step is parked: what to do](planning.md#a-step-is-parked-what-to-do) and [Reading a plan run](reading-a-plan-run.md).

### Frozen tests

Frozen tests are the test files from an accepted tests step. The file tools refuse to change them for the rest of the plan, so code cannot pass by editing its tests. This works only in tests-first plans, which are off by default.
Glossary: [frozen tests](glossary.md#frozen-tests). Deep: [Freezing accepted tests](tests-first.md#freezing-accepted-tests).

## Where files live

- Chat tools work on files on the hub.
- A plan step works on a copy of your project on a worker. Fleet syncs the changes back to the hub checkout after the step.
- Plans, conversations, settings and logs are in the backend's folders. See [Where things live](getting-started.md#where-things-live).

Next: [Getting started](getting-started.md) to install Fleet, or [Reading a plan run](reading-a-plan-run.md) to see what a finished run looks like.
