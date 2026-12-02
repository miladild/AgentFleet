namespace AgentFleet;

/// <summary>One value the model fills in for a custom tool's command.</summary>
/// <param name="Name">Matches a {name} placeholder in the command or working folder.</param>
/// <param name="Description">What the model should pass, for example "path to the test project".</param>
/// <param name="Required">A required value the model leaves out is an error; an optional one drops its whole argument.</param>
internal sealed record FleetCustomToolParameter(string Name, string? Description = null, bool Required = true);

/// <summary>
/// A tool made from a command, without writing code: "dotnet test {project}" becomes a tool the model calls with a
/// project. The command runs as a program with separate arguments, not through a shell, so a value the model passes
/// is always one argument and can never add a second command.
/// </summary>
/// <param name="Description">What the tool does, shown to the model so it knows when to call the tool.</param>
/// <param name="Command">The command line, with {placeholders} for what the model fills in. The program itself is fixed.</param>
/// <param name="Parameters">The values the model fills in, one entry per placeholder.</param>
/// <param name="WorkingDirectory">Where it runs; may contain placeholders. Missing means the backend's working folder.</param>
/// <param name="TimeoutSeconds">How long the command may run before it is stopped. Missing means the default of 120 seconds; the limit is 600.</param>
/// <param name="ReadOnly">It only reads, so it stays available while a plan waits for approval.</param>
/// <param name="Enabled">False keeps the tool in the file but does not offer it to the model.</param>
internal sealed record FleetCustomToolConfig(
    string Description,
    string Command,
    IReadOnlyList<FleetCustomToolParameter>? Parameters = null,
    string? WorkingDirectory = null,
    int? TimeoutSeconds = null,
    bool ReadOnly = false,
    bool Enabled = true);
