using Serilog;

namespace AgentFleet;

/// <summary>Host setup that runs before any service is registered: the Windows service hook and the rolling log file.</summary>
internal static class FleetHostLogging
{
    /// <summary>Sets up the host to run as a Windows service and to write a rolling daily log file next to the program.</summary>
    public static void UseFleetHost(this WebApplicationBuilder builder)
    {
        // No-ops when run normally (dotnet run, F5, etc.) - only changes behavior when
        // Windows Service Control Manager actually launches this as a service, so dev
        // workflow is unaffected. Lets this run as a real background Windows Service
        // without IIS: see "Run it all the time" in docs/getting-started.md (scripts/Install-Autostart.ps1).
        builder.Host.UseWindowsService();

        // Deployed as a Windows Service, stdout goes nowhere and nothing was reaching
        // Windows Event Log either - there was no way to see what the backend was
        // doing short of attaching a debugger. A plain rolling text file next to the
        // exe fixes that: `tail`/open logs\agent-*.log to watch requests, routing
        // decisions, and errors as they happen.
        builder.Host.UseSerilog((context, loggerConfiguration) => loggerConfiguration
            .MinimumLevel.Information()
            // ASP.NET Core's own request/HttpClient logging at Information level floods
            // the file with framework noise for every hop - raised to Warning so the
            // log reads as "what the fleet did," not "what ASP.NET Core did."
            .MinimumLevel.Override("Microsoft", Serilog.Events.LogEventLevel.Warning)
            .MinimumLevel.Override("System", Serilog.Events.LogEventLevel.Warning)
            .Enrich.FromLogContext()
            .WriteTo.Console()
            .WriteTo.File(
                Path.Combine(AppContext.BaseDirectory, "logs", "agent-.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 14,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}"));
    }
}
