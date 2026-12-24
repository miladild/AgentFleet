namespace AgentFleet;

/// <summary>
/// Classification of a failed round: the environment, the infrastructure, a broken check, code progress, a stall or
/// no edit at all.
/// </summary>
internal static partial class PlanFailure
{
    /// <summary>
    /// Sorts a round's failure into the class that decides what the runner does next. The exception is read first,
    /// then the check output; a repeated output is compared with the previous round.
    /// </summary>
    public static FailureClass Classify(
        FailureCause? exception,
        string? checkOutput,
        IReadOnlyList<FailureRound> roundHistory,
        int filesChanged = 0,
        bool editToolCalled = false)
    {
        if (exception?.Kind == FailureCauseKind.PathRefused) return FailureClass.Unknown;

        // A test that passed says nothing about the failure, whatever its name says ("file not found gives a 404").
        string checkEvidence = string.Join('\n', (checkOutput ?? string.Empty).Split('\n').Where(line => TestOutputText.PassedTestName(line) is null));
        string evidence = string.Join('\n', new[] { exception?.Text, checkEvidence }.Where(value => !string.IsNullOrWhiteSpace(value)));
        if (EnvironmentFailure().IsMatch(evidence)) return FailureClass.Environment;
        if (exception?.Kind == FailureCauseKind.Infrastructure || MissingLlamaServer().IsMatch(evidence))
        {
            return FailureClass.Infra;
        }

        if (exception is not null)
        {
            // An environment pattern in the evidence was already answered above.
            return exception.Kind == FailureCauseKind.Unauthorized ? FailureClass.Environment : FailureClass.Unknown;
        }

        if (IsCheckDefect(evidence)) return FailureClass.CheckDefect;

        FailureFingerprint current = FailureSignature(checkOutput);
        if (current.Size == 0) return FailureClass.Unknown;

        return ClassifyRepeat(current, roundHistory, filesChanged, editToolCalled);
    }

    // A syntax error in a project source file is the code's fault, not the check's; the verify command's own parser errors have no such file.
    // An error quoted in the details of a test that ran is the test's failure, not the check's.
    private static bool IsCheckDefect(string evidence)
    {
        string outsideTests = WithoutTestFailureDetails(evidence);
        return (CheckSyntaxError().IsMatch(outsideTests) && !InSourceFile(outsideTests)) || MissingCheckInput().IsMatch(outsideTests);
    }

    private static FailureClass ClassifyRepeat(
        FailureFingerprint current,
        IReadOnlyList<FailureRound> roundHistory,
        int filesChanged,
        bool editToolCalled)
    {
        FailureRound? previous = roundHistory.LastOrDefault(round => !string.IsNullOrWhiteSpace(round.Signature));
        if (previous is not null)
        {
            if (string.Equals(previous.Signature, current.Value, StringComparison.Ordinal))
            {
                return filesChanged == 0 ? FailureClass.Stall : FailureClass.CodeProgress;
            }

            if (NarrowsEarlierItems(previous, current))
            {
                return FailureClass.CodeProgress;
            }
        }

        if (!editToolCalled && filesChanged == 0) return FailureClass.NoOp;
        return FailureClass.CodeProgress;
    }

    private static bool NarrowsEarlierItems(FailureRound previous, FailureFingerprint current)
    {
        string[] previousItems = previous.Signature!.StartsWith("sha256:", StringComparison.Ordinal)
            ? []
            : previous.Signature.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        return current.Items.Count > 0 && previousItems.Length > current.Items.Count &&
            current.Items.All(item => previousItems.Contains(item, StringComparer.OrdinalIgnoreCase));
    }
}
