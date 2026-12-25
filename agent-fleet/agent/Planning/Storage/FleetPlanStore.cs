using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet;

/// <summary>
/// What a new plan is made from: the title, goal and notes the model gave, the steps and the optional scope and requirements.
/// </summary>
internal sealed record PlanDraft(
    string Title,
    string Goal,
    string? WorkingDirectory,
    IEnumerable<string>? Assumptions,
    IEnumerable<string>? OpenQuestions,
    IEnumerable<string>? Risks,
    string? Diagram,
    string? DiagramNote,
    IReadOnlyList<PlanStepInput> Steps,
    string? RecoveryScope = null,
    IReadOnlyList<string>? Requirements = null);

/// <summary>
/// Plans as files: one JSON document per plan in a "plans" folder next to the running
/// exe (or FLEET_PLANS_DIR), same convention as sessions/ and logs/ so a redeploy never
/// overwrites them. Ids are 32 hex characters and validated on every access, which closes
/// off path traversal.
/// </summary>
internal sealed partial class FleetPlanStore : IDisposable, IWorkerRunStore, IFrozenTestRunStore, IStepRoundRunStore, IStepRetryStore
{
    /// <summary>The most steps one plan may have.</summary>
    public const int MaxSteps = 20;
    /// <summary>The run duration a plan gets when it does not set its own.</summary>
    public static readonly TimeSpan DefaultRunDuration = PlanRunDeadline.DefaultDuration;

    /// <summary>
    /// The run time a plan approved now gets, read at each approval so a change saved in Settings applies to the next approval.
    /// The host points it at the plan-run limits; without that it is the built-in run time.
    /// </summary>
    public Func<TimeSpan> RunDuration { get; set; } = () => DefaultRunDuration;

    /// <summary>
    /// Why no plan may start now, or null when nothing stops one. Read at each approval, under the store's lock, so a long job
    /// that starts at the same moment either sees the approved plan or makes the approval refuse. The host points it at the
    /// long jobs that share the machines with plans; without that nothing refuses.
    /// </summary>
    public Func<string?> StartRefusal { get; set; } = () => null;

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private static readonly string[] Tiers = [FleetTiers.Heavy, FleetTiers.Standard, FleetTiers.Light];

    private readonly string _directory;
    private string WorkerBaselinesDirectory => Path.Combine(_directory, "worker-baselines");

    /// <summary>The folder the plan files live in. Worker sync records are kept beside them.</summary>
    internal string PlansDirectory => _directory;
    private readonly object _lock = new();
    private readonly ILogger<FleetPlanStore> _logger;

    /// <summary>
    /// Takes the plans folder from FLEET_PLANS_DIR, or a plans folder next to the running program. The logger is
    /// optional so a store can be made without the host; the host supplies it.
    /// </summary>
    public FleetPlanStore(IConfiguration configuration, ILogger<FleetPlanStore>? logger = null)
    {
        _directory = configuration["FLEET_PLANS_DIR"] ?? Path.Combine(AppContext.BaseDirectory, "plans");
        _logger = logger ?? NullLogger<FleetPlanStore>.Instance;
        Directory.CreateDirectory(_directory);
    }

    /// <summary>True when a plan that still matters runs inside this context, so the context must not be deleted.</summary>
    public bool UsesContext(string contextId)
    {
        lock (_lock)
        {
            return StoredPlans()
                .Any(stored => stored.Plan.Summary.ContextId == contextId && stored.Plan.Summary.Status != PlanStatus.Rejected);
        }
    }

    /// <summary>The contexts of plans that are not finished (waiting, approved, running or blocked): history cleanup keeps these.</summary>
    public IReadOnlySet<string> UnfinishedContextIds()
    {
        lock (_lock)
        {
            return StoredPlans()
                .Select(stored => stored.Plan.Summary)
                .Where(plan => plan.ContextId is not null &&
                    plan.Status is PlanStatus.AwaitingApproval or PlanStatus.Approved or PlanStatus.Running or PlanStatus.Blocked)
                .Select(plan => plan.ContextId!)
                .ToHashSet(StringComparer.Ordinal);
        }
    }

    /// <summary>
    /// Creates a plan from a draft, in the awaiting-approval state with its steps numbered from 1, and saves it.
    /// </summary>
    public PlanRecord Create(PlanDraft draft)
    {
        var (title, goal, workingDirectory, assumptions, openQuestions, risks, diagram, diagramNote, steps, recoveryScope, requirements) = draft;
        RequireNewPlanShape(title, steps);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var plan = new PlanRecord(
            Guid.NewGuid().ToString("N"),
            title.Trim(),
            goal?.Trim() ?? string.Empty,
            PlanStatus.AwaitingApproval,
            string.IsNullOrWhiteSpace(workingDirectory) ? null : workingDirectory.Trim(),
            Clean(assumptions),
            Clean(openQuestions),
            Clean(risks),
            string.IsNullOrWhiteSpace(diagram) ? null : diagram.Trim(),
            diagramNote,
            [.. steps.Select((step, index) => ToStep(step, index + 1))],
            now,
            now,
            null,
            RecoveryScope: PlanRecoveryScope.Normalize(recoveryScope),
            Requirements: requirements is { Count: > 0 }
                ? requirements.Select((text, index) => new PlanRequirement("R" + (index + 1), text.Trim(), [])).ToList()
                : null);

        plan = PlanGraph.Normalize(plan);
        Save(plan);
        return plan;
    }

    // A new plan needs a title and between one and MaxSteps steps.
    private static void RequireNewPlanShape(string title, IReadOnlyList<PlanStepInput> steps)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            throw new ArgumentException("A plan needs a title.");
        }

        if (steps.Count == 0)
        {
            throw new ArgumentException("A plan needs at least one step.");
        }

        if (steps.Count > MaxSteps)
        {
            throw new ArgumentException($"A plan can have at most {MaxSteps} steps; split the work into smaller plans.");
        }
    }

    /// <summary>
    /// Reads a plan by id. Returns null when the id is not a valid plan id, or no plan with that id is stored.
    /// </summary>
    public PlanRecord? Get(string id)
    {
        if (!PlanId.IsValid(id))
        {
            return null;
        }

        lock (_lock)
        {
            // A plan saved before steps could depend on each other has none written down: it reads as the chain it was.
            return Read(PathFor(id)) is { } stored ? PlanGraph.Normalize(stored) : null;
        }
    }

    /// <summary>
    /// The stored plans in full, newest first by last update. With a time, only the plans changed at or after it: an older
    /// finished plan is not in memory and is read from its file for the call, so a caller that looks back over a window
    /// says where the window starts.
    /// </summary>
    public IReadOnlyList<PlanRecord> ListRecords(DateTimeOffset? changedSinceUtc = null)
    {
        (string Path, CachedPlan Plan)[] listed;
        lock (_lock)
        {
            listed = [.. StoredPlans()
                .Where(stored => changedSinceUtc is null || stored.Plan.Summary.UpdatedUtc >= changedSinceUtc)
                .OrderByDescending(stored => stored.Plan.Summary.UpdatedUtc)];
        }

        // The records no longer in memory are read after the lock is let go, so a long history does not hold up a running plan.
        return [.. listed.Select(stored => RecordOf(stored.Path, stored.Plan)).OfType<PlanRecord>()];
    }

    /// <summary>
    /// A summary of every stored plan, newest first by last update, with the counts of done and parked steps.
    /// </summary>
    public IReadOnlyList<PlanSummary> List()
    {
        lock (_lock)
        {
            return [.. StoredPlans()
                .Select(stored => stored.Plan.Summary)
                .OrderByDescending(plan => plan.UpdatedUtc)];
        }
    }

    private static PlanSummary Summarize(PlanRecord plan) => new(
        plan.Id,
        plan.Title,
        plan.Status,
        plan.Steps.Count(step => step.IsDone),
        plan.Steps.Count,
        plan.UpdatedUtc,
        plan.ContextId,
        plan.Steps.Count(step => step.Status == StepStatus.Parked),
        [.. plan.Steps.Where(step => step.Status == StepStatus.Parked)
            .Select(step =>
            {
                PlanRunEvent? parked = (plan.Events ?? []).LastOrDefault(runEvent =>
                    runEvent.Kind == RunEventKind.StepParked && runEvent.StepId == step.Id);
                return new ParkedStepSummary(step.Id, step.Title, parked?.AtUtc, parked?.FailureSignature);
            })],
        plan.Evidence);

    /// <summary>True when a plan is running or approved: the long jobs that share the machines with plans wait for it.</summary>
    public bool AnyActive() => List().Any(plan => plan.Status is PlanStatus.Running or PlanStatus.Approved);

    /// <summary>
    /// The most recently updated plan that is waiting, approved, running or blocked, or null when there is none.
    /// </summary>
    public PlanRecord? FindActive()
    {
        lock (_lock)
        {
            // An unfinished plan's record is always in memory.
            return StoredPlans()
                .Select(stored => stored.Plan)
                .Where(plan => plan.Summary.Status is PlanStatus.AwaitingApproval or PlanStatus.Approved or PlanStatus.Running or PlanStatus.Blocked)
                .OrderByDescending(plan => plan.Summary.UpdatedUtc)
                .FirstOrDefault()?.Record;
        }
    }

    /// <summary>
    /// Applies a change to a plan under the store's lock and saves the result, so two writers cannot overwrite each
    /// other's updates. Returns null when the plan does not exist.
    /// </summary>
    public PlanRecord? Update(string id, Func<PlanRecord, PlanRecord> change)
    {
        if (!PlanId.IsValid(id))
        {
            return null;
        }

        lock (_lock)
        {
            PlanRecord? current = Get(id);
            if (current is null)
            {
                return null;
            }

            PlanRecord updated = KeepFinalStatus(current, change(current)) with { UpdatedUtc = DateTimeOffset.UtcNow };
            Save(updated);
            return updated;
        }
    }

    // A done or rejected plan keeps its status whatever the change says. The other changes in the same write still apply.
    private PlanRecord KeepFinalStatus(PlanRecord current, PlanRecord changed)
    {
        if (!PlanStatus.IsFinal(current.Status) || changed.Status == current.Status)
        {
            return changed;
        }

        _logger.LogWarning("Plan {PlanId} stays {Status}: a write tried to set it to {Attempted}.", current.Id, current.Status, changed.Status);
        return changed with { Status = current.Status };
    }

    /// <summary>The longest detail text stored on an ordinary run event; longer text is cut.</summary>
    public const int MaxEventDetailCharacters = 1200;
    /// <summary>The longest detail text stored on a files-changed run event.</summary>
    public const int MaxFilesChangedCharacters = 4000;
    /// <summary>The most changed file names kept on one run event.</summary>
    public const int MaxChangedFilesPerEvent = 12;

    /// <summary>Raised with the plan id when a plan moves to approved, which is what starts it running.</summary>
    public event Action<string>? Approved;

    /// <summary>The failure class that marks a step-retried event as the runner's own.</summary>
    internal const string AutoRetryClass = "AutoRetry";

    /// <summary>Marks the fresh start of a tests step and of the step after it, when the fixed tests turned out to be wrong.</summary>
    internal const string TestsReopenedClass = "TestsReopened";

    /// <summary>The failure class that marks a step-retried event as the start of the hub's one last try at the step.</summary>
    internal const string HubLastTryClass = "HubLastTry";

    /// <summary>The most files a light-tier step may name; a step that names more is raised to the standard tier.</summary>
    internal const int MaxLightStepFiles = 2;
}

/// <summary>Raised when a plan cannot be exported to its project folder, with the reason.</summary>
internal sealed class PlanExportException(string message) : Exception(message);

/// <summary>Raised when a plan cannot start now because another long job uses the machines, with the reason; nothing was changed.</summary>
internal sealed class PlanStartRefusedException(string message) : Exception(message);
