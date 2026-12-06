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

    /// <summary>How many model calls the round made, and the sum of what Ollama reported for them (see OllamaTimings).</summary>
    public int ModelCalls { get; private set; }

    private readonly object _gate = new();
    private OllamaCallTiming _total;
    private string? _doneReason;

    /// <summary>Adds one model call's timings, as Ollama reported them, to the round's totals.</summary>
    public void RecordModelCall(OllamaCallTiming timing)
    {
        lock (_gate)
        {
            ModelCalls++;
            _doneReason = string.IsNullOrWhiteSpace(timing.DoneReason) ? _doneReason : timing.DoneReason;
            _total = new OllamaCallTiming(_total.PromptTokens + timing.PromptTokens, _total.PromptEvalSeconds + timing.PromptEvalSeconds,
                _total.EvalTokens + timing.EvalTokens, _total.EvalSeconds + timing.EvalSeconds, _total.LoadSeconds + timing.LoadSeconds, _total.TotalSeconds + timing.TotalSeconds);
        }
    }

    private int _windowFloor;

    /// <summary>
    /// Raises the smallest context window this round's later model calls may ask for to at least the given size and returns the
    /// floor now in force. It never goes down, and it is gone with the round, so a new round starts from nothing.
    /// </summary>
    public int RaiseWindowFloor(int size)
    {
        lock (_gate)
        {
            _windowFloor = Math.Max(_windowFloor, size);
            return _windowFloor;
        }
    }

    /// <summary>The largest context window any model call of this round asked for so far, or 0 before the first.</summary>
    public int WindowFloor
    {
        get
        {
            lock (_gate)
            {
                return _windowFloor;
            }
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

    /// <summary>One sentence for the run log: the calls, the prompt tokens and the time to read them, the answer tokens and the time to write them, then a clause on how alike the starts of the prompts were. Null when no call reported timings.</summary>
    public string? DescribeModelCalls()
    {
        lock (_gate)
        {
            if (ModelCalls == 0)
            {
                return null;
            }

            static string Rate(long tokens, double seconds) => seconds > 0 ? $"{tokens / seconds:0.0} tokens/s" : "no time reported";
            System.Globalization.CultureInfo c = System.Globalization.CultureInfo.InvariantCulture;
            return string.Create(c, $"{ModelCalls} model call{(ModelCalls == 1 ? string.Empty : "s")}: prompt {_total.PromptTokens} tokens in {_total.PromptEvalSeconds:0.0} s ({Rate(_total.PromptTokens, _total.PromptEvalSeconds)}), " +
                $"answer {_total.EvalTokens} tokens in {_total.EvalSeconds:0.0} s ({Rate(_total.EvalTokens, _total.EvalSeconds)}), model load {_total.LoadSeconds:0.0} s, total {_total.TotalSeconds:0.0} s.") + _prefixes.Describe();
        }
    }

    /// <summary>
    /// How the last model call ended and what it held, as Ollama reports it: the prompt tokens, the answer tokens and the reason it
    /// stopped ("stop" for a finished answer, "length" for one cut by its cap). Says so when no call reported anything, so a reply
    /// with no text can be told from a call that never reached the machine.
    /// </summary>
    public string DescribeEnd()
    {
        lock (_gate)
        {
            return ModelCalls == 0
                ? "the machine reported no model call"
                : $"{ModelCalls} model call{(ModelCalls == 1 ? string.Empty : "s")}, prompt {_total.PromptTokens} tokens, answer {_total.EvalTokens} tokens, ended: {_doneReason ?? "no reason reported"}";
        }
    }

    /// <summary>Whether the last model call that reported a reason was cut off by its answer cap (the reason is "length").</summary>
    public bool EndedByLength
    {
        get
        {
            lock (_gate)
            {
                return string.Equals(_doneReason, "length", StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    /// <summary>Told of each tool call as the model makes it, in order. The runner uses it to see that a model call is still working.</summary>
    public Action<string, string?>? Observed { get; set; }

    /// <summary>How much of a command the run log keeps.</summary>
    private const int LoggedCommandCharacters = 200;

    /// <summary>Told of each web lookup a stuck step's model makes, with its query or URL, so the run log shows what left the LAN.</summary>
    public Action<string, string>? WebLookup { get; set; }

    /// <summary>Passes one web lookup of a stuck step's model to the <see cref="WebLookup"/> observer, when one is set.</summary>
    public void RecordWebLookup(string toolName, string target) => WebLookup?.Invoke(toolName, target);

    /// <summary>
    /// Told of each test command the model ran, with its family, outcome class and printed output; answers what the stuck-step guard
    /// makes of it (see <see cref="StuckStepGuard"/>). Null when the guard is off.
    /// </summary>
    public Func<string, OutcomeClass, string?, StuckDecision>? StuckGuard { get; set; }

    /// <summary>Counts identical commands run in a row with no file changed in between (see <see cref="RepeatedRunWatch"/>).</summary>
    public RepeatedRunWatch RepeatedRuns { get; } = new();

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
    public bool RepairRound { get; init; }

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
