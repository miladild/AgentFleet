namespace AgentFleet;

// The model call of one model attempt. The ambient scopes (journal, hub, worker, edit check) are opened in the method that awaits
// the call, because an AsyncLocal set in a method that is awaited does not flow back to its caller.
internal sealed partial class ModelAttemptRunner
{
    private sealed partial class AttemptRun
    {
        // Sends the step's message to the model, then finishes the edit check and records the reply (the scopes stay open for both).
        private async Task CallModelAsync()
        {
            // A rewrite is sent on its own: no record of the plan is put into it.
            using IDisposable? scope = _runner._services.Journal is not null && _contextId is not null && !_conversation.Rewrite
                ? _runner._services.Journal.Push(new FleetRequestIdentity(_contextId, _runId, "plan-runner", FleetPlanContext.StepTaskId(_plan.Id, _step.Id)))
                : null;
            // dispute_test is offered to an ordinary step while frozen tests are in play, and a dispute from any other reply is not read.
            bool disputeOffered = !_runner._options.IsTestFirstTestsStep(_step) && _runner._options.TestFirst == TestFirstMode.On && _plan.FrozenTests is { Count: > 0 };
            bool webOffered = !_conversation.Rewrite && _runner.WebLookupOffered(_plan, _step);
            if (webOffered)
            {
                _runner.RecordWebLookupOffered(_plan, _step, _attempt, _tier, _machine, _modelMachine, _conversation);
            }

            _activity.WebLookup = (toolName, target) => _runner._store.AddEvent(_at.PlanId,
                _at.Event(WebLookupEvent, $"{toolName}: {RunText.Cut(target, WebLookupDetailCharacters)}") with { Node = _machine });
            StepAgentReply reply;
            using IDisposable? hubScope = _worker is null ? _runner._frozenTests.HubFrozenScopeFor(_plan) : null;
            using (IDisposable? workerScope = _worker?.Enter())
            {
                // The edit check looks at each file edit the model makes; the context is ambient for the model call only.
                using IDisposable? editCheckScope = _editCheck is null ? null : EditCheckContext.Push(_editCheck);
                string message = _runner.PrepareAttemptMessage(_plan, _step, _attempt, _lastFailure, _fileContext, _parallelGroup, _contextId,
                    _retryRoute, _machine, _worker, _conversation, _activity, disputeOffered, webOffered);

                Task<StepAgentReply> call = StartModelCall(message);
                reply = await _stall.WaitAsync(call, _attemptCancellation, _cancellationToken);
                if (_conversation.Rewrite && !_conversation.VerifyOnly)
                {
                    reply = await _runner.WriteRewriteAsync(_plan, _step, _attempt, _tier, _machine, _modelMachine, _conversation.Rung, _conversation.Round,
                        reply, _attemptCancellation.Token);
                }
            }
            string? editCheckNote = await _runner.FinishEditCheckAsync(_editCheck, _plan, _step, _attempt);
            _editCheck = null;
            string summary = reply.Text;

            _runner.RecordModelEnded(_plan, _step, _attempt, _tier, _machine, _modelMachine, _conversation, summary, _stopwatch.Elapsed, editCheckNote, _activity);

            _result = _runner.SucceededAttempt(_step, reply, summary, _machine, _modelMachine, _worker, _work, disputeOffered);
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
