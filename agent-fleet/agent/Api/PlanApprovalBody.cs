using System.Text.Json;

namespace AgentFleet;

/// <summary>
/// Reads the approval options from a plan approve call. A bare POST with no body and no content type is allowed, and it
/// keeps the options the plan already has; a bound body parameter would refuse that call with 415 before the body is checked.
/// </summary>
internal static class PlanApprovalBody
{
    /// <summary>Returns the options from the body, empty when there is no JSON body, or the error when the body is not valid JSON.</summary>
    internal static async Task<(PlanApprovalRequest? Request, string? Error)> ReadAsync(HttpRequest http, CancellationToken cancellationToken)
    {
        if (http.ContentLength is null or 0 || !http.HasJsonContentType())
        {
            return (new PlanApprovalRequest(), null);
        }

        try
        {
            return (await http.ReadFromJsonAsync<PlanApprovalRequest>(cancellationToken) ?? new PlanApprovalRequest(), null);
        }
        catch (JsonException)
        {
            return (null, "The request body is not valid JSON.");
        }
    }
}
