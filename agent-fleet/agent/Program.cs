using AgentFleet;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

var builder = WebApplication.CreateBuilder(args);

// Host setup: the Windows service hook and the rolling log file (see FleetHostLogging).
builder.UseFleetHost();

// Service registrations, in the order they are made (see FleetServiceRegistration).
var (fleetConfigStore, fleetOptions) = builder.AddFleetCoreServices();
builder.AddFleetHttpClients();
builder.AddFleetRuntimeServices(fleetConfigStore);

// How much conversation each model sees, when a machine does not set its own (see OllamaNodeClient).
int defaultContextLength = OllamaNodeClient.ConfiguredDefault(builder.Configuration["FLEET_CONTEXT_LENGTH"]);

var app = builder.Build();

// First in the pipeline, so an unhandled exception from any later middleware or endpoint ends here (see FleetExceptionHandler).
app.UseExceptionHandler(FleetExceptionHandler.Fallback);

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

// The lock that keeps a second copy of the backend off the graphics card, and the note of an engine that is starting, exist before any logger does.
CardLockFile.Shared.Logger = loggerFactory.CreateLogger("AgentFleet.GraphicsCard");
CardReservationFile.Shared.Logger = CardLockFile.Shared.Logger;

// Builds the router from the machines in the config. Called at startup and again whenever the saved
// machines or triage model change, so those apply without a restart (see SwappableChatClient).
//
// Every node comes from fleet.config.json. Text nodes normally fall back to the fallback
// node when they are down; a worker plan scope disables that cross-machine fallback so
// a model and its workspace tools cannot silently split across machines. Vision nodes
// also have no fallback: no text node can see images, so surface a clear error instead.
GraphicsCardGuard.Shared.UseLogger(loggerFactory.CreateLogger("AgentFleet.GraphicsCard"));
var routerBuilder = new FleetRouterBuilder(fleetOptions,
    new FleetRouterDependencies(healthMonitor, modeService, planModeService, planStore, readOnlyTools, activityLog),
    contextJournal, new FleetNodeClientDefaults(contextFitter, defaultContextLength, loggerFactory, GraphicsCardGuard.Shared), testFirstMode);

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
// when its own verify command passes - live in the parts PlanTools builds, not in the prompt.
string frontendUrl = builder.Configuration["FLEET_FRONTEND_URL"] ?? "http://localhost:3000";
var planTools = new PlanTools(
    planStore,
    new FrontendDiagramValidator(httpClientFactory, frontendUrl),
    (command, workingDirectory, cancellationToken) =>
        WorkspaceTools.RunCommandAsync(command, workingDirectory, shellOptions, shellLogger, cancellationToken),
    contextJournal,
    new PlanToolsOptions(WorkerWorkspacesEnabled: true, TestFirst: testFirstMode));

var (toolDescriptions, builtInTools, blockedByPlanTool) = BuiltInTools.Create(
    sandbox, contextJournal,
    new WebToolServices(fleetConfigStore, httpClientFactory, loggerFactory),
    new ShellToolSettings(shellOptions, shellLogger),
    descriptions => PlanToolRegistration.Create(descriptions, planTools));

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

AITool[] agentTools = [.. builtInTools.Select(tool => tool.Tool), blockedByPlanTool];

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

// The plan-run limits the environment sets (FLEET_PLAN_STEP_TOOL_ROUNDS, FLEET_PLAN_STEP_MINUTES, FLEET_PLAN_ATTEMPT_MINUTES and
// FLEET_PLAN_ROUNDS_PER_RUNG), read once here. See FleetSettings for the ranges and defaults. The config file's limits block wins
// over them and is read live: a run reads the fleet-wide limits when it starts, an attempt its machine's own time limit, an
// approval the run time and a model round its tool-round limit, so a change saved in Settings needs no restart (see PlanLimits).
FleetSettings planSettings = FleetSettings.FromConfiguration(builder.Configuration);
PlanLimits CurrentPlanLimits() => PlanLimits.Resolve(fleetConfigStore.Current.Limits, planSettings);
planStore.RunDuration = () => CurrentPlanLimits().RunDuration;

// The edit check runs a step's check after each file edit a worker model makes, and undoes an edit that stops the project
// loading (see EditCheckGate). On by default; FLEET_PLAN_EDIT_CHECK=off, false or 0 switches it off.
var editCheckSettings = EditCheckSettings.Parse(builder.Configuration["FLEET_PLAN_EDIT_CHECK"],
    builder.Configuration["FLEET_PLAN_EDIT_CHECK_SECONDS"], builder.Configuration["FLEET_PLAN_EDIT_CHECK_PATIENCE"]);

// The switches of the repair-loop hardening (FLEET_HARNESS_*): each part is on unless a setting turns it off, and a run's log names them.
var harnessOptions = HarnessOptions.FromSettings(name => builder.Configuration[name]);
var invoker = new FleetFunctionInvoker(contextJournal, toolLoopLogger,
    new FleetPlanCallPolicy(planModeService, planStore, readOnlyTools, planTools, planSettings.PlanStepToolRounds)
    {
        StepToolRoundsSource = () => CurrentPlanLimits().ToolCallsPerRound.Value
    },
    new ChatApprovalPolicy(chatApprovals, () => fleetConfigStore.Current.ChatApprovalSettings.Mode!), harnessOptions);
var agentServices = new FleetAgentServices(toolRegistry, contextJournal, planModeService, invoker);
IChatClient agentClient = FleetHarness.BuildAgentClient(fleetClient, agentServices, loggerFactory,
    string.Equals(builder.Configuration["FLEET_CHAT_RECOVERY_NOTE"], "on", StringComparison.OrdinalIgnoreCase));

string agentInstructions = AgentInstructions.Build();
// The framework's harness agent (see FleetHarness.BuildAgent). The paragraph about the machine the tools act on (the hub, or a
// plan step's worker) comes from a context provider.
AIAgent fleetAgent = FleetHarness.BuildAgent(agentClient, agentInstructions, agentTools, [new MachinePathContextProvider()], loggerFactory);
AIAgent instrumentedFleetAgent = FleetTelemetry.Instrument(fleetAgent, app.Services);

var (planNotifier, webhookNotifier) = app.Services.GetRequiredService<FleetPlanNoticeSet>();

// Executes approved plans in the background: see FleetStartupTasks. The fail-first check (FLEET_PLAN_FAIL_FIRST) is read once
// here: off unless set to warn or enforce.
FailFirstMode failFirstMode = FailFirst.ParseMode(builder.Configuration["FLEET_PLAN_FAIL_FIRST"], loggerFactory.CreateLogger("AgentFleet.FailFirst"));
// One guard for the plans and the model lab's jobs: the computer may sleep again when the last of them has ended.
var sleepGuard = new SystemSleepGuard(loggerFactory.CreateLogger("AgentFleet.Power"));
var planRunner = new PlanRunner(
    planStore,
    planTools,
    new FleetStepAgent(instrumentedFleetAgent),
    loggerFactory.CreateLogger("AgentFleet.PlanRunner"),
    new PlanRunnerSetup(
        Options: new PlanRunnerOptions
        {
            StepGuidance = stepGuidanceEnabled,
            FailFirst = failFirstMode,
            TestFirst = testFirstMode,
            EditCheck = editCheckSettings,
            Harness = harnessOptions
        },
        Services: new PlanRunnerServices
        {
            Fleet = fleetOptions,
            Workers = workerWorkspaces,
            Mode = modeService,
            Health = healthMonitor,
            Recorder = new PlanContextRecorder(contextStore, planStore, loggerFactory.CreateLogger("AgentFleet.PlanContext")),
            Journal = contextJournal,
            SleepGuard = sleepGuard,
            Notifier = planNotifier,
            CancelFitProbes = reason => fitProbeService.CancelAll(reason),
            TestWriterNode = () => fleetConfigStore.Current.Plan?.TestWriterNode,
            HeavyStepsOnHub = () => fleetConfigStore.Current.Plan?.HeavyStepsOnHub ?? false,
            Limits = CurrentPlanLimits,
            MachineAttemptMinutes = machine => fleetConfigStore.Current.Nodes
                .FirstOrDefault(node => string.Equals(node.Name, machine, StringComparison.OrdinalIgnoreCase))?.AttemptMinutes
        }));
planStore.Approved += planRunner.Enqueue;
app.StartFleetPlanRunner(planRunner);
app.SweepStaleCommandTemp();

// The engines' own controls. A save that switches a machine to another engine turns the engines it no longer uses off through
// them (see EngineTurnOff), and the machines list can start Junie Local when nothing listens. The fleet starts no engine by itself.
var engineControl = new EngineControl(EngineControlSeams.Real(
    () => httpClientFactory.CreateClient(ConfigEndpoints.ModelListClientName), loggerFactory.CreateLogger("AgentFleet.Engines"), app.Lifetime.ApplicationStopping));
app.MapFleetStatusEndpoints(new StatusEndpointServices(healthMonitor, fleetOptions, modeService, planModeService, activityLog, engineControl));
// The machines view: each Ollama server's installed models, and its graphics card and memory, read on this computer or over the
// machine's SSH workspace with fixed commands (see MachineInventory). Its start route runs Junie Local's own program on the owner's
// click, from the install folder next to Junie Local's settings and with fixed arguments (see MachineEngineEndpoints).
app.MapFleetMachineEndpoints(new MachineInventory(new MachineInventorySeams(
    () => fleetOptions.Nodes,
    httpClientFactory,
    ConfigEndpoints.ModelListClientName,
    new SshWorkspaceShellFactory(),
    MachineInventory.ReadThisComputerWithProbeAsync,
    OllamaAddress.IsThisMachine,
    TimeProvider.System)),
    new MachineEngineServices(engineControl, fleetOptions, healthMonitor, loggerFactory.CreateLogger("AgentFleet.Engines")));
var toolSurface = new ConfigEndpoints.ToolSurface(toolRegistry, toolDescriptions, builtInTools, sandbox);
// After a save that switches a machine to another engine, the engines it no longer uses are turned off through their own
// controls, unless a plan or a long lab job runs or the fleet has a request open to that engine (see EngineTurnOff).
var engineTurnOff = new EngineTurnOff(
    engineControl,
    new EngineTurnOffSeams(
        () => fleetConfigStore.Current.EngineSettings.TurnOffUnused,
        () => planStore.AnyActive()
            ? "a plan is running or waiting to run"
            : app.Services.GetRequiredService<LabJobGate>().Running() is { } job ? $"{char.ToLowerInvariant(job[0])}{job[1..]} is running" : null,
        EngineRequests.Shared.IsServing,
        OllamaAddress.IsThisMachine,
        GraphicsCardGuard.Shared),
    loggerFactory.CreateLogger("AgentFleet.Engines"));
app.MapFleetConfigEndpoints(new ConfigEndpoints.Dependencies(
    new FleetConfigSource(fleetConfigStore, fleetOptions, defaultContextLength, planSettings), toolSurface, router, loggerFactory, engineTurnOff));
app.MapFleetPlanEndpoints(new PlanEndpointServices(planStore, planRunner, fleetOptions,
    new PlanSubmitServices(planStore, planTools.Proposer, fleetConfigStore, contextStore, contextJournal)));
app.MapFleetChatEndpoints(new ChatEndpointServices(chatApprovals, contextStore, planStore, fleetConfigStore, toolSurface));

// ---- Setup: the web UI's checklist, and the fixes it can make itself --------------------------------------
// Downloading models, starting Ollama, and setting up the code sandbox (including over SSH) from the browser,
// so a first-time user does not need a terminal. RequestGuard keeps other websites out, as for the rest.
ModelPullService modelPulls = app.Services.GetRequiredService<ModelPullService>();
modelPulls.Finished += _ => healthMonitor.Forget();
// The long jobs that share the machines see each other through one gate (see LabJobGate): model lab jobs hold it, fit
// measurements and Ollama updates are watched by it. A plan does not start while training holds the hub's GPU, Ollama is
// being updated or an engine is being installed; comparisons and fit measurements give way to a plan by themselves.
var labJobs = app.Services.GetRequiredService<LabJobGate>();
labJobs.SleepGuard = sleepGuard;
planStore.StartRefusal = labJobs.PlanRefusal;

// Updating Ollama on a machine: only on the owner's click, never while a plan, a model lab job or a fit measurement runs.
var ollamaUpdates = new OllamaUpdateService(
    httpClientFactory,
    () => fleetConfigStore.Current,
    new OllamaUpdateSeams(
        new HttpOllamaVersionProbe(httpClientFactory),
        new WindowsOllamaHost(),
        new SshRemoteShellFactory(),
        planStore.AnyActive,
        () => labJobs.Running(ModelLabComparisonService.JobKind, ModelLabTrainingService.JobKind, LabJobGate.Question, ModelLabRuntimeUpdateService.JobKind, LabJobGate.FitMeasurement, LabJobGate.EngineInstall)),
    loggerFactory.CreateLogger("AgentFleet.OllamaUpdate"));
labJobs.Watch(LabJobGate.OllamaUpdate, () => ollamaUpdates.IsUpdating);
ollamaUpdates.Finished += _ => healthMonitor.Forget();

// Installing and removing inference engines: off unless a machine's config allows it, and only after a confirmed click on this
// computer (see EngineInstallService and docs/engines.md).
var engineInstalls = new EngineInstallService(
    () => fleetConfigStore.Current,
    new EngineInstallSeams(
        new EngineShellFactory(),
        new EngineDownloader(httpClientFactory).DownloadAsync,
        new HttpOllamaVersionProbe(httpClientFactory),
        name => healthMonitor.TryGetCachedNode(name, out NodeHealthSnapshot? health) && health.Reachable,
        planStore.AnyActive,
        () => labJobs.Running(ModelLabComparisonService.JobKind, ModelLabTrainingService.JobKind, LabJobGate.Question, ModelLabRuntimeUpdateService.JobKind, LabJobGate.FitMeasurement, LabJobGate.OllamaUpdate)),
    loggerFactory.CreateLogger("AgentFleet.EngineInstall"));
labJobs.Watch(LabJobGate.EngineInstall, () => engineInstalls.IsWorking);
engineInstalls.Finished += healthMonitor.Forget;
var modelRegressionNotifier = webhookNotifier is null
    ? null
    : new ModelRegressionNotifier(webhookNotifier, fitProbeService.LabDirectory, loggerFactory.CreateLogger("AgentFleet.ModelResults"));
// The weekly fit measurement of the workers is a hosted service (see WeeklyFitProbeService); the endpoints and setup share its instance.
var weeklyFitProbe = app.Services.GetRequiredService<WeeklyFitProbeService>();
var setupService = new FleetSetupService(fleetConfigStore,
    new FleetSetupProbes(fleetOptions, healthMonitor, httpClientFactory, OllamaModelFiles.DefaultFolder), sandbox,
    new FleetSetupModelSources(planStore, fitProbeService, modelRegressionNotifier, weeklyFitProbe));

// Benchmark batches imported by hand (see BenchResults.cs). They sit in the same lab folder as the fit history.
BenchResultStore benchResults = new(fitProbeService.LabDirectory);
// The model lab's settings variants: their records sit in the same lab folder.
ModelLabService modelLab = new(fleetOptions, app.Services.GetRequiredService<ModelLabStore>(), httpClientFactory);

// The comparisons share the lab job gate with training and never run while a plan runs or is approved.
var modelLabSource = new ModelLabSource(Path.Combine(fitProbeService.LabDirectory, "model-lab-settings.json"));
// Training datasets: built from uploaded JSONL and from the saved chats picked (nothing from a chat is used unless it is picked).
var modelLabDatasets = new ModelLabDatasetService(
    new ModelLabDatasetStore(Path.Combine(fitProbeService.LabDirectory, "model-lab-datasets.json"), Path.Combine(fitProbeService.LabDirectory, "model-lab-datasets")),
    contextStore.GetSessionRecord);
// The lab's polls read the plan check through a one-second cache; a start asks the plans again. Plan execution does not use it.
var modelLabPlanBusy = new ModelLabPlanBusy(planStore.AnyActive, TimeProvider.System);
// The script checks this backend's own configuration and its own loopback address, so it never checks another live backend.
var modelLabComparisons = new ModelLabComparisonService(
    modelLab, modelLabSource, labJobs, new SystemLabProcessLauncher(), benchResults,
    new ModelLabComparisonStore(Path.Combine(fitProbeService.LabDirectory, "model-lab-comparisons.json")),
    Path.Combine(fitProbeService.LabDirectory, "model-lab-runs"),
    modelLabPlanBusy,
    configPath: fleetConfigStore.ConfigPath,
    liveUrl: () => ModelLabComparisonService.LoopbackUrl(
        app.Services.GetRequiredService<Microsoft.AspNetCore.Hosting.Server.IServer>()
            .Features.Get<Microsoft.AspNetCore.Hosting.Server.Features.IServerAddressesFeature>()?.Addresses ?? Array.Empty<string>()));

// Training runs Unsloth in WSL (see scripts/model-lab/train.py) and registers each GGUF in this PC's Ollama. It shares the job gate.
var modelLabOllama = new ModelLabOllama(httpClientFactory);
var modelLabOllamaUri = ModelLabOllama.LocalRoot(builder.Configuration);
var modelLabCardGuard = app.Services.GetRequiredService<GraphicsCardGuard>();
var modelLabDistro = builder.Configuration["FLEET_MODELLAB_WSL_DISTRO"] ?? ModelLabTrainingPaths.DefaultDistro;
var modelLabTrainingStore = new ModelLabTrainingStore(Path.Combine(fitProbeService.LabDirectory, "model-lab-training.json"));
var modelLabHardware = new ModelLabHardwareReader(
    HardwareProbe.ReadAsync, app.Services.GetRequiredService<ILabWsl>(), modelLabDistro, modelLabSource.LabFolder);
var modelLabTraining = new ModelLabTrainingService(
    modelLabSource, labJobs, new SystemLabProcessLauncher(),
    app.Services.GetRequiredService<ILabWsl>(), app.Services.GetRequiredService<ILabWslFiles>(),
    app.Services.GetRequiredService<IModelLabRegistrar>(), modelLabDatasets,
    modelLabOllama, modelLabOllamaUri, modelLabCardGuard,
    modelLabTrainingStore,
    planStore.AnyActive,
    modelLabDistro,
    hardware: modelLabHardware.ReadAsync);
// One question to the untouched and the trained model of a finished job. It has the card to itself, like training, and asks Ollama.
var modelLabAsks = new ModelLabAskService(
    modelLabTrainingStore, labJobs, planStore.AnyActive,
    ct => modelLabCardGuard.ForLabJobAsync(modelLabOllamaUri, "the model lab is asking its models a question", ct, asksOllama: true),
    modelLabOllama, new ModelLabChat(httpClientFactory), app.Services.GetRequiredService<IModelLabRegistrar>().OllamaRoot);
// The training environment's update: a new environment is built and tested beside the one in use, then made the one in use.
// It shares the job gate with training, so neither runs while the other does; a finished switch tells the training page to ask again.
var modelLabRuntime = new ModelLabRuntimeUpdateService(
    modelLabSource, labJobs, new SystemLabProcessLauncher(),
    app.Services.GetRequiredService<ILabWsl>(), app.Services.GetRequiredService<ILabWslFiles>(),
    ct => modelLabCardGuard.ForLabJobAsync(modelLabOllamaUri, "a new training environment is being tested on the same computer", ct),
    () => modelLabCardGuard.BlockForLabJob(modelLabOllamaUri, "the model lab is making sure that the test of a training environment has ended"),
    new ModelLabRuntimeUpdateStore(Path.Combine(fitProbeService.LabDirectory, "model-lab-runtime-update.json")),
    new PyPiReleases(httpClientFactory.CreateClient()),
    planStore.AnyActive,
    modelLabDistro,
    modelLabTraining.ForgetEnvironment);

app.MapFleetLabAndSetupEndpoints(
    new LabEndpointServices(fitProbeService, weeklyFitProbe, planStore, benchResults, modelLab, modelLabComparisons, modelLabSource, modelLabDatasets, modelLabTraining, modelLabAsks, modelLabRuntime),
    new SetupEndpointServices(setupService, modelPulls, toolRegistry, healthMonitor, fleetOptions));
app.MapFleetOllamaAndSandboxEndpoints(ollamaUpdates,
    new SandboxEndpointServices(fleetConfigStore, sandbox, sandboxLogger, builder.Configuration));
EngineInstallEndpoints.Map(app, engineInstalls, loggerFactory.CreateLogger("AgentFleet.EngineInstall"));
app.MapFleetAgentEndpoint(instrumentedFleetAgent);

await app.RunAsync();
