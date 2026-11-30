using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace AgentFleet;

/// <summary>
/// Composition of the agent pipeline. Five rules govern the architecture:
/// 1. Context fitting happens once, per machine, in the node client (ContextSizeChatClient).
/// 2. The tools a model is offered are decided in one place: the tool registry through DynamicToolsChatClient.
/// 3. Tool-call policy lives in the function invoker (FleetFunctionInvoker).
/// 4. Conversation history has one owner: the session store.
/// 5. New hooks use the framework's extension points (middleware, the function-invocation hook, context providers for adding instructions, the session store).
/// </summary>
internal static class FleetHarness
{
    /// <summary>
    /// Build the agent chat client from the fleet client and supporting services.
    /// </summary>
    internal static IChatClient BuildAgentClient(
        IChatClient fleetClient,
        FleetToolRegistry toolRegistry,
        FleetContextJournal journal,
        FleetPlanModeService planModeService,
        FleetFunctionInvoker invoker,
        ILoggerFactory loggerFactory,
        bool recoveryNoteEnabled = false)
    {
        var builder = new ChatClientBuilder(fleetClient);
        if (recoveryNoteEnabled)
        {
            // Added only when the setting is on, so with it off the chain and the model input are exactly as before.
            builder.Use(inner => new ChatRecoveryNoteClient(inner, journal, enabled: true));
        }

        return builder
            // The current tool list goes onto the request before anything looks for a tool by name.
            .Use(inner => new DynamicToolsChatClient(inner, toolRegistry, (messages, options, toolName) =>
                PlanRunnerToolPolicy.Offers(
                    toolName,
                    fromRunner: RunnerCallContext.IsRunnerCall(options),
                    role: RunnerCallContext.Role(options),
                    disputeOffered: RunnerCallContext.DisputeOffered(options),
                    webOffered: RunnerCallContext.WebOffered(options)) &&
                ContextTools.ShouldOffer(
                    toolName,
                    hasContext: journal.Current is not null,
                    planModeOn: planModeService.Effective,
                    fromPlanRunner: RunnerCallContext.IsRunnerCall(options),
                    lastUserText: messages.LastOrDefault(message => message.Role == ChatRole.User)?.Text)))
            .UseFunctionInvocation(loggerFactory, invocation =>
            {
                invocation.IncludeDetailedErrors = true;
                invocation.MaximumIterationsPerRequest = 200;
                invocation.MaximumConsecutiveErrorsPerRequest = 6;
                invocation.FunctionInvoker = invoker.InvokeAsync;
            })
            // Inside the function-invocation layer, so it sees each model answer of a request (see UnofferedToolCallGuard).
            .Use(inner => new UnofferedToolCallGuard(inner))
            .Build();
    }

    /// <summary>
    /// The agent: the framework's HarnessAgent over the agent client. Its parts that the fleet does its own way are off: its
    /// default instructions (they ask a model to explain its reasoning between tool calls, the opposite of what the plan steps
    /// measured), its compaction (fitting is per machine, in the node client), its web search (the fleet's own web tools are
    /// used), skills, to-dos, modes, file memory, its tool auto-approval and its telemetry (the agent is instrumented with the
    /// fleet's allow-list). The agent client keeps its own function invocation innermost, so every tool call, the harness's
    /// included, passes the fleet's tool policy once.
    /// </summary>
    internal static HarnessAgent BuildAgent(IChatClient agentClient, string instructions, IList<AITool> tools,
        IEnumerable<AIContextProvider> contextProviders, ILoggerFactory? loggerFactory = null) =>
        agentClient.AsHarnessAgent(new HarnessAgentOptions
        {
            Name = "fleet",
            Description = "Local coding assistant routed across the available fleet",
            HarnessInstructions = "",
            ChatOptions = new ChatOptions { Instructions = instructions, Tools = tools },
            AIContextProviders = [.. contextProviders],
            // No MaxContextWindowTokens or CompactionStrategy: the harness compacts nothing.
            DisableWebSearch = true,
            DisableAgentSkillsProvider = true,
            DisableTodoProvider = true,
            DisableAgentModeProvider = true,
            DisableFileMemory = true,
            DisableToolAutoApproval = true,
            DisableOpenTelemetry = true,
        }, loggerFactory);
}

/// <summary>
/// A plan runner's request (ruler, reviewer, auditor, step worker) is offered a set of tools. A call to any other name is not
/// something the function invoker can run: the framework answers it with "not found" and goes on asking, up to its iteration cap.
/// The first such call gets a note, in the model's own answer, listing the tools the request has. A further such call after
/// the note ends the turn. Chat requests pass through untouched, because a client's own tools must come back to the client.
/// </summary>
internal sealed class UnofferedToolCallGuard(IChatClient inner) : DelegatingChatClient(inner)
{
    private const string NotePrefix = "Fleet note:";

    public override async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        IList<ChatMessage> history = messages as IList<ChatMessage> ?? messages.ToList();
        ChatResponse response = await base.GetResponseAsync(history, options, cancellationToken);
        if (options?.AdditionalProperties?.ContainsKey(FleetRoutingChatClient.RunnerTierKey) != true)
        {
            return response;
        }

        HashSet<string> offered = (options.Tools ?? []).Select(tool => tool.Name).ToHashSet(StringComparer.Ordinal);
        bool Unoffered(AIContent content) => content is FunctionCallContent call && !offered.Contains(call.Name);
        ChatMessage? carrier = response.Messages.FirstOrDefault(message => message.Contents.Any(Unoffered));
        if (carrier is null)
        {
            return response;
        }

        bool noted = history.Any(message => message.Contents.OfType<TextContent>().Any(text => text.Text.StartsWith(NotePrefix, StringComparison.Ordinal)));
        if (!noted)
        {
            string names = offered.Count == 0 ? "none" : string.Join(", ", offered.Order(StringComparer.Ordinal));
            string tool = carrier.Contents.OfType<FunctionCallContent>().First(call => !offered.Contains(call.Name)).Name;
            // The line break keeps the model's own words off the note's line: a ruling is read line by line.
            carrier.Contents.Insert(0, new TextContent($"{NotePrefix} the tool '{tool}' is not offered in this request. The tools you may call here are: {names}.\n"));
            return response;
        }

        // Repeated after the note: the unknown calls are dropped, and when nothing else was asked for the turn ends here.
        foreach (ChatMessage message in response.Messages)
        {
            message.Contents = message.Contents.Where(content => !Unoffered(content)).ToList();
        }

        if (!response.Messages.Any(message => message.Contents.OfType<FunctionCallContent>().Any()))
        {
            ChatMessage last = response.Messages.Last();
            string separator = last.Contents.OfType<TextContent>().Any(text => text.Text.Length > 0) ? "\n" : string.Empty;
            last.Contents.Add(new TextContent($"{separator}{NotePrefix} the turn ended: the model called a tool that is not offered in this request after the note."));
        }

        return response;
    }
}
