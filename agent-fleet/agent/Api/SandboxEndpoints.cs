namespace AgentFleet;

/// <summary>The code sandbox settings: saving, its SSH key, testing and preparing it.</summary>
internal static class SandboxEndpoints
{
    public static void Map(WebApplication app, FleetConfigStore fleetConfigStore, SandboxHolder sandbox, Microsoft.Extensions.Logging.ILogger sandboxLogger, IConfiguration configuration)
    {
        // The sandbox settings: what is saved, what is in use, and the fleet's SSH key (only ever its public half).
        object SandboxPayload(string? message = null, string? keyPathAsked = null)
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

        FleetSandboxConfig CleanSandbox(FleetSandboxConfig request)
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

        (DockerSandboxOptions? Options, string? Error) ResolveSandbox(FleetSandboxConfig candidate)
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

        // keyPath: describe that key instead (the settings form asks while someone types a path).
        app.MapGet("/api/setup/sandbox", (string? keyPath) =>
            Results.Json(SandboxPayload(keyPathAsked: string.IsNullOrWhiteSpace(keyPath) ? null : keyPath.Trim())));

        app.MapPut("/api/setup/sandbox", (FleetSandboxConfig request) =>
        {
            FleetSandboxConfig cleaned = CleanSandbox(request);
            (DockerSandboxOptions? options, string? error) = ResolveSandbox(cleaned);
            if (options is null)
            {
                return Results.BadRequest(new { error });
            }

            fleetConfigStore.Save(fleetConfigStore.Current with { Sandbox = cleaned });
            sandbox.Apply(options);
            return Results.Json(SandboxPayload($"Saved and applied: {options.Summary}."));
        });

        app.MapPost("/api/setup/sandbox/key", (SandboxKeyRequest request) =>
        {
            try
            {
                return Results.Json(SandboxSetup.CreateKey(request.Path));
            }
            catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
            {
                return Results.BadRequest(new { error = exception.Message });
            }
        });

        app.MapPost("/api/setup/sandbox/test", async (FleetSandboxConfig request, CancellationToken cancellationToken) =>
        {
            (DockerSandboxOptions? options, string? error) = ResolveSandbox(CleanSandbox(request));
            return options is null
                ? Results.BadRequest(new { error })
                : Results.Json(await SandboxSetup.TestAsync(options, cancellationToken));
        });

        // The password is used for this one connection and is never stored or logged.
        app.MapPost("/api/setup/sandbox/install-key", async (SandboxKeyInstallRequest request, CancellationToken cancellationToken) =>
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

            return Results.Json(await SandboxSetup.InstallKeyAsync(
                request.Host.Trim(), port, request.User.Trim(), request.Password,
                string.IsNullOrWhiteSpace(request.KeyPath) ? SandboxSetup.DefaultKeyPath() : request.KeyPath.Trim(),
                string.IsNullOrWhiteSpace(request.HostKey) ? null : request.HostKey.Trim(),
                cancellationToken));
        });

        app.MapPost("/api/setup/sandbox/prepare", (FleetSandboxConfig request) =>
        {
            (DockerSandboxOptions? options, string? error) = ResolveSandbox(CleanSandbox(request));
            if (options is null || options.Mode == SandboxMode.Off)
            {
                return Results.BadRequest(new { error = error ?? "The sandbox is switched off: there is nothing to prepare." });
            }

            SandboxSetup.StartPrepare(options, sandboxLogger);
            return Results.Json(SandboxSetup.PrepareStatus);
        });
    }
}
