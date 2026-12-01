namespace AgentFleet.Tests;

/// <summary>
/// Characterisation tests for FleetFunctionInvoker: wiring of policy checks, gate blocks, loop guard markers,
/// termination conditions, and journal recording.
/// </summary>
[Collection(ContextTestBase.SqliteRecordCollection)]
public sealed partial class FleetFunctionInvokerTests : ContextTestBase
{
}
