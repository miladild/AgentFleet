# Plan files and plans from GitHub Copilot

> **At a glance**
>
> - **What this page is for:** how to hand the fleet a plan that was written elsewhere: as a Markdown plan file, or from a chat with GitHub Copilot in VS Code. It lists every field a plan file can hold.
> - **Who needs it:** anyone who writes plans by hand or plans in another chat first.
> - **Time:** about 5 minutes.
> - **You need first:** read [Plan mode](planning.md). Terms such as [step](glossary.md) and [check](glossary.md) are in the [glossary](glossary.md).

## Contents

| Section | What it answers |
|---|---|
| [A plan file](#a-plan-file) | The Markdown format, every field, what Fleet does with the file |
| [A plan made with GitHub Copilot](#a-plan-made-with-github-copilot) | Two ways to hand over a plan made in VS Code |

## A plan file

A plan written as a Markdown file in the format below is read by the fleet itself. Every step keeps its instructions exactly as written.

This matters for two reasons. The machine that runs a step sees only that step. A planning model asked to copy a long plan shortens it.

To use it, point the fleet at the file. Example: `@fleet /plan carry out the plan in C:\src\board\PLAN.md`. The proposal comes back for approval as usual, after the same review as any plan.

```markdown
# Plan: a reliable, tested board

Working directory: `C:\src\board`

Goal: one paragraph on what the plan achieves.

Decisions:
- Tests use node:test through tsx: no new dependencies.

## Step 1: Add a test runner

- Tier: light
- Files: `package.json`, `test/smoke.test.ts`
- Check: `npm test`

Everything after those lines is the step's instructions, kept as written: what to change, the names other steps rely
on, the cases its test must cover.

## Step 2: Holidays

- Tier: heavy
- Parallel group: core
- Files: `src/server/marketHours.ts`, `test/marketHours.test.ts`
- Check: `node --import tsx --test test/marketHours.test.ts`

...
```

| Field | Meaning |
|---|---|
| `Working directory` | Optional. The project folder. The file's folder is used otherwise. |
| `Goal`, `Decisions` (or `Assumptions`), `Risks` | Context for the plan. |
| `Tier` | `heavy`, `standard` or `light`. A light-tier step that names more than 2 files is raised to standard when the plan is saved. |
| `Parallel group` | Marks steps that do not depend on each other. With worker workspaces they still run one after another, because each step's changes sync back to the hub before the next one stages the project. |
| `Retries` | 0 to 5. How many times the fleet retries a parked step automatically before it waits for you. The plan's default applies if not set. |
| `Rescue` | `worker-only` or `allow-hub-rescue`. Overrides whether the hub model may take over if the worker's model fails. The plan's default applies if not set. When it is allowed, the hub helps early in Aggressive Hub mode, and in Conservative mode it gets only [one last try](plan-runs-reference.md#the-hubs-last-try). |
| `Review` | `off` or `auto`. Overrides whether a second opinion reads the step's changes before it is accepted. The plan's default applies if not set. |
| `Check` | The command the fleet runs to decide whether the step worked. |
| `Files` | The files the step changes. Name every file a step creates here. |
| `Depends` | The numbers of earlier steps this one needs first (`- Depends: 1, 3`). Without it a step needs the one before it. The last step always needs all of them. Use it for steps that really are independent, so that a stuck step holds back only what needs it. |

Other `##` sections after the steps (notes, an appendix) are ignored.

What the fleet does when your message names a plan file:

1. It checks the file first.
2. It tells the planning model to hand it over straight away, rather than reading around the project.
3. Whatever the planning model proposes in answer to that message, the steps come from the file. This holds even if the model proposes a plan of its own.
4. If the planning model retypes a plan file it read, or one named earlier in the chat, the fleet notices (the same number of steps) and takes the steps from the file too.


## A plan made with GitHub Copilot

You can work a plan out with GitHub Copilot or any chat model in VS Code, and have the fleet carry it out. There are two ways.

### Way 1: ask Copilot to hand it over

The extension gives Copilot a tool, **Run a plan on Agent Fleet** (`#fleetPlan`).

1. In agent mode, say "send this plan to the fleet" or "run it overnight on my machines".
2. Copilot sends the plan with a check command and a tier for every step.
3. The fleet reviews it as it would its own plan. It tells Copilot what to fix.
4. VS Code asks you to confirm, with the steps in front of you.
5. Once you allow it, the plan starts in the background.

The plan gets its own record in the fleet. It appears under **Sessions**. Every machine that runs a step is handed the plan's history. `#fleetStatus`, or `@fleet /status`, tells you how it is going.

### Way 2: ask `@fleet`

1. Plan with Copilot in a chat.
2. In the same chat, send `@fleet /plan`, or `@fleet run the plan above`.
3. `@fleet` reads the rest of the chat with the chat's **Copy All** command and puts your clipboard text back afterwards. VS Code shows a chat participant only its own turns, which is why it does this. Turn this off with the `agentFleet.readWholeChat` setting.
4. The strongest machine keeps the plan's steps and decisions and checks them against the code.
5. It proposes them as a fleet plan with checks and tiers. You approve as usual.

Which to choose:

- Way 1 keeps Copilot's wording and needs no planning on your machines.
- Way 2 lets the fleet check the plan against the code first.

Next: [Plan mode](planning.md) to approve and follow a run, or [Tests-first plans](tests-first.md) for the `kind` of a step.
