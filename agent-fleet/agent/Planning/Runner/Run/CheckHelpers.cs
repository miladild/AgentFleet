namespace AgentFleet;

/// <summary>
/// The helpers a step's check leans on: they judge a passing check, hint at a failing one, keep the frozen tests, heal a check that
/// is broken, and repair the machine's environment for it.
/// </summary>
internal sealed record CheckHelpers(UnverifiedPass Unverified, TypecheckAdvisor Typecheck, FrozenTestKeeper FrozenTests, CheckHealer Healer,
    EnvironmentRepairer Environment);
