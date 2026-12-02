namespace AgentFleet;

/// <summary>
/// The first-run side of the config store: the config written when no file exists yet, built from the app settings.
/// </summary>
internal sealed partial class FleetConfigStore
{
    // One local node and nothing machine-specific: the file is created so it can be
    // edited, and any further machines are added by whoever owns this deployment.
    private static FleetConfig SeededConfig(IConfiguration configuration) => new(
            TriageModel: configuration["TRIAGE_OLLAMA_MODEL"] ?? "llama3.2:latest",
            Mode: "conservative",
            PlanModeEnabled: false,
            Nodes:
            [
                new FleetNodeConfig(
                    "hub",
                    configuration["HUB_OLLAMA_URL"] ?? "http://127.0.0.1:11434/v1",
                    configuration["HUB_OLLAMA_MODEL"] ?? "qwen2.5-coder:7b",
                    "this machine: coding, tools and fallback",
                    Tier: FleetTiers.Heavy,
                    Fallback: true)
            ],
            Tools: new Dictionary<string, FleetToolConfig>(StringComparer.Ordinal)
            {
                ["run_sandboxed_code"] = new FleetToolConfig(true),
                ["read_file"] = new FleetToolConfig(true),
                ["write_file"] = new FleetToolConfig(true),
                ["edit_file"] = new FleetToolConfig(true),
                ["list_directory"] = new FleetToolConfig(true),
                ["find_files"] = new FleetToolConfig(true),
                ["search_files"] = new FleetToolConfig(true),
                ["run_git_command"] = new FleetToolConfig(true),
                ["run_command"] = new FleetToolConfig(true),
                ["web_search"] = new FleetToolConfig(true),
                ["web_fetch"] = new FleetToolConfig(true),
                ["project_overview"] = new FleetToolConfig(true),
                ["move_file"] = new FleetToolConfig(true),
                ["delete_file"] = new FleetToolConfig(true),
                ["http_request"] = new FleetToolConfig(true)
            });
}
