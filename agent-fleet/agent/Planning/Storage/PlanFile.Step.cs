using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>Reads one step's section of a plan document: the field lines at its top, then the instructions, which are kept exactly as written.</summary>
internal static partial class PlanFile
{
    private static PlanStepInput Step(string title, string[] body)
    {
        var fields = new PlanStepFields();
        int line = 0;
        while (line < body.Length && string.IsNullOrWhiteSpace(body[line]))
        {
            line++;
        }

        // The field lines at the top of the section; the rest is the instructions, kept as written.
        for (; line < body.Length; line++)
        {
            Match field = FieldLine().Match(body[line]);
            if (!field.Success)
            {
                break;
            }

            fields.Apply(field.Groups[1].Value.ToLowerInvariant().Replace(" ", string.Empty), field.Groups[2].Value.Trim());
        }

        string detail = string.Join('\n', body[line..]).Trim();
        return new PlanStepInput(title, detail.Length > 0 ? detail : title, fields.Files, fields.Check, fields.Tier, fields.ParallelGroup,
            DependsOn: fields.DependsOn, Retries: fields.Retries, Rescue: fields.Rescue, Review: fields.Review);
    }

    [GeneratedRegex(@"^\s*[-*]\s*(?:\*\*)?(Tier|Parallel group|Depends(?: on)?|Retries|Rescue|Review|Files|Check|Verify)(?:\*\*)?\s*:\s*(.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex FieldLine();
}
