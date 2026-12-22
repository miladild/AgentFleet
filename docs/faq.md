# Frequently asked questions

> **At a glance**
> - **What this page is for:** short answers to the 21 questions people ask most, each with a link to the page that explains more.
> - **Who needs it:** anyone who is deciding whether to try Fleet, or who has a quick question.
> - **Time:** read one answer in under a minute.
> - **You need first:** nothing. Words such as [hub](glossary.md#hub), [worker](glossary.md#worker) and [park](glossary.md#park) are in the [glossary](glossary.md).

## Before you install

### 1. Does Fleet send my code to a cloud model?

No. The models run on your own machines through [Ollama](glossary.md#ollama). Two optional features reach the internet: web search and fetch, and the Ollama update check. See [Other connections the fleet makes](security.md#other-connections-the-fleet-makes).

### 2. What does it cost?

Fleet is free under the MIT license, and there is no bill per token. You pay for the hardware and its electricity. See [README](../README.md#why-you-might-want-this).

### 3. Does it need a graphics card?

A card with 8 GB of memory or more is best. Without one, a smaller model still works, but more slowly. See [What you need](getting-started.md#what-you-need).

### 4. Does it need the internet?

Only for the first setup, which downloads packages and a model. Afterwards it works offline, except for web search. See [What you need](getting-started.md#what-you-need).

### 5. Which operating systems work?

The hub runs on Windows, Linux and macOS. The worker setup scripts exist for Windows and Linux. The macOS start-at-logon path follows the Linux plan but has not been run on a Mac yet. See [Getting started](getting-started.md#linux-or-macos) and [Adding machines](adding-machines.md#prepare-a-worker-by-hand).

### 6. Which model should I use?

Open **Config > Setup**. It suggests three models that fit your memory and marks one as recommended. For other choices, see [Choosing models](adding-machines.md#choosing-models).

### 7. Can I use a program other than Ollama, such as LM Studio?

Yes, for chat. Set the machine's `api` to `openai` for any OpenAI-compatible server, to `magnitude` for a Magnitude server, or to `junie` for Junie Local (Engine in the machine's settings). That server chooses its own context size, and the measurement lab skips it. See [Nodes](configuration.md#nodes) and [Measure what fits](model-lab.md).

When you switch a machine from one engine to another and save, the fleet turns off the engines that machine no longer uses, so the new one has the graphics memory to itself: it unloads the old model from Ollama or Junie Local, or stops Magnitude's model on this computer. The engines keep running and load a model again on their next request. The Config panel lists what was done. To keep the old engine loaded, set `"engines": { "turnOffUnused": false }`. See [`engines`](configuration.md#engines).

If Junie Local's gateway has stopped, the machines list shows a **Start Junie Local** button on that machine. It starts the gateway on this computer, and only when you press it: the fleet never starts it by itself. See [Starting Junie Local](configuration.md#starting-junie-local).

### 8. How many machines do I need?

One is enough for chat. An approved plan also needs at least one worker with a worker workspace. There is no set upper limit. See [Adding machines](adding-machines.md).

## Chat and plans

### 9. What is the difference between chat mode and plan mode?

In chat mode the assistant answers at once. In plan mode it proposes small steps with checks, and nothing runs until you approve. See [Concepts in 5 minutes](concepts.md#chat-mode-and-plan-mode).

### 10. Why did my approved plan not start or run?

The usual cause is that no worker has a ready worker workspace. On a single machine you can read a proposed plan, but an approved plan blocks and says why. See [Getting started: step 4](getting-started.md#step-4-try-plan-mode) and [Let plans run on a worker](adding-machines.md#let-plans-run-on-a-worker).

### 11. Does Fleet edit my files directly?

In chat, the file tools edit files on the hub, and by default Fleet asks before it runs a command, a Git command or an HTTP call. In a plan, a worker edits a copy of your project, and Fleet syncs the changes to your project folder after the work. See [Concepts: where files live](concepts.md#where-files-live) and [Worker plan workspaces](security.md#worker-plan-workspaces).

### 12. What is a parked step?

A parked step is one that Fleet could not finish. It is set aside with its reason, and only the steps that depend on it wait. You retry it or skip it. See [A step is parked: what to do](planning.md#a-step-is-parked-what-to-do).

### 13. Why did a plan stop?

A plan stops as **Blocked** when nothing more can run, for example when a step is parked. It also stops at the run deadline, which is 8 hours by default. The report says where and why. See [Where to look when a plan stops](planning.md#where-to-look-when-a-plan-stops).

### 14. Can I stop a running plan?

Yes. Press **stop** in the live view. In VS Code, `@fleet /status` has **Stop it**. A stopped plan can be resumed. See [Approve and run](planning.md#approve-and-run).

### 15. Does closing the browser stop the plan?

No. The plan runs in the backend. You can close the browser and VS Code. See [Approve and run](planning.md#approve-and-run).

### 16. What does a step's check do, and can the model skip it?

The check is a command that must pass. Fleet never edits, weakens or skips a check that failed on its merits. See [What Fleet never does](plan-runs-reference.md#what-fleet-never-does).

### 17. Where can I read what a plan did?

Open the plan in the **Plans** panel, expand **Run log**, and press **Open the full report**. See [Reading a plan run](reading-a-plan-run.md).

## Safety and problems

### 18. Is it safe to put Fleet on the internet?

No. Fleet has no login. Anything that can reach the backend can make it read your files and run commands with your account's permissions. Never expose it or an Ollama port to the internet. See [The LAN-only rule](security.md#the-lan-only-rule).

### 19. Where are the logs?

The web UI's **Logs** button shows the backend log live. Log files are in the backend's `logs` folder. Each plan also keeps a run log and a report. See [Where things live](getting-started.md#where-things-live).

### 20. Something does not work. Where do I start?

Open **Config > Setup**. It checks this computer, the machines, the tools and the network, and gives a fix for each problem. Then see [Troubleshooting](troubleshooting.md).

### 21. Why does the first answer after a pause take longer on Junie Local?

Junie Local unloads its model by itself after 10 idle minutes, and loads it again on the next request, which takes tens of seconds on a 16 GB card. The fleet loads the model when a plan that uses the machine starts, and a request that arrives while the model is loading is waited for (up to three minutes) instead of failing. The machines list says whether the model is loaded, loading or answering, so you can tell a wait from a fault. See [Configuration](configuration.md#nodes) and [Junie Local settings that suit the fleet](configuration.md#junie-local-settings-that-suit-the-fleet).

Next: [Concepts in 5 minutes](concepts.md) for the main ideas, or [Documentation index](README.md) for every page.
