namespace AgentFleet;

/// <summary>
/// The model call of one model attempt. The ambient scopes (journal, hub, worker, edit check) are opened in the method that awaits
/// the call, because an AsyncLocal set in a method that is awaited does not flow back to its caller.
/// </summary>
internal sealed partial class ModelAttemptRunner
{
    private sealed partial class AttemptRun
    {
        // Sends the step's message to the model, then finishes the edit check and records the reply (the scopes stay open for both).
        private async Task CallModelAsync()
        {
            // A rewrite is sent on its own: no record of the plan is put into it.
            using IDisposable? scope = _services.Journal is not null && _contextId is not null && !_conversation.Rewrite
                ? _services.Journal.Push(new FleetRequestIdentity(_contextId, _runId, "plan-runner", FleetPlanContext.StepTaskId(_plan.Id, _step.Id)))
                : null;
            // dispute_test is offered to an ordinary step while frozen tests are in play, and a dispute from any other reply is not read.
            bool disputeOffered = !_options.IsTestFirstTestsStep(_step) && _options.TestFirst == TestFirstMode.On && _plan.FrozenTests is { Count: > 0 };
            bool webOffered = !_conversation.Rewrite && _prompt.WebLookupOffered(_step);
            // The tools are offered to every call of the step; only the note and the log line wait for repeated failures.
            bool webAdvised = webOffered && _prompt.WebLookupAdvised(_plan, _step);
            if (webAdvised)
            {
                _prompt.RecordWebLookupOffered(_plan, _step, _attempt, RoundScope(_modelMachine, _machine), _machine);
            }

            _activity.WebLookup = (toolName, target) => _store.AddEvent(_at.PlanId,
                _at.Event(WebLookupEvent, $"{toolName}: {RunText.Cut(target, WebLookupDetailCharacters)}") with { Node = _machine });
            StepAgentReply reply;
            using IDisposable? hubScope = _stage.Worker is null ? _collaborators.FrozenTests.HubFrozenScopeFor(_plan) : null;
            using (IDisposable? workerScope = _stage.Worker?.Enter())
            {
                // The edit check looks at each file edit the model makes; the context is ambient for the model call only.
                using IDisposable? editCheckScope = _stage.EditCheck is null ? null : EditCheckContext.Push(_stage.EditCheck);
                string message = _prompt.Prepare(
                    new AttemptPromptInput(_plan, _step, _attempt, _conversation, _lastFailure, _stage.FileContext, _stage.Worker, _machine, _retryRoute,
                        _parallelGroup, _contextId is not null, _activity),
                    disputeOffered, webOffered, webAdvised);

                Task<StepAgentReply> call = StartModelCall(message);
                reply = await _stall.WaitAsync(call, _attemptCancellation, _cancellationToken);
                reply = await ReaskWrittenOutCallAsync(reply);
                if (_conversation.Rewrite && !_conversation.VerifyOnly)
                {
                    reply = await _rewriter.WriteAsync(reply, _plan, _step, RoundScope(_modelMachine, _machine), _machine, _attemptCancellation.Token);
                }
            }
            string? editCheckNote = await FinishEditCheckAsync();
            _stage.EditCheck = null;
            string summary = reply.Text;

            RecordModelEnded(summary, _stopwatch.Elapsed, editCheckNote);

            _result = SucceededAttempt(reply, summary, disputeOffered);
        }

        // A reply that made no tool call but wrote one out as text (or continued the shortened-history note) is asked once more in the
        // same round, and the first reply is dropped. A second such reply is used as it is, as any reply without a call is.
        private async Task<StepAgentReply> ReaskWrittenOutCallAsync(StepAgentReply reply)
        {
            if (_conversation.Rewrite || _conversation.VerifyOnly || reply.ToolCalls != 0 || !WrittenOutCall.Looks(reply.Text))
            {
                return reply;
            }

            _store.AddEvent(_at.PlanId, _at.Event(WrittenOutCallEvent, "The reply wrote a tool call out as text and made no call; asked once more to call it through the tool interface.") with { Node = _machine });
            // The first reply may have taken most of the stall limit; the second call starts its own wait.
            _stall.Progress();
            Task<StepAgentReply> again =_conversation.Session.SendAsync(WrittenOutCall.Reask, _tier, _modelMachine, _attemptCancellation.Token);
            return await _stall.WaitAsync(again, _attemptCancellation, _cancellationToken);
        }

        // Starts the model call for a message. A verify-only round makes no model call: its corrected test already passes the check.
        private Task<StepAgentReply> StartModelCall(string message) =>
            _conversation.VerifyOnly
                ? Task.FromResult(new StepAgentReply("No model round: the corrected test passes the check.", 0, false))
                : _conversation.Session.SendAsync(
                    message,
                    _tier,
                    _modelMachine,
                    _attemptCancellation.Token);
    }
}
