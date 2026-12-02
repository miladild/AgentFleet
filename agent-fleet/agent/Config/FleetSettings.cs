
namespace AgentFleet;

/// <summary>
/// The plan-run limits that the configuration sets at startup. Each value is read once, when the backend starts, and
/// used as given. A value is used only when it parses as an integer (current culture, the same rules as int.TryParse
/// with no style or culture argument) and lies inside its range; a missing, blank, non-numeric, out-of-range, negative
/// or too-large value gives the default. Nothing is logged for these keys.
/// </summary>
internal sealed record FleetSettings(int PlanStepToolRounds, int PlanStepMinutes, int PlanAttemptMinutes, int PlanRoundsPerRung)
{
    /// <summary>The default step clock, in minutes: four hours.</summary>
    public const int DefaultPlanStepMinutes = 240;

    /// <summary>The default longest model round, in minutes.</summary>
    public const int DefaultPlanAttemptMinutes = 30;

    /// <summary>The default number of rounds a step gets on each repair rung.</summary>
    public const int DefaultPlanRoundsPerRung = 3;

    /// <summary>Reads the limits. Each is read once.</summary>
    public static FleetSettings FromConfiguration(IConfiguration configuration) => new(
        // How many tool rounds one attempt at a plan step gets. Measured: a small worker wrote and ran the same test file for more
        // than ten minutes, and the hub once spent 34 rounds on one step. After the budget the model's turn ends and the step's own
        // check decides; a failure goes back into the same conversation as the next round (see the repair ladder in the plan runner).
        PlanStepToolRounds: ReadInt(configuration, "FLEET_PLAN_STEP_TOOL_ROUNDS", 5, 200, 25),
        // How long one plan step may work (model calls and checks, not waiting for a machine) before it stops with what it tried.
        PlanStepMinutes: ReadInt(configuration, "FLEET_PLAN_STEP_MINUTES", 5, 1440, DefaultPlanStepMinutes),
        // The longest one round of model work may run: a machine that makes 11 tokens a second needs most of 20 minutes to write a test file.
        PlanAttemptMinutes: ReadInt(configuration, "FLEET_PLAN_ATTEMPT_MINUTES", 5, 240, DefaultPlanAttemptMinutes),
        // How many rounds (model works, then the approved check runs) a step gets on each rung of the repair ladder before it
        // climbs to the next one.
        PlanRoundsPerRung: ReadInt(configuration, "FLEET_PLAN_ROUNDS_PER_RUNG", 1, 10, DefaultPlanRoundsPerRung));

    private static int ReadInt(IConfiguration configuration, string key, int min, int max, int fallback)
    {
        string? text = configuration[key];
        return int.TryParse(text, out int value) && value >= min && value <= max ? value : fallback;
    }
}
