namespace AgentFleet;

/// <summary>
/// One worker call that may lose its connection: the operation as the run log names it, the tokens that stop the call and stop the
/// reconnect pauses, the run-log place its long pauses are written to, and the test that says whether a failure is a lost connection.
/// </summary>
internal sealed record ReconnectCall(string Operation, CancellationToken OperationToken, CancellationToken PauseToken, ReconnectLog? Log = null,
    Func<Exception, CancellationToken, Task<bool>>? ShouldReconnect = null);
