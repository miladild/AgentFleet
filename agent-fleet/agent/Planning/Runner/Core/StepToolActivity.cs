namespace AgentFleet;

/// <summary>
/// The tool calls one attempt has made so far, counted as they run. A reply is the only other place these come from, and an
/// attempt that times out has no reply, so the runner reads this instead.
/// </summary>
internal sealed class StepToolActivity
{
    /// <summary>The key under which the attempt's activity object is carried in a model call's properties.</summary>
    public const string Key = "fleet.runner.activity";

    /// <summary>The number of tool calls the model has made in this attempt so far.</summary>
    public int ToolCalls { get; private set; }

    /// <summary>Whether any tool call so far was an edit to a file.</summary>
    public bool EditToolCalled { get; private set; }

    /// <summary>How many model calls the round made, and the sum of what the model server reported for them (see OllamaTimings and EngineCallTimingChatClient).</summary>
    public int ModelCalls { get; private set; }

    private readonly object _gate = new();
    private OllamaCallTiming _total;

    /// <summary>Adds one model call's timings, as the model server reported them (or as the fleet measured them), to the round's totals.</summary>
    public void RecordModelCall(OllamaCallTiming timing)
    {
        lock (_gate)
        {
            ModelCalls++;
            _total = new OllamaCallTiming(_total.PromptTokens + timing.PromptTokens, _total.PromptEvalSeconds + timing.PromptEvalSeconds,
                _total.EvalTokens + timing.EvalTokens, _total.EvalSeconds + timing.EvalSeconds, _total.LoadSeconds + timing.LoadSeconds, _total.TotalSeconds + timing.TotalSeconds,
                _total.CachedPromptTokens + timing.CachedPromptTokens);
        }
    }

    private readonly PrefixTally _prefixes = new();

    /// <summary>Adds the start of one request, as hashes and numbers, to what the round's log line says about its prompts.</summary>
    public void RecordPrefix(PrefixSample sample)
    {
        lock (_gate)
        {
            _prefixes.Add(sample);
        }
    }

    /// <summary>
    /// One sentence for the run log: the calls, the prompt tokens (and how many of them the engine took from its cache, when it said so)
    /// and the time to read them, the answer tokens and the time to write them, then a clause on how alike the starts of the prompts were.
    /// Null when no call reported timings.
    /// </summary>
    public string? DescribeModelCalls()
    {
        lock (_gate)
        {
            if (ModelCalls == 0)
            {
                return null;
            }

            System.Globalization.CultureInfo c = System.Globalization.CultureInfo.InvariantCulture;
            string Time(long tokens, double seconds) => seconds > 0 ? string.Create(c, $" in {seconds:0.0} s ({tokens / seconds:0.0} tokens/s)") : string.Empty;
            string cached = _total.CachedPromptTokens > 0 ? string.Create(c, $", {_total.CachedPromptTokens} of them from the engine's cache") : string.Empty;
            string promptTime = Time(_total.PromptTokens, _total.PromptEvalSeconds);
            string comma = cached.Length > 0 && promptTime.Length > 0 ? "," : string.Empty;

            // An engine that reports no times of its own: the whole call was timed, so the real writing speed is higher than this.
            string atLeast = _total is { EvalSeconds: 0, EvalTokens: > 0, TotalSeconds: > 0 }
                ? string.Create(c, $" (writes at least {_total.EvalTokens / _total.TotalSeconds:0.0} tokens/s)") : string.Empty;
            return string.Create(c, $"{ModelCalls} model call{(ModelCalls == 1 ? string.Empty : "s")}: prompt {_total.PromptTokens} tokens{cached}{comma}{promptTime}, " +
                $"answer {_total.EvalTokens} tokens{Time(_total.EvalTokens, _total.EvalSeconds)}, model load {_total.LoadSeconds:0.0} s, total {_total.TotalSeconds:0.0} s{atLeast}.") + _prefixes.Describe();
        }
    }

    /// <summary>Told of each tool call as the model makes it, in order. The runner uses it to see that a model call is still working.</summary>
    public Action<string, string?>? Observed { get; set; }

    /// <summary>How much of a command the run log keeps.</summary>
    private const int LoggedCommandCharacters = 200;

    /// <summary>
    /// Told of each test command the model ran, with its family, outcome class and printed output; answers what the stuck-step guard
    /// makes of it (see <see cref="StuckStepGuard"/>). Null when the guard is off.
    /// </summary>
    public Func<string, OutcomeClass, string?, StuckDecision>? StuckGuard { get; set; }

    /// <summary>Counts identical commands run in a row with no file changed in between (see <see cref="RepeatedRunWatch"/>).</summary>
    public RepeatedRunWatch RepeatedRuns { get; } = new();

    /// <summary>
    /// Counts test runs that failed on the same tests with edits in between (see <see cref="EditLoopWatch"/>). Null when the watch is
    /// off, and for the tests step of test-first mode, whose tests are meant to fail while it writes them.
    /// </summary>
    public EditLoopWatch? EditLoop { get; init; }

    /// <summary>Whether the round was ended because the same tests kept failing after edits.</summary>
    public bool EndedForEditLoop { get; set; }

    /// <summary>The failing test names that kept coming back when the round was ended for an edit loop.</summary>
    public IReadOnlyList<string> EditLoopNames { get; set; } = [];

    /// <summary>Counts one tool call the model made, and tells the observer of the attempt about it.</summary>
    /// <param name="toolName">The tool the model called.</param>
    /// <param name="command">For a command call, the command that runs (after any change the fleet made to it), so the run log shows what a round spent its time on.</param>
    public void Record(string toolName, string? command = null)
    {
        ToolCalls++;
        EditToolCalled |= IsEdit(toolName);
        string? logged = command is null ? null
            : command.Length <= LoggedCommandCharacters ? command : command[..LoggedCommandCharacters].TrimEnd() + "...";
        Observed?.Invoke(toolName, logged);
    }

    /// <summary>Whether a tool changes a file: the tools that write, edit, move or delete one.</summary>
    public static bool IsEdit(string toolName) => toolName is "write_file" or "edit_file" or "move_file" or "delete_file";

    /// <summary>Whether this is a repair round: one that starts with the step's files in its message (see HarnessOptions.EnableBudgetFilter).</summary>
    public bool RepairRound
    {
        get;
        init
        {
            field = value;
            LimitsReads = value;
        }
    }

    /// <summary>Whether the reads in a row are limited now: always in a repair round, and in any round once the model was asked to stop looking.</summary>
    public bool LimitsReads { get; private set; }

    /// <summary>
    /// Limits the reads in a row from here on. A first round reads as it needs to, but when its turn ended with reads only and the model
    /// is asked once more to do the work, reading everything again is not an answer.
    /// </summary>
    public void LimitReads()
    {
        lock (_gate)
        {
            if (!LimitsReads)
            {
                LimitsReads = true;
                _consecutiveReads = 0;
            }
        }
    }

    /// <summary>Whether the round was ended because the model kept reading without writing.</summary>
    public bool EndedForReads { get; set; }

    private int _consecutiveReads;

    /// <summary>
    /// Counts a finished call: a write that worked starts the count again, a call that only looks (a read, a search, a command) adds
    /// one. Returns the reads in a row so far.
    /// </summary>
    public int CountRead(string toolName, bool worked)
    {
        lock (_gate)
        {
            if (IsEdit(toolName))
            {
                if (worked) _consecutiveReads = 0;
            }
            else if (IsLook(toolName))
            {
                _consecutiveReads++;
            }

            return _consecutiveReads;
        }
    }

    private static bool IsLook(string toolName) =>
        toolName is "read_file" or "list_directory" or "find_files" or "search_files" or "project_overview" or "run_command" or "run_git_command";
}
