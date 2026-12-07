using System.Collections.Concurrent;

namespace AgentFleet;

/// <summary>Checks the Mermaid diagram of a proposed plan and validates diagram source on request.</summary>
internal sealed class PlanDiagrams
{
    private const int MaxDiagramAttempts = 2;
    private const int MaxDiagramCharacters = 6000;

    private readonly IDiagramValidator _validator;
    private readonly ConcurrentDictionary<string, int> _diagramAttempts = new(StringComparer.Ordinal);

    /// <summary>Creates the diagram checks over the Mermaid checker.</summary>
    public PlanDiagrams(IDiagramValidator validator)
    {
        _validator = validator;
    }

    /// <summary>Checks the optional diagram. The first element is a reply to send back instead of saving the plan. Otherwise the
    /// elements are the diagram code and a note to keep with the plan. A second syntax failure for the same title keeps
    /// the plan and drops the diagram.</summary>
    internal async Task<(string? Refusal, string? Code, string? Note)> CheckDiagramAsync(string? diagram, string title, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(diagram))
        {
            return (null, null, null);
        }

        if (diagram.Length > MaxDiagramCharacters)
        {
            return ($"Error: the diagram is longer than {MaxDiagramCharacters} characters. Make it smaller and call propose_plan again.", null, null);
        }

        DiagramCheck check = await _validator.CheckAsync(diagram, cancellationToken);
        string attemptKey = title.Trim().ToLowerInvariant();
        if (check.Valid)
        {
            return (null, check.Code, check.Validated ? null : "The diagram could not be checked for syntax errors.");
        }

        int attempts = _diagramAttempts.AddOrUpdate(attemptKey, 1, (_, count) => count + 1);
        if (attempts < MaxDiagramAttempts)
        {
            return ("The plan was NOT saved because its Mermaid diagram has a syntax error:\n" +
                    $"{check.Error}\n\n" +
                    "Fix the diagram and call propose_plan again with the same steps. Put every node label in double " +
                    "quotes, for example A[\"Label (details)\"], and avoid special characters in ids.", null, null);
        }

        // A second failure: keep the plan, drop the diagram, and say so. A plan is worth
        // more than its picture.
        return (null, null, $"The diagram was left out because it kept failing to parse ({check.Error}).");
    }

    /// <summary>Checks Mermaid source with the diagram checker and returns the verdict with the source, fenced for display.</summary>
    public async Task<string> ValidateDiagramAsync(string code, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return "Error: provide Mermaid source to validate.";
        }

        if (code.Length > MaxDiagramCharacters)
        {
            return $"Error: the diagram is longer than {MaxDiagramCharacters} characters.";
        }

        DiagramCheck check = await _validator.CheckAsync(code, cancellationToken);
        string fencedCode = $"```mermaid\n{check.Code}\n```";
        if (!check.Validated)
        {
            return "The Mermaid checker is unavailable, so this source is unchecked. The checker applied its safe formatting fixes; " +
                   "you can still use or edit the source below.\n\n" + fencedCode;
        }

        return check.Valid
            ? "The Mermaid source is valid after safe formatting fixes.\n\n" + fencedCode
            : $"The Mermaid source is invalid: {check.Error}\n\nSanitized source:\n\n{fencedCode}";
    }
}
