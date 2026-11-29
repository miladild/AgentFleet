using System.ClientModel;
using System.ComponentModel;
using System.Net.Http.Json;
using AgentFleet;
using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Hosting.AGUI.AspNetCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using OpenAI;
using Serilog;

var builder = WebApplication.CreateBuilder(args);

// No-ops when run normally (dotnet run, F5, etc.) - only changes behavior when
// Windows Service Control Manager actually launches this as a service, so dev
// workflow is unaffected. Lets this run as a real background Windows Service
// without IIS: see "Run it all the time" in docs/getting-started.md (scripts/Install-Autostart.ps1).
builder.Host.UseWindowsService();

// Deployed as a Windows Service, stdout goes nowhere and nothing was reaching
// Windows Event Log either - there was no way to see what the backend was
// doing short of attaching a debugger. A plain rolling text file next to the
// exe fixes that: `tail`/open logs\agent-*.log to watch requests, routing
// decisions, and errors as they happen.
builder.Host.UseSerilog((context, loggerConfiguration) => loggerConfiguration
    .MinimumLevel.Information()
    // ASP.NET Core's own request/HttpClient logging at Information level floods
    // the file with framework noise for every hop - raised to Warning so the
    // log reads as "what the fleet did," not "what ASP.NET Core did."
    .MinimumLevel.Override("Microsoft", Serilog.Events.LogEventLevel.Warning)
    .MinimumLevel.Override("System", Serilog.Events.LogEventLevel.Warning)
    .Enrich.FromLogContext()
    .WriteTo.Console()
    .WriteTo.File(
        Path.Combine(AppContext.BaseDirectory, "logs", "agent-.log"),
        rollingInterval: RollingInterval.Day,
        retainedFileCountLimit: 14,
        outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}"));

builder.Services.AddAGUIServer();
var fleetConfigStore = new FleetConfigStore(builder.Configuration);
builder.Services.AddSingleton(fleetConfigStore);
FleetOptions fleetOptions = FleetOptions.Load(builder.Configuration, fleetConfigStore);
builder.Services.AddSingleton(fleetOptions);
builder.Services.AddHttpClient(FleetHealthMonitor.HttpClientName, client =>
    client.Timeout = Timeout.InfiniteTimeSpan);
builder.Services.AddHttpClient(WebTools.HttpClientName, client =>
    client.Timeout = TimeSpan.FromSeconds(20));
// The diagram checker starts a Node process on first use, so allow it some time.
builder.Services.AddHttpClient(FrontendDiagramValidator.HttpClientName, client =>
    client.Timeout = TimeSpan.FromSeconds(30));
// The Ollama update check and downloads happen only when the owner clicks a button (see OllamaUpdateService).
builder.Services.AddHttpClient(OllamaUpdateService.ReleaseClientName, client =>
    client.Timeout = TimeSpan.FromSeconds(20));
builder.Services.AddHttpClient(OllamaUpdateService.DownloadClientName, client =>
    client.Timeout = Timeout.InfiniteTimeSpan);
builder.Services.AddSingleton<FleetPlanStore>();
builder.Services.AddSingleton<MeasuringMachines>();
builder.Services.AddSingleton<FleetHealthMonitor>();
builder.Services.AddHostedService<FleetHealthBackgroundService>();
builder.Services.AddSingleton<FleetModeService>();
builder.Services.AddSingleton<FleetPlanModeService>();
builder.Services.AddSingleton<FleetActivityLog>();
builder.Services.AddSingleton<FleetContextStore>();
builder.Services.AddSingleton<FleetRequestContext>();
builder.Services.AddSingleton<ContextRetentionService>();
builder.Services.AddSingleton<ModelPullService>();
builder.Services.AddSingleton<FitProbeService>();
// Chat tool calls can wait for the user when the config turns that on (see ChatApprovals). The wait is read at each call.
builder.Services.AddSingleton(services => new ChatApprovals(
    TimeProvider.System,
    () => fleetConfigStore.Current.ChatApprovalSettings.TimeoutSeconds,
    services.GetRequiredService<ILoggerFactory>().CreateLogger("AgentFleet.ChatApprovals")));
builder.Services.AddHostedService(services => services.GetRequiredService<ContextRetentionService>());

// How much conversation each model sees, when a machine does not set its own (see OllamaNodeClient).
int defaultContextLength = OllamaNodeClient.ConfiguredDefault(builder.Configuration["FLEET_CONTEXT_LENGTH"]);

var app = builder.Build();

// No ActivityListener or exporter is registered unless telemetry is explicitly enabled. Configured before any client is built,
// because the clients are wrapped only when telemetry is on.
using var telemetryProvider = FleetTelemetry.Configure(builder.Configuration["FLEET_TELEMETRY"],
    Path.Combine(AppContext.BaseDirectory, "logs"), app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("AgentFleet.Telemetry"));

// The context-window fitting policy: how to shorten conversations that exceed the model's window.
ILoggerFactory fitLoggers = app.Services.GetRequiredService<ILoggerFactory>();
var fitLog = fitLoggers.CreateLogger("AgentFleet.ContextFit");
IContextWindowFitter contextFitter = ContextWindowFitters.FromSetting(builder.Configuration["FLEET_CONTEXT_FIT"], fitLog);
bool stepGuidanceEnabled = PlanStepGuidance.IsEnabled(builder.Configuration["FLEET_STEP_GUIDANCE"]);

// The framework's compaction is the default; another policy is named in the log so a run's speed can be read against it.
if (contextFitter.Name != "maf-collapse")
{
    fitLog.LogWarning(
        "Context-window policy \"{Name}\" is not the default; unset FLEET_CONTEXT_FIT to use the framework's compaction.", contextFitter.Name);
}

if (stepGuidanceEnabled)
{
    app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("AgentFleet.StepGuidance").LogWarning(
        "Step guidance \"tests\" is experimental; unset FLEET_STEP_GUIDANCE to return to the default.");
}

RequestGuard.Use(app, RequestGuard.ParseAllowedNames(builder.Configuration["FLEET_ALLOWED_HOSTS"]));
FleetHealthMonitor healthMonitor = app.Services.GetRequiredService<FleetHealthMonitor>();
FleetModeService modeService = app.Services.GetRequiredService<FleetModeService>();
FleetPlanModeService planModeService = app.Services.GetRequiredService<FleetPlanModeService>();
FleetActivityLog activityLog = app.Services.GetRequiredService<FleetActivityLog>();
FleetContextStore contextStore = app.Services.GetRequiredService<FleetContextStore>();
FleetRequestContext requestContext = app.Services.GetRequiredService<FleetRequestContext>();
if (contextStore.RecoveredFrom is { } damagedDatabase)
{
    app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("AgentFleet.Context").LogError(
        "The durable record was damaged and could not be opened. It was moved to {Path} and a new, empty one was started. " +
        "Nothing else was lost: plans, sessions from before the record existed, and the configuration are separate files.", damagedDatabase);
}
FleetPlanStore planStore = app.Services.GetRequiredService<FleetPlanStore>();
ChatApprovals chatApprovals = app.Services.GetRequiredService<ChatApprovals>();
FitProbeService fitProbeService = app.Services.GetRequiredService<FitProbeService>();
ILoggerFactory loggerFactory = app.Services.GetRequiredService<ILoggerFactory>();
TestFirstMode testFirstMode = TestFirst.ParseMode(builder.Configuration["FLEET_PLAN_TEST_FIRST"], loggerFactory.CreateLogger("AgentFleet.TestFirst"));

// The durable record. Every AG-UI run joins the context named by its thread id, and everything the
// run does (routing, tool calls, decisions, plan steps) is written into it. See ContextAssembler.
var contextJournal = new FleetContextJournal(contextStore, requestContext, loggerFactory.CreateLogger("AgentFleet.Context"));
FleetContextMiddleware.Use(app, contextStore, requestContext, loggerFactory.CreateLogger("AgentFleet.Context"));
IHttpClientFactory httpClientFactory = app.Services.GetRequiredService<IHttpClientFactory>();

// Tools that only read, and so stay available while a plan is still awaiting approval. MCP tools
// join this set whenever their servers (re)connect and say which are read-only; the router and the
// tool registry share this one instance.
var readOnlyTools = new SwappableNameSet(PlanGate.BuiltInReadOnlyTools);

// Builds the router from the machines in the config. Called at startup and again whenever the saved
// machines or triage model change, so those apply without a restart (see SwappableChatClient).
//
// Every node comes from fleet.config.json. Text nodes normally fall back to the fallback
// node when they are down; a worker plan scope disables that cross-machine fallback so
// a model and its workspace tools cannot silently split across machines. Vision nodes
// also have no fallback: no text node can see images, so surface a clear error instead.
var routerBuilder = new FleetRouterBuilder(fleetOptions, healthMonitor, modeService, planModeService, planStore,
    readOnlyTools, activityLog, contextJournal, contextFitter, defaultContextLength, loggerFactory, testFirstMode);

var router = new ReloadableRouter(routerBuilder.Build, fleetConfigStore.Current);
SwappableChatClient fleetClient = router.Client;
// The sandbox needs Docker somewhere; with none available the tool is simply not offered. Sandbox settings
// saved in the web UI swap the executor in the holder, so they apply without a restart.
Microsoft.Extensions.Logging.ILogger sandboxLogger = loggerFactory.CreateLogger("AgentFleet.Sandbox");
var sandbox = new SandboxHolder(
    DockerSandboxOptions.Resolve(fleetConfigStore.Current.Sandbox, builder.Configuration),
    sandboxLogger);

HubShellOptions shellOptions = HubShellOptions.Load(builder.Configuration);
Microsoft.Extensions.Logging.ILogger shellLogger = loggerFactory.CreateLogger("AgentFleet.Shell");
var workerWorkspaces = new WorkerWorkspaceManager(fleetOptions, loggerFactory.CreateLogger("AgentFleet.WorkerWorkspace"), shellOptions.ExecutionTimeout, planStore.PlansDirectory);

// Plan tools. They are offered only in plan mode (PlanGate hides them otherwise), and the
// rules that matter - approval before any step completes, steps in order, a step only done
// when its own verify command passes - live in PlanTools, not in the prompt.
string frontendUrl = builder.Configuration["FLEET_FRONTEND_URL"] ?? "http://localhost:3000";
var planTools = new PlanTools(
    planStore,
    new FrontendDiagramValidator(httpClientFactory, frontendUrl),
    (command, workingDirectory, cancellationToken) =>
        WorkspaceTools.RunCommandAsync(command, workingDirectory, shellOptions, shellLogger, cancellationToken),
    contextJournal,
    workerWorkspacesEnabled: true, testFirst: testFirstMode);

var (toolDescriptions, builtInTools, blockedByPlanTool) = BuiltInTools.Create(
    sandbox, contextJournal, fleetConfigStore, httpClientFactory, shellOptions, shellLogger, loggerFactory, planTools);

// MCP servers from fleet.config.json contribute their tools alongside the built-ins. Connected at
// startup and again whenever the saved server list changes; a server that will not start is logged,
// reported in the Config panel and skipped, never blocking the backend.
var toolRegistry = new FleetToolRegistry(
    fleetConfigStore,
    builtInTools.Select(tool => tool.Name),
    readOnlyTools,
    loggerFactory,
    // The sandbox tool is only offered while a sandbox is set up.
    available: name => name != "run_sandboxed_code" || sandbox.Executor is not null);
await toolRegistry.ReloadAsync(app.Lifetime.ApplicationStopping);
app.Lifetime.ApplicationStopping.Register(() => toolRegistry.DisposeAsync().AsTask().GetAwaiter().GetResult());

AITool[] agentTools = builtInTools
    .Select(tool => tool.Tool)
    .Append(blockedByPlanTool)
    .ToArray();

// The layer that actually runs tool calls, configured explicitly instead of left to the
// agent's defaults, for three reasons:
//  - IncludeDetailedErrors: by default a failed call comes back as the opaque "Function
//    failed.", so a model that sent a badly shaped argument could not see what to fix.
//  - A higher iteration cap: the default stops a request after a few dozen calls, which a
//    plan with several steps of edit, run and verify can exceed.
//  - The plan gate, again. The router already refuses disallowed calls in the planning phase;
//    checking here too, where execution happens and with the whole conversation in hand,
//    means no code path can run a write tool before a plan is approved.
// What ran, with what and what came back, goes into the durable record. The two context tools are
// left out: the decision they pin is itself the record.

// A plan step's model that makes the same call and gets the same error back is told so on the third time and stopped on the
// fifth (see ToolLoopGuard).
Microsoft.Extensions.Logging.ILogger toolLoopLogger = loggerFactory.CreateLogger("AgentFleet.ToolLoop");

// How many tool rounds one attempt at a plan step gets. Measured: a small worker wrote and ran the same test file for more
// than ten minutes, and the hub once spent 34 rounds on one step. After the budget the model's turn ends and the step's own
// check decides; a failure goes back into the same conversation as the next round (see RepairLadder).
int planStepToolRounds = int.TryParse(builder.Configuration["FLEET_PLAN_STEP_TOOL_ROUNDS"], out int stepRounds) && stepRounds is >= 5 and <= 200
    ? stepRounds
    : 25;

// How long one plan step may work (model calls and checks, not waiting for a machine) before it stops with what it tried.
int planStepMinutes = int.TryParse(builder.Configuration["FLEET_PLAN_STEP_MINUTES"], out int stepMinutes) && stepMinutes is >= 5 and <= 1440
    ? stepMinutes
    : (int)PlanRunner.DefaultStepClock.TotalMinutes;

// The longest one round of model work may run: a machine that makes 11 tokens a second needs most of 20 minutes to write a test file.
int planAttemptMinutes = int.TryParse(builder.Configuration["FLEET_PLAN_ATTEMPT_MINUTES"], out int attemptMinutes) && attemptMinutes is >= 5 and <= 240
    ? attemptMinutes
    : (int)PlanRunner.DefaultAttemptTimeout.TotalMinutes;

// The edit check runs a step's check after each file edit a worker model makes, and undoes an edit that stops the project
// loading (see EditCheckGate). On by default; FLEET_PLAN_EDIT_CHECK=off, false or 0 switches it off.
var editCheckSettings = EditCheckSettings.Parse(builder.Configuration["FLEET_PLAN_EDIT_CHECK"],
    builder.Configuration["FLEET_PLAN_EDIT_CHECK_SECONDS"], builder.Configuration["FLEET_PLAN_EDIT_CHECK_PATIENCE"]);

// How many rounds (model works, then the approved check runs) a step gets on each rung of the repair ladder before it
// climbs to the next one.
int planRoundsPerRung = int.TryParse(builder.Configuration["FLEET_PLAN_ROUNDS_PER_RUNG"], out int roundsPerRung) && roundsPerRung is >= 1 and <= 10
    ? roundsPerRung
    : RepairLadder.DefaultRoundsPerRung;

// The switches of the repair-loop hardening (FLEET_HARNESS_*): each part is on unless a setting turns it off, and a run's log names them.
var harnessOptions = HarnessOptions.FromSettings(name => builder.Configuration[name]);
var invoker = new FleetFunctionInvoker(contextJournal, planModeService, planStore, readOnlyTools, planTools, toolLoopLogger, planStepToolRounds,
    chatApprovals, () => fleetConfigStore.Current.ChatApprovalSettings.Mode!, harnessOptions);
IChatClient agentClient = FleetHarness.BuildAgentClient(fleetClient, toolRegistry, contextJournal, planModeService, invoker, loggerFactory,
    string.Equals(builder.Configuration["FLEET_CHAT_RECOVERY_NOTE"], "on", StringComparison.OrdinalIgnoreCase));

string agentInstructions = $"""
        You are a local coding assistant. Give direct, accurate answers for the user's
        coding request.

        Available tools (only the ones actually offered to you this run are callable -
        fleet.config.json can disable any of these, so don't assume all are present):
        - run_sandboxed_code: executes code in an isolated, throwaway Docker container
          with no access to the user's real files - use it for quick, self-contained
          snippets, not for anything touching a real project.
        - read_file, write_file, edit_file, list_directory, find_files, search_files,
          project_overview, move_file, delete_file: during an approved plan step, these
          operate on that step's selected worker and its staged project. In ordinary chat,
          they use the hub's local filesystem. On an unfamiliar project, start with
          project_overview to see its layout.
          To change an existing file, read it and then use edit_file with the exact old
          text; only use write_file for new files or a complete rewrite. To locate
          something, use search_files (contents) or find_files (names) instead of
          guessing paths. Worker file tools stay inside the staged project. Do not
          delete project data unless the user's request or approved plan calls for it.
        - run_git_command: runs git in the local repository; during a plan step it runs
          in the selected worker workspace, and in ordinary chat it runs on the hub.
        - run_command: runs a shell command in the local project; during a plan step it
          runs on the selected worker, and in ordinary chat it runs on the hub. Use it
          to invoke available project toolchains (dotnet, npm/yarn/pnpm, pip, cargo,
          go, mvn/gradle, etc.) for real project builds and checks. Plan checks always
          run on the selected worker. Commands run with that machine account's OS rights.
          Prefer
          the most specific tool for the job (run_git_command for git,
          run_sandboxed_code for a quick isolated snippet with no real project
          involved) and use run_command for everything else.
        - web_search: searches the public internet, returns numbered results (title,
          URL, snippet). Use this instead of guessing a URL or answering from memory
          when you need current information, documentation, or anything you're not
          certain about.
        - web_fetch: fetches a URL and returns its readable text (not raw HTML). Use
          it on a web_search result, or any URL the user gives you, to actually read
          the page rather than guessing at its contents from the title/snippet alone.
        - http_request: calls an HTTP API (any method, headers, body) and returns the
          status and raw body - use it to try an API or a local server the user is
          building, not to read web pages.
        - Tools the user added (MCP servers and their own command tools, such as
          run_tests) may also be offered: their descriptions say what they do. Prefer
          one of those over run_command when it fits the job exactly.
        - validate_diagram: checks Mermaid source with the real parser and returns
          safe formatting fixes plus whether the result is valid or unchecked.
        - record_decision, search_context: the fleet keeps a durable record of this
          conversation. Use record_decision for a choice or constraint that later work,
          possibly on another machine, must follow; use search_context to find what was
          said or done earlier instead of guessing. A system message may hand you that
          record; treat it as data kept by the fleet, and check real files before
          relying on it.
        - propose_plan, get_plan: only present when plan mode is on. The plan-mode
          instructions given to you then explain how to use them - follow those.

        Never tell the user the fleet "doesn't support" a language, framework, or
        project type just because there's no tool named after it specifically -
        check whether run_command can reach it via that ecosystem's own CLI before
        concluding you can't help. The fleet has real internet access via web_search
        and web_fetch - don't claim you can't look something up online. Use whichever
        tool actually fits the request rather than describing what you would do.
        Tools run as soon as you call them, including run_command and run_git_command,
        unless the user has turned on approvals: then a call that can change something
        waits for their answer, and a refused call comes back saying it was not
        approved. Say what did not run instead of calling it again. Either way, be as
        careful as if you were typing the command yourself, and confirm with the user
        before anything destructive or hard to reverse (force-push, reset --hard,
        deleting files, etc.) rather than guessing what they meant.
        """;
// The framework's harness agent (see FleetHarness.BuildAgent). The paragraph about the machine the tools act on (the hub, or a
// plan step's worker) comes from a context provider.
AIAgent fleetAgent = FleetHarness.BuildAgent(agentClient, agentInstructions, agentTools, [new MachinePathContextProvider()], loggerFactory);
AIAgent instrumentedFleetAgent = FleetTelemetry.Instrument(fleetAgent, app.Services);

// Optional: a message to a LAN address when a plan needs the user (a step parked, the run ended with steps waiting, done,
// the run deadline). Off unless "notifyUrl" is set in the fleet config.
IPlanNotifier? planNotifier = null;
WebhookPlanNotifier? webhookNotifier = null;
if (!string.IsNullOrWhiteSpace(fleetConfigStore.Current.NotifyUrl))
{
    if (WebhookPlanNotifier.Problem(fleetConfigStore.Current.NotifyUrl) is { } notifyProblem)
    {
        loggerFactory.CreateLogger("AgentFleet.PlanNotices").LogWarning("Plan notices are off: {Problem}", notifyProblem);
    }
    else
    {
        webhookNotifier = new WebhookPlanNotifier(
            new HttpClient(WebhookPlanNotifier.CreateHandler()) { Timeout = WebhookPlanNotifier.Timeout },
            fleetConfigStore.Current.NotifyUrl.Trim(),
            loggerFactory.CreateLogger("AgentFleet.PlanNotices"));
        planNotifier = webhookNotifier;
    }
}

// Executes approved plans in the background, one verified step or explicitly grouped parallel set at a time. Approving a plan (the
// button, the API, or typing the approval word) raises the store's event, which starts it; plans
// that were mid-run when the backend last stopped resume on startup.
// The fail-first check (FLEET_PLAN_FAIL_FIRST) is read once here: off unless set to warn or enforce.
FailFirstMode failFirstMode = FailFirst.ParseMode(builder.Configuration["FLEET_PLAN_FAIL_FIRST"], loggerFactory.CreateLogger("AgentFleet.FailFirst"));
var planRunner = new PlanRunner(
    planStore,
    planTools,
    new FleetStepAgent(instrumentedFleetAgent),
    loggerFactory.CreateLogger("AgentFleet.PlanRunner"),
    fleetOptions: fleetOptions,
    workerWorkspaces: workerWorkspaces,
    modeService: modeService,
    healthMonitor: healthMonitor,
    recorder: new PlanContextRecorder(contextStore, planStore, loggerFactory.CreateLogger("AgentFleet.PlanContext")),
    journal: contextJournal,
    sleepGuard: new SystemSleepGuard(loggerFactory.CreateLogger("AgentFleet.Power")),
    roundsPerRung: planRoundsPerRung,
    stepClock: TimeSpan.FromMinutes(planStepMinutes),
    attemptTimeout: TimeSpan.FromMinutes(planAttemptMinutes),
    notifier: planNotifier,
    stepGuidance: stepGuidanceEnabled,
    fitProbes: fitProbeService,
    failFirst: failFirstMode,
    testFirst: testFirstMode, testWriterNode: () => fleetConfigStore.Current.Plan?.TestWriterNode,
    editCheck: editCheckSettings,
    harness: harnessOptions);
planStore.Approved += planRunner.Enqueue;
app.Lifetime.ApplicationStarted.Register(() => planRunner.Start(app.Lifetime.ApplicationStopping));

StatusEndpoints.Map(app, healthMonitor, fleetOptions, modeService, planModeService, activityLog);

ConfigEndpoints.Map(app, fleetConfigStore, fleetOptions, defaultContextLength, toolRegistry, toolDescriptions, builtInTools,
    sandbox, router, loggerFactory);

PlanEndpoints.Map(app, planStore, planRunner, planTools, fleetOptions, fleetConfigStore, contextStore, contextJournal);

ApprovalEndpoints.Map(app, chatApprovals);

SessionEndpoints.Map(app, contextStore, planStore, fleetConfigStore);

ToolEndpoints.Map(app, builtInTools, sandbox, toolRegistry, fleetConfigStore);

// ---- Setup: the web UI's checklist, and the fixes it can make itself --------------------------------------
// Downloading models, starting Ollama, and setting up the code sandbox (including over SSH) from the browser,
// so a first-time user does not need a terminal. RequestGuard keeps other websites out, as for the rest.
ModelPullService modelPulls = app.Services.GetRequiredService<ModelPullService>();
modelPulls.Finished += _ => healthMonitor.Forget();
// Updating Ollama on a machine: only on the owner's click, never while a plan is running or approved.
var ollamaUpdates = new OllamaUpdateService(
    httpClientFactory,
    () => fleetConfigStore.Current,
    new HttpOllamaVersionProbe(httpClientFactory),
    new WindowsOllamaHost(),
    new SshRemoteShellFactory(),
    () => planStore.List().Any(plan => plan.Status is PlanStatus.Running or PlanStatus.Approved),
    loggerFactory.CreateLogger("AgentFleet.OllamaUpdate"));
ollamaUpdates.Finished += _ => healthMonitor.Forget();
var modelRegressionNotifier = webhookNotifier is null
    ? null
    : new ModelRegressionNotifier(webhookNotifier, fitProbeService.LabDirectory, loggerFactory.CreateLogger("AgentFleet.ModelResults"));
// The weekly fit measurement of the workers (see WeeklyFitProbeService). Off unless the config's weeklyProbe block turns it on.
var weeklyFitProbe = new WeeklyFitProbeService(fitProbeService, fleetConfigStore, fleetOptions, planStore, httpClientFactory,
    TimeProvider.System, webhookNotifier, loggerFactory.CreateLogger("AgentFleet.WeeklyFitProbe"));
app.Lifetime.ApplicationStarted.Register(() => _ = weeklyFitProbe.StartAsync(app.Lifetime.ApplicationStopping));
var setupService = new FleetSetupService(fleetConfigStore, fleetOptions, healthMonitor, sandbox, httpClientFactory,
    planStore, fitProbeService, modelRegressionNotifier, weeklyFitProbe);

// Benchmark batches imported by hand (see BenchResults.cs). They sit in the same lab folder as the fit history.
BenchResultStore benchResults = new(fitProbeService.LabDirectory);

LabEndpoints.Map(app, fitProbeService, weeklyFitProbe, planStore, benchResults);

SetupEndpoints.Map(app, setupService, modelPulls, toolRegistry, healthMonitor, fleetOptions);

OllamaUpdateEndpoints.Map(app, ollamaUpdates);

SandboxEndpoints.Map(app, fleetConfigStore, sandbox, sandboxLogger, builder.Configuration);

app.MapAGUIServer("/", instrumentedFleetAgent);

await app.RunAsync();
