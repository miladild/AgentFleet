using System.Globalization;

namespace AgentFleet;

/// <summary>Settings for the run_command shell tool, read from configuration when the backend starts.</summary>
internal sealed class HubShellOptions
{
    private HubShellOptions(TimeSpan executionTimeout)
    {
        ExecutionTimeout = executionTimeout;
    }

    /// <summary>The longest a shell command may run before it is stopped.</summary>
    public TimeSpan ExecutionTimeout { get; }

    /// <summary>
    /// Reads SHELL_EXECUTION_TIMEOUT_SECONDS (an integer from 1 to 600, default 120). A bad value stops startup
    /// rather than falling back quietly, so the limit in effect is always the one configured.
    /// </summary>
    public static HubShellOptions Load(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        string? rawValue = configuration["SHELL_EXECUTION_TIMEOUT_SECONDS"];
        int seconds = 120;
        if (!string.IsNullOrWhiteSpace(rawValue))
        {
            if (!int.TryParse(rawValue, NumberStyles.None, CultureInfo.InvariantCulture, out seconds) ||
                seconds is < 1 or > 600)
            {
                throw new InvalidOperationException(
                    "SHELL_EXECUTION_TIMEOUT_SECONDS must be an integer between 1 and 600.");
            }
        }

        return new HubShellOptions(TimeSpan.FromSeconds(seconds));
    }
}
