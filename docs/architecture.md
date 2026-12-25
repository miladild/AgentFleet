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

## Contents of the reference sections

The sections below are reference for people who change the code. Each section answers one question.

| Question | Section |
|---|---|
| Which parts exist and how do they connect? | [Pieces](#pieces) |
| Which folder holds which backend code? | [Where the backend code is](#where-the-backend-code-is) |
| Which folder may use which? | [Folder dependency rules](#folder-dependency-rules) |
| Where is the web UI code? | [Where the web UI code is](#where-the-web-ui-code-is) |
| Where is the VS Code extension code? | [Where the VS Code extension code is](#where-the-vs-code-extension-code-is) |
| What happens to one chat request? | [A request, end to end](#a-request-end-to-end) |
| How is the agent built? | [Agent Framework harness](#agent-framework-harness) |
| How is configuration loaded? | [Configuration as data](#configuration-as-data) |
| How does plan mode work in code? | [Plan mode](#plan-mode) |
| How is the durable record kept? | [Durable context](#durable-context) |
| Which code protects the machine? | [Security-relevant code](#security-relevant-code) |
| How do I open and test the backend? | [Opening the backend in Visual Studio](#opening-the-backend-in-visual-studio), [Tests](#tests) |
| Which libraries does it build on? | [Building blocks worth knowing](#building-blocks-worth-knowing) |

## Pieces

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

| Folder | What it holds |
|---|---|
| `agent-fleet/agent/` | The backend: ASP.NET Core minimal API, Microsoft Agent Framework (`HarnessAgent`), AG-UI server |
| `agent-fleet/agent.Tests/` | xUnit tests |
| `agent-fleet/src/` | The web UI: Next.js App Router, CopilotKit chat, the API proxy routes |
| `agent-fleet/scripts/` | Dev run scripts, the UI launcher, the headless Mermaid checker |
| `vscode-fleet/` | The VS Code extension: the `@fleet` chat participant and the Fleet Router chat model |
| `scripts/` | Setup, deploy and health-check scripts |

## Where the backend code is

`agent-fleet/agent/` is one project and one namespace. `Program.cs` builds the services, the tools and the agent. The folders hold everything else. File names on this page are given without their folder.

The sections here:

1. [Top-level folders](#top-level-folders), in layer order.
2. [Folders inside Planning](#folders-inside-planning).
3. [Folders inside Planning/Runner](#folders-inside-planningrunner).
4. [Folder dependency rules](#folder-dependency-rules).

### Top-level folders

The folders are listed from the lowest layer to the highest. A folder may use types of its own folder and of the folders listed above it in this table. It may not use types of a folder listed below it.

| Folder | What it holds | Examples |
|---|---|---|
| `Common/` | Small helpers with no fleet knowledge | `AtomicFile`, `IpAddressPolicy`, `PlanMarker`, `TextClip`, `ProcessTools` |
| `Config/` | The saved configuration and its settings types | `FleetConfigStore`, `FleetConfig`, `PlanLimits`, `WebFetchHosts` |
| `Diagnostics/` | The activity log and telemetry | `FleetActivityLog`, `FleetTelemetry` |
| `Machines/` | Ollama access, machine health, model pulls, Ollama updates, and turning off the engines a switch left unused | `FleetHealthMonitor`, `OllamaApi`, `ModelPullService`, `EngineTurnOff` |
| `Context/` | The durable record and what is handed to a model from it | `FleetContextStore`, `ContextAssembler`, `ContextRetention` |
| `Workspace/` | A step's project copy on a worker, and the file tools shared by the hub and the workers | `FileTools`, `IFileToolStorage`, `WorkerFileStorage`, `FileGlob`, `WorkerWorkspaceManager` |
| `Engines/` | Finding, installing and removing inference engines: the pinned files, the fixed scripts and the job | `EngineCatalogue`, `EngineScripts`, `EngineInstallService` |
| `Tools/` | Tools a model can call, MCP servers and the code sandbox | `BuiltInTools`, `HubFileStorage`, `HubShellTools`, `CommandTempFolders`, `DockerSandboxExecutor`, `McpToolProvider` |
| `Planning/` | Plan mode: the model, storage, tools, checks, repair and the runner | See the next two sections |
| `Chat/` | Routing, the chat client wrappers, context fitting and the tool-call harness | `FleetRoutingChatClient`, `FleetHarness`, `ContextSizeChatClient`, `ToolLoopGuard` |
| `Lab/` | Context-fit measurements and benchmark counts. `Lab/ModelLab/` holds the model lab: settings variants, comparisons, training datasets, training in WSL and questions to trained models | `FitProbe`, `ModelScorecards`, `WeeklyFitCheck`, `ModelLabService`, `ModelLabComparisonService`, `ModelLabDatasetStore`, `ModelLabTrainingService`, `ModelLabAskService` |
| `Setup/` | The setup checklist | `FleetSetup` |
| `Api/` | HTTP routes, one file group per area, and the request guard | `RequestGuard`, `PlanEndpoints`, `ConfigEndpoints` |
| `Hosting/` | Service registration, endpoint mapping, startup tasks and the global exception handler | `FleetServiceRegistration`, `FleetExceptionHandler` |

How the file tools are split:

- `FileTools` (in `Workspace/`) holds the behaviour of read, write, edit, list, find, search, move, delete and project overview. It has one reply text and one set of limits.
- `IFileToolStorage` (in `Workspace/`) says where files are and which paths are allowed.
- `HubFileStorage` (in `Tools/`) is the hub's storage. `WorkerFileStorage` (in `Workspace/`) is the worker's storage.
- `FileGlob` holds the glob patterns of `find_files` and `search_files`.
- `CommandTempFolders` (in `Tools/`) gives each command that the hub starts for a model its own temp folder.
- The built-in tool list is in `BuiltInTools.cs`. Its parts are in `BuiltInTools.*.cs`.

### Folders inside Planning

| Folder | What it holds | Builds on |
|---|---|---|
| `Planning/` (files directly in it) | `FleetPlanModeService`, `FleetModeService` and `PlanNotices.cs` (the webhook notifier) | The folders below |
| `Planning/Domain/` | The plan's rules only: the plan model, steps, the step graph, failures, park causes, repair rungs, transitions and requirements coverage | Nothing else in Planning |
| `Planning/Notices/` | The notice contracts (`IPlanNotifier`) and the few notice types: plan, step, kind and cause | Nothing else in Planning |
| `Planning/Storage/` | Saving plans and step baselines to disk, the run-log store, scheduling and step control, `StepPass` (one pass over the repair ladder, read from the run log), and the plan documents | `Domain` |
| `Planning/Checks/` | Judging a step's check: guards, hints, failure location, the check run after each edit, `PlanRunnerToolPolicy` and `EnvironmentDoctor` | `Domain`, `Storage` |
| `Planning/PlanTools/` | The planning tools: arguments, completion, git queries, snapshots and running a step | `Domain`, `Storage`, `Checks` |
| `Planning/Proposing/` | Proposing a plan: `PlanGate`, existing tests, project documents, the toolchain review and the diagram check | `Domain`, `Checks` |
| `Planning/Prompts/` | The prompts and context packet given to a model for a plan step | `Domain`, `Checks`, `Proposing` |
| `Planning/Repair/` | Repairing a failing step: the ladder, the repair message and packet, and the reading of a disputed frozen test | `Domain`, `Checks`, `Prompts` |
| `Planning/Runner/` | The plan runner. See the next section | All of the above |

`PlanningDomainDependencyTests` checks that `Planning/Domain` names no type that another folder declares.

### Folders inside Planning/Runner

`PlanRunner` (the runner itself) is directly in `Planning/Runner/`. It owns the queue, the start and stop, and the running of each plan's ready steps. `PlanRunnerSetup` and `FileGuard` are in this folder too. `FileGuard` keeps a step's model from changing the project's dependencies and settings on its own.

| Folder | What it holds |
|---|---|
| `Core/` | The runner's shared parts: `PlanRunnerCore`, `PlanRunnerOptions`, `PlanRunnerServices` and `PlanRunnerClock`. Also `RunLimits`, `HubModeLog`, `RepairRound`, `StepToolActivity`, `StepAgentContract`, `PrefixDiagnostics`, `EditLoopWatch` and `RepeatedRunWatch` |
| `Run/` | `PlanRunnerParts` (builds the parts below), `PlanRunQueue` (the plan queue), `RunLifecycle` (how a run starts and ends, and the run-log lines that name them) and `RunEnds` (what a run leaves behind when the user stops it, when it ends unexpectedly, and once it is over) |
| `Steps/` | `StepRunner` runs one step from its first attempt to done, parked or blocked: its rounds, its repair ladder, and the judging and review of each round. Its loop is the nested `StepRun` (files `StepRunner.StepRun.*.cs`). Also `StepCheckVerdict` and `ExhaustedStepParking` |
| `Attempts/` | `ModelAttemptRunner` runs one model attempt (its machines, its model call and the publish of its changes to the hub). Its state is in the nested `AttemptRun`. Also `ModelStallWatch`, `ToolWatch`, `MachineRouter`, `WorkerStager` and `WorkPublisher` |
| `Verification/` | `StepChecks` (runs a step's check, with its repairs), `CheckHealer`, `EnvironmentRepairer`, `FrozenTestKeeper`, `RoundRecorder` and `UnverifiedPass` |
| `Acceptance/` | `StepAcceptance` (the rules a passing check must still pass), `StepReview` and `IndependentReviewers` (pick the model that reviews a step) |
| `Routing/` | `MachineAssignment`: picks the machine for a step, reroutes it after a failure, and copies its work to a worker, reconnecting if the link drops |
| `Recovery/` | `InterruptedStepRecovery`: carries on a step that a restart interrupted |
| `Parallel/` | `ParallelGroupRunner` and `ParallelGroupEnvironment`: run the first attempts of consecutive steps side by side when it is safe |
| `Parking/` | `StepParking` (parks a step that cannot be finished and ends a run with stopped steps), `EnvironmentProblems`, `RetryOutlook` (whether another pass would only repeat the last one), `ProgressRetry`, `ParkAdvice` (what the parking message tells the person) and `StepCheckpoint` |
| `StartingState/` | `StepStartingState`, `StepBaselines`, `StepHistory`, `AttemptPlacement` and `ProjectFingerprint` (a cheap fingerprint of the project) |
| `RunLog/` | `PlanRunContexts` (the durable context of each run), `StepRoundLog`, `ChangedFilesLog`, `StuckStepGuard`, `StuckStepLog`, `ToolCallLogKinds`, `RunText` and `LastStepFailures` |

The parts of one step, and what each does:

| Part | Folder | What it does |
|---|---|---|
| `StepRun` | `Steps/` | The loop of one step: its state, its attempts and its rounds. One method runs a round and calls one method per phase (ask, judge, failed round, no verdict) |
| `StepCheckVerdict` | `Steps/` | Gives a round's result under the step's own rules: the tests step's decision (which freezes the tests it accepts), a passing check that verified nothing it names, and a passing check whose tests do not test the change (fail-first) |
| `ExhaustedStepParking` | `Steps/` | Parks a step that ran out of rounds and records why: no test ran, no work done, the review failed or the check failed |
| `StepAcceptance` | `Acceptance/` | The rules a passing check still has to pass: listed files left untouched, files the plan does not name, the whole-project check, added parts that nothing uses, debugging output, and the skeleton-step rule in test-first mode. Each rule gives the worker at most one extra round per attempt |
| `EditLoopWatch` | `Core/` | Counts test runs in a row that fail on the same named tests although the model edited files between them. It adds a note first, then ends the round, so the next round can start a new conversation with the last failure |
| `RepeatedRunWatch` | `Core/` | Counts identical commands run in a row with no file change between them. It adds a note at 3 runs and ends the round at 5 |
| `ToolWatch` | `Attempts/` | Watches the tool calls of one attempt. Each call is progress for the stall watch, a changing call is logged, and the stuck guard sees test commands |
| `ModelStallWatch` | `Attempts/` | Asks a model call to stop when it is silent for the whole limit, then stops waiting for it |
| `StuckStepGuard` | `RunLog/` | Notes or stops a step that keeps failing the same way |

### Folder dependency rules

All of the backend shares one namespace, so the compiler does not say which folder may use which. Tests read the source and enforce the order.

1. `FolderDependencyTests` keeps the top-level folders in the order of the table above. A folder may name types of its own folder and of the folders before it, never of a folder after it. The order is `Common`, `Config`, `Diagnostics`, `Machines`, `Context`, `Workspace`, `Tools`, `Planning`, `Chat`, `Lab`, `Setup`, `Api`, `Hosting`, then files in the project root.
2. The same tests fail when two top-level folders depend on each other in a loop, when a type is declared in more than one top-level folder, and when a new folder has no place in the order.
3. Inside `Planning`, `Planning/Domain` is the leaf: it names no other Planning folder. `Planning/Storage` does not name `Planning/Runner` types.
4. Inside `Planning`, a list of folder pairs stays one way. The lower folder of a pair may not name a type of the higher one. Examples: `Checks` below `Prompts`, `Proposing` and `Repair`; and `Acceptance`, `Attempts`, `Parking`, `Steps`, `Verification` and `RunLog` below `Run`.
5. No loop of Planning folders is allowed, and there is no exception list for Planning.
6. When a lower folder needs a type of a higher one, move the type down. Or declare a small interface in the lower folder and implement it in the higher one. The edit check port is the example: it is declared in `Workspace` and implemented in `Planning`.

The scan maps each top-level type to the folder of its file. It skips comments and string literals. If a member shares a type's name and shows up as a false edge, rename the member. Do not weaken the test.

## Where the web UI code is

`agent-fleet/src/` is the Next.js app. Its pages are in `src/app/`. The panels and their helpers are in `src/components/`.

| Folder | What it holds |
|---|---|
| `src/app/` | `(chat)/page.tsx` (the chat page), `live/` (the live plan view) and `api/` (proxy routes to the backend) |
| `src/components/` | No files directly in this folder. The panels and helpers are grouped in the folders below |
| `src/components/shared/` | Helpers used across panels: the API client, the polling hook and loop, and the vision presentation |
| `src/components/chatPage/` | The sessions list, fleet switches, machines and activity, help and log panels, and the attachment and project-folder controls |
| `src/components/chat/` | The chat in the middle of the page, mounted once and moved between layouts, and its start screen |
| `src/components/shells/` | The three page layouts (Workbench, Focus, Inbox), chosen under Config, Appearance; they only place the parts listed in `src/components/parts/` |
| `src/components/ui/` | Shared controls: icons, buttons, drawers, popovers, badges and notices; the page's colours are in `src/app/(chat)/tokens.css` |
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

`vscode-fleet/src/` has one file per concern.

| File | What it does |
|---|---|
| `extension.ts` | Activation and commands |
| `chatParticipant.ts` | The `@fleet` handler. Its turn steps are in `chatTurnSetup.ts` and its tool rounds in `chatToolRounds.ts` |
| `languageModelProvider.ts` | Fleet Router |
| `backend.ts` | The calls to the backend |
| `chatApprovals.ts` | Approval prompts |
| `planWatch.ts` | Plan progress and notices |
| `chatContinuation.ts` | Continuing a fleet chat in VS Code |

Logic that the tests run without VS Code is kept in files such as `fleetLink.ts`, `planNotices.ts` and `approvalPrompts.ts`.

## A request, end to end

These steps follow one chat request.

1. The client posts an AG-UI run to `POST /`. The post holds the conversation, any client-declared tools and AG-UI `context`. VS Code sends its own tools. The web UI declares `open_fleet_settings` and `set_project_folder`, which run in the browser. The web UI sends its project folder as `context`.
2. The AG-UI endpoint drops `context`. `FleetRequestContext` reads it instead, bounded to 8 entries of 2000 characters. The router hands it to the model with the durable-record block.
3. The agent (a `HarnessAgent`) calls its chat client. The outer layers are described in [Agent Framework harness](#agent-framework-harness). They end in `FleetRoutingChatClient`.
4. The function-invocation layer runs tool calls by name. It allows 200 iterations per request. It returns detailed errors, because small models need to see the real error to correct themselves.
5. `FleetRoutingChatClient` decides where the call goes. It works out the **plan phase** from the messages (see [Plan mode](#plan-mode)).
6. Images in the conversation go to a vision node. With no vision node they are stripped.
7. Planning always goes to the heavy tier. A runner request goes to its step's tier. Otherwise the triage model, run on the fallback node, picks a node. When that model gives no answer, a ready light machine on another computer picks with its own model (`TriageStandIn`). The triage prompt is generated from the tiers actually present. With one text node, triage is skipped.
8. The router picks a client for that node. The layers of a node client are listed in the next section.
9. Streamed updates pass back through `PlanGate.GuardCalls`. It rewrites any disallowed tool call while planning.
10. The journal records routes, outputs, tool calls, errors and partial streamed output against the conversation context. The route is also identified in the response and in the Context timeline.

The backend is **stateless per request**. The client sends the whole conversation each time. Clients save sessions through `/api/sessions`, and the backend does not need them to answer.

What the VS Code participant adds:

- It adds bounded, untrusted editor context (attachments, selections and the active editor path) before it posts the request.
- It invokes VS Code tools through `vscode.lm.invokeTool` with the chat invocation token. Tools can then request VS Code's native confirmation UI.
- `/api/fleet-tools` exposes only the descriptions and schemas of enabled fleet MCP tools, for safe duplicate detection. It does not return MCP URLs, headers or the full config.

## Agent Framework harness

The agent is a `HarnessAgent` from Microsoft Agent Framework. `FleetHarness.BuildAgent` builds it and AG-UI serves it. Plan steps call the same agent through its session API (`FleetStepSession`), so a step and a chat turn share one composition. The chat client is built in one place, `FleetHarness.BuildAgentClient`.

A request passes these layers, from outermost to innermost:

| # | Layer | What it does |
|---|---|---|
| 1 | `HarnessAgent` | The agent, its sessions and the AG-UI endpoint |
| 2 | `EndedTurnChatClient` | When a call ends the turn, answers the other calls of that reply with "not run". Without it the function loop that the `HarnessAgent` adds would run them past the fleet's tool policy |
| 3 | `ChatRecoveryNoteClient` | Only when `FLEET_CHAT_RECOVERY_NOTE` is `on`. It reminds the model about recorded tool calls that are missing from the transcript |
| 4 | `DynamicToolsChatClient` | Offers the tools that the registry and the tool policies allow for this request (`FleetToolRegistry`) |
| 5 | `FunctionInvokingChatClient` | The framework's tool-call loop, with the `FleetFunctionInvoker` hook (runner policy, plan gate, loop guard, journal). It sits above the router and calls it on every round |
| 6 | `SwappableChatClient` | Holds the current router, so a saved configuration takes effect on the next request |
| 7 | `FleetRoutingChatClient` | Chooses a machine for each request |
| 8a | `ResilientChatClient` | Per machine. Fails over to the hub fallback when a node fails before it answers |
| 8b | `ToolCallRescueChatClient` | Per machine. Repairs a known Ollama parser bug, where the `qwen3-coder` parser leaks a tool call as text |
| 8c | `ContextSizeChatClient` | Per machine. Sizes the context window and shortens a conversation that outgrew it through the context policy. It runs once per machine. For a Strata machine, and for another OpenAI-style server with its own `contextLength`, `EngineContextFitChatClient` does the shortening. For Strata this is needed because the server's context is fixed and it refuses a longer conversation instead of cutting it |
| 9 | The model server | Ollama |

`ContextSizeChatClient` is used for the Ollama-native API. A node configured with `"api": "openai"` gets the OpenAI-compatible client in its place. The fleet cannot size that server's context, but `EngineContextFitChatClient` shortens a long conversation to the node's `contextLength` when it is set. A node with `"api": "magnitude"` gets the same client at `/inference/v1`, wrapped in `ReasoningOffChatClient` (reasoning effort `none` while the node's thinking is off). `EngineModelClient` sends each request under Magnitude's own id for the model, found in its model list by the configured name: with no model loaded, Magnitude loads only by that id. A node with `"api": "junie"` gets it at `/v1` with Junie Local's key (from `FLEET_JUNIE_API_KEY`, or from Junie Local's own settings for its gateway on this computer) put on each request by `NodeKeyHandler` (read when the request goes out, so a changed key needs no restart), the same wrapper, and the same id resolution, since Junie Local names a model only by its exact id. The health check of either engine reads its model list and asks no routine question, since each holds one model and a question would load it; the triage classifier for such a fallback goes to the Ollama beside it. A node with `"api": "strata"` is reached at `/v1` the same way, on this computer or another, with the key from `FLEET_STRATA_API_KEY` when one is set. While its thinking is off, a request carries both the reasoning effort `none` and `chat_template_kwargs` with `enable_thinking` false.

Junie Local also reports on its `/status` page whether its model is loaded, loading or unloaded and whether a request is running or waiting. `FleetHealthMonitor` reads that page with every health check of such a machine and keeps only the state, the request counts, the graphics memory (while the model is loaded) and the context limit, never the free text the page also carries. A machine that is running a request counts as answering the forced health question without being asked another, which would only queue behind that work. When a plan run starts, `EngineWarmup` asks each Junie Local machine the plan's open steps will use, if its model is unloaded, the question that loads it, in the background, so the first step does not wait for the load. In conservative mode the hub is not warmed unless a step is pinned to it. A request that arrives while the engine is loading its model is waited for (up to three minutes) instead of failing: `JunieRetryPolicy` sends it again after the pause the gateway asks for in `Retry-After`, or after three seconds, for as long as the gateway answers 503 or 429. It tries a quick server error or a dropped connection once more after two seconds. A refused key, an unknown model and a cancelled request are never sent again. The forced health question waits the same way within its own two-minute limit.

The fleet ends a request with a note about the files and the latest checks, and that note changes every time. Strata and Junie Local keep what they have read only up to the last message, so `LastingPrefixHandler` adds `strata_prefix` with the number of messages before the note; without it they read the whole conversation again on every request. The model reads the same text either way.

A Strata machine gets the same treatment (`NodeApi.ReportsActivity`), from its own status page (`GET /v1/status`): `loaded`, `activity.in_flight`, `concurrency.serving`, `machine.gpu` and `cache_max_tokens`, each left out when it is missing. A model that is not loaded while a request is in flight is being loaded for it. Strata lists no model at all while its engine has stopped by itself, and starts it again on the next request, so an empty list is not reported as a missing model.

That state is shown in two places. The `engine` object of the health and fleet status routes carries it (see [http-api.md](http-api.md#health-and-status)), and the machines list in the web UI says in words whether the model is loaded, loading or answering, with the graphics memory and the context size when they are known. A step that waits out an infrastructure failure on such a machine says in its run-log line when the model is loading or the engine is answering other requests.

The `model timings` line of a plan round on such a machine is built by the fleet, because Junie Local reports token counts and no times. `EngineCallTimingChatClient` reads the prompt tokens, the answer tokens and how many prompt tokens the engine took from its cache, and measures two times itself: the wait for the first word and the whole call. The first is written as the time to read the prompt, so it includes any wait for the model to load and for other requests to finish, and the line has no separate model load time. A round whose model only calls tools has no words to wait for. The client library hands over a tool call when the answer has ended, so the first word and the whole call come out nearly the same. A reply that carries no token counts leaves no line. The cache clause (`N of them from the engine's cache`) shows whether the start of a prompt is read again on every call. Ollama's line is the same as before.

The routing question goes to the Ollama beside a hub that holds one model, so its answer says nothing about the engine the hub's model runs on. It does not mark that hub answered or failed in the health monitor, which is left to the hub's own health checks and plan calls.

An engine that holds one model needs the graphics card to itself, so an Ollama model must never hold it at the same time. `GraphicsCardGuard` (in `Machines/`) keeps them apart. It reads the Ollama beside the engine (`api/ps`, through `OllamaApi.ParseLoaded`), unloads every model with graphics memory (`keep_alive` 0), reads again, and refuses with a reason when one stays; a refused connection counts as clear, and so does an unreadable Ollama on another computer, unless a machine uses it and it accepts a connection. A clear answer is kept for three seconds. It stands in front of three things: the chat request (`GraphicsCardGuardHandler`, a delegating handler that `OllamaNodeClient` adds for those machines only), the forced health question that the plan-start warm-up asks (`FleetHealthMonitor`, before each ask), and **Start Junie Local** (`JunieLauncher`, through `EngineControlSeams`, which holds the card until the gateway answers). The routing question beside such an engine is asked with `num_gpu` 0 (`ContextSizeSettings.ProcessorOnly`), and `ProcessorOnlyChatClient` reads the Ollama afresh after each answer: a routing model found on the card is unloaded and not used again until the configuration is applied again, so the router falls back to the hub. The setup checks (`FleetSetup.Checks.cs`) warn about a model on the card and about a routing model whose weights file is missing (`OllamaModelFiles` reads the manifest and the blob files). The tests fake the Ollama (`FakeCardOllama`), so nothing in the suite can unload a real one.

The guard also works the other way round: a one-model engine (Strata, Junie Local, Magnitude) that the fleet uses, or that runs unlisted on the backend's computer, can be asked to give the card back. `OllamaCardGuardHandler` stands in front of every client that can make an Ollama load a model: the node clients (chat, vision and routing) and the named clients of the health question, the fit measurement and the model lab. When such an engine is on the same computer, it is asked to unload first (`GraphicsCardGuard.ForOllamaAsync`). Only an answer that says the model is gone, or a refused connection (it is not running), lets the request go; a busy engine is asked again for up to fifteen seconds, and anything else refuses the request with HTTP 409. An unload request and a model kept on the processor (`num_gpu` 0) pass without asking.

A model lab job holds the whole card for as long as it runs (`GraphicsCardGuard.LabJob.cs`). `ForLabJobAsync` asks every one-model engine on the computer to unload, clears the Ollama there, and gives a lease. Until the lease ends, every guarded request that would load a model on that computer is refused at once with HTTP 409, also on a computer without a one-model engine. A training job, the test run of a training engine update and a question to a trained model take such a lease. Only the question lets its own Ollama requests through (`CardLease.OwnRequests`). `LookForLabJobAsync` answers the ready check without unloading anything. After a backend restart the card stays blocked until the runner of an interrupted job has ended. The health monitor asks a held machine nothing and reports it as ready, with the reason `in use by the model lab`.

What the guard knows of open requests is known inside one process. A second fleet process on the same computer (another copy of the backend, or an old one that is still shutting down) is kept apart by `CardLockFile`: an open file, `agentfleet-graphics-card.lock` in `%ProgramData%` on Windows and in `/tmp` elsewhere, so that every copy finds the same one whichever user or folder it runs from. The system closes the file when a process ends, also after a crash. It is empty and is never deleted. An engine that is still starting outlives the backend that started it, so that is noted in a second file (see below).

- A process takes the lock before the check and keeps it until its last lease ends; a lab job keeps it for as long as it has the card. A request to an engine or a lab job has it alone. Requests to Ollama share it, so two copies that only use Ollama do not wait for each other. Addresses on other computers do not take it.
- While another process has it, the card counts as busy: the guard asks again for up to fifteen seconds, then refuses with the reason. There is no queue. A copy with requests that overlap without a break keeps the lock, and the other copy is refused until there is a gap. That is accepted, because one backend per computer is the normal case and a refused plan step asks again.
- Taking the lock anew means that another process may have loaded a model, so an earlier clear answer is not trusted then.
- A lease ends when the answer starts. After that the engine itself refuses to unload while it answers. Magnitude does not, so the lock is kept until its answer to the fleet has ended.
- A lock file that cannot be used at all (no access, no folder) is logged once as a warning, and requests go on: the checks of what the engines hold still stand, and a broken folder must not shut out every engine. The lock does not reach programs that are not the fleet, a backend in a container or a virtual machine with its own file system, or a version of the backend from before the lock.

The lock ends with the process, but **Start Junie Local** leaves a program running that loads its model a little later. So that a restarted backend does not give the card to another server in between, `CardReservationFile` keeps a small file beside the lock, `agentfleet-graphics-card.starting.json`. It holds the kind of engine, its port and the UTC time until which it counts, and nothing else (`GraphicsCardGuard.Reservation.cs`).

- `JunieLauncher` writes it before it runs the start program and removes it when the start is over: the gateway answers, the program could not be run, or the time for a late answer has passed. A backend that shuts down or crashes in between leaves it there.
- A backend that finds a file it did not write refuses the card to other engines, Ollama loads and lab jobs on this computer, as for a busy engine: it asks again for up to fifteen seconds. Requests to the engine itself pass. It asks the engine's port without a key, and the first answer of any kind ends the reservation; from then on the engine is asked to unload like any other.
- It counts for five and a half minutes at most: a minute for the start command, ninety seconds for the answer and three minutes for a late one. A time further ahead than that (the clock was changed) does not count, and neither does a file that cannot be read or makes no sense. A process also counts the time since it first saw the file, so setting the clock back does not make it longer.
- A file that cannot be written is logged as a warning and does not stop the start. An expired one may stay on disk; the next start replaces it.

Two one-model engines on one computer are kept apart in the same way (`GraphicsCardGuard.Engines.cs`). Before a request makes one of them load its model, every other one-model engine that a machine uses, or used until a save, on that computer is asked to unload. A busy one is asked again for up to fifteen seconds; anything but a clear yes refuses the request.

- Strata and Junie Local are asked over HTTP (`EngineUnloadRequest`). Junie Local loads its model by itself after a start, so when it says that no model is loaded its status is read too, and a loading one counts as busy.
- Magnitude has no unload request. When something listens at its address and the fleet has no request open to it, its own program stops the model (`MagnitudeControl`), on the backend's computer only. A Magnitude that runs on another computer cannot be asked, so a request to the engine beside it is refused.
- A refused connection means the engine is not running and holds nothing.
- An engine that runs on the backend's computer although no machine names it is asked in the same way, also before an Ollama request or a lab job (`GraphicsCardGuard.Installed.cs`). `InstalledEngines` finds a Magnitude (its program is installed and port 10100 is in use) and a Junie Local (the port its settings file names is in use). It is asked at every check, so it looks at the system's list of ports first.
- An engine that is alone on its computer costs no extra call. A computer and a port count as one engine, whichever of this computer's names the address has.

The guard then reads the card itself (`GraphicsCardGuard.Memory.cs`), because an engine's word says nothing about other programs. It does so for a server on the backend's computer only, and only when the server has a model to load:

- `CardMemoryReader` runs `nvidia-smi` for the used and total memory and keeps nothing. No NVIDIA card means no check. A card that cannot be read twice in a row refuses the request.
- The free memory must reach the machine's `freeGraphicsMemoryMiB`. Without that setting, what is in use must not be over a quarter of the card or 2048 MiB, whichever is more. Too little is read again for up to fifteen seconds and then refused.
- The check is skipped when the engine's own model is on the card: another request to it is on its way, its status says that the model is loaded or loading, or, for an engine that does not say, a request was let through within the time it keeps an idle model (an hour for Magnitude, ten minutes otherwise). When nothing of this is known and the card is too full, the engine is asked to unload once; what is still in use then is not its own.
- An Ollama is held to the same rule (`GraphicsCardGuard.OllamaMemory.cs`), less what its own models hold (`api/ps`). The check is skipped for a model on that list, and while a request that was let through is still having a model loaded. It runs with the lease in hand and outside the computer's gate, so requests for loaded models go on during a wait. One request at a time reads the card, those waiting behind it use its reading, and a computer without a card is not looked at again for ten minutes.

`GraphicsCardGuard.Switches.cs` logs each change of hands once, at Information: the server that asked, what was unloaded, the memory in use before and after, and the result. The same server asking again with the same outcome leaves no line, and the memory is read for the log only when the card changes hands. A refusal that unloaded nothing is logged by whoever asked.

The details of both:

- `FleetRouterBuilder` gives the guard the machines at startup and after each save. An engine that a save removed is remembered until it has said it holds nothing, and again when work that began before the save still sends it a request. A guard that was given no engine never contacts one, and looks for installed ones and reads the card only when it was given the means (`Installed`, `ReadMemory`), which is what the tests rely on.
- While a request to one server is on its way (until its answer starts), a request to another server on that computer waits, so the two checks cannot pass each other. Requests to the same server run side by side.
- Before a request to an engine the guard also clears any other Ollama that a machine uses on that computer, on whatever port. Such an Ollama on another computer that cannot be read refuses the request; one that no machine uses still counts as clear. Once such an unused Ollama has not answered within the time limit, later requests do not wait for it: it is looked at beside them, and checked before each request again from its first answer on. An Ollama on this computer is asked only when something listens on its port, because a refused connection there can take two seconds.
- A routine health check asks an Ollama beside a one-model engine no question, because the question would unload that engine.
- Two addresses are the same computer when both are this computer's own or when their host names are equal. Give all machines of one computer the same host name or IP address in the config: the guard does not look names up.

The rules the harness follows:

1. Context fitting happens once, per machine, in the node client (`ContextSizeChatClient`).
2. The tools a model is offered are decided in one place: the tool registry through `DynamicToolsChatClient`.
3. Tool-call policy lives in the function invoker (`FleetFunctionInvoker`).
4. Conversation history has one owner: the session store.
5. New hooks use the framework's extension points (middleware, the function-invocation hook, context providers for adding instructions, the session store).

### What stays our own code, and why

These parts are ours:

- The plan engine: durable steps, checks, the repair ladder, parks and deadlines.
- Plan-level approval.
- The SSH worker sandbox: it pins each worker's SHA256 host key, confines paths to the staged project, and filters what is staged.

The framework's harness offers no equivalent for any of these. The project's security requirements (see [security.md](security.md)) keep them in our code.

### Context policy

`FLEET_CONTEXT_FIT` selects the context-window policy. The default is `maf-collapse`: the framework's truncation plus tool-result collapsing. `maf-truncate` (truncation only) and `classic` (the fleet's own rules) are kept for comparison runs. Context is cut exactly once, per machine, in the node client. The background note at the end of a request is not counted as a turn: it stays last, and the newest tool call and its result stay whole before it. With `maf-collapse`, the sentence that replaces the older tool calls counts them per tool and names the five newest files of each. The values are listed in [configuration.md](configuration.md#environment-variables).

## Configuration as data

`FleetConfigStore` loads `fleet.config.json`, normalizes it (default tiers, one fallback, `/v1` on addresses), validates it, and persists changes. `Current` is a lock-free read. Writers take a lock.

| Setting | When it is read |
|---|---|
| Nodes, triage model, tools, MCP servers, sandbox, history | When saved from the Config panel or the API: the tool registry reloads and `ReloadableRouter` swaps in a new router. A hand edit of the file applies at start-up |
| Mode and plan mode | Per request |
| Run limits (`limits` block) | When a plan run starts |
| Turning off unused engines (`engines` block) | At a save that switches a machine to another engine or address |

Turning off the engines a switch left unused (see [`engines`](configuration.md#engines)):

- The save route (`ConfigEndpoints.Save.cs`) reads the machines in use before it swaps the router in, and hands them with the saved ones to `EngineTurnOff` (in `Machines/`). The save answers at once with a `running` report; the work goes on in the background.
- `EngineSwitch` decides, as a pure function of the machines before and after, which engines no machine uses any more: one server per computer and port, the Ollama beside a Magnitude, Junie Local or Strata machine always kept, and from an Ollama only the models no machine names there any more, never the routing model.
- `EngineControl` turns one engine off through the engine's own controls, behind an HTTP seam and a program seam that the tests fake: Ollama's `keep_alive` 0, Junie Local's unload request, Magnitude's own `models stop` command on this computer only, Strata's unload request on any computer. The graphics-card guard uses the same calls (`EngineUnloadRequest` for Junie Local and Strata, `MagnitudeControl` for Magnitude). It also starts one engine, Junie Local's gateway, on the same seams (`StartAsync`, `Describe` and `AnswersAsync`; `JunieLauncher` holds the rules). The program is found only in the install folder next to Junie Local's settings file, run with the fixed arguments `control` and `start`, and the start is checked by asking the gateway for its model list. Only `POST /api/machines/{name}/engine` calls it, from a button: nothing in the fleet starts an engine by itself. Once the program has been run, the start goes on to its end even when the page that asked for it is closed: it keeps the start gate and the graphics card until the gateway answers or the start has failed, and its outcome is logged. When the gateway has not answered after ninety seconds, the card is kept for up to three minutes more, because the model may still be loading. A backend that shuts down stops waiting at once and leaves the program running.
- `EngineTurnOff` skips every engine while a plan or a long lab job runs, and an engine the fleet has a request open to. `EngineRequests` (in `Common/`) counts those requests; every node client from `OllamaNodeClient` is wrapped in `EngineRequestCountingChatClient`, which counts a streamed answer until its stream ends. The look for an open request and the unload are one step in the graphics-card guard (`GraphicsCardGuard.TurnOffAsync`): a request that comes meanwhile waits until the engine has been turned off, and while a model lab job or another fleet process has the card nothing is turned off.
- Each outcome is logged, and the latest report is kept for `GET /api/fleet-config/engine-turn-off`, which the Config panel polls until it is done.

Context-fit measurement:

- `FitProbe` and `FitProbeService` do it. The service checks whether a measurement is allowed, runs and records it, and cancels it when plan work needs the machine.
- `ModelScorecards` summarizes recent plan work as counts.
- The context recommendation is based on measured speed. It can change only a node's context length. It does not rank models or measure coding skill.
- The weekly measurement runs as a hosted service. It starts with the backend and acts only inside the configured window.

One global handler catches an unhandled error in any endpoint (`Hosting/FleetExceptionHandler.cs`). The caller gets HTTP 500 with `{ "error": "..." }` and a generic message. The cause is written to the backend log.

## Plan mode

A diagram of how one step is run, checked and repaired (repair ladder, fresh conversation, final check, retries, parking) is in [diagrams/step-repair-flow.html](diagrams/step-repair-flow.html). Open it in a browser. An overview of a whole plan run is in [diagrams/plan-run-overview.html](diagrams/plan-run-overview.html). [planning.md](planning.md) describes the same behaviour for users.

![The repair flow of one step: rounds, the repair ladder, the final check and parking.](images/step-repair-flow.png)

*The step repair flow: it shows where a failing check sends the step next.*

The sections here:

1. [Main files](#main-files)
2. [How the phase is found and writes are stopped](#how-the-phase-is-found-and-writes-are-stopped)
3. [How the runner executes a plan](#how-the-runner-executes-a-plan)
4. [How a step is repaired](#how-a-step-is-repaired)
5. [Checks that are broken, not failing](#checks-that-are-broken-not-failing)
6. [Limits and safety nets](#limits-and-safety-nets)
7. [Other plan mode facts](#other-plan-mode-facts)

### Main files

| File | Folder | What it does |
|---|---|---|
| `PlanRecord.cs`, `PlanStep.cs` | `Planning/Domain/` | The plan and step models |
| `FleetPlanStore.cs` | `Planning/Storage/` | Saves a plan as `plans/<id>.json` plus a `.md` file |
| `PlanToolRegistration.cs`, `PlanProposer.cs` | `Planning/PlanTools/` | The tools `propose_plan` and `get_plan` |
| `PlanGate.cs`, `DiagramValidator.cs` | `Planning/Proposing/` | The plan gate and the diagram check |
| `PlanRunner.cs` | `Planning/Runner/` | The runner |

### How the phase is found and writes are stopped

**The phase is derived, not stored.** `PlanGate.Evaluate` finds a `[plan:<id>]` marker (`PlanMarker`) in the conversation. The plan tool result or the approval message puts it there. The gate combines it with the stored plan status. The phase is `Planning`, `Executing` or `Off` (plan mode is off). While a plan awaits approval, the phase is still `Planning`. Any client works without server-side conversation state.

**Three layers stop writes while planning:**

1. The tool list offered to the model is filtered.
2. `PlanGate.GuardCalls` rewrites a call to a disallowed tool into `blocked_by_plan_mode`.
3. The function-invocation layer checks again at execution time with the whole conversation.

The first layer alone leaked in testing, because the invocation layer runs any call by name.

### How the runner executes a plan

**Execution is code, not conversation.** `PlanRunner` takes approved plans from a queue, one plan at a time.

1. The plan is a graph (`PlanGraph`). `PlanStep.DependsOn` holds the edges. A saved plan with none is read as a straight chain, and the last step always depends on all the others.
2. `RunPlanAsync` runs the next step whose dependencies are done.
3. A step that cannot be finished is parked (`StepStatus.Parked`, `ParkStep` in `Parking/StepParking.cs`, event `step-parked`). Only its dependents wait.
4. The run ends partial when nothing can run (`EndWithStoppedSteps`, events `plan-needs-attention` and `plan-blocked`).
5. The run deadline, and a restart that is unsafe to repeat, still end the whole run.
6. `IPlanNotifier` gets one notice per transition. `WebhookPlanNotifier` (`PlanNotices.cs`) posts it to the optional private-network `notifyUrl`.

How steps run side by side:

- Steps run one at a time.
- `ParallelGroupRunner` can run the first model attempts of consecutive steps in one `parallelGroup` together. It does so only when their project-local file paths are disjoint and their distinct tiers have ready nodes.
- It never does so when worker workspaces are configured, because each step syncs back before the next one stages. So in a normal plan run, groups run in order.
- Each attempt includes bounded text context from the step's named project-local files. The prompt labels their contents as untrusted data.
- State lives in the plan file.

How a restart is handled:

- `InterruptedStepRecovery` compares an interrupted worker step's files with the baseline staged before the stop.
- A conflict blocks the step and keeps the workspace.
- Non-conflicting edits are checked as a round.
- An unchanged workspace is requeued when the step is safe to replay or made no changing call.
- Any other interrupted step that is not marked safe to replay blocks for review.

How requests are routed:

- Requests from the runner carry `fleet.runner.tier` in `ChatOptions.AdditionalProperties`. They pass through a separate execution-time tool policy (`PlanRunnerToolPolicy`).
- Conservative mode routes by the requested tier.
- Aggressive mode sends unpinned model calls to the hub. All file tools and checks still use a configured worker workspace.
- An explicitly pinned worker normally handles its own model call.
- Before model tools run, a worker staging transport failure may move to a ready same-tier workspace. A workspace conflict or sync failure blocks. The route journal records both machines.
- An attempt that the machine router ends on purpose before any model is called marks the result `NoModelCall`. A wait for a machine or a workspace is never marked. For a reason other than its worker workspace, the step is parked at once with cause `no-model-call` and no round is charged (`StepParking.ParkForNoModelCall`).

### How a step is repaired

When a step's check fails, its output goes back into the same model conversation (`IStepSession`, one round). The repair ladder is in `Planning/Repair/RepairLadder.cs`. The `RepairLadder.*.cs` partials hold its rung and round bookkeeping. The rungs are:

1. More rounds on the step's machine.
2. The same conversation on the hub model. This happens only if the saved plan recovery scope allows it and the hub mode is Aggressive (`PlanRunnerServices`).
3. A fresh conversation with a brief of what was tried.

In Conservative mode the hub is not on the ladder. When `StepParking` is about to park a step whose workers have used up their ladder and their automatic retries, it gives the hub one last try instead (`PlanRunnerServices.AllowsHubLastTry`). The try is a `step-retried` event with the class `HubLastTry`. `StepPass` reads it back from the run log, so a restart goes on with the same try and does not give a second one.

Plan step workers get a short prompt of their own (`StepWorkerInstructions.cs`), not the chat prompt.

What changes how fast a step climbs:

- A round that changed nothing, or repeated the same failures with no file changed, climbs at once.
- `EditLoopWatch` ends a round when the model keeps editing and rerunning the same failing tests. `RepeatedRunWatch` ends a round when it keeps running one command with no change.
- A round that leaves the step worse than its best round is undone from an in-memory checkpoint of the changed files (`PlanWorkSnapshots.RestoreToSnapshotAsync`).
- A step has a working-time limit.
- A loop guard stops a model turn that repeats one failing call (`ToolLoopGuard`).
- Climbing changes only the model route, never the workspace or the tier. The rung survives a restart through the run log.

After a round, the step is judged in this order:

1. `StepChecks` runs the check.
2. `StepCheckVerdict` applies the step's own rules (tests step, unverified pass, fail-first).
3. `StepAcceptance` applies the acceptance rules (untouched files, unlisted files, whole-project check, skeleton bodies, added parts that nothing uses, debugging output).
4. An independent review runs when the plan asks for one (`StepRunner.Review.cs`).
5. A step that ran out of rounds is parked by `ExhaustedStepParking`, with the reason.

### Checks that are broken, not failing

A check that is broken rather than failing is not a round.

1. `StepChecks.RunCheckWithRepairsAsync` (in `Verification/StepChecks.Repairs.cs`) runs the check inside the worker scope.
2. On a defect, it asks an auditor session for one replacement. A defect (`CheckDefects`) is: the check never exits, a shell parse error, a missing program or file, two identical timeouts, or a model's `report_blocker` backed by the output.
3. The auditor session is `IStepAgent.OpenSession(role)` with `PlanRunnerToolPolicy.CheckAuditRole`. It has read-only tools and `propose_check`, nothing else.
4. `CheckGuard` accepts or refuses the replacement.
5. An accepted replacement is stored (`PlanStep.OriginalVerify` keeps the saved check), logged as `check-healed` and run again in the same workspace.

Related parts:

- `EnvironmentDoctor` does the same for a project dependency the machine lacks, from a fixed list of project-local commands.
- Before a step starts, `CheckHealer.PreflightChecksAsync` heals a check that can never finish.
- The plan's `HealChecks` (`auto` or `ask`) decides whether a proposal is applied or parks the step.

### Limits and safety nets

- Every step has a bounded check.
- The last step must provide whole-project validation.
- A cross-process lease prevents duplicate runners.
- A run deadline bounds a run. The default is eight hours.
- The run limits (`Config/PlanLimits.cs`) come from three places, in this order: the config's `limits` block, then the `FLEET_PLAN_*` environment variables, then the defaults.
- The limits are read when a run starts and held for it by `RunLimits`. A machine's own `attemptMinutes` is read when each attempt starts.
- Every command a plan run starts for a step gets its own temp folder (`CommandTempFolders`).

### Other plan mode facts

- **Project export is explicit.** The web plan card can save an approved Markdown snapshot under `<project>/.agent-fleet/plans/<id>.md`. The checkbox is off by default. Chat and VS Code approvals do not export.
- **Why not let the model report progress?** It was tried. A small model wrote the files, never called the completion tool, and drifted into unrelated work. The completion decision moved into code.
- **Tool arguments are parsed leniently.** Models send list arguments as strings and whole arrays as JSON text. `propose_plan` takes raw `JsonElement`s and normalizes them. A raw `JsonElement` parameter needs a `[Description]`, or Ollama rejects the schema (`true` is not an object). Optional parameters need `= null`, or they are marked required.
- **Diagrams** are validated by a child Node process (Mermaid plus a jsdom shim). The web app exposes it at `/api/validate-diagram`. The backend fails open if the web app is unreachable. `DiagramSanitizer` quotes labels with parentheses, the commonest error of small models. The ordinary chat Markdown renderer uses Streamdown's Mermaid fence renderer with Mermaid's strict security level. The read-only `validate_diagram` tool exposes the same parser and sanitizer outside plan creation.
- **Morning plan notice.** The chat page polls the persisted plan summaries. It shows an in-app notice for done or blocked plans updated in the last 36 hours. Dismissals are stored in browser `localStorage`, keyed by plan, status and update time. Closing the app does not lose an unread result, and an intentional retry can notify again.
- **Evidence labels.** When a step is done, its own check passed. The plan card labels that evidence. It shows a second-opinion label only when an independent review also agrees. The plan label reflects its weakest completed step.

## Durable context

Everything a conversation does is appended to one SQLite journal (`FleetContextStore`, WAL mode). Each model call gets a small projection of it. [context.md](context.md) is the user-facing description.

| Topic | How it works |
|---|---|
| **Identity** | The AG-UI `threadId` is the context id when it is a hyphenated GUID. `FleetContextMiddleware` reads it without consuming the body and puts it in an `AsyncLocal`, `FleetRequestContext`. Any other thread id is not journaled. A client that joins a conversation with a message list of its own (the VS Code model picker linked with "Continue a fleet chat") sends `forwardedProps.fleetTranscript: "journal"`. Its messages are journaled without replacing the visible transcript, and the assembled block then includes the conversation's latest turns |
| **Writing** | `FleetContextJournal` records routes and assistant output (from `FleetRoutingChatClient`), executed tool calls and results (from `FleetFunctionInvoker`), and pinned decisions. The middleware upserts the run's transcript (idempotent by message id and content hash). Every method is best effort and never throws |
| **Reading** | `ContextAssembler.AssembleSplit` builds two parts with their own size budgets. See below |
| **Plans** | `PlanContextRecorder` gives a plan a context (the chat's, if proposed there), a task per step, verification events, hashed artifacts for each step's files, drift detection (`RecordArtifactDivergences`), a `HandoffEnvelope` at each step boundary, and checkpoints. The runner sets the step's identity around each model attempt, so everything the model does lands under that step's task. `PlanStepCompletion.TryCompleteStepAsync` refuses a step whose declared new files do not exist |
| **Sessions** | Sessions are the chats of the journal (`/api/sessions*`). Old JSON sessions are imported once per file |
| **Retention** | `ContextRetention` trims each context to its newest delivered blocks. When `history.deleteAfterDays` is set, it deletes contexts idle that long, except those an unfinished plan uses (`FleetPlanStore.UnfinishedContextIds`). `ContextRetentionService` runs it every six hours. Connections use `secure_delete`. Every delete checkpoints and truncates the WAL, so deleted text does not stay in the files. A manual cleanup also runs `VACUUM` |
| **Per-machine response styles** | `caveman` and `ponytail` values are read from each node's config and added to that node's model instructions. They are prompt modes (brevity and minimal coding changes), not skill installs. The request style is carried through fallback, so a change of machine does not silently change the requested style |
| **Live plan feed** | See below |

The two parts that reading builds:

1. The stable part (pinned facts, handoff, summary) leads the prompt. `FleetRoutingChatClient` inserts it after the leading system messages (`ContextInjection.Apply`). It stays the same between calls, so the model server can reuse its work.
2. The background note (artifact status against the disk, recent failures) goes at the end as a user-role message (`ContextInjection.ApplyTail`). It is marked as data and wrapped in marker lines.

The journal records what it inserted. `ContextCompactor` writes rule-based, versioned summaries without deleting anything.

The live plan feed:

- The web UI's `/api/live` routes project recent plan-run and context events into a small polling feed.
- The page shows planning reads, step and retry state, requested tier and answering machine, tool activity, and verification output.
- A saved machine choice applies to the next eligible attempt without changing the requested tier. Running, dependency-waiting and in-flight parallel steps cannot be moved.
- The machine and step rail and the event journal collapse independently. Their summaries keep busy and failed step counts and live event alerts visible.
- It identifies the machine and tier. It does not identify the exact Ollama model alias for each visual agent card.

## Security-relevant code

| File | What it does for security |
|---|---|
| `Api/RequestGuard.cs` | Rejects requests to unknown host names and browser requests from other origins |
| `Tools/HubFileStorage.cs`, `Tools/HubShellTools.cs` | No path or command restrictions, by design (see [security.md](security.md)) |
| `Tools/DockerSandboxExecutor.cs` | The one place with a real boundary |
| `Workspace/FileTools.cs` (shared) | Never follows a link and never shows a secret or private file when it walks a folder (`find_files`, `search_files`, `project_overview`). `move_file` and `delete_file` refuse the project folder itself |
| `Workspace/WorkerFileStorage.cs` | On a worker, refuses any path outside the project or through a link |
| `Tools/CommandTempFolders.cs` | See below |

`CommandTempFolders` rules:

- Each command the fleet starts on the hub for a model gets its own `TEMP`, `TMP` and `TMPDIR` folder. The folder is removed when the command ends.
- Folders left behind are swept after a day, except those whose owning backend process still runs.
- A base temp folder that is a link is neither used nor swept.
- On Linux and macOS the base temp folder is kept private to its user.

Nothing here reads or stores credentials. MCP secrets come from environment variables through `${env:NAME}`.

## Opening the backend in Visual Studio

1. Open `AgentFleet.slnx` at the top of the repository. It holds the backend and its tests. Visual Studio 2026 and recent Visual Studio 2022 releases open it.
2. Start the backend.

You should see: the backend listens on `http://localhost:5000`. It keeps its settings and data beside the built program, apart from an installed fleet.

To use the same port and folders as `npm run dev`, set the variables listed in `agent-fleet/scripts/run-agent.bat` in the debug profile.

The web UI (`agent-fleet/`) and the VS Code extension (`vscode-fleet/`) are Node projects. They are not part of the solution.

## Tests

| Part | Folder | Command |
|---|---|---|
| Backend | `agent-fleet/agent.Tests/` | `dotnet test` |
| Web UI (Playwright) | `agent-fleet/e2e/` | `npm run test:e2e`, run from `agent-fleet/` |
| VS Code extension | `vscode-fleet/test/` | `npm test`, run from `vscode-fleet/` |

```powershell
cd agent-fleet\agent.Tests
dotnet test
```

What they cover:

- The backend tests cover the file tools, config loading and validation, routing prompt and route parsing, tool-call rescue, MCP helpers, the plan store, gate, tools, runner and prompts, the request guard, the sandbox options and the folder dependency rules.
- The web UI tests run against a loopback test server with mocked Fleet APIs. They do not need Ollama. They use the Chromium that Playwright downloads. Set `E2E_CHANNEL=chrome` to use the Chrome that is installed instead. `E2E_PORT` moves the test server from port 3101.
- Real-model behavior (routing quality, plan quality) is not unit-testable. It is evaluated with local model runs and recorded in the plan documentation.

## Building blocks worth knowing

- **AG-UI** ([ag-ui-protocol](https://github.com/ag-ui-protocol/ag-ui)) is the streaming protocol between the UI and the agent. CopilotKit is the React side.
  - `AGUI.Server` is pinned to 0.0.6 or later. Version 0.0.5, which the hosting preview pulls in, hid every server tool call of a run once the chat had used a browser-side tool.
  - The web UI uses CopilotKit's `useRenderTool` (tool cards, with `useDefaultRenderTool` for MCP and command tools), `useFrontendTool`, `useAgentContext`, `useConfigureSuggestions` and the assistant message's thumbs callbacks.
- **Microsoft Agent Framework** provides `HarnessAgent` and the AG-UI hosting package.
- **`Microsoft.Extensions.AI`** provides `IChatClient`, `FunctionInvokingChatClient` and `AIFunctionFactory`. Most of the routing and guarding logic is `DelegatingChatClient` layers around it.
- **ModelContextProtocol** (the official C# SDK) is the MCP client.

Next: [Planning](planning.md), [Security](security.md)
