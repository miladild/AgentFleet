using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet;

/// <summary>
/// Plans as files: one JSON document per plan in a "plans" folder next to the running
/// exe (or FLEET_PLANS_DIR), same convention as sessions/ and logs/ so a redeploy never
/// overwrites them. Ids are 32 hex characters and validated on every access, which closes
/// off path traversal.
/// </summary>
internal sealed partial class FleetPlanStore
{
    public const int MaxSteps = 20;
    public static readonly TimeSpan DefaultRunDuration = PlanRunDeadline.DefaultDuration;

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private static readonly string[] Tiers = [FleetTiers.Heavy, FleetTiers.Standard, FleetTiers.Light];

    private readonly string _directory;
    private string WorkerBaselinesDirectory => Path.Combine(_directory, "worker-baselines");

    // The folder the plan files live in; worker sync records are kept beside them.
    internal string PlansDirectory => _directory;
    private readonly object _lock = new();
    private readonly ILogger<FleetPlanStore> _logger;

    // The logger is optional so a store can be made without the host; the host supplies it.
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
            return Directory.EnumerateFiles(_directory, "*.json")
                .Select(path => TryRead(path))
                .OfType<PlanRecord>()
                .Any(plan => plan.ContextId == contextId && plan.Status != PlanStatus.Rejected);
        }
    }

    /// <summary>The contexts of plans that are not finished (waiting, approved, running or blocked): history cleanup keeps these.</summary>
    public IReadOnlySet<string> UnfinishedContextIds()
    {
        lock (_lock)
        {
            return Directory.EnumerateFiles(_directory, "*.json")
                .Select(path => TryRead(path))
                .OfType<PlanRecord>()
                .Where(plan => plan.ContextId is not null &&
                    plan.Status is PlanStatus.AwaitingApproval or PlanStatus.Approved or PlanStatus.Running or PlanStatus.Blocked)
                .Select(plan => plan.ContextId!)
                .ToHashSet(StringComparer.Ordinal);
        }
    }

    public static bool IsValidId(string? id) => id is not null && PlanIdPattern().IsMatch(id);

    // The marker every plan-related tool result carries, so a later request can find which
    // plan a conversation belongs to just by reading its own history.
    public static string Marker(string id) => $"[plan:{id}]";

    public static string? FindMarkerId(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        Match match = MarkerPattern().Match(text);
        return match.Success ? match.Groups["id"].Value : null;
    }

    public PlanRecord Create(
        string title,
        string goal,
        string? workingDirectory,
        IEnumerable<string>? assumptions,
        IEnumerable<string>? openQuestions,
        IEnumerable<string>? risks,
        string? diagram,
        string? diagramNote,
        IReadOnlyList<PlanStepInput> steps,
        string? recoveryScope = null,
        IReadOnlyList<string>? requirements = null)
    {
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
            steps.Select((step, index) => ToStep(step, index + 1)).ToList(),
            now,
            now,
            null,
            RecoveryScope: PlanRecoveryScope.Normalize(recoveryScope),
            Requirements: requirements is { Count: > 0 }
                ? requirements.Select((text, index) => new PlanRequirement("R" + (index + 1), text.Trim(), new List<string>())).ToList()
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

    public PlanRecord? Get(string id)
    {
        if (!IsValidId(id))
        {
            return null;
        }

        lock (_lock)
        {
            string path = PathFor(id);

            // A plan saved before steps could depend on each other has none written down: it reads as the chain it was.
            return File.Exists(path)
                ? JsonSerializer.Deserialize<PlanRecord>(File.ReadAllText(path), SerializerOptions) is { } stored ? PlanGraph.Normalize(stored) : null
                : null;
        }
    }

    public IReadOnlyList<PlanRecord> ListRecords()
    {
        lock (_lock)
        {
            return Directory.EnumerateFiles(_directory, "*.json")
                .Select(path => TryRead(path))
                .OfType<PlanRecord>()
                .OrderByDescending(plan => plan.UpdatedUtc)
                .ToList();
        }
    }

    public IReadOnlyList<PlanSummary> List()
    {
        lock (_lock)
        {
            return Directory.EnumerateFiles(_directory, "*.json")
                .Select(path => TryRead(path))
                .OfType<PlanRecord>()
                .OrderByDescending(plan => plan.UpdatedUtc)
                .Select(plan => new PlanSummary(
                    plan.Id,
                    plan.Title,
                    plan.Status,
                    plan.Steps.Count(step => step.IsDone),
                    plan.Steps.Count,
                    plan.UpdatedUtc,
                    plan.ContextId,
                    plan.Steps.Count(step => step.Status == StepStatus.Parked),
                    plan.Steps.Where(step => step.Status == StepStatus.Parked)
                        .Select(step =>
                        {
                            PlanRunEvent? parked = (plan.Events ?? []).LastOrDefault(runEvent =>
                                runEvent.Kind == RunEventKind.StepParked && runEvent.StepId == step.Id);
                            return new ParkedStepSummary(step.Id, step.Title, parked?.AtUtc, parked?.FailureSignature);
                        })
                        .ToList(),
                    plan.Evidence))
                .ToList();
        }
    }

    // Most recent plan still waiting on, or in the middle of, work - what "get_plan" with
    // no id should show.
    public PlanRecord? FindActive()
    {
        lock (_lock)
        {
            return Directory.EnumerateFiles(_directory, "*.json")
                .Select(path => TryRead(path))
                .OfType<PlanRecord>()
                .Where(plan => plan.Status is PlanStatus.AwaitingApproval or PlanStatus.Approved or PlanStatus.Running or PlanStatus.Blocked)
                .OrderByDescending(plan => plan.UpdatedUtc)
                .FirstOrDefault();
        }
    }

    // Applies a change under the store's lock and saves it, so two callers cannot
    // overwrite each other's step updates.
    public PlanRecord? Update(string id, Func<PlanRecord, PlanRecord> change)
    {
        if (!IsValidId(id))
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

    public const int MaxEvents = RunLogTrim.MaxEvents;

    // Past this many events the run log drops its oldest events whatever they are (see RunLogTrim).
    public const int HardMaxEvents = RunLogTrim.HardMaxEvents;
    public const int MaxEventDetailCharacters = 1200;

    /// <summary>
    /// A ruling keeps more than other events: the start of a ruler's reply that gave no verdict, and a code-wrong paragraph that
    /// a retried attempt is given again, have to be readable later.
    /// </summary>
    public const int MaxRulingDetailCharacters = 6000;
    public const int MaxFilesChangedCharacters = 4000;
    public const int MaxChangedFilesPerEvent = 12;

    /// <summary>Raised with the plan id when a plan moves to approved, which is what starts it running.</summary>
    public event Action<string>? Approved;

    /// <summary>The failure class that marks a step-retried event as the runner's own.</summary>
    internal const string AutoRetryClass = "AutoRetry";

    /// <summary>The most files a light-tier step may name; a step that names more is raised to the standard tier.</summary>
    internal const int MaxLightStepFiles = 2;
}

internal sealed class PlanExportException(string message) : Exception(message);
