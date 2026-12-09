# Architecture

> **At a glance**
> - **What this page is for:** it shows how the backend, the web UI and the VS Code extension fit together, and where the code is.
> - **Who needs it:** people who change the code. Users do not need this page. The other pages are listed in the [documentation index](README.md).
> - **Time:** 3 minutes for the overview. The deeper sections are reference.
> - **You need first:** basic knowledge of C# and TypeScript. Terms such as [hub, worker, step, round and repair ladder](glossary.md) are in the glossary.

## Overview on one page

The fleet is one backend and two clients.

- The **backend** is a .NET program on the hub. It serves the AG-UI protocol, routes each model call to a machine, offers tools, keeps plans and a durable record, and runs approved plans in the background.
- The **web UI** (Next.js) and the **VS Code extension** (`@fleet`) are the clients. Each client sends the whole conversation with every request. The backend keeps no conversation state between requests.
- The **machines** run Ollama and answer model calls over an OpenAI-compatible `/v1` address. The hub is also a machine.

What happens in a chat request:

1. A client posts a request to the backend.
2. The agent calls its chat client. The router decides which machine answers.
3. The model may call tools. Tool calls run in the backend, on the hub or, during a plan step, on a worker.
4. The journal records the route, the answer and the tool calls.

What happens in a plan run:

1. In plan mode the assistant proposes a plan. Only read-only tools exist until you approve it.
2. After approval, `PlanRunner` runs the plan's steps in code, not in conversation. It runs each step on a worker. It asks the model to work on the step. Each time the model finishes a round, the runner runs the step's check.
3. A failing check starts the repair ladder. A step that cannot be finished is parked. The run ends when nothing can run.

A diagram of a whole plan run is in [diagrams/plan-run-overview.html](diagrams/plan-run-overview.html). Open it in a browser.

![A picture of one plan run, from approval to done or parked.](images/plan-run-overview.png)

*The plan run overview diagram: it shows the order of the stages and where a step can be parked.*

The diagram of one step's repair ladder is in [diagrams/step-repair-flow.html](diagrams/step-repair-flow.html).

## Deeper sections

The sections below are reference for people who change the code.

### Pieces

```mermaid
flowchart TB
  subgraph Clients
    UI["Web UI (Next.js + CopilotKit)"]
    VS["VS Code extension (@fleet)"]
  end
  subgraph Backend[".NET backend"]
    AGUI["AG-UI endpoint (POST /)"]
    Agent["HarnessAgent + function invocation"]
    Router["FleetRoutingChatClient<br/>plan gate, triage, node choice"]
    Runner["PlanRunner (background)"]
    Tools["Tools: files, shell, git, web, sandbox, MCP"]
    Store["Stores: config, plans, durable context"]
    Health["Health monitor (10 s)"]
  end
  Ollama["Ollama nodes (OpenAI-compatible /v1)"]
  UI -->|"CopilotKit runtime"| AGUI
  VS --> AGUI
  AGUI --> Agent --> Router --> Ollama
  Agent --> Tools
  Runner --> Agent
  Runner --> Store
  Agent --> Store
  Tools --> Store
  Router --> Health
  Health --> Ollama
```

| Folder | What |
|---|---|
| `agent-fleet/agent/` | The backend: ASP.NET Core minimal API, Microsoft Agent Framework (`HarnessAgent`), AG-UI server |
| `agent-fleet/agent.Tests/` | xUnit tests |
| `agent-fleet/src/` | The web UI: Next.js App Router, CopilotKit sidebar, the API proxy routes |
| `agent-fleet/scripts/` | Dev run scripts, the UI launcher, the headless Mermaid checker |
| `vscode-fleet/` | The VS Code extension: the `@fleet` chat participant and the Fleet Router chat model |
| `scripts/` | Setup, deploy and health-check scripts |

## Where the backend code is

`agent-fleet/agent/` is one project and one namespace. `Program.cs` builds the services, the tools and the agent; the
folders hold everything else. File names on this page are given without their folder. The folders form layers, low to high:
`Common`, `Config`, `Diagnostics`, `Machines`, `Context`, `Workspace`, `Tools`, `Planning`, `Chat`, then `Lab`, `Setup`, `Api` and
`Hosting`. A folder names types of its own folder and of those below it, not above (`FolderDependencyTests` checks this, with a short
list of known exceptions).

| Folder | What is in it |
|---|---|
| `Api/` | HTTP routes, one file per group, and the request guard |
| `Planning/` | Plan mode services, plan notices and the IP address policy; the rest of planning is in the folders below |
| `Planning/Domain/` | The plan's rules only: the plan model, steps, the step graph, failures, transitions and requirements coverage. It names no type declared outside the folder (`PlanningDomainDependencyTests` checks this) |
| `Planning/Storage/` | Saving plans and step baselines to disk, and their scheduling and step control |
| `Planning/PlanTools/` | The planning tools: arguments, completion, git queries, review, snapshots and running a step |
| `Planning/Proposing/` | Proposing a plan: the planning gate, plan review, existing tests, project documents and the diagram check |
| `Planning/Prompts/` | The prompts and context packet given to a model for a plan step |
| `Planning/Runner/` | `PlanRunner`, the runner itself: its queue, its start and stop, and the running of each plan's ready steps. `PlanRunnerParts` builds the parts below; `PlanRunnerCore`, `PlanRunnerOptions`, `PlanRunnerServices` and `PlanRunnerClock` hold its collaborators, settings and clock |
| `Planning/Runner/Run/` | `PlanRunQueue` (the plan queue), `HubModeLog` (the hub mode of each run), `RunLifecycle` (how a run starts and ends, and the run-log lines that name them, with the harness options), `RunEnds` (what a run leaves behind when the user stops it, when it ends unexpectedly, and once it is over) |
| `Planning/Runner/Steps/` | `StepRunner` (runs one step from its first attempt to done, parked or blocked: its rounds, its repair ladder, the judging and review of each round; its loop is the nested `StepRun`), `StuckStepGuard` (notes or stops a step that keeps failing the same way) |
| `Planning/Runner/Attempts/` | `ModelAttemptRunner` (runs one model attempt at a step: its machines, its model call and the publish of its changes to the hub; the attempt's state is in its nested `AttemptRun`), `ModelStallWatch` (notices when a model call stops answering), `PlanRunnerToolPolicy` (which tools a call may use) |
| `Planning/Runner/Verification/` | `StepChecks` (runs a step's check, with its repairs), `CheckHealer` (heals a check that cannot run or finish), `EnvironmentRepairer` (installs what the machine lacks), `FrozenTestKeeper` (the frozen test files), `RoundRecorder` (classifies each round), `FailureExceptions` (sorts the exception that ended a round into the kinds the failure rules read) |
| `Planning/Runner/Acceptance/` | `StepAcceptance` (accepts a step's work, with its file rules), `IndependentReviewers` (picks the model that reviews a step; the review itself is in `StepRunner.Review.cs`) |
| `Planning/Runner/Routing/` | `MachineAssignment` (picks the machine for a step, reroutes it after a failure, and copies its work to a worker, reconnecting if the link drops) |
| `Planning/Runner/Recovery/` | `InterruptedStepRecovery` (carries on a step that a restart interrupted) |
| `Planning/Runner/Parallel/` | `ParallelGroupRunner` (decides whether the next parallel group can run side by side, and runs it; its nested `ParallelGroupRun` runs one group's steps, and the judging of the first attempts is in `ParallelGroupRunner.Run.Judge.cs`), `ParallelGroupEnvironment` (the file-overlap and machine-tier checks, which read the project folder and the fleet settings) |
| `Planning/Runner/Parking/` | `StepParking` (parks a step that cannot be finished and ends a run with stopped steps), `EnvironmentProblems` (spots a broken worker setup in a failed check's output) |
| `Planning/Runner/StartingState/` | `StepStartingState` (records and leaves a step's starting state), `StepBaselines` (the saved baselines), `ProjectFingerprint` (a cheap fingerprint of the project) |
| `Planning/Runner/RunLog/` | `PlanRunContexts` (the durable context of each run), `RunEvents` (builders of the run-log events that the store appends), `StepRoundLog` (round events in the store), `ChangedFilesLog` (git's list of changed files), `StuckStepLog` (writes the stuck-step guard's notes and stops), `ToolCallLogKinds` (the run-log kinds of a round's tool calls), `RunText` (text helpers for run-log details), `LastStepFailures` (the last failure of each step, read back from the run log) |
| `Planning/Checks/` | Judging a step's check: guards, hints and the check run after each edit |
| `Planning/Repair/` | Repairing a failing step: the ladder, the repair message and packet, and the reading of a disputed frozen test |
| `Workspace/` | A step's project copy on a worker machine, and the file tools shared by the hub and the workers: `FileTools` (read, write, edit, list, find, search, move, delete and project overview, with one reply text and one set of limits) over an `IFileToolStorage` that decides where files are and which paths are allowed (`HubFileStorage` in `Tools/`, `WorkerFileStorage` here), and `FileGlob` (the glob patterns of `find_files` and `search_files`) |
| `Context/` | The durable record and what is handed to a model from it |
| `Chat/` | Routing, the chat client wrappers, context fitting and the tool-call harness |
| `Tools/` | Tools a model can call (the built-in list is in `BuiltInTools.cs`, its parts in `BuiltInTools.*.cs`), MCP servers and the code sandbox |
| `Machines/` | Ollama, machine health and setup |
| `Lab/` | Context-fit measurements and benchmark counts |
| `Config/`, `Diagnostics/` | The saved configuration; activity log and telemetry |

## Where the web UI code is

`agent-fleet/src/` is the Next.js app. Its pages are in `src/app/`, and the panels and their helpers in `src/components/`:

| Folder | What is in it |
|---|---|
| `src/app/` | `(chat)/page.tsx` (the chat page), `live/` (the live plan view) and `api/` (proxy routes to the backend) |
| `src/components/` | No files directly in this folder; the panels and helpers are grouped in the folders below |
| `src/components/shared/` | Helpers used across panels: the API client, the polling hook and loop, and the vision presentation |
| `src/components/chatPage/` | The chat page's sidebar, toggles, status, log, help and session panels, and the attachment and project-folder controls |
| `src/components/toolRenderers/` | How each tool call looks in the chat |
| `src/components/plan/` | The plans: the plan card, the plans panel and dialog, notifications, steps, action buttons, run log and the plan model |
| `src/components/live/` | The live view: pipeline, machines, planning feed and log |
| `src/components/approvals/` | The approval prompts, the approval settings and their presentation helpers |
| `src/components/config/` | The Config panel and its machine cards, the add-machine flow and its API helpers |
| `src/components/contextPanel/` | The Context panel and its sections |
| `src/components/tools/` | The tools settings: the built-in tools, MCP server tabs and command tools |
| `src/components/sandbox/` | The sandbox settings, its SSH fields and its test result |
| `src/components/models/` | The models tab, its import forms and lists, and the fit probe |
| `src/components/setup/` | The setup banner and settings, this-computer setup, Ollama versions and the weekly probe settings |

## Where the VS Code extension code is

`vscode-fleet/src/` has one file per concern: `extension.ts` (activation and commands), `chatParticipant.ts` (the `@fleet`
handler, with its turn steps in `chatTurnSetup.ts` and its tool rounds in `chatToolRounds.ts`), `languageModelProvider.ts`
(Fleet Router), `backend.ts` (the calls to the backend), `chatApprovals.ts` (approval prompts), `planWatch.ts` (plan progress
and notices) and `chatContinuation.ts` (continuing a fleet chat in VS Code). Logic that the tests run without VS Code is kept
in files such as `fleetLink.ts`, `planNotices.ts` and `approvalPrompts.ts`.

## A request, end to end

1. The client posts an AG-UI run to `POST /` with the conversation, any client-declared tools (VS Code sends its own; the
   web UI declares `open_fleet_settings` and `set_project_folder`, which run in the browser) and AG-UI `context` (the web
   UI's project folder). The AG-UI endpoint drops `context`, so `FleetRequestContext` reads it (bounded: 8 entries of 2000
   characters) and the router hands it to the model with the durable-record block.
2. The agent (a `HarnessAgent`) calls its chat client: the outer layers of the harness (see [Agent Framework harness](#agent-framework-harness)),
   ending in `FleetRoutingChatClient`. The function-invocation layer runs tool calls by name, with a per-request cap of 200
   iterations and detailed errors (small models need to see the real error to correct themselves).
3. `FleetRoutingChatClient` decides where the call goes:
   - It works out the **plan phase** from the messages (see below).
   - Images in the conversation go to a vision node; with no vision node they are stripped.
   - Planning always goes to the heavy tier. A runner request goes to its step's tier. Otherwise the triage model, run on
     the fallback node, picks a node (the prompt is generated from the tiers actually present; with one text node, triage is
     skipped).
   - It picks a client for that node. Each node client is a `ResilientChatClient` (health-aware, falls back to the fallback
     node on failure) around a `ToolCallRescueChatClient` (repairs a known Ollama bug where the `qwen3-coder` parser leaks a
     tool call as text) around a `ContextSizeChatClient` (fits the conversation to that machine's context window, once per
     machine) around the Ollama client. A node with `"api": "openai"` gets the OpenAI-compatible client in its place, with
     no context sizing.
4. Streamed updates pass back through `PlanGate.GuardCalls`, which rewrites any disallowed tool call while planning.
5. Routes, outputs, tool calls, errors and partial streamed output are journaled against the conversation context. The
   route is also identified in the response and Context timeline.

The backend is **stateless per request**: the client sends the whole conversation each time. Sessions are saved by clients
through `/api/sessions`, not needed by the backend to answer.

The VS Code participant adds bounded, untrusted editor context (attachments,
selections and the active editor path) before posting the request. It invokes
VS Code tools through `vscode.lm.invokeTool` with the chat invocation token, so
tools can request VS Code's native confirmation UI. `/api/fleet-tools` exposes
only enabled fleet MCP tool descriptions and schemas for safe duplicate
detection; it does not return MCP URLs, headers or the full config.

## Agent Framework harness

The agent is a `HarnessAgent` from Microsoft Agent Framework, built by `FleetHarness.BuildAgent` and served over AG-UI. Plan steps call the same agent
through its session API (`FleetStepSession`), so a step and a chat turn share one composition. The chat client is built
in one place, `FleetHarness.BuildAgentClient`. From outermost to innermost, a request passes these layers:

1. `HarnessAgent`: the agent, its sessions, and the AG-UI endpoint.
2. `ChatRecoveryNoteClient`: only when `FLEET_CHAT_RECOVERY_NOTE` is `on`. It reminds the model about recorded tool calls that are missing from the transcript.
3. `DynamicToolsChatClient`: offers the tools that the registry and the tool policies allow for this request (`FleetToolRegistry`).
4. `FunctionInvokingChatClient`: the framework's tool-call loop, with the `FleetFunctionInvoker` hook (runner policy,
   plan gate, loop guard, journal). It sits above the router and calls it on every round.
5. `SwappableChatClient`: holds the current router, so a saved configuration takes effect on the next request.
6. `FleetRoutingChatClient`: chooses a machine for each request.
7. Per machine: `ResilientChatClient` (fails over to the hub fallback when a node fails before it answers), then
   `ToolCallRescueChatClient` (repairs a known Ollama tool-call parser bug), then `ContextSizeChatClient` (sizes the
   context window and shortens a conversation that outgrew it through the context policy), then the model server.

`ContextSizeChatClient` is used for the Ollama-native API. Nodes configured with the `openai` API get the raw
OpenAI-compatible client and no context sizing.

The rules the harness follows:

1. Context fitting happens once, per machine, in the node client (`ContextSizeChatClient`).
2. The tools a model is offered are decided in one place: the tool registry through `DynamicToolsChatClient`.
3. Tool-call policy lives in the function invoker (`FleetFunctionInvoker`).
4. Conversation history has one owner: the session store.
5. New hooks use the framework's extension points (middleware, the function-invocation hook, context providers for
   adding instructions, the session store).

### What stays our own code, and why

The plan engine is ours: durable steps, checks, the repair ladder, parks and deadlines. Plan-level approval is ours too.
The SSH worker sandbox is ours as well: it pins each worker's SHA256 host key, confines paths to the staged project, and
filters what is staged. The framework's harness offers no equivalent for any of these, and the project's security
requirements (see [security.md](security.md)) keep them in our code.

### Context policy

`FLEET_CONTEXT_FIT` selects the context-window policy. The default is `classic`; the framework's compaction policies
(`maf-truncate`, `maf-collapse`) are experimental alternatives. Context is cut exactly once, per machine, in the node client.

## Configuration as data

`FleetConfigStore` loads `fleet.config.json`, normalizes it (default tiers, one fallback, `/v1` on addresses), validates it,
and persists changes. `Current` is a lock-free read; writers take a lock. Nodes, tools, MCP servers and the sandbox are read
once at startup and baked into the clients and the agent's tool list. Mode and plan mode are read per request.

Context-fit measurement is handled by `FitProbe` and `FitProbeService`: the service checks whether a measurement is allowed, runs and records it, and cancels it when plan work needs the machine. `ModelScorecards` summarizes recent plan work as counts. The context recommendation is based on measured speed and can change only a node's context length; it does not rank models or measure coding skill. The weekly measurement runs as a hosted service that starts with the backend and acts only inside the configured window.

An unhandled error in any endpoint is caught by one global handler (`Hosting/FleetExceptionHandler.cs`): the caller gets HTTP 500 with `{ "error": "..." }` and a generic message, and the cause is written to the backend log.

## Plan mode

A diagram of how one step is run, checked and repaired (repair ladder, fresh conversation, final check, retries, parking) is in
[diagrams/step-repair-flow.html](diagrams/step-repair-flow.html); open it in a browser. An overview of a whole plan run is in
[diagrams/plan-run-overview.html](diagrams/plan-run-overview.html). [planning.md](planning.md) describes
the same behaviour for users.

- **Files.** `PlanRecord.cs` and `PlanStep.cs` (in `Planning/Domain/`), `FleetPlanStore.cs` (a plan is `plans/<id>.json` plus a `.md`), `PlanToolRegistration.cs` and `PlanProposer.cs` (`propose_plan`,
  `get_plan`), `PlanGate.cs`, `PlanRunner.cs`, `DiagramValidator.cs`.
- **Phase is derived, not stored.** `PlanGate.Evaluate` finds a `[plan:<id>]` marker (`PlanMarker`) in the conversation (put there by the plan
  tool result or the approval message) and combines it with the stored plan status: `Planning`,
  `Executing` (`Off` when plan mode is off). While a plan awaits approval the phase is still `Planning`. Any client works
without server-side conversation state.
- **Three layers stop writes while planning.** The tool list offered to the model is filtered; `PlanGate.GuardCalls` rewrites a call
  to a disallowed tool into `blocked_by_plan_mode`; and the function-invocation layer re-checks at execution time with the
  whole conversation. The first layer alone leaked in testing, because the invocation layer runs any call by name.
- **Execution is code, not conversation.** `PlanRunner` takes approved plans from a queue, one plan at a time. The plan is a
  graph (`PlanGraph`: `PlanStep.DependsOn`, read as the straight chain when a saved plan has none, the last step always
  depending on all): `RunPlanAsync` runs the next step whose dependencies are done, a step that cannot be finished is
  parked (`StepStatus.Parked`, `ParkStep` in `Parking/StepParking.cs`, event `step-parked`) and only its dependents wait, and
  the run ends partial (`EndWithStoppedSteps`, events `plan-needs-attention` and `plan-blocked`) when nothing can run.
  The run deadline and a restart that is unsafe to repeat still end the whole run. `IPlanNotifier` (`PlanNotices.cs`)
  gets one notice per transition; `WebhookPlanNotifier` posts it to the optional private-network `notifyUrl`. Steps are
  run one at a time. `ParallelGroupRunner` can run the first model attempts of consecutive steps in one `parallelGroup`
  together only when their project-local file paths are disjoint and their distinct tiers have ready nodes, and never
  when worker workspaces are configured (each step syncs back before the next one stages), so in a normal plan run groups
  run in order. Each attempt includes bounded text context from the
  step's named project-local files; the prompt labels their contents as untrusted data. State lives in the plan file.
  After a restart, `InterruptedStepRecovery` compares an interrupted worker step's files with the baseline staged before
  the stop: a conflict blocks and preserves the workspace, non-conflicting edits are checked as a round, and an unchanged
  workspace is requeued when the step is safe to replay or made no changing call. Any other interrupted step that is not
  marked safe to replay blocks for review. Requests from the runner carry `fleet.runner.tier` in
  `ChatOptions.AdditionalProperties` and pass through a separate execution-time tool policy. Conservative mode routes by
  the requested tier; Aggressive mode sends unpinned model calls to the hub while all file tools and checks use a configured
  worker workspace. An explicitly pinned worker normally handles its own model call. When a step's check fails, its output
  goes back into the same model conversation (`IStepSession`, a round) and the step climbs a repair ladder in `Planning/Repair/RepairLadder.cs` (its rung and round bookkeeping in the `RepairLadder.*.cs` partials):
  more rounds on its machine, then the same conversation on the hub model if the saved plan recovery scope allows it and
  the hub mode is Aggressive (`PlanRunnerServices`), then a
  fresh conversation with a brief of what was tried. Plan step workers get a short prompt of their own (`StepWorkerInstructions.cs`), not the chat prompt. A round that changed nothing, or repeated the same failures with no file
  changed, climbs at once; a round that leaves the step worse than its best round is undone from an in-memory checkpoint of
  the changed files (`PlanWorkSnapshots.RestoreToSnapshotAsync`); a step also has a working-time limit and a loop guard stops a model
  turn that repeats one failing call (`ToolLoopGuard`); climbing changes only the model route, never the workspace or the
  tier, and the rung survives a restart through the run log. A check that is broken rather than failing is not a round:
  `StepChecks.RunCheckWithRepairsAsync` (in `Verification/StepChecks.Repairs.cs`) runs the check inside the worker scope and, on a defect
  (`CheckDefects`: never exits, shell parse error, missing program or file, two identical timeouts, a model's
  `report_blocker` backed by the output), asks an auditor session (`IStepAgent.OpenSession(role)` with
  `PlanRunnerToolPolicy.CheckAuditRole`: read-only tools and `propose_check`, nothing else) for one replacement that
  `CheckGuard` accepts or refuses; an accepted one is stored (`PlanStep.OriginalVerify` keeps the saved check), logged as
  `check-healed` and run again in the same workspace. `EnvironmentDoctor` does the same for a project dependency the
  machine lacks, from a fixed list of project-local commands. Before a step starts, `CheckHealer.PreflightChecksAsync` heals a check
  that can never finish. The plan's `HealChecks` (`auto` or `ask`) decides whether a proposal is applied or parks the step.
  Before model tools run, a worker
  staging transport failure may move to a ready same-tier workspace; a workspace conflict or sync failure blocks. The route
  journal records both machines. An attempt that the machine router ends on purpose before any model is called (it marks
  the result `NoModelCall`; a wait for a machine or a workspace is never marked), for a reason other than its worker
  workspace, parks the step at once with cause `no-model-call` and charges no round (`StepParking.ParkForNoModelCall`). Every
  step has a bounded check, the last step must provide whole-project validation, a cross-process lease prevents duplicate
  runners, and a run deadline (eight hours by default) bounds a run. The run limits (`Config/PlanLimits.cs`: the config's
  `limits` block, then the `FLEET_PLAN_*` environment variables, then the defaults) are read when a run starts and held for
  it by `RunLimits`; a machine's own `attemptMinutes` is read when each attempt starts.
- **Project export is explicit.** The web plan card can save an approved Markdown snapshot under
  `<project>/.agent-fleet/plans/<id>.md`. The checkbox is off by default; chat and VS Code approvals do not export.
- **Why not let the model report progress?** It was tried: a small model wrote the files, never called the completion tool,
  and drifted into unrelated work. The completion decision moved into code.
- **Tool arguments are parsed leniently.** Models send list arguments as strings and whole arrays as JSON text.
  `propose_plan` takes raw `JsonElement`s and normalizes them. A raw `JsonElement` parameter needs a `[Description]`, or
  Ollama rejects the schema (`true` is not an object); optional parameters need `= null` or they are marked required.
- **Diagrams** are validated by a child Node process (Mermaid plus a jsdom shim) exposed by the web app at
  `/api/validate-diagram`; the backend fails open if the web app is unreachable. `DiagramSanitizer` quotes labels with
  parentheses, the commonest error of small models. The ordinary chat Markdown renderer uses Streamdown's Mermaid
  fence renderer with Mermaid's strict security level. The read-only `validate_diagram` tool exposes the same parser
  and sanitizer outside plan creation.
- **Morning plan notice.** `PlansPanel` polls the persisted plan summaries and shows an in-app notice for done or blocked
  plans updated in the last 36 hours. Dismissals are stored in browser `localStorage`, keyed by plan, status, and update
  time, so closing the app does not lose an unread result and an intentional retry can notify again.

When a step is done, its own check passed. The plan card labels that evidence; it shows a second-opinion label only when an independent review also agrees. The plan label reflects its weakest completed step.

## Durable context

Everything a conversation does is appended to one SQLite journal (`FleetContextStore`, WAL mode), and each model call gets a
small projection of it.

- **Identity.** The AG-UI `threadId` is the context id when it is a hyphenated GUID (`FleetContextMiddleware` reads it without
  consuming the body and puts it in an `AsyncLocal`, `FleetRequestContext`). Any other thread id is simply not journaled.
  A client that joins a conversation with a message list of its own (the VS Code model picker linked with "Continue a fleet
  chat") sends `forwardedProps.fleetTranscript: "journal"`: its messages are journaled without replacing the visible
  transcript, and the assembled block then includes the conversation's latest turns.
- **Writing.** `FleetContextJournal` records routes and assistant output (from `FleetRoutingChatClient`), executed tool calls
  and results (from `FleetFunctionInvoker`), and pinned decisions. The run's transcript is upserted by the
  middleware (idempotent by message id and content hash). Every method is best effort and never throws.
- **Reading.** `ContextAssembler.AssembleSplit` builds two parts with their own size budgets. The stable part (pinned facts,
  handoff, summary) leads the prompt: `FleetRoutingChatClient` inserts it after the leading system messages
  (`ContextInjection.Apply`), and it stays the same between calls so the model server can reuse its work. The background note
  (artifact status against the disk, recent failures) goes at the end as a user-role message (`ContextInjection.ApplyTail`),
  marked as data and wrapped in marker lines. The journal records what it inserted. `ContextCompactor` writes rule-based, versioned
  summaries without deleting anything.
- **Plans.** `PlanContextRecorder` gives a plan a context (the chat's, if proposed there), a task per step, verification
  events, hashed artifacts for each step's files, drift detection (`RecordArtifactDivergences`), a `HandoffEnvelope` at each
  step boundary, and checkpoints. The runner sets the step's identity around each model attempt so everything the model does
  lands under that step's task. `PlanStepCompletion.TryCompleteStepAsync` refuses a step whose declared new files do not exist.
- **Sessions** are the chats of the journal (`/api/sessions*`); old JSON sessions are imported once per file.
- **Retention.** `ContextRetention` trims each context to its newest delivered blocks and, when `history.deleteAfterDays` is
  set, deletes contexts idle that long except those an unfinished plan uses (`FleetPlanStore.UnfinishedContextIds`).
  `ContextRetentionService` runs it every six hours. Connections use `secure_delete`, and every delete checkpoints and
  truncates the WAL, so deleted text does not stay in the files; a manual cleanup also runs `VACUUM`.

- **Per-machine response styles.** `caveman` and `ponytail` values are read from each node's config and added to that
  node's model instructions. They are prompt modes (brevity and minimal coding changes), not skill installs. The request
  style is carried through fallback so a change of machine does not silently change the requested style.

- **Live plan feed.** The web UI's `/api/live` routes project recent plan-run and context events into a small polling
  feed. The page shows planning reads, step and retry state, requested tier and answering machine, tool activity, and
  verification output. A saved machine choice applies to the next eligible attempt without changing the requested tier;
  running, dependency-waiting, and in-flight parallel steps cannot be moved. The machine/step rail and event journal
  collapse independently; their summaries keep busy/failed step counts and live event alerts visible. It currently
  identifies the machine and tier, not the exact Ollama model alias for each visual agent card.

See [context.md](context.md) for the user-facing description.

## Security-relevant code

- `RequestGuard.cs` rejects requests to unknown host names and browser requests from other origins.
- `HubFileStorage.cs` and `HubShellTools.cs` have no path or command restrictions by design (see
  [security.md](security.md)). `DockerSandboxExecutor.cs` is the one place with a real boundary. The shared `FileTools` still
  never follow a link or show a secret or private file when they walk a folder (`find_files`, `search_files`,
  `project_overview`), and `move_file` and `delete_file` refuse the project folder itself; on a worker,
  `WorkerFileStorage` also refuses any path outside the project or through a link.
- `CommandTempFolders.cs` gives each command the fleet starts on the hub for a model its own TEMP, TMP and TMPDIR folder,
  removed when the command ends. Folders left behind are swept after a day, except those whose owning backend process still
  runs. A base temp folder that is a link is neither used nor swept, and on Linux and macOS it is kept private to its user.
- Nothing here reads or stores credentials. MCP secrets come from environment variables through `${env:NAME}`.

## Opening the backend in Visual Studio

Open `AgentFleet.slnx` at the top of the repository. It holds the backend and its tests. Visual Studio 2026 and recent
Visual Studio 2022 releases open it. The web UI (`agent-fleet/`) and the VS Code extension (`vscode-fleet/`) are Node projects
and are not part of it.

Without extra settings, a backend started from Visual Studio listens on `http://localhost:5000` and keeps its settings and
data beside the built program, apart from an installed fleet. To use the same port and folders as `npm run dev`, set the
variables listed in `agent-fleet/scripts/run-agent.bat` in the debug profile.

## Tests

```powershell
cd agent-fleet\agent.Tests
dotnet test
```

The backend tests cover the file tools, config loading and validation, routing prompt and route parsing, tool-call rescue,
MCP helpers, the plan store, gate, tools, runner and prompts, the request guard, and the sandbox options. The Next.js UI has
Playwright coverage in `agent-fleet/e2e/`; it runs against a loopback test server with mocked Fleet APIs and does not need
Ollama. Run `npm run test:e2e` from `agent-fleet/`. The VS Code extension has Node tests under `vscode-fleet/test/`, run
with `npm test` there. Real-model behavior (routing quality, plan quality) is not unit-testable; it is evaluated with
local model runs and recorded in the plan documentation.

## Building blocks worth knowing

- **AG-UI** ([ag-ui-protocol](https://github.com/ag-ui-protocol/ag-ui)) is the streaming protocol between the UI and the agent.
  CopilotKit is the React side. `AGUI.Server` is pinned to 0.0.6 or later: 0.0.5, which the hosting preview pulls in, hid
  every server tool call of a run once the chat had used a browser-side tool. The web UI uses CopilotKit's `useRenderTool`
  (tool cards, with `useDefaultRenderTool` for MCP and command tools), `useFrontendTool`, `useAgentContext`,
  `useConfigureSuggestions` and the assistant message's thumbs callbacks.
- **Microsoft Agent Framework** provides `HarnessAgent` and the AG-UI hosting package.
- **`Microsoft.Extensions.AI`** provides `IChatClient`, `FunctionInvokingChatClient` and `AIFunctionFactory`. Most of the
  routing and guarding logic is `DelegatingChatClient` layers around it.
- **ModelContextProtocol** (the official C# SDK) is the MCP client.

Next: [Planning](planning.md), [Security](security.md)
