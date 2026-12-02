namespace AgentFleet;

/// <summary>The code sandbox settings: saving, its SSH key, testing and preparing it.</summary>
internal static class SandboxEndpoints
{
    /// <summary>Maps the sandbox routes: saved settings, the SSH key and connection, and preparing the sandbox.</summary>
    public static void Map(WebApplication app, FleetConfigStore fleetConfigStore, SandboxHolder sandbox, Microsoft.Extensions.Logging.ILogger sandboxLogger, IConfiguration configuration)
    {
        MapSettingsRoutes(app, fleetConfigStore, sandbox, configuration);
        MapKeyAndConnectionRoutes(app, fleetConfigStore, configuration);
        MapPrepareRoutes(app, fleetConfigStore, sandboxLogger, configuration);
    }

    // The saved sandbox settings: reading them and saving them.
    private static void MapSettingsRoutes(WebApplication app, FleetConfigStore fleetConfigStore, SandboxHolder sandbox, IConfiguration configuration)
    {
        var group = app.MapGroup("/api/setup/sandbox");
        // keyPath: describe that key instead (the settings form asks while someone types a path).
        group.MapGet("", (string? keyPath) =>
            Results.Json(SandboxPayload(fleetConfigStore, sandbox, keyPathAsked: string.IsNullOrWhiteSpace(keyPath) ? null : keyPath.Trim())));

        group.MapPut("", (FleetSandboxConfig request) =>
        {
            FleetSandboxConfig cleaned = CleanSandbox(fleetConfigStore, request);
            (DockerSandboxOptions? options, string? error) = ResolveSandbox(configuration, cleaned);
            if (options is null)
            {
                return Results.BadRequest(new { error });
            }

            fleetConfigStore.Save(fleetConfigStore.Current with { Sandbox = cleaned });
            sandbox.Apply(options);
            return Results.Json(SandboxPayload(fleetConfigStore, sandbox, $"Saved and applied: {options.Summary}."));
        });
    }

    // The SSH key and the connection to the sandbox machine: making a key, testing the connection, installing the key.
    private static void MapKeyAndConnectionRoutes(WebApplication app, FleetConfigStore fleetConfigStore, IConfiguration configuration)
    {
        var group = app.MapGroup("/api/setup/sandbox");
        group.MapPost("/key", (SandboxKeyRequest request) => CreateKey(request));

        group.MapPost("/test", (FleetSandboxConfig request, CancellationToken cancellationToken) =>
            TestConnectionAsync(fleetConfigStore, configuration, request, cancellationToken));

        // The password is used for this one connection and is never stored or logged.
        group.MapPost("/install-key", (SandboxKeyInstallRequest request, CancellationToken cancellationToken) =>
            InstallKeyAsync(request, cancellationToken));
    }

    private static IResult CreateKey(SandboxKeyRequest request)
    {
        try
        {
            return Results.Json(SandboxSetup.CreateKey(request.Path));
        }
        catch (Exception exception) when (FileErrors.IsExpectedOrArgument(exception))
        {
            return Results.BadRequest(new { error = exception.Message });
        }
    }

    private static async Task<IResult> TestConnectionAsync(
        FleetConfigStore fleetConfigStore,
        IConfiguration configuration,
        FleetSandboxConfig request,
        CancellationToken cancellationToken)
    {
        (DockerSandboxOptions? options, string? error) = ResolveSandbox(configuration, CleanSandbox(fleetConfigStore, request));
        return options is null
            ? Results.BadRequest(new { error })
            : Results.Json(await SandboxSetup.TestAsync(options, cancellationToken));
    }

    private static async Task<IResult> InstallKeyAsync(SandboxKeyInstallRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Host) || string.IsNullOrWhiteSpace(request.User) || string.IsNullOrEmpty(request.Password))
        {
            return Results.BadRequest(new { error = "Enter the machine's address, the account and its password." });
        }

        int port = request.Port ?? 22;
        if (port is < 1 or > 65535)
        {
            return Results.BadRequest(new { error = "The ssh port must be between 1 and 65535." });
        }

        var login = new SshPasswordLogin(request.Host.Trim(), port, request.User.Trim(), request.Password);
        return Results.Json(await SandboxSetup.InstallKeyAsync(
            login,
            string.IsNullOrWhiteSpace(request.KeyPath) ? SandboxSetup.DefaultKeyPath() : request.KeyPath.Trim(),
            string.IsNullOrWhiteSpace(request.HostKey) ? null : request.HostKey.Trim(),
            cancellationToken));
    }

    // Starting the preparation of the sandbox machine.
    private static void MapPrepareRoutes(WebApplication app, FleetConfigStore fleetConfigStore, Microsoft.Extensions.Logging.ILogger sandboxLogger, IConfiguration configuration)
    {
        var group = app.MapGroup("/api/setup/sandbox");
        group.MapPost("/prepare", (FleetSandboxConfig request) =>
        {
            (DockerSandboxOptions? options, string? error) = ResolveSandbox(configuration, CleanSandbox(fleetConfigStore, request));
            if (options is null || options.Mode == SandboxMode.Off)
            {
                return Results.BadRequest(new { error = error ?? "The sandbox is switched off: there is nothing to prepare." });
            }

            SandboxSetup.StartPrepare(options, sandboxLogger);
            return Results.Json(SandboxSetup.PrepareStatus);
        });
    }

    // The sandbox settings: what is saved, what is in use, and the fleet's SSH key (only ever its public half).
    private static object SandboxPayload(FleetConfigStore fleetConfigStore, SandboxHolder sandbox, string? message = null, string? keyPathAsked = null)
    {
        FleetSandboxConfig saved = fleetConfigStore.Current.Sandbox ?? new FleetSandboxConfig();
        DockerSandboxOptions active = sandbox.Options;
        string keyPath = keyPathAsked ?? saved.KeyPath ?? (active.Mode == SandboxMode.Ssh ? active.KeyPath : SandboxSetup.DefaultKeyPath());
        return new
        {
            saved,
            active = new
            {
                mode = active.Mode.ToString().ToLowerInvariant(),
                summary = active.Summary,
                host = active.Host,
                port = active.Port,
                user = active.User,
                keyPath = active.KeyPath,
                sudo = active.UseSudo,
                timeoutSeconds = (int)active.ExecutionTimeout.TotalSeconds,
                hostKey = active.HostKey
            },
            key = SandboxSetup.ReadKey(keyPath),
            defaultKeyPath = SandboxSetup.DefaultKeyPath(),
            defaultUser = Environment.UserName,
            dockerOnThisMachine = QuickProcess.FindOnPath("docker") is not null,
            prepare = SandboxSetup.PrepareStatus,
            message
        };
    }

    // Trims the saved form values and forgets a remembered host key that belongs to a different host.
    private static FleetSandboxConfig CleanSandbox(FleetConfigStore fleetConfigStore, FleetSandboxConfig request)
    {
        static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        string? mode = Clean(request.Mode)?.ToLowerInvariant();
        FleetSandboxConfig cleaned = request with
        {
            Mode = mode is "auto" ? null : mode,
            Host = Clean(request.Host),
            User = Clean(request.User),
            KeyPath = Clean(request.KeyPath),
            HostKey = Clean(request.HostKey)
        };

        // A remembered identity belongs to one machine: carried over to another host it would lock that one out.
        FleetSandboxConfig? saved = fleetConfigStore.Current.Sandbox;
        if (cleaned.HostKey is not null && saved?.HostKey == cleaned.HostKey &&
            !string.Equals(saved.Host, cleaned.Host, StringComparison.OrdinalIgnoreCase))
        {
            cleaned = cleaned with { HostKey = null };
        }

        return cleaned;
    }

    private static (DockerSandboxOptions? Options, string? Error) ResolveSandbox(IConfiguration configuration, FleetSandboxConfig candidate)
    {
        try
        {
            return (DockerSandboxOptions.Resolve(candidate, configuration), null);
        }
        catch (InvalidOperationException exception)
        {
            return (null, exception.Message);
        }
    }
}
