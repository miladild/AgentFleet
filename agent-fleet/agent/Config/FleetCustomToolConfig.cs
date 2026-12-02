namespace AgentFleet;

/// <param name="Name">Matches a {name} placeholder in the command or working folder.</param>
/// <param name="Description">What the model should pass, for example "path to the test project".</param>
/// <param name="Required">A required value the model leaves out is an error; an optional one drops its whole argument.</param>
internal sealed record FleetCustomToolParameter(string Name, string? Description = null, bool Required = true);

/// <summary>
/// A tool made from a command, without writing code: "dotnet test {project}" becomes a tool the model calls with a
/// project. The command runs as a program with separate arguments, not through a shell, so a value the model passes
/// is always one argument and can never add a second command.
/// </summary>
/// <param name="Command">The command line, with {placeholders} for what the model fills in. The program itself is fixed.</param>
/// <param name="WorkingDirectory">Where it runs; may contain placeholders. Missing means the backend's working folder.</param>
/// <param name="ReadOnly">It only reads, so it stays available while a plan waits for approval.</param>
internal sealed record FleetCustomToolConfig(
    string Description,
    string Command,
    IReadOnlyList<FleetCustomToolParameter>? Parameters = null,
    string? WorkingDirectory = null,
    int? TimeoutSeconds = null,
    bool ReadOnly = false,
    bool Enabled = true);
