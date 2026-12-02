using System.Text.Json;

namespace AgentFleet;

/// <summary>Reads and writes a plan's JSON record, and the readable copies kept beside it.</summary>
internal sealed partial class FleetPlanStore
{
    private PlanRecord? TryRead(string path)
    {
        try
        {
            return JsonSerializer.Deserialize<PlanRecord>(File.ReadAllText(path), SerializerOptions);
        }
        catch (Exception exception) when (exception is JsonException or IOException)
        {
            return null;
        }
    }

    private void Save(PlanRecord plan)
    {
        string path = PathFor(plan.Id);
        byte[] json = System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(plan, SerializerOptions));

        // The plan file is what a restart resumes from, so it must never be half written. It is flushed to the disk before the swap,
        // and a virus scanner holding the file for a moment is waited out rather than stopping a plan in the night.
        AtomicFile.WriteAllBytes(path, json, new AtomicWrite(Flush: true, Retries: 4));

        WriteReadableCopies(plan);
    }

    // A readable copy next to the data, so a run left going overnight can be read with any text
    // viewer. Best effort: the JSON is the record, this is for people.
    private void WriteReadableCopies(PlanRecord plan)
    {
        try
        {
            File.WriteAllText(Path.Combine(_directory, plan.Id + ".md"), PlanDocuments.ToMarkdown(plan));
            if (plan.Events is { Count: > 0 })
            {
                File.WriteAllText(Path.Combine(_directory, plan.Id + ".report.md"), PlanDocuments.ToReportMarkdown(plan));
            }
        }
        catch (IOException)
        {
        }
    }

    private string PathFor(string id) => Path.Combine(_directory, id + ".json");
}
