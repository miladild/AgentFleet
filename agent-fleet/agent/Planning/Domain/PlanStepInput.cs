using System.ComponentModel;

namespace AgentFleet;

/// <summary>What the model supplies for one step when it proposes a plan.</summary>
internal sealed record PlanStepInput(
    [property: Description("Short imperative title, for example: Add the rate limiter class")] string Title,
    [property: Description("What to do and why, specific enough that a smaller model could carry it out without the rest of the conversation")] string Detail,
    [property: Description("Files this step reads or changes")] string[]? Files = null,
    [property: Description("A shell command that succeeds only if this step actually worked, for example: dotnet build, or npm test. Leave empty only if nothing can be checked automatically")] string? Verify = null,
    [property: Description("How capable a model the step needs: heavy for hard or risky work, standard for ordinary work, light for trivial edits")] string? Tier = null,
    [property: Description("Optional shared short label for two or more consecutive, independent steps that can run at the same time. Leave empty unless their files are disjoint and neither depends on the other")] string? ParallelGroup = null,
    [property: Description("Set true only when this step's project-local edits and commands are safe to repeat if the backend restarts mid-step. Otherwise false; interrupted steps then wait for user review")] bool RetrySafe = false,
    [property: Description("Numbers of the earlier steps this one needs finished first. Leave empty for the usual chain (each step needs the one before it); the last step always needs all of them. A step that cannot be finished holds back only the steps that need it")] int[]? DependsOn = null,
    [property: Description("Optional, only when the user asked: how many times the fleet may retry this step by itself before it waits for the user (0 to 5). Leave empty to use the plan's setting")] int? Retries = null,
    [property: Description("Optional, only when the user asked: allow-hub-rescue or worker-only for this step. Leave empty to use the plan's setting")] string? Rescue = null,
    [property: Description("Optional, only when the user asked: auto or off, whether a second model reads this step before it is accepted. Leave empty to use the plan's setting")] string? Review = null,
    [property: Description("tests for a step that only writes tests; empty for every other step")] string? Kind = null);
