namespace AgentFleet;

/// <summary>
/// What the plan runner does when a step's approved check fails. The model is not restarted from zero: the failure goes
/// back into the conversation it already has (a round), and only when rounds stop paying off does the step climb a rung:
/// 1 the requested tier, 2 the hub model continuing the same conversation, 3 a fresh conversation on the hub that starts
/// from a brief. A plan that does not allow hub rescue has no hub rung: its third rung is a fresh conversation on a worker.
/// </summary>
internal static partial class RepairLadder
{
    /// <summary>The rounds a rung gets before the step climbs, when the settings do not give another number.</summary>
    public const int DefaultRoundsPerRung = FleetSettings.DefaultPlanRoundsPerRung;

    /// <summary>Rung 1: the model tier the step was asked for.</summary>
    public const int RequestedTierRung = 1;

    /// <summary>Rung 2: the hub model, continuing the same conversation.</summary>
    public const int HubRung = 2;

    /// <summary>Rung 3: a fresh conversation, started from a brief of what was tried.</summary>
    public const int FreshRung = 3;

    /// <summary>The name of a rung as the messages to the model say it.</summary>
    public static string Name(int rung) => rung switch
    {
        RequestedTierRung => "the requested tier",
        HubRung => "the hub model, same conversation",
        _ => "a fresh conversation with a brief"
    };

    /// <summary>
    /// What to do after a round whose check failed. A round that changed nothing (no edit, or the same failures with no
    /// file changed) cannot be improved by another round on the same model, so it climbs at once; otherwise a rung gets
    /// its round budget first.
    /// </summary>
    public static RepairDecision Decide(int rung, int roundsInRung, int roundsPerRung, RoundNoChange noChange, bool hubRungAvailable)
    {
        // A round that changed nothing sends the step up a rung at once, but the last rung has nowhere to go: there it is spent like any
        // other round. Measured (benchmark p2, a standard worker): four of six parked steps ended on one round of a fresh conversation
        // in which the model answered, or ran commands, and changed no file; the rung's other two rounds were never tried.
        if ((!noChange.Occurred || rung == FreshRung) && roundsInRung < roundsPerRung)
        {
            return new RepairDecision(RepairMove.NextRound, rung, string.Empty);
        }

        string why = noChange.Occurred
            ? noChange.Why
            :$"{roundsInRung} round{(roundsInRung == 1 ? string.Empty : "s")} on this rung did not get the check passing";
        return rung switch
        {
            RequestedTierRung when hubRungAvailable => new RepairDecision(RepairMove.ContinueOnHub, HubRung, why),
            RequestedTierRung or HubRung => new RepairDecision(RepairMove.FreshConversation, FreshRung, why),
            _ => new RepairDecision(RepairMove.GiveUp, rung, why)
        };
    }
}
